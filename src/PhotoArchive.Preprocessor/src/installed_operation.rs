use std::fs::File;
use std::io;

/// Keep the same Windows sharing lease as the app and C# CLI until preprocessing has finished.
#[cfg(windows)]
pub fn acquire(output: &std::path::Path) -> io::Result<Option<File>> {
    use std::fs::OpenOptions;
    use std::os::windows::fs::OpenOptionsExt;
    let executable = std::env::current_exe()?;
    let Some(current) = executable.parent() else {
        return Ok(None);
    };
    let Some(root) = current.parent() else {
        return Ok(None);
    };
    let installed = current
        .file_name()
        .is_some_and(|name| name.eq_ignore_ascii_case("current"))
        && root.join("Update.exe").is_file();
    let protected = crate::analysis::path_key(if installed { root } else { current });
    let output_key = crate::analysis::path_key(output);
    if output_key == protected || crate::is_descendant(&output_key, &protected) {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Choose an archive folder outside the program installation.",
        ));
    }
    if !installed {
        return Ok(None);
    }
    let path = root.join(".photoarchive-operations.lock");
    crate::archive::reject_links(&path)?;
    // Rust requires write access when creating a file; release that handle before taking the read lease.
    if !path.exists()
        && let Err(error) = OpenOptions::new().write(true).create_new(true).open(&path)
        && error.kind() != io::ErrorKind::AlreadyExists
    {
        return Err(error);
    }
    OpenOptions::new()
        .read(true)
        .share_mode(1) // FILE_SHARE_READ: neither replacement nor deletion may race this operation.
        .open(path)
        .map(Some)
}

#[cfg(not(windows))]
pub fn acquire(_output: &std::path::Path) -> io::Result<Option<File>> {
    Ok(None)
}
