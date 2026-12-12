use image::{Rgb, RgbImage};
use std::io::{self, Read, Write};
use std::path::Path;
use std::process::{Child, Command, Stdio};
use std::sync::mpsc;
use std::time::{Duration, Instant};

const MAX_OUTPUT: u64 = 24 + 480 * 480 * 4;
const DIAGNOSTIC_BYTES: usize = 8192;

pub fn decode(source: &Path, executable: Option<&Path>) -> io::Result<(RgbImage, u32, u32)> {
    static SLOTS: crate::resources::Slots = crate::resources::Slots::new(1);
    let _permit = SLOTS.acquire();

    let adjacent = std::env::current_exe()?.with_file_name(if cfg!(windows) {
        "PhotoArchive.App.exe"
    } else {
        "PhotoArchive.App"
    });
    let executable = executable.unwrap_or(&adjacent);
    if !executable.is_file() {
        return Err(io::Error::new(
            io::ErrorKind::NotFound,
            "PhotoArchive image decoder is unavailable. Package PhotoArchive.App beside Rust-preprocessor or supply --image-decoder.",
        ));
    }
    let mut command = if executable
        .extension()
        .is_some_and(|extension| extension.to_string_lossy().eq_ignore_ascii_case("dll"))
    {
        let mut command =
            Command::new(std::env::var_os("DOTNET_HOST_PATH").unwrap_or_else(|| "dotnet".into()));
        command.arg(executable);
        command
    } else {
        Command::new(executable)
    };
    command.arg("--thumbnail-decode-worker");
    let bytes = run(&mut command, source, Duration::from_secs(90))?;
    read_frame(&bytes)
}

// Every exit/error path reaps the helper. The helper owns a kill-on-close Windows job
// for its native decoder, including when this wrapper is stopped by setup cancellation.
struct RunningChild(Child);
impl Drop for RunningChild {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}

fn run(command: &mut Command, source: &Path, timeout: Duration) -> io::Result<Vec<u8>> {
    let mut request = serde_json::to_vec(source)?;
    request.push(b'\n');
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x08000000); // CREATE_NO_WINDOW
    }
    let mut child = RunningChild(
        command
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()?,
    );
    let mut output = child.0.stdout.take().expect("redirected stdout");
    let mut errors = child.0.stderr.take().expect("redirected stderr");
    let (output_tx, output_rx) = mpsc::channel();
    let (error_tx, error_rx) = mpsc::channel();
    let (input_tx, input_rx) = mpsc::channel();
    let mut input = child.0.stdin.take().expect("redirected stdin");
    std::thread::spawn(move || {
        let _ = input_tx.send(input.write_all(&request));
    });
    std::thread::spawn(move || {
        let mut bytes = Vec::new();
        let result = output
            .by_ref()
            .take(MAX_OUTPUT + 1)
            .read_to_end(&mut bytes)
            .map(|_| bytes);
        let _ = output_tx.send(result);
    });
    std::thread::spawn(move || {
        let mut tail = Vec::new();
        let mut buffer = [0; 4096];
        while let Ok(count) = errors.read(&mut buffer) {
            if count == 0 {
                break;
            }
            tail.extend_from_slice(&buffer[..count]);
            if tail.len() > DIAGNOSTIC_BYTES {
                tail.drain(..tail.len() - DIAGNOSTIC_BYTES);
            }
        }
        let _ = error_tx.send(tail);
    });
    let started = Instant::now();
    let status = loop {
        if let Some(status) = child.0.try_wait()? {
            break status;
        }
        if started.elapsed() >= timeout {
            return Err(io::Error::new(
                io::ErrorKind::TimedOut,
                "The bounded image decoder timed out.",
            ));
        }
        std::thread::sleep(Duration::from_millis(5));
    };
    let errors = error_rx
        .recv_timeout(Duration::from_secs(2))
        .map_err(|_| io::Error::other("Image decoder diagnostics did not close."))?;
    if !status.success() {
        return Err(io::Error::other(format!(
            "Image decoder exited with {status}: {}",
            String::from_utf8_lossy(&errors)
        )));
    }
    input_rx
        .recv_timeout(Duration::from_secs(2))
        .map_err(|_| io::Error::other("Image decoder input did not close."))??;
    let output = output_rx
        .recv_timeout(Duration::from_secs(2))
        .map_err(|_| io::Error::other("Image decoder output did not close."))??;
    if output.len() as u64 > MAX_OUTPUT {
        return Err(io::Error::other(
            "Image decoder output exceeded the frame limit.",
        ));
    }
    Ok(output)
}

