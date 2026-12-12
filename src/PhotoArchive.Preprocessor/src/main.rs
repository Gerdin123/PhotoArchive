mod analysis;
mod archive;
mod decoder;
mod grouped;
mod installed_operation;
mod manifest;
mod resources;
mod thumbnails;

#[cfg(all(windows, target_env = "msvc", not(target_feature = "crt-static")))]
compile_error!(
    "Windows release builds require the repository's static C runtime configuration; run Cargo from the repository root."
);

use crate::manifest::{ExecutionResult, Manifest, ManifestSettings, SCHEMA_VERSION};
use std::env;
use std::fs::File;
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::process::ExitCode;
use time::{OffsetDateTime, macros::format_description};

const USAGE: &str = "Usage: Rust-preprocessor --input <folder> --output <folder> [--analysis-mode A|B|C] [--execute] [--approved-plan <manifest>] [--manifest <path>] [--allow-output-inside-input] [--image-decoder <PhotoArchive.App.exe>]";

#[derive(Clone, Copy, PartialEq, Debug)]
enum AnalysisMode {
    A,
    B,
    C,
}

struct Options {
    analysis_mode: AnalysisMode,
    input: PathBuf,
    output: PathBuf,
    execute: bool,
    allow_output_inside_input: bool,
    preview_replacing_output: bool,
    manifest_path: Option<PathBuf>,
    approved_plan: Option<PathBuf>,
    image_decoder: Option<PathBuf>,
}

fn main() -> ExitCode {
    let args: Vec<_> = env::args_os().skip(1).collect();
    if args.len() == 1 && args[0] == "--help" {
        println!("{USAGE}");
        return ExitCode::SUCCESS;
    }
    let options = match parse(args) {
        Ok(options) => options,
        Err(error) => {
            eprintln!("{error}\n{USAGE}");
            return ExitCode::from(1);
        }
    };
    match run(options) {
        Ok(true) => ExitCode::SUCCESS,
        Ok(false) => ExitCode::from(3),
        Err(error) => {
            eprintln!("{error}");
            ExitCode::from(2)
        }
    }
}

fn parse(args: Vec<std::ffi::OsString>) -> io::Result<Options> {
    let mut input = None;
    let mut output = None;
    let mut manifest_path = None;
    let mut approved_plan = None;
    let mut image_decoder = None;
    let mut execute = false;
    let mut allow_output_inside_input = false;
    let mut preview_replacing_output = false;
    let mut analysis_mode = None;
    let mut arguments = args.into_iter();
    while let Some(argument) = arguments.next() {
        let flag = argument
            .to_str()
            .ok_or_else(|| invalid("Invalid option encoding."))?;
        let option = match flag {
            "--analysis-mode" if analysis_mode.is_none() => {
                analysis_mode = Some(match arguments.next().as_deref().and_then(|v| v.to_str()) {
                    Some("A") => AnalysisMode::A,
                    Some("B") => AnalysisMode::B,
                    Some("C") => AnalysisMode::C,
                    _ => return Err(invalid("--analysis-mode requires A, B or C")),
                });
                continue;
            }
            "--input" => &mut input,
            "--output" => &mut output,
            "--manifest" => &mut manifest_path,
            "--approved-plan" => &mut approved_plan,
            "--image-decoder" => &mut image_decoder,
            "--execute" if !execute => {
                execute = true;
                continue;
            }
            "--allow-output-inside-input" if !allow_output_inside_input => {
                allow_output_inside_input = true;
                continue;
            }
            "--preview-replacing-output" if !preview_replacing_output => {
                preview_replacing_output = true;
                continue;
            }
            _ => return Err(invalid(format!("Unknown or repeated option: {flag}"))),
        };
        if option.is_some() {
            return Err(invalid(format!("Repeated option: {flag}")));
        }
        let value = arguments
            .next()
            .filter(|value| !value.is_empty() && !value.to_string_lossy().starts_with("--"))
            .ok_or_else(|| invalid(format!("Option {flag} requires a path.")))?;
        *option = Some(std::path::absolute(value)?);
    }
    if approved_plan.is_some() && !execute {
        return Err(invalid("--approved-plan requires --execute."));
    }
    if preview_replacing_output && execute {
        return Err(invalid(
            "--preview-replacing-output is only available for a dry run.",
        ));
    }
    Ok(Options {
        analysis_mode: analysis_mode.unwrap_or(AnalysisMode::A),
        input: input.ok_or_else(|| invalid("--input is required."))?,
        output: output.ok_or_else(|| invalid("--output is required."))?,
        execute,
        allow_output_inside_input,
        preview_replacing_output,
        manifest_path,
        approved_plan,
        image_decoder,
    })
}

