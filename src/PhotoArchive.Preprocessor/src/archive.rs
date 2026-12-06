use crate::analysis::{self, AnalyzedFile, is_link, metadata_score, path_key};
use crate::manifest::{ExecutionResult, FileRecord, Manifest, MediaKind};
use std::collections::{HashMap, HashSet};
use std::fs::{self, File, OpenOptions};
use std::io::{self, BufWriter, Write};
use std::path::{Path, PathBuf};
use time::macros::format_description;

pub fn plan(files: Vec<AnalyzedFile>, output: &Path) -> Vec<FileRecord> {
    let mut canonical = HashMap::new();
    for (index, file) in files.iter().enumerate() {
        let key = file.hash.as_str();
        match canonical.get_mut(key) {
            Some(best) if canonical_rank(file) > canonical_rank(&files[*best]) => *best = index,
            Some(_) => {}
            None => {
                canonical.insert(key, index);
            }
        }
    }

    let mut dated: Vec<_> = canonical
        .values()
        .copied()
        .filter(|index| {
            let file = &files[*index];
            is_media(file.kind) && file.date.is_some()
        })
        .collect();
    dated.sort_by_cached_key(|index| {
        let file = &files[*index];
        (file.date, path_key(&file.path), file.hash.clone())
    });
    let mut counts = HashMap::new();
    let mut sequences = HashMap::new();
    for index in dated {
        let day = files[index].date.expect("dated media").date();
        let count = counts.entry(day).or_insert(0);
        *count += 1;
        sequences.insert(index, *count);
    }

    let canonical_paths: HashMap<_, _> = canonical
        .into_iter()
        .map(|(hash, index)| (hash.to_owned(), (index, files[index].path.clone())))
        .collect();
    let mut reserved = HashSet::new();
    files
        .into_iter()
        .enumerate()
        .map(|(index, file)| {
            let (canonical_index, canonical_path) = &canonical_paths[&file.hash];
            let duplicate = index != *canonical_index;
            let kind = if duplicate {
                MediaKind::Duplicate
            } else {
                file.kind
            };
            let destination = destination(output, &file, kind, sequences.get(&index).copied());
            FileRecord {
                source_path: file.path,
                planned_destination: reserve(destination, &mut reserved),
                duplicate_group_id: duplicate.then(|| file.hash.clone()),
                canonical_source_path: duplicate.then(|| canonical_path.clone()),
                sha256_hash: file.hash,
                media_kind: kind,
                inferred_date: file.date,
                date_confidence: file.confidence,
                date_source: file.date_source.to_owned(),
                is_duplicate: duplicate,
                execution_result: ExecutionResult::Planned,
                error: None,
                thumbnail_path: None,
                thumbnail_status: None,
                thumbnail_error: None,
                file_size_bytes: file.size,
                date_evidence: file.evidence,
                average_color_hex: None,
                perceptual_hash: None,
            }
        })
        .collect()
}

fn canonical_rank(file: &AnalyzedFile) -> (bool, bool, u8, usize) {
    (
        file.kind == MediaKind::SupportedImage,
        file.kind == MediaKind::SupportedVideo,
        metadata_score(&file.evidence, file.date),
        file.path.to_string_lossy().encode_utf16().count(),
    )
}

pub fn is_media(kind: MediaKind) -> bool {
    matches!(kind, MediaKind::SupportedImage | MediaKind::SupportedVideo)
}

fn destination(
    output: &Path,
    file: &AnalyzedFile,
    kind: MediaKind,
    sequence: Option<u64>,
) -> PathBuf {
    let extension = analysis::extension(&file.path);
    let mut path = match kind {
        MediaKind::SupportedImage | MediaKind::SupportedVideo => output.join("Photos"),
        MediaKind::Duplicate => output.join("Duplicates"),
        MediaKind::Unsupported if matches!(extension.as_str(), "info" | "pe3" | "pe4") => {
            output.join("Unsupported").join("TechnicalMetadata")
        }
        MediaKind::Unsupported => output.join("Unsupported"),
    };
    if let Some(date) = file.date {
        let year = date.year();
        let decade = year.div_euclid(10) * 10;
        path.push(format!("{decade:04}-{:04}", decade + 9));
        path.push(format!("{year:04}"));
    } else {
        path.push("UnknownDate");
    }

    if is_media(kind) {
        match (file.date, sequence) {
            (Some(date), Some(sequence)) => path.join(format!(
                "{} - {sequence}.{extension}",
                date.format(format_description!("[year][month][day]"))
                    .expect("valid date format")
            )),
            _ => path.join(format!("UnknownDate - {}.{extension}", &file.hash[..12])),
        }
    } else {
        path.join(file.path.file_name().expect("scanned file name"))
    }
}

fn reserve(destination: PathBuf, reserved: &mut HashSet<String>) -> PathBuf {
    if reserved.insert(path_key(&destination)) {
        return destination;
    }

    let stem = destination
        .file_stem()
        .unwrap_or_default()
        .to_string_lossy();
    let extension = destination.extension().map_or(String::new(), |value| {
        format!(".{}", value.to_string_lossy())
    });
    for index in 1u64.. {
        let candidate = destination.with_file_name(format!("{stem}_{index}{extension}"));
        if reserved.insert(path_key(&candidate)) {
            return candidate;
        }
    }
    unreachable!("collision index exhausted");
}

