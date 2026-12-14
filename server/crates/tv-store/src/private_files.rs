//! Keeps the database files private to the owner (mode 0600).

use std::path::{Path, PathBuf};

/// Creates `path` empty with mode 0600 if it does not exist yet, so SQLite
/// finds it and gives its `-wal` and `-shm` files the same mode.
pub(crate) fn create_private(path: &Path) -> std::io::Result<()> {
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        match std::fs::OpenOptions::new().write(true).create_new(true).mode(0o600).open(path) {
            Ok(_) => {}
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {}
            Err(e) => return Err(e),
        }
    }
    #[cfg(not(unix))]
    let _ = path;
    Ok(())
}

/// Removes group and other access from the database and its side files,
/// logging each one it had to change.
pub(crate) fn tighten_db_files(path: &Path) {
    for file in [path.to_owned(), suffixed(path, "-wal"), suffixed(path, "-shm")] {
        tighten(&file);
    }
}

fn suffixed(path: &Path, suffix: &str) -> PathBuf {
    let mut name = path.as_os_str().to_owned();
    name.push(suffix);
    PathBuf::from(name)
}

/// Makes the file at `path` readable and writable by its owner only, if it
/// exists and is more permissive; logs when it changes something.
pub fn tighten(path: &Path) {
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let Ok(meta) = std::fs::metadata(path) else { return };
        let mode = meta.permissions().mode() & 0o777;
        if mode & 0o077 == 0 {
            return;
        }
        match std::fs::set_permissions(path, std::fs::Permissions::from_mode(0o600)) {
            Ok(()) => tracing::warn!(
                file = %path.display(),
                "{} was readable by other users (mode {mode:o}); set it to 0600",
                path.display()
            ),
            Err(e) => {
                tracing::warn!(file = %path.display(), "cannot make {} private: {e}", path.display())
            }
        }
    }
    #[cfg(not(unix))]
    let _ = path;
}