fn run(options: Options) -> Result<bool, Box<dyn std::error::Error>> {
    let _installed_operation = installed_operation::acquire(&options.output)?;
    archive::reject_links(&options.input)?;
    if !options.input.is_dir() {
        return Err(invalid(format!(
            "Input directory does not exist: {}",
            options.input.display()
        ))
        .into());
    }
    let input_key = analysis::path_key(&options.input);
    let output_key = analysis::path_key(&options.output);
    let output_inside_input = is_descendant(&output_key, &input_key);
    if input_key == output_key || (output_inside_input && !options.allow_output_inside_input) {
        return Err(invalid(
            "Output path cannot be the input path or inside input without explicit approval.",
        )
        .into());
    }

    let run_timestamp = OffsetDateTime::now_utc();
    let audit_directory = options.output.join("Manifests");
    let run_name = format!(
        "{}-{}",
        run_timestamp
            .format(format_description!(
                "[year][month][day]-[hour][minute][second]-[subsecond digits:9]"
            ))
            .expect("valid run timestamp format"),
        std::process::id()
    );
    let manifest_path = options
        .manifest_path
        .unwrap_or_else(|| audit_directory.join(format!("preprocessing-{run_name}.json")));
    let operation_log = audit_directory.join(format!("operations-{run_name}.log"));
    if manifest_path.parent() != Some(audit_directory.as_path())
        || !manifest_path
            .file_name()
            .is_some_and(|value| value.to_string_lossy().starts_with("preprocessing-"))
        || manifest_path
            .extension()
            .is_none_or(|value| value != "json")
    {
        return Err(invalid(
            "The manifest path must be a preprocessing JSON file in the output Manifests folder.",
        )
        .into());
    }
    if manifest_path.exists() || operation_log.exists() {
        return Err(invalid("A manifest or operation log already exists for this run.").into());
    }

    let paths = analysis::scan(
        &options.input,
        output_inside_input.then_some(options.output.as_path()),
    )?;
    let total = paths.len();
    progress("Scanning", total, total, "Input scanned.");
    let started = std::time::Instant::now();
    let files = if options.analysis_mode == AnalysisMode::A {
        let mut resources = resources::Resources::new();
        let mut files = Vec::with_capacity(total);
        let mut paths = paths.into_iter();
        while files.len() < total {
            let workers = resources.workers();
            let batch: Vec<_> = paths.by_ref().take(workers).collect();
            let results = std::thread::scope(|scope| {
                let handles: Vec<_> = batch
                    .into_iter()
                    .map(|path| scope.spawn(move || analysis::analyze(path)))
                    .collect();
                handles
                    .into_iter()
                    .map(|handle| handle.join().expect("analysis worker panicked"))
                    .collect::<Vec<_>>()
            });
            for result in results {
                files.push(result?);
            }
            progress("Analyzing", files.len(), total, "Files analyzed.");
        }
        files
    } else {
        grouped::run(&paths, options.analysis_mode)?
    };
    let seconds = started.elapsed().as_secs_f64();
    progress(
        "Analyzing",
        total,
        total,
        &format!(
            "Rust {:?}: {} files in {:.3} s",
            options.analysis_mode, total, seconds
        ),
    );
    progress("Planning", 0, 1, "Building the output plan.");
    let files = archive::plan(files, &options.output);
    let mut manifest = Manifest {
        app_version: env!("CARGO_PKG_VERSION").to_owned(),
        run_timestamp_utc: run_timestamp,
        input_root: options.input,
        output_root: options.output,
        settings: ManifestSettings {
            execute: options.execute,
            allow_output_inside_input: options.allow_output_inside_input,
        },
        files,
        schema_version: SCHEMA_VERSION,
        execution_completed: false,
    };

    if let Some(approved) = options.approved_plan {
        validate_approval(&approved, &manifest)?;
    }
    archive::validate_destinations(&manifest, options.preview_replacing_output)?;
    progress("Planning", 1, 1, "Output plan validated.");

    progress("Writing manifest", 0, 1, "Writing the pre-copy manifest.");
    archive::write_manifest(&manifest_path, &manifest)?;
    archive::write_log(&operation_log, &manifest)?;
    progress("Writing manifest", 1, 1, "Pre-copy manifest written.");
    if options.execute {
        execute_plan(&mut manifest, options.image_decoder.as_deref());
        progress(
            "Writing final manifest",
            0,
            1,
            "Writing copy and thumbnail results.",
        );
        archive::write_manifest(&manifest_path, &manifest)?;
        archive::write_log(&operation_log, &manifest)?;
        progress(
            "Writing final manifest",
            1,
            1,
            "Copy and thumbnail results written.",
        );
    }

    println!("Manifest:      {}", manifest_path.display());
    println!("Operation log: {}", operation_log.display());
    let failures: Vec<_> = manifest
        .files
        .iter()
        .filter(|file| file.execution_result == ExecutionResult::Failed)
        .collect();
    if !failures.is_empty() {
        eprintln!(
            "Completed with {} failed operation(s). See the manifest and operation log.",
            failures.len()
        );
        for file in failures.iter().take(10) {
            eprintln!(
                "{}: {}",
                file.source_path.display(),
                file.error.as_deref().unwrap_or("Copy failed.")
            );
        }
    }
    Ok(failures.is_empty())
}