pub fn reject_links(path: &Path) -> io::Result<()> {
    for ancestor in path
        .ancestors()
        .filter(|ancestor| !ancestor.as_os_str().is_empty())
    {
        match fs::symlink_metadata(ancestor) {
            Ok(metadata) if is_link(&metadata) => {
                return Err(io::Error::new(
                    io::ErrorKind::InvalidInput,
                    format!(
                        "Path uses a symbolic link or junction: {}",
                        ancestor.display()
                    ),
                ));
            }
            Ok(_) => {}
            Err(error) if error.kind() == io::ErrorKind::NotFound => {}
            Err(error) => return Err(error),
        }
    }
    Ok(())
}

pub fn validate_destinations(
    manifest: &Manifest,
    preview_replacing_output: bool,
) -> io::Result<()> {
    reject_links(&manifest.output_root)?;
    let mut required = 0u64;
    for file in &manifest.files {
        reject_links(&file.planned_destination)?;
        match fs::symlink_metadata(&file.planned_destination) {
            Ok(_) if preview_replacing_output => {}
            Ok(_) => {
                return Err(io::Error::new(
                    io::ErrorKind::AlreadyExists,
                    format!(
                        "Destination already exists: {}",
                        file.planned_destination.display()
                    ),
                ));
            }
            Err(error) if error.kind() == io::ErrorKind::NotFound => {}
            Err(error) => return Err(error),
        }
        required = required.saturating_add(file.file_size_bytes);
    }

    let existing_directory = manifest
        .output_root
        .ancestors()
        .find(|path| path.is_dir())
        .ok_or_else(|| io::Error::new(io::ErrorKind::NotFound, "Output drive is not available."))?;
    if fs2::available_space(existing_directory)? < required {
        return Err(io::Error::other(
            "Output drive does not have enough free space.",
        ));
    }
    Ok(())
}

pub fn copy(file: &FileRecord) -> io::Result<()> {
    reject_links(&file.source_path)?;
    reject_links(&file.planned_destination)?;
    let mut source = File::open(&file.source_path)?;
    fs::create_dir_all(
        file.planned_destination
            .parent()
            .expect("absolute destination"),
    )?;
    let mut destination = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&file.planned_destination)?;
    let result = io::copy(&mut source, &mut destination).and_then(|_| destination.sync_all());
    drop(destination);
    let verified = result.and_then(|_| {
        if analysis::hash(&file.planned_destination)? != file.sha256_hash {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "Copied file hash did not match source hash.",
            ));
        }
        Ok(())
    });
    if let Err(error) = verified {
        if let Err(cleanup_error) = fs::remove_file(&file.planned_destination) {
            return Err(io::Error::other(format!(
                "{error}. Could not remove incomplete copy: {cleanup_error}"
            )));
        }
        return Err(error);
    }
    Ok(())
}

pub fn write_manifest(path: &Path, manifest: &Manifest) -> io::Result<()> {
    write_atomic(path, |writer| {
        serde_json::to_writer_pretty(&mut *writer, manifest)?;
        writeln!(writer)
    })
}

pub fn write_log(path: &Path, manifest: &Manifest) -> io::Result<()> {
    write_atomic(path, |writer| {
        for file in &manifest.files {
            writeln!(
                writer,
                "{:?}\t{:?}\t{}\t{}\t{}",
                file.execution_result,
                file.media_kind,
                file.source_path.display(),
                file.planned_destination.display(),
                file.error
                    .as_deref()
                    .unwrap_or_default()
                    .replace(['\r', '\n', '\t'], " ")
            )?;
            if let Some(status) = file.thumbnail_status {
                writeln!(
                    writer,
                    "{status:?}\tThumbnail\t{}\t{}\t{}",
                    file.planned_destination.display(),
                    file.thumbnail_path
                        .as_deref()
                        .map_or(String::new(), |path| path.display().to_string()),
                    file.thumbnail_error
                        .as_deref()
                        .unwrap_or_default()
                        .replace(['\r', '\n', '\t'], " ")
                )?;
            }
        }
        Ok(())
    })
}

fn write_atomic(
    path: &Path,
    write: impl FnOnce(&mut BufWriter<File>) -> io::Result<()>,
) -> io::Result<()> {
    reject_links(path)?;
    fs::create_dir_all(path.parent().expect("absolute audit path"))?;
    let temp = path.with_extension(format!(
        "{}.{}.tmp",
        path.extension().unwrap_or_default().to_string_lossy(),
        std::process::id()
    ));
    let stream = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&temp)?;
    let mut writer = BufWriter::new(stream);
    let result = write(&mut writer)
        .and_then(|_| writer.flush())
        .and_then(|_| writer.get_ref().sync_all());
    drop(writer);
    let result = result.and_then(|_| fs::rename(&temp, path));
    if result.is_err() {
        let _ = fs::remove_file(&temp);
    }
    result
}
