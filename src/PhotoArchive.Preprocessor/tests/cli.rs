use serde_json::Value;
use std::fs::{self, File};
use std::path::{Path, PathBuf};
use std::process::{Command, Output};
use std::sync::atomic::{AtomicU32, Ordering};

struct Fixture {
    root: PathBuf,
    input: PathBuf,
    output: PathBuf,
}

impl Fixture {
    fn new() -> Self {
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let root = Path::new(env!("CARGO_TARGET_TMPDIR")).join(format!(
            "photoarchive-rust-test-{}-{}",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        let input = root.join("input");
        let output = root.join("output");
        fs::create_dir_all(&input).unwrap();
        Self {
            root,
            input,
            output,
        }
    }

    fn run(&self, name: &str, flags: &[&str], approved: Option<&Path>) -> (Output, PathBuf) {
        let path = self
            .output
            .join("Manifests")
            .join(format!("preprocessing-{name}.json"));
        let mut command = Command::new(env!("CARGO_BIN_EXE_Rust-preprocessor"));
        command
            .arg("--input")
            .arg(&self.input)
            .arg("--output")
            .arg(&self.output)
            .arg("--manifest")
            .arg(&path)
            .args(flags);
        if let Some(approved) = approved {
            command.arg("--approved-plan").arg(approved);
        }
        (command.output().unwrap(), path)
    }
}

impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.root);
    }
}

fn manifest(path: &Path) -> Value {
    serde_json::from_reader(File::open(path).unwrap()).unwrap()
}

fn assert_success(result: Output) {
    assert!(
        result.status.success(),
        "{}",
        String::from_utf8_lossy(&result.stderr)
    );
}

#[test]
fn deeply_nested_json_value_is_rejected_with_a_bounded_parser_error() {
    let input = format!("{}null{}", "[".repeat(2_000), "]".repeat(2_000));
    let error = serde_json::from_str::<Value>(&input).unwrap_err();
    assert!(error.to_string().contains("recursion limit"));
}

#[test]
fn malformed_deep_approved_plan_exits_cleanly_without_mutating_sources_or_archive() {
    let fixture = Fixture::new();
    let source = fixture.input.join("20070414.txt");
    fs::write(&source, b"preserve original").unwrap();
    let approved = fixture.root.join("malformed.json");
    let input = format!(
        "{{\"unknown\":{}null{}}}",
        "[".repeat(2_000),
        "]".repeat(2_000)
    );
    fs::write(&approved, input).unwrap();
    let (result, executed) = fixture.run("executed", &["--execute"], Some(&approved));
    assert_eq!(result.status.code(), Some(2));
    assert!(!result.stderr.is_empty());
    assert_eq!(fs::read(source).unwrap(), b"preserve original");
    assert!(!executed.exists());
    assert!(!fixture.output.join("Photos").exists());
    assert!(!fixture.output.join("Unsupported").exists());
}

#[test]
fn preview_is_repeatable_and_execute_copies_supported_and_unsupported_files() {
    let fixture = Fixture::new();
    let png = image::RgbImage::from_pixel(24, 16, image::Rgb([12, 24, 36]));
    png.save(fixture.input.join("20070414-photo.png")).unwrap();
    fs::create_dir(fixture.input.join("longer-folder")).unwrap();
    fs::copy(
        fixture.input.join("20070414-photo.png"),
        fixture.input.join("longer-folder/20070414-duplicate.png"),
    )
    .unwrap();
    fs::write(fixture.input.join("20070414-video.mp4"), b"malformed video").unwrap();
    fs::write(fixture.input.join("20070414-index.pe3"), b"camera index").unwrap();
    fs::write(fixture.input.join("Thumbs.db"), b"ignore me").unwrap();

    let (result, preview) = fixture.run("preview", &[], None);
    assert_success(result);
    let (result, repeat) = fixture.run("repeat", &[], None);
    assert_success(result);
    let dry = manifest(&preview);
    assert_eq!(dry["Files"], manifest(&repeat)["Files"]);
    assert_eq!(dry["ExecutionCompleted"], false);
    assert_eq!(dry["Files"].as_array().unwrap().len(), 4);
    assert!(!fixture.output.join("Photos").exists());

    let (result, executed) = fixture.run("executed", &["--execute"], Some(&preview));
    assert_success(result);
    let final_manifest = manifest(&executed);
    assert_eq!(final_manifest["ExecutionCompleted"], true);
    assert_eq!(final_manifest["SchemaVersion"], 1);
    let files = final_manifest["Files"].as_array().unwrap();
    for file in files {
        assert_eq!(file["ExecutionResult"], "Copied");
        let source = Path::new(file["SourcePath"].as_str().unwrap());
        let destination = Path::new(file["PlannedDestination"].as_str().unwrap());
        assert_eq!(fs::read(source).unwrap(), fs::read(destination).unwrap());
    }
    let photo = files
        .iter()
        .find(|file| file["MediaKind"] == "SupportedImage")
        .unwrap();
    let duplicate = files
        .iter()
        .find(|file| file["IsDuplicate"] == true)
        .unwrap();
    assert_eq!(duplicate["CanonicalSourcePath"], photo["SourcePath"]);
    assert_eq!(duplicate["DuplicateGroupId"], photo["Sha256Hash"]);
    assert_eq!(photo["ThumbnailStatus"], "Generated");
    let video = files
        .iter()
        .find(|file| file["MediaKind"] == "SupportedVideo")
        .unwrap();
    assert_eq!(video["ThumbnailStatus"], "Generated");
    assert_eq!(
        image::image_dimensions(video["ThumbnailPath"].as_str().unwrap()).unwrap(),
        (480, 270)
    );
    let technical = files
        .iter()
        .find(|file| file["MediaKind"] == "Unsupported")
        .unwrap();
    let destination = Path::new(technical["PlannedDestination"].as_str().unwrap());
    assert_eq!(
        destination,
        fixture
            .output
            .join("Unsupported/TechnicalMetadata/2000-2009/2007/20070414-index.pe3")
    );
}

