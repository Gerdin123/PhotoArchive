use serde::{Deserialize, Serialize};
use std::path::PathBuf;
use time::OffsetDateTime;

pub const SCHEMA_VERSION: u32 = 1;
pub type EvidenceDate = Option<OffsetDateTime>;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum MediaKind {
    SupportedImage,
    SupportedVideo,
    Unsupported,
    Duplicate,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ExecutionResult {
    Planned,
    Copied,
    Failed,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ThumbnailStatus {
    Generated,
    Failed,
    Skipped,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum Confidence {
    High,
    Medium,
    Low,
    Unknown,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct DateEvidence {
    pub original_file_name: String,
    #[serde(default, with = "time::serde::rfc3339::option")]
    pub exif_date_time_original: EvidenceDate,
    #[serde(default, with = "time::serde::rfc3339::option")]
    pub exif_create_date: EvidenceDate,
    #[serde(default, with = "time::serde::rfc3339::option")]
    pub xmp_date_created: EvidenceDate,
    #[serde(default, with = "time::serde::rfc3339::option")]
    pub file_created_date: EvidenceDate,
    #[serde(default, with = "time::serde::rfc3339::option")]
    pub file_modified_date: EvidenceDate,
    pub camera_make: Option<String>,
    pub camera_model: Option<String>,
    pub width: Option<u32>,
    pub height: Option<u32>,
}

#[derive(Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct FileRecord {
    pub source_path: PathBuf,
    pub planned_destination: PathBuf,
    pub sha256_hash: String,
    pub media_kind: MediaKind,
    #[serde(default, with = "time::serde::rfc3339::option")]
    pub inferred_date: EvidenceDate,
    pub date_confidence: Confidence,
    pub date_source: String,
    pub is_duplicate: bool,
    pub duplicate_group_id: Option<String>,
    pub canonical_source_path: Option<PathBuf>,
    pub execution_result: ExecutionResult,
    pub error: Option<String>,
    pub thumbnail_path: Option<PathBuf>,
    pub thumbnail_status: Option<ThumbnailStatus>,
    pub thumbnail_error: Option<String>,
    pub file_size_bytes: u64,
    pub date_evidence: DateEvidence,
    pub average_color_hex: Option<String>,
    pub perceptual_hash: Option<String>,
}

#[derive(Debug, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ManifestSettings {
    pub execute: bool,
    pub allow_output_inside_input: bool,
}

#[derive(Debug, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct Manifest {
    pub app_version: String,
    #[serde(with = "time::serde::rfc3339")]
    pub run_timestamp_utc: OffsetDateTime,
    pub input_root: PathBuf,
    pub output_root: PathBuf,
    pub settings: ManifestSettings,
    pub files: Vec<FileRecord>,
    pub schema_version: u32,
    pub execution_completed: bool,
}
