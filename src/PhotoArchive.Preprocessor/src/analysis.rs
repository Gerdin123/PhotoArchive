use crate::manifest::{Confidence, DateEvidence, EvidenceDate, MediaKind};
use chrono::{DateTime, Datelike, FixedOffset, Local, NaiveDate, NaiveDateTime, TimeZone, Utc};
use regex::Regex;
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::fs::{self, File};
use std::io::{self, BufRead, BufReader};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::LazyLock;

static FILENAME_DATE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(19[0-9]{2}|20[0-9]{2})[-_ ]?(0[1-9]|1[0-2])[-_ ]?(0[1-9]|[12][0-9]|3[01])")
        .expect("constant date pattern")
});

pub struct AnalyzedFile {
    pub path: PathBuf,
    pub kind: MediaKind,
    pub hash: String,
    pub size: u64,
    pub evidence: DateEvidence,
    pub date: EvidenceDate,
    pub confidence: Confidence,
    pub date_source: &'static str,
}

pub fn scan(input: &Path, excluded_root: Option<&Path>) -> io::Result<Vec<PathBuf>> {
    let mut pending = vec![input.to_path_buf()];
    let mut files = Vec::new();
    while let Some(directory) = pending.pop() {
        for entry in fs::read_dir(directory)? {
            let entry = entry?;
            let path = entry.path();
            let metadata = fs::symlink_metadata(&path)?;
            if is_link(&metadata) {
                return Err(io::Error::new(
                    io::ErrorKind::InvalidData,
                    format!(
                        "Input contains a symbolic link or junction: {}",
                        path.display()
                    ),
                ));
            }

            if metadata.is_dir() {
                if excluded_root != Some(path.as_path()) {
                    pending.push(path);
                }
            } else if metadata.is_file() && !should_skip(&path) {
                files.push(path);
            }
        }
    }

    files.sort_by_cached_key(|path| path_key(path));
    Ok(files)
}

pub fn path_key(path: &Path) -> String {
    path.to_string_lossy().to_uppercase()
}

pub fn is_link(metadata: &fs::Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        metadata.file_attributes() & 0x400 != 0
    }
    #[cfg(not(windows))]
    {
        metadata.is_symlink()
    }
}

fn should_skip(path: &Path) -> bool {
    let extension = extension(path);
    let name = path.file_name().unwrap_or_default().to_string_lossy();
    let stem = path
        .file_stem()
        .unwrap_or_default()
        .to_string_lossy()
        .to_ascii_lowercase();
    extension == "thm"
        || name.eq_ignore_ascii_case("thumbs.db")
        || ["thumb", "thm", "thumbnail"].iter().any(|prefix| {
            stem == *prefix
                || stem
                    .strip_prefix(prefix)
                    .is_some_and(|suffix| suffix.starts_with(['-', '_']))
        })
}

pub fn extension(path: &Path) -> String {
    path.extension()
        .unwrap_or_default()
        .to_string_lossy()
        .to_ascii_lowercase()
}

fn classify(path: &Path) -> MediaKind {
    // The C# classifier retains supported extensions even when a signature is unknown.
    match extension(path).as_str() {
        "jpg" | "jpeg" | "png" | "gif" | "bmp" | "tif" | "tiff" | "webp" | "heic" | "heif" => {
            MediaKind::SupportedImage
        }
        "mp4" | "avi" => MediaKind::SupportedVideo,
        _ => MediaKind::Unsupported,
    }
}

pub fn hash(path: &Path) -> io::Result<String> {
    let mut reader = BufReader::new(File::open(path)?);
    let mut digest = Sha256::new();
    loop {
        let bytes = reader.fill_buf()?;
        if bytes.is_empty() {
            break;
        }
        let length = bytes.len();
        digest.update(bytes);
        reader.consume(length);
    }
    const HEX: &[u8] = b"0123456789abcdef";
    let mut result = String::with_capacity(64);
    for byte in digest.finalize() {
        result.push(char::from(HEX[usize::from(byte >> 4)]));
        result.push(char::from(HEX[usize::from(byte & 15)]));
    }
    Ok(result)
}

pub fn analyze(path: PathBuf) -> io::Result<AnalyzedFile> {
    let metadata = fs::symlink_metadata(&path)?;
    if !metadata.is_file() || is_link(&metadata) {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            format!("Input changed: {}", path.display()),
        ));
    }
    let kind = classify(&path);
    let hash = hash(&path)?;
    let mut evidence = DateEvidence {
        original_file_name: path
            .file_name()
            .unwrap_or_default()
            .to_string_lossy()
            .into_owned(),
        file_created_date: metadata
            .created()
            .ok()
            .map(|time| DateTime::<Utc>::from(time).fixed_offset()),
        file_modified_date: metadata
            .modified()
            .ok()
            .map(|time| DateTime::<Utc>::from(time).fixed_offset()),
        ..DateEvidence::default()
    };
    enrich_with_exiftool(&path, &mut evidence);
    let (date, confidence, date_source) = infer(&evidence);
    Ok(AnalyzedFile {
        path,
        kind,
        hash,
        size: metadata.len(),
        evidence,
        date,
        confidence,
        date_source,
    })
}

