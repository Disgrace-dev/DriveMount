use crate::{Result, home, lock, login, remote, run};
use std::io::{Read, Write};
use std::process::Stdio;
use std::time::{Duration, Instant};

const SIZE: usize = 8 * 1024 * 1024;

fn rate(elapsed: Duration) -> f64 {
    (SIZE as f64 / 1048576.0) / elapsed.as_secs_f64().max(0.001)
}

pub fn measure(name: &str) -> Result<()> {
    let source = remote(name)?;
    let _guard = lock(&home()?)?;
    let id = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map_err(|e| e.to_string())?
        .as_nanos();
    let dest = format!("{source}/drive-mount-speed-{id}-{}.bin", std::process::id());
    // Synthetic, non-compressible traffic only. Do not send a user's files.
    let mut x = (id as u64) | 1;
    let mut data = vec![0u8; SIZE];
    for chunk in data.chunks_exact_mut(8) {
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        chunk.copy_from_slice(&x.to_le_bytes());
    }
    let opts = [
        "--ask-password=false",
        "--retries",
        "1",
        "--contimeout",
        "10s",
        "--timeout",
        "30s",
        "--stats",
        "0",
    ];
    let mut up = login::for_remote(name)?;
    up.args(["rcat", &dest, "--size", &SIZE.to_string(), "--immutable"])
        .args(opts)
        .stdin(Stdio::piped());
    let start = Instant::now();
    let mut child = up.spawn().map_err(|e| e.to_string())?;
    let sent = child.stdin.take().unwrap().write_all(&data);
    let status = child.wait().map_err(|e| e.to_string())?;
    if !status.success() || sent.is_err() {
        return Err(format!(
            "Не удалось записать тестовый файл. Проверь {dest}."
        ));
    }
    let upload = rate(start.elapsed());
    let start = Instant::now();
    let mut down = login::for_remote(name)?
        .args(["cat", &dest, "--count", &(SIZE + 1).to_string()])
        .args(opts)
        .stdout(Stdio::piped())
        .spawn()
        .map_err(|e| e.to_string())?;
    let mut received = Vec::with_capacity(SIZE + 1);
    let read = down.stdout.take().unwrap().read_to_end(&mut received);
    let status = down.wait().map_err(|e| e.to_string())?;
    if !status.success() || read.is_err() || received != data {
        return Err(format!(
            "Не удалось сверить данные. Тестовый файл оставлен: {dest}"
        ));
    }
    let download = rate(start.elapsed());
    println!("Отдача {upload:.2} МиБ/с  ·  Чтение {download:.2} МиБ/с");
    run(login::for_remote(name)?
        .args(["deletefile", &dest])
        .args(opts))
    .map_err(|_| format!("Удали тестовый файл вручную: {dest}"))
}

#[test]
fn includes_full_request_latency() {
    assert_eq!(rate(Duration::from_secs(2)), 4.0);
}
