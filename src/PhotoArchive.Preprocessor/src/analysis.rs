use crate::manifest::{Confidence, DateEvidence, EvidenceDate, MediaKind};
use regex::Regex;
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::fs::{self, File};
use std::io::{self, BufRead, BufReader};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::LazyLock;
use time::{
    Date, Duration, Month, OffsetDateTime, PrimitiveDateTime, UtcOffset,
    format_description::well_known::Rfc3339, macros::format_description,
};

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
        || name.to_ascii_lowercase().ends_with("thm.jpg")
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

fn inspect(path: PathBuf) -> io::Result<AnalyzedFile> {
    let metadata = fs::symlink_metadata(&path)?;
    if !metadata.is_file() || is_link(&metadata) {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            format!("Input changed: {}", path.display()),
        ));
    }
    let kind = classify(&path);
    let hash = hash(&path)?;
    let evidence = DateEvidence {
        original_file_name: path
            .file_name()
            .unwrap_or_default()
            .to_string_lossy()
            .into_owned(),
        file_created_date: metadata.created().ok().map(OffsetDateTime::from),
        file_modified_date: metadata.modified().ok().map(OffsetDateTime::from),
        ..DateEvidence::default()
    };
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

pub fn analyze(path: PathBuf) -> io::Result<AnalyzedFile> {
    let mut file = inspect(path)?;
    if let Some(row) =
        metadata_rows(std::slice::from_ref(&file.path)).and_then(|rows| rows.into_iter().next())
    {
        apply_metadata(&mut file, &row);
    }
    Ok(file)
}

pub fn analyze_group(paths: &[PathBuf]) -> io::Result<Vec<AnalyzedFile>> {
    let mut files = paths
        .iter()
        .cloned()
        .map(inspect)
        .collect::<io::Result<Vec<_>>>()?;
    let rows = metadata_rows(paths).unwrap_or_default();
    for file in &mut files {
        let row = rows.iter().find(|row| {
            row["SourceFile"]
                .as_str()
                .is_some_and(|source| Path::new(source) == file.path)
        });
        if let Some(row) = row.filter(|row| row.get("Error").is_none()) {
            apply_metadata(file, row);
        } else if let Some(row) =
            metadata_rows(std::slice::from_ref(&file.path)).and_then(|rows| rows.into_iter().next())
        {
            apply_metadata(file, &row);
        }
    }
    Ok(files)
}

fn metadata_rows(paths: &[PathBuf]) -> Option<Vec<Value>> {
    static SLOTS: crate::resources::Slots = crate::resources::Slots::new(4);
    let _permit = SLOTS.acquire();
    let executable = std::env::current_exe()
        .ok()
        .and_then(|path| path.parent().map(resolve_exiftool))
        .unwrap_or_else(|| PathBuf::from("exiftool"));
    let mut command = Command::new(executable);
    command.args(["-config", ""]);
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x0800_0000);
        command
            .env("LC_ALL", "C")
            .env("LC_CTYPE", "C")
            .env("LANG", "C");
    }
    let output = command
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
        .args(paths)
        .stdin(Stdio::null())
        .stderr(Stdio::null())
        .output()
        .ok()?;
    if !output.status.success() && (paths.len() == 1 || output.stdout.is_empty()) {
        return None;
    }
    let rows: Vec<Value> = serde_json::from_slice(&output.stdout).ok()?;
    Some(
        rows.into_iter()
            .filter(|row| row.get("Error").is_none())
            .collect(),
    )
}

fn apply_metadata(file: &mut AnalyzedFile, row: &Value) {
    let evidence = &mut file.evidence;
    evidence.exif_date_time_original = row["DateTimeOriginal"]
        .as_str()
        .and_then(parse_metadata_date);
    evidence.exif_create_date = row["CreateDate"].as_str().and_then(parse_metadata_date);
    evidence.xmp_date_created = row["DateCreated"].as_str().and_then(parse_metadata_date);
    evidence.camera_make = json_string(&row["Make"]);
    evidence.camera_model = json_string(&row["Model"]);
    evidence.width = json_dimension(&row["ImageWidth"]);
    evidence.height = json_dimension(&row["ImageHeight"]);
    (file.date, file.confidence, file.date_source) = infer(evidence);
}

