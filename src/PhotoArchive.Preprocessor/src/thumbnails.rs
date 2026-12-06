use crate::archive::reject_links;
use crate::manifest::{FileRecord, MediaKind, ThumbnailStatus};
use image::codecs::jpeg::JpegEncoder;
use image::{DynamicImage, ImageDecoder, ImageReader, Limits, Rgb, RgbImage};
use std::fs::{self, OpenOptions};
use std::io::{self, BufWriter, Write};
use std::path::Path;

pub fn generate(file: &mut FileRecord, output: &Path, image_decoder: Option<&Path>) {
    match generate_thumbnail(file, output, image_decoder) {
        Ok(()) => file.thumbnail_status = Some(ThumbnailStatus::Generated),
        Err(error) => {
            file.thumbnail_status = Some(ThumbnailStatus::Failed);
            file.thumbnail_error = Some(error.to_string());
        }
    }
}

fn generate_thumbnail(
    file: &mut FileRecord,
    output: &Path,
    image_decoder: Option<&Path>,
) -> Result<(), Box<dyn std::error::Error>> {
    let (thumbnail, width, height) = if file.media_kind == MediaKind::SupportedVideo {
        (video_poster(), 480, 270)
    } else {
        decode_image(&file.planned_destination).or_else(|primary_error| {
            crate::decoder::decode(&file.planned_destination, image_decoder).map_err(|error| {
                io::Error::other(format!(
                    "Image decoder: {primary_error}; bounded decoder: {error}"
                ))
            })
        })?
    };
    let directory = output.join("Thumbnails");
    let destination = directory.join(format!("{}.jpg", file.sha256_hash));
    reject_links(&destination)?;
    fs::create_dir_all(&directory)?;
    write_jpeg(&destination, &thumbnail)?;

    file.thumbnail_path = Some(destination);
    file.date_evidence.width.get_or_insert(width);
    file.date_evidence.height.get_or_insert(height);
    file.average_color_hex = Some(average_color(&thumbnail));
    file.perceptual_hash = Some(average_hash(&thumbnail));
    Ok(())
}

fn decode_image(source: &Path) -> image::ImageResult<(RgbImage, u32, u32)> {
    let mut reader = ImageReader::open(source)?.with_guessed_format()?;
    let mut limits = Limits::default();
    limits.max_alloc = Some(128 * 1024 * 1024);
    limits.max_image_width = Some(32768);
    limits.max_image_height = Some(32768);
    reader.limits(limits.clone());
    let mut decoder = reader.into_decoder()?;
    let orientation = decoder.orientation()?;
    if decoder.total_bytes() > limits.max_alloc.expect("configured allocation limit") {
        return Err(image::ImageError::Limits(
            image::error::LimitError::from_kind(image::error::LimitErrorKind::InsufficientMemory),
        ));
    }
    let mut decoded = DynamicImage::from_decoder(decoder)?;
    decoded.apply_orientation(orientation);
    let (width, height) = (decoded.width(), decoded.height());
    let thumbnail = if width > 480 || height > 480 {
        decoded.thumbnail(480, 480).into_rgb8()
    } else {
        decoded.into_rgb8()
    };
    Ok((thumbnail, width, height))
}

fn write_jpeg(path: &Path, pixels: &RgbImage) -> io::Result<()> {
    let stream = OpenOptions::new().write(true).create_new(true).open(path)?;
    let mut writer = BufWriter::new(stream);
    let result = JpegEncoder::new_with_quality(&mut writer, 82)
        .encode_image(pixels)
        .map_err(io::Error::other)
        .and_then(|_| writer.flush());
    drop(writer);
    if result.is_err() {
        let _ = fs::remove_file(path);
    }
    result
}

fn video_poster() -> RgbImage {
    RgbImage::from_fn(480, 270, |x, y| {
        let vertical = y.abs_diff(130);
        if (211..=270).contains(&x) && vertical * 2 <= 270 - x {
            Rgb([242, 245, 249])
        } else if y >= 216 {
            Rgb([22, 34, 53])
        } else {
            Rgb([32, 50, 76])
        }
    })
}

fn average_color(image: &RgbImage) -> String {
    let sample = image::imageops::resize(
        image,
        image.width().min(32),
        image.height().min(32),
        image::imageops::FilterType::Nearest,
    );
    let count = u64::from(sample.width() * sample.height());
    let mut sum = [0u64; 3];
    for pixel in sample.pixels() {
        for (channel, value) in sum.iter_mut().zip(pixel.0) {
            *channel += u64::from(value);
        }
    }
    format!(
        "#{:02X}{:02X}{:02X}",
        sum[0] / count,
        sum[1] / count,
        sum[2] / count
    )
}

fn average_hash(image: &RgbImage) -> String {
    let sample = image::imageops::resize(image, 8, 8, image::imageops::FilterType::Nearest);
    let gray: Vec<_> = sample
        .pixels()
        .map(|pixel| {
            let [r, g, b] = pixel.0.map(u32::from);
            (r * 299 + g * 587 + b * 114) / 1000
        })
        .collect();
    let mean = gray.iter().sum::<u32>() / 64;
    let hash = gray
        .into_iter()
        .enumerate()
        .fold(0u64, |hash, (index, gray)| {
            hash | (u64::from(gray >= mean) << index)
        });
    format!("{hash:016X}")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn poster_is_stable_without_video_input() {
        let first = video_poster();
        let second = video_poster();
        assert_eq!((480, 270), first.dimensions());
        assert_eq!(first, second);
        assert_eq!(16, average_hash(&first).len());
    }
}
