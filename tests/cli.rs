use std::process::Command;

fn cli() -> Command {
    Command::new(env!("CARGO_BIN_EXE_drive-mount"))
}
#[test]
fn rejects_bad_input_without_starting_external_tools() {
    for arguments in [
        vec!["add", "bad:name", "drive"],
        vec!["add", "valid", "--help"],
        vec!["mount", "--help"],
        vec!["init", "x:/private"],
        vec!["mount", "remote", "C"],
        vec!["demo", "Z", "unknown"],
        vec!["plan", "disk", "G", "auto", "--rc"],
    ] {
        let out = cli().args(arguments).output().unwrap();
        assert!(!out.status.success());
        assert!(!out.stderr.is_empty());
    }
}
#[test]
fn plan_is_offline_and_read_only_cache_is_isolated() {
    let out = cli()
        .env("DRIVE_MOUNT_RCLONE", "missing")
        .args(["plan", "disk1", "X", "game", "--read-only"])
        .output()
        .unwrap();
    assert!(out.status.success());
    let text = String::from_utf8_lossy(&out.stdout);
    for value in [
        "disk1:DriveMount",
        "X:",
        "--read-only",
        "512K:off",
        "remote-disk1",
        "ro\"",
    ] {
        assert!(text.contains(value), "{text}");
    }
}
#[test]
fn rejects_an_existing_session_without_invoking_rclone() {
    let dir = std::env::temp_dir().join(format!(
        "drive-mount-test-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos()
    ));
    let data = dir.join("DriveMount");
    std::fs::create_dir_all(&data).unwrap();
    let path = data.join("session.lock");
    let file = std::fs::File::create_new(&path).unwrap();
    file.try_lock().unwrap();
    let out = cli()
        .env("LOCALAPPDATA", &dir)
        .env("DRIVE_MOUNT_RCLONE", "missing")
        .args(["init", "abc"])
        .output()
        .unwrap();
    drop(file);
    std::fs::remove_file(path).unwrap();
    std::fs::remove_dir(data).unwrap();
    std::fs::remove_dir(dir).unwrap();
    assert!(!out.status.success());
    assert!(String::from_utf8_lossy(&out.stderr).contains("сессия"));
}