fn read_frame(bytes: &[u8]) -> io::Result<(RgbImage, u32, u32)> {
    if bytes.len() < 24 {
        return Err(io::Error::other("Incomplete image decoder header."));
    }
    let fields: Vec<_> = bytes[..24]
        .as_chunks::<4>()
        .0
        .iter()
        .map(|part| u32::from_le_bytes(*part))
        .collect();
    let [protocol, width, height, output_width, output_height, length] = fields[..] else {
        unreachable!()
    };
    if protocol != 1
        || width == 0
        || height == 0
        || width > i32::MAX as u32
        || height > i32::MAX as u32
        || output_width == 0
        || output_height == 0
        || output_width > 480
        || output_height > 480
        || output_width > width
        || output_height > height
        || length != output_width * output_height * 4
        || bytes.len() != 24 + length as usize
    {
        return Err(io::Error::other(
            "Invalid image decoder dimensions or frame length.",
        ));
    }
    let image = RgbImage::from_fn(output_width, output_height, |x, y| {
        let index = 24 + ((y * output_width + x) * 4) as usize;
        // Flatten transparency onto white, matching a JPEG thumbnail's opaque canvas.
        let alpha = u32::from(bytes[index + 3]);
        let channel =
            |value: u8| ((u32::from(value) * alpha + 255 * (255 - alpha) + 127) / 255) as u8;
        Rgb([
            channel(bytes[index + 2]),
            channel(bytes[index + 1]),
            channel(bytes[index]),
        ])
    });
    Ok((image, width, height))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frame(fields: [u32; 6], pixels: &[u8]) -> Vec<u8> {
        fields
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .chain(pixels.iter().copied())
            .collect()
    }

    #[test]
    fn reads_oriented_dimensions_and_converts_bgra_with_transparency() {
        let bytes = frame([1, 200, 400, 2, 1, 8], &[0, 0, 255, 255, 255, 0, 0, 0]);
        let (image, width, height) = read_frame(&bytes).unwrap();
        assert_eq!((200, 400), (width, height));
        assert_eq!(&Rgb([255, 0, 0]), image.get_pixel(0, 0));
        assert_eq!(&Rgb([255, 255, 255]), image.get_pixel(1, 0));
    }

    #[test]
    fn rejects_bad_protocol_dimensions_lengths_truncated_and_extra_pixels() {
        for fields in [
            [2, 1, 1, 1, 1, 4],
            [1, 0, 1, 1, 1, 4],
            [1, 1, 1, 481, 1, 1924],
            [1, 1, 1, 2, 1, 8],
            [1, 1, 1, 1, 1, 3],
            [1, u32::MAX, 1, 1, 1, 4],
        ] {
            assert!(read_frame(&frame(fields, &[0; 4])).is_err());
        }
        assert!(read_frame(&[]).is_err());
        assert!(read_frame(&frame([1, 1, 1, 1, 1, 4], &[0; 3])).is_err());
        assert!(read_frame(&frame([1, 1, 1, 1, 1, 4], &[0; 5])).is_err());
    }

    #[cfg(windows)]
    #[test]
    fn helper_timeout_and_noisy_nonzero_exit_are_bounded() {
        let mut sleeping = Command::new("powershell.exe");
        sleeping.args([
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            "Start-Sleep -Seconds 30",
        ]);
        let started = Instant::now();
        let long_path = "a".repeat(20000);
        assert_eq!(
            io::ErrorKind::TimedOut,
            run(
                &mut sleeping,
                Path::new(&long_path),
                Duration::from_millis(200)
            )
            .unwrap_err()
            .kind()
        );
        assert!(started.elapsed() < Duration::from_secs(5));
        let mut noisy = Command::new("powershell.exe");
        noisy.args(["-NoProfile", "-NonInteractive", "-Command", "[Console]::Error.Write('x' * 100000); [Console]::Error.Write('fixture failure'); exit 7"]);
        let error = run(
            &mut noisy,
            Path::new(r"X:\Fixture\source.heic"),
            Duration::from_secs(10),
        )
        .unwrap_err()
        .to_string();
        assert!(error.ends_with("fixture failure"));
        assert!(error.len() < DIAGNOSTIC_BYTES + 100);
    }
}