fn is_descendant(candidate: &str, root: &str) -> bool {
    candidate
        .strip_prefix(root.trim_end_matches(['/', '\\']))
        .is_some_and(|suffix| suffix.starts_with(['/', '\\']))
}

fn validate_approval(path: &Path, manifest: &Manifest) -> Result<(), Box<dyn std::error::Error>> {
    let approved: Manifest = serde_json::from_reader(File::open(path)?)?;
    if approved.schema_version != SCHEMA_VERSION
        || approved.settings.execute
        || approved.execution_completed
        || approved.settings.allow_output_inside_input
            != manifest.settings.allow_output_inside_input
        || approved.input_root != manifest.input_root
        || approved.output_root != manifest.output_root
        || approved.files != manifest.files
    {
        return Err(invalid("The approved plan no longer matches the current files and destinations. Run another dry run.").into());
    }
    Ok(())
}

fn execute_plan(manifest: &mut Manifest, image_decoder: Option<&Path>) {
    let total = manifest.files.len();
    progress("Copying", 0, total, "Copying and verifying files.");
    let mut resources = resources::Resources::new();
    let workers = resources.workers().min(2);
    for (batch_index, batch) in manifest.files.chunks_mut(workers).enumerate() {
        std::thread::scope(|scope| {
            for file in batch {
                scope.spawn(move || match archive::copy(file) {
                    Ok(()) => file.execution_result = ExecutionResult::Copied,
                    Err(error) => {
                        file.execution_result = ExecutionResult::Failed;
                        file.error = Some(error.to_string());
                    }
                });
            }
        });
        progress(
            "Copying",
            ((batch_index + 1) * workers).min(total),
            total,
            "Copy operations finished.",
        );
    }
    if manifest
        .files
        .iter()
        .all(|file| file.execution_result == ExecutionResult::Copied)
    {
        let mut groups =
            std::collections::BTreeMap::<String, Vec<&mut manifest::FileRecord>>::new();
        for file in manifest
            .files
            .iter_mut()
            .filter(|file| archive::is_media(file.media_kind))
        {
            groups
                .entry(file.sha256_hash.clone())
                .or_default()
                .push(file);
        }
        let count = groups.values().map(Vec::len).sum();
        let mut completed = 0;
        progress("Thumbnails", 0, count, "Generating thumbnails.");
        let mut groups = groups.into_values();
        while completed < count {
            // Reserve enough for the native decoder and its working buffers per concurrent group.
            let workers = resources
                .workers()
                .min((resources.memory() / (1024 * 1024 * 1024)).max(1) as usize);
            let batch: Vec<_> = groups.by_ref().take(workers).collect();
            let batch_count: usize = batch.iter().map(Vec::len).sum();
            if resources.memory() < 1024 * 1024 * 1024 {
                for group in batch {
                    for file in group {
                        file.thumbnail_status = Some(manifest::ThumbnailStatus::Failed);
                        file.thumbnail_error = Some(
                            "Available thumbnail memory budget is below the decode reservation."
                                .to_owned(),
                        );
                    }
                }
                completed += batch_count;
                progress(
                    "Thumbnails",
                    completed,
                    count,
                    "Insufficient decode memory.",
                );
                continue;
            }
            let output = &manifest.output_root;
            std::thread::scope(|scope| {
                for group in batch {
                    scope.spawn(move || {
                        for file in group {
                            thumbnails::generate(file, output, image_decoder);
                        }
                    });
                }
            });
            completed += batch_count;
            progress(
                "Thumbnails",
                completed,
                count,
                "Thumbnail operations finished.",
            );
        }
    }
    manifest.execution_completed = true;
}

fn progress(phase: &str, processed: usize, total: usize, message: &str) {
    println!("PROGRESS|{phase}|{processed}|{total}|{message}");
    let _ = io::stdout().flush();
}

fn invalid(message: impl Into<String>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidInput, message.into())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn image_decoder_option_requires_one_path_and_is_available_to_dry_runs() {
        let base = ["--input", "input", "--output", "output"];
        for extra in [
            vec!["--image-decoder"],
            vec!["--image-decoder", "--execute"],
            vec!["--image-decoder", "one.exe", "--image-decoder", "two.exe"],
        ] {
            assert!(parse(base.iter().copied().chain(extra).map(Into::into).collect()).is_err());
        }
        let parsed = parse(
            base.into_iter()
                .chain(["--image-decoder", "PhotoArchive.App.exe"])
                .map(Into::into)
                .collect(),
        )
        .unwrap();
        assert!(parsed.image_decoder.unwrap().is_absolute());
        assert!(!parsed.execute);
    }
}