#[test]
fn rejects_an_approved_plan_after_source_content_changes() {
    let fixture = Fixture::new();
    let source = fixture.input.join("20070414.txt");
    fs::write(&source, "before").unwrap();
    let (result, preview) = fixture.run("preview", &[], None);
    assert_success(result);
    fs::write(&source, "change").unwrap();
    let (result, executed) = fixture.run("executed", &["--execute"], Some(&preview));
    assert_eq!(result.status.code(), Some(2));
    assert!(String::from_utf8_lossy(&result.stderr).contains("no longer matches"));
    assert!(!executed.exists());
    assert!(!fixture.output.join("Unsupported").exists());
}

#[test]
fn refuses_a_destination_collision_and_preserves_existing_bytes() {
    let fixture = Fixture::new();
    fs::write(fixture.input.join("20070414.txt"), b"new").unwrap();
    let (result, preview) = fixture.run("preview", &[], None);
    assert_success(result);
    let dry = manifest(&preview);
    let destination = Path::new(dry["Files"][0]["PlannedDestination"].as_str().unwrap());
    fs::create_dir_all(destination.parent().unwrap()).unwrap();
    fs::write(destination, b"existing").unwrap();
    let (result, _) = fixture.run("executed", &["--execute"], Some(&preview));
    assert_eq!(result.status.code(), Some(2));
    assert!(String::from_utf8_lossy(&result.stderr).contains("Destination already exists"));
    assert_eq!(fs::read(destination).unwrap(), b"existing");
}

#[test]
fn missing_decoder_preserves_the_copy_and_records_a_thumbnail_failure() {
    let fixture = Fixture::new();
    let source = fixture.input.join("20070414-corrupt.heic");
    fs::write(&source, b"corrupt HEIC fixture").unwrap();
    let decoder = fixture.root.join("missing-decoder.exe");
    let (result, preview) = fixture.run("preview", &[], None);
    assert_success(result);
    let (result, executed) = fixture.run(
        "executed",
        &["--execute", "--image-decoder", decoder.to_str().unwrap()],
        Some(&preview),
    );
    assert_success(result);
    let final_manifest = manifest(&executed);
    assert_eq!(final_manifest["ExecutionCompleted"], true);
    let file = &final_manifest["Files"][0];
    assert_eq!(file["ExecutionResult"], "Copied");
    assert_eq!(file["ThumbnailStatus"], "Failed");
    assert!(file["ThumbnailPath"].is_null());
    assert!(
        file["ThumbnailError"]
            .as_str()
            .unwrap()
            .contains("--image-decoder")
    );
    assert_eq!(fs::read(&source).unwrap(), b"corrupt HEIC fixture");
    assert_eq!(
        fs::read(file["PlannedDestination"].as_str().unwrap()).unwrap(),
        b"corrupt HEIC fixture"
    );
}

#[test]
fn grouped_and_queued_match_original_across_groups_and_invalid_files() {
    let fixture = Fixture::new();
    for index in 0..73 {
        let path = fixture.input.join(format!("bild å {index}.png"));
        if index % 8 == 3 {
            fs::write(path, b"broken image").unwrap();
        } else {
            image::RgbImage::new(index + 1, 2).save(path).unwrap();
        }
    }
    let (result, reference) = fixture.run("baseline", &[], None);
    assert_success(result);
    let reference = manifest(&reference);
    for mode in ["B", "C"] {
        let (result, output) = fixture.run(mode, &["--analysis-mode", mode], None);
        assert_success(result);
        assert_eq!(manifest(&output)["Files"], reference["Files"]);
    }
}