fn resolve_exiftool(directory: &Path) -> PathBuf {
    let tools = directory.join("tools").join("exiftool");
    if tools.is_dir() || directory.join("release-manifest.json").is_file() {
        tools.join(if cfg!(windows) {
            "exiftool.exe"
        } else {
            "exiftool"
        })
    } else {
        PathBuf::from("exiftool")
    }
}

#[test]
fn packaged_exiftool_resolution_never_uses_path_even_when_the_tool_is_missing() {
    struct Temporary(std::path::PathBuf);
    impl Drop for Temporary {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    let unique = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap()
        .as_nanos();
    let directory =
        Temporary(std::env::temp_dir().join(format!("photoarchive-tool-resolution-{unique}")));
    fs::create_dir_all(&directory.0).unwrap();
    assert_eq!(resolve_exiftool(&directory.0), PathBuf::from("exiftool"));
    fs::write(directory.0.join("release-manifest.json"), b"{}").unwrap();
    let expected = directory
        .0
        .join("tools")
        .join("exiftool")
        .join(if cfg!(windows) {
            "exiftool.exe"
        } else {
            "exiftool"
        });
    assert_eq!(resolve_exiftool(&directory.0), expected);
    fs::create_dir_all(expected.parent().unwrap()).unwrap();
    fs::write(&expected, b"fixture").unwrap();
    assert_eq!(resolve_exiftool(&directory.0), expected);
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
    if let Ok(date) = OffsetDateTime::parse(text, &Rfc3339) {
        return Some(date);
    }
    for format in [
        format_description!(
            "[year]:[month]:[day] [hour]:[minute]:[second][offset_hour sign:mandatory]:[offset_minute]"
        ),
        format_description!(
            "[year]:[month]:[day] [hour]:[minute]:[second][offset_hour sign:mandatory][offset_minute]"
        ),
    ] {
        if let Ok(date) = OffsetDateTime::parse(text, format) {
            return Some(date);
        }
    }
    for format in [
        format_description!("[year]:[month]:[day] [hour]:[minute]:[second]"),
        format_description!("[year]-[month]-[day]T[hour]:[minute]:[second]"),
    ] {
        if let Ok(date) = PrimitiveDateTime::parse(text, format) {
            return local_date(date);
        }
    }
    None
}

fn local_date(date: PrimitiveDateTime) -> EvidenceDate {
    resolve_local_date(date, |instant| UtcOffset::local_offset_at(instant).ok())
}

fn resolve_local_date(
    date: PrimitiveDateTime,
    offset_at: impl Fn(OffsetDateTime) -> Option<UtcOffset>,
) -> EvidenceDate {
    // Sample both sides of any nearby offset transition, then validate each candidate
    // against the OS. Preserve the previous policy: reject gaps and choose the later
    // instant during an autumn overlap, without normalizing missing local times.
    [-48, -24, 0, 24, 48]
        .into_iter()
        .filter_map(|hours| date.assume_utc().checked_add(Duration::hours(hours)))
        .filter_map(&offset_at)
        .map(|offset| date.assume_offset(offset))
        .filter(|candidate| offset_at(*candidate) == Some(candidate.offset()))
        .max()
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
    let date = Date::from_calendar_date(
        found[1].parse().ok()?,
        Month::try_from(found[2].parse::<u8>().ok()?).ok()?,
        found[3].parse().ok()?,
    )
    .ok()?;
    local_date(date.midnight())
}

pub fn metadata_score(evidence: &DateEvidence, date: EvidenceDate) -> u8 {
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
    fn metadata_parsing_preserves_offset_precision_and_rejects_bad_dates() {
        let expected = parse_metadata_date("2007-04-14T09:30:00+02:00").unwrap();
        for value in ["2007:04:14 09:30:00+02:00", "2007:04:14 09:30:00+0200"] {
            let actual = parse_metadata_date(value).unwrap();
            assert_eq!(actual, expected);
            assert_eq!(actual.offset(), expected.offset());
        }
        let precise = parse_metadata_date("2007-04-14T09:30:00.1234567-05:45").unwrap();
        assert_eq!(precise.nanosecond(), 123456700);
        assert_eq!(precise.offset().whole_seconds(), -(5 * 3600 + 45 * 60));
        for value in [
            "2021:02:29 00:00:00+0200",
            "2020:13:01 00:00:00",
            "not a date",
            "",
        ] {
            assert!(parse_metadata_date(value).is_none());
        }
    }

    #[test]
    fn local_times_reject_dst_gaps_and_choose_the_later_overlap_on_both_sides_of_utc() {
        for (spring, autumn, winter_hours, summer_hours, gap, overlap) in [
            (
                "2020-03-29T01:00:00Z",
                "2020-10-25T01:00:00Z",
                1,
                2,
                "2020-03-29T02:30:00",
                "2020-10-25T02:30:00",
            ),
            (
                "2020-03-08T07:00:00Z",
                "2020-11-01T06:00:00Z",
                -5,
                -4,
                "2020-03-08T02:30:00",
                "2020-11-01T01:30:00",
            ),
        ] {
            let spring = OffsetDateTime::parse(spring, &Rfc3339).unwrap();
            let autumn = OffsetDateTime::parse(autumn, &Rfc3339).unwrap();
            let winter = UtcOffset::from_hms(winter_hours, 0, 0).unwrap();
            let summer = UtcOffset::from_hms(summer_hours, 0, 0).unwrap();
            let offset_at = |instant| {
                Some(if instant >= spring && instant < autumn {
                    summer
                } else {
                    winter
                })
            };
            let format = format_description!("[year]-[month]-[day]T[hour]:[minute]:[second]");
            assert!(
                resolve_local_date(PrimitiveDateTime::parse(gap, format).unwrap(), offset_at)
                    .is_none()
            );
            let overlap = PrimitiveDateTime::parse(overlap, format).unwrap();
            let resolved = resolve_local_date(overlap, offset_at).unwrap();
            assert_eq!(resolved, overlap.assume_offset(winter));
            assert_eq!(resolved.offset(), winter);
            assert!(resolve_local_date(overlap, |_| None).is_none());
        }
    }

    #[test]
    fn manifest_dates_remain_rfc3339_strings_with_optional_legacy_fields() {
        for text in [
            "2007-04-14T09:30:00.1234567+02:00",
            "1999-12-31T23:59:59-05:45",
            "2020-01-01T00:00:00Z",
        ] {
            let date = parse_metadata_date(text).unwrap();
            let evidence = DateEvidence {
                exif_date_time_original: Some(date),
                ..DateEvidence::default()
            };
            let json = serde_json::to_value(&evidence).unwrap();
            assert_eq!(json["ExifDateTimeOriginal"], text);
            assert!(json["ExifCreateDate"].is_null());
            assert_eq!(
                serde_json::from_value::<DateEvidence>(json).unwrap(),
                evidence
            );
        }
        let evidence: DateEvidence = serde_json::from_value(serde_json::json!({"OriginalFileName":"fixture.jpg","CameraMake":null,"CameraModel":null,"Width":null,"Height":null})).unwrap();
        assert!(evidence.exif_date_time_original.is_none());
        let early = parse_metadata_date("2007-04-14T11:00:00+05:00").unwrap();
        let late = parse_metadata_date("2007-04-14T09:00:00Z").unwrap();
        assert!(early < late); // Chronological sequence compares instants, not local clock text.
    }

    #[test]
    fn skips_only_known_thumbnail_artifacts() {
        for name in [
            "thumbs.db",
            "thumb_foo.jpg",
            "THM-IMG.jpg",
            "thumbnail.png",
            "frame.ThM",
            "IMG_0010THM.JPG",
            "clip_thm.jpg",
        ] {
            assert!(should_skip(Path::new(name)), "{name}");
        }
        for name in [
            "thumbnailized-photo.jpg",
            "IMG_0010THM.jpeg",
            "clip_thm.jpg.bak",
        ] {
            assert!(!should_skip(Path::new(name)), "{name}");
        }
    }
}