fn enrich_with_exiftool(path: &Path, evidence: &mut DateEvidence) {
    let mut command = Command::new("exiftool");
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x0800_0000);
    }
    let Ok(output) = command
        .args([
            "-json",
            "-DateTimeOriginal",
            "-CreateDate",
            "-DateCreated",
            "-Make",
            "-Model",
            "-ImageWidth",
            "-ImageHeight",
        ])
        .arg(path)
        .stdin(Stdio::null())
        .stderr(Stdio::null())
        .output()
    else {
        return;
    };
    if !output.status.success() {
        return;
    }
    let Ok(rows) = serde_json::from_slice::<Vec<Value>>(&output.stdout) else {
        return;
    };
    let Some(row) = rows.first() else {
        return;
    };
    evidence.exif_date_time_original = row["DateTimeOriginal"]
        .as_str()
        .and_then(parse_metadata_date);
    evidence.exif_create_date = row["CreateDate"].as_str().and_then(parse_metadata_date);
    evidence.xmp_date_created = row["DateCreated"].as_str().and_then(parse_metadata_date);
    evidence.camera_make = json_string(&row["Make"]);
    evidence.camera_model = json_string(&row["Model"]);
    evidence.width = json_dimension(&row["ImageWidth"]);
    evidence.height = json_dimension(&row["ImageHeight"]);
}

fn json_string(value: &Value) -> Option<String> {
    match value {
        Value::String(text) if !text.trim().is_empty() => Some(text.clone()),
        Value::Number(number) => Some(number.to_string()),
        _ => None,
    }
}

fn json_dimension(value: &Value) -> Option<u32> {
    json_string(value)
        .and_then(|text| text.parse().ok())
        .filter(|value| *value <= i32::MAX as u32)
}

fn parse_metadata_date(text: &str) -> EvidenceDate {
    if let Ok(date) = DateTime::parse_from_rfc3339(text) {
        return Some(date);
    }
    for format in ["%Y:%m:%d %H:%M:%S%:z", "%Y:%m:%d %H:%M:%S%z"] {
        if let Ok(date) = DateTime::parse_from_str(text, format) {
            return Some(date);
        }
    }
    for format in ["%Y:%m:%d %H:%M:%S", "%Y-%m-%dT%H:%M:%S"] {
        if let Ok(date) = NaiveDateTime::parse_from_str(text, format) {
            return local_date(date);
        }
    }
    None
}

fn local_date(date: NaiveDateTime) -> EvidenceDate {
    Local
        .from_local_datetime(&date)
        .latest()
        .map(|time| time.fixed_offset())
}

fn infer(evidence: &DateEvidence) -> (EvidenceDate, Confidence, &'static str) {
    for (date, source) in [
        (evidence.exif_date_time_original, "EXIF:DateTimeOriginal"),
        (evidence.exif_create_date, "EXIF:CreateDate"),
        (evidence.xmp_date_created, "XMP:DateCreated"),
    ] {
        if plausible(date) {
            return (date, Confidence::High, source);
        }
    }
    if let Some(date) = filename_date(&evidence.original_file_name) {
        return (Some(date), Confidence::Medium, "Filename");
    }
    for (date, source) in [
        (evidence.file_created_date, "FileCreatedDate"),
        (evidence.file_modified_date, "FileModifiedDate"),
    ] {
        if plausible(date) {
            return (date, Confidence::Low, source);
        }
    }
    (None, Confidence::Unknown, "Unknown")
}

fn plausible(date: EvidenceDate) -> bool {
    date.is_some_and(|value| (1800..=2100).contains(&value.year()))
}

fn filename_date(name: &str) -> EvidenceDate {
    let mut matches = FILENAME_DATE.captures_iter(name).filter(|capture| {
        let matched = capture.get(0).expect("whole capture");
        !name[..matched.start()]
            .chars()
            .next_back()
            .is_some_and(|value| value.is_numeric())
            && !name[matched.end()..]
                .chars()
                .next()
                .is_some_and(|value| value.is_numeric())
    });
    let found = matches.next()?;
    if matches.next().is_some() {
        return None;
    }
    let date = NaiveDate::from_ymd_opt(
        found[1].parse().ok()?,
        found[2].parse().ok()?,
        found[3].parse().ok()?,
    )?;
    local_date(date.and_hms_opt(0, 0, 0)?)
}

pub fn metadata_score(evidence: &DateEvidence, date: Option<DateTime<FixedOffset>>) -> u8 {
    u8::from(evidence.exif_date_time_original.is_some()) * 4
        + u8::from(evidence.exif_create_date.is_some()) * 3
        + u8::from(evidence.xmp_date_created.is_some()) * 2
        + u8::from(date.is_some())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_ambiguous_and_invalid_filename_dates() {
        for name in ["20100102-20100304.jpg", "1201001029.jpg", "20210229.jpg"] {
            assert_eq!(filename_date(name), None);
        }
        assert_eq!(filename_date("camera_2020-02-29.jpg").unwrap().day(), 29);
    }

    #[test]
    fn metadata_precedes_filename_and_filesystem() {
        let evidence = DateEvidence {
            original_file_name: "photo-20200101.jpg".to_owned(),
            exif_date_time_original: parse_metadata_date("2007:04:14 09:30:00+02:00"),
            exif_create_date: parse_metadata_date("2008:04:14 09:30:00+02:00"),
            ..DateEvidence::default()
        };
        let (date, confidence, source) = infer(&evidence);
        assert_eq!(date.unwrap().year(), 2007);
        assert_eq!(confidence, Confidence::High);
        assert_eq!(source, "EXIF:DateTimeOriginal");
    }

    #[test]
    fn skips_only_known_thumbnail_artifacts() {
        for name in [
            "thumbs.db",
            "thumb_foo.jpg",
            "THM-IMG.jpg",
            "thumbnail.png",
            "frame.ThM",
        ] {
            assert!(should_skip(Path::new(name)), "{name}");
        }
        assert!(!should_skip(Path::new("thumbnailized-photo.jpg")));
    }
}
