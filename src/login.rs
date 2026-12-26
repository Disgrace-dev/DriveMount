use crate::{Result, engine};
use std::io::{BufRead, BufReader, Read, Write};
use std::process::{Command, Stdio};
use std::sync::mpsc;
use std::time::{Duration, Instant};

#[derive(Debug, PartialEq, Clone, Copy)]
enum Event {
    Waiting,
    Received,
    Port,
    Browser,
    Refused,
    Exchange,
    Cancel,
}

// Whitelist messages only. Raw diagnostic lines may include OAuth parameters.
fn event(line: &str) -> Option<Event> {
    let s = line.to_ascii_lowercase();
    if s.contains("failed to start auth webserver") || s.contains("bind:") {
        Some(Event::Port)
    } else if s.contains("failed to open browser") {
        Some(Event::Browser)
    } else if s.contains("waiting for code") {
        Some(Event::Waiting)
    } else if s.contains("got code") {
        Some(Event::Received)
    } else if s.contains("failed to get token") {
        Some(Event::Exchange)
    } else if s.contains("access_denied") || s.contains("state mismatch") {
        Some(Event::Refused)
    } else {
        None
    }
}

fn client_path(name: &str) -> Result<std::path::PathBuf> {
    crate::remote(name)?;
    Ok(crate::home()?.join(format!("google-{name}.conf")))
}

fn apply_client(cmd: &mut Command, raw: &str) -> Result<()> {
    let mut lines = raw.lines();
    let id = lines.next().unwrap_or("");
    let secret = lines.next().unwrap_or("");
    let valid = |v: &str| {
        !v.is_empty()
            && v.len() <= 256
            && v.bytes()
                .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'_' | b'.'))
    };
    if !valid(id)
        || !id.ends_with(".apps.googleusercontent.com")
        || !valid(secret)
        || lines.next().is_some()
    {
        return Err("Нужен JSON OAuth-клиента Google типа Desktop app.".into());
    }
    cmd.env("RCLONE_DRIVE_CLIENT_ID", id)
        .env("RCLONE_DRIVE_CLIENT_SECRET", secret);
    Ok(())
}

pub fn for_remote(name: &str) -> Result<Command> {
    let mut cmd = engine()?;
    match std::fs::read_to_string(client_path(name)?) {
        Ok(raw) => apply_client(&mut cmd, &raw)?,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => {}
        Err(_) => return Err("Не удалось прочитать локальные настройки Google.".into()),
    }
    if std::fs::read_dir(crate::home()?)
        .map_err(|e| e.to_string())?
        .flatten()
        .any(|f| f.file_name().to_string_lossy().starts_with("google-"))
    {
        if let Some(group) = crate::pool::catalog()?
            .into_iter()
            .find(|g| g.name == name && g.kind == "union")
        {
            for member in group.members {
                let path = client_path(&member)?;
                if path.try_exists().map_err(|e| e.to_string())? {
                    let data = std::fs::read_to_string(path)
                        .map_err(|_| "Не удалось загрузить параметры Google.")?;
                    let mut probe = Command::new("rclone");
                    apply_client(&mut probe, &data)?;
                    let key = format!(
                        "RCLONE_CONFIG_{}",
                        member.to_ascii_uppercase().replace('-', "_")
                    );
                    let mut lines = data.lines();
                    cmd.env(format!("{key}_CLIENT_ID"), lines.next().unwrap())
                        .env(format!("{key}_CLIENT_SECRET"), lines.next().unwrap());
                }
            }
        }
    }
    Ok(cmd)
}

pub fn add(name: &str, provider: &str) -> Result<()> {
    let mut cmd = engine()?;
    cmd.args([
        "config",
        "create",
        name,
        provider,
        "config_is_local=true",
        "--low-level-retries",
        "1",
        "--retries",
        "1",
        "--contimeout",
        "10s",
        "--timeout",
        "30s",
        "--ask-password=false",
        "--log-level",
        "NOTICE",
    ]);
    let pipe = std::env::var_os("DRIVE_MOUNT_LOGIN_PIPE").is_some();
    let path = client_path(name)?;
    let choices = pipe && provider == "onedrive";
    if choices {
        cmd.args(["config_type=onedrive", "--non-interactive"]);
    } else {
        cmd.arg("--no-output");
    }
    let google = pipe && provider == "drive";
    let reuse = std::env::var("DRIVE_MOUNT_REUSE").ok().filter(|_| google);
    let custom =
        google && (reuse.is_some() || std::env::var_os("DRIVE_MOUNT_CUSTOM_GOOGLE").is_some());
    if provider == "drive" && !custom {
        cmd.arg("config_shared_client_id=true");
    }
    if path.exists() {
        return Err("Есть сохранённые настройки Google. Выбери другое имя подключения.".into());
    }
    if custom {
        let mut raw = String::new();
        if let Some(old) = reuse {
            if !crate::pool::catalog()?
                .iter()
                .any(|e| e.name == old && e.kind == "drive")
            {
                return Err("Нет выбранного подключения Google.".into());
            }
            raw = std::fs::read_to_string(client_path(&old)?).map_err(|_| "Выбери JSON заново.")?;
        } else {
            for _ in 0..2 {
                std::io::stdin()
                    .read_line(&mut raw)
                    .map_err(|_| "Ошибка чтения параметров Google")?;
            }
        }
        apply_client(&mut cmd, &raw)?;
        let mut file = std::fs::File::create_new(&path)
            .map_err(|_| "Не удалось сохранить настройки Google.")?;
        if file.write_all(raw.as_bytes()).is_err() {
            drop(file);
            let _ = std::fs::remove_file(&path);
            return Err("Не удалось записать настройки Google.".into());
        }
    }
    let result = supervise(&mut cmd, pipe, choices, false);
    if custom && result.is_err() {
        let _ = std::fs::remove_file(&path);
    }
    result
}

pub fn select_drive(name: &str, id: Option<&str>) -> Result<()> {
    crate::remote(name)?;
    if std::env::var_os("DRIVE_MOUNT_LOGIN_PIPE").is_none()
        || !crate::pool::catalog()?
            .iter()
            .any(|e| e.name == name && e.kind == "onedrive")
    {
        return Err("Выбери подключение OneDrive.".into());
    }
    // Only resume an incomplete configuration. Never retarget a working remote.
    let probe = engine()?
        .args([
            "about",
            &format!("{name}:"),
            "--json",
            "--ask-password=false",
            "--retries",
            "1",
            "--low-level-retries",
            "1",
            "--contimeout",
            "5s",
            "--timeout",
            "8s",
        ])
        .output()
        .map_err(|e| e.to_string())?;
    let diagnostic = String::from_utf8_lossy(&probe.stderr);
    if probe.status.success()
        || !diagnostic.contains("drive_id")
        || !diagnostic.contains("drive_type")
    {
        return Err(
            "Не удалось подтвердить незавершённый вход. Выбери другое имя для нового диска.".into(),
        );
    }
    let mut cmd = engine()?;
    cmd.args([
        "config",
        "update",
        name,
        "config_refresh_token=false",
        "--non-interactive",
        "--ask-password=false",
        "--low-level-retries",
        "1",
        "--retries",
        "1",
        "--contimeout",
        "8s",
        "--timeout",
        "20s",
    ]);
    if let Some(id) = id {
        if id.is_empty()
            || id.len() > 256
            || !id
                .bytes()
                .all(|c| c.is_ascii_alphanumeric() || b"!-_.".contains(&c))
        {
            return Err("Некорректный идентификатор диска.".into());
        }
        cmd.args([
            "config_type=driveid",
            &format!("config_driveid_fixed={id}"),
            &format!("config_driveid={id}"),
            "config_drive_ok=true",
        ]);
    } else {
        cmd.arg("config_type=onedrive");
    }
    supervise(&mut cmd, true, true, true)
}

fn supervise(cmd: &mut Command, cancel_pipe: bool, choices: bool, finishing: bool) -> Result<()> {
    let mut child = cmd
        .stdin(Stdio::null())
        .stdout(if choices {
            Stdio::piped()
        } else {
            Stdio::null()
        })
        .stderr(Stdio::piped())
        .spawn()
        .map_err(|e| e.to_string())?;
    let reply = child.stdout.take().map(|stream| {
        std::thread::spawn(move || {
            let mut bytes = Vec::new();
            stream
                .take(1024 * 1024)
                .read_to_end(&mut bytes)
                .map(|_| bytes)
        })
    });
    let (tx, rx) = mpsc::channel();
    let err = child.stderr.take().unwrap();
    let diagnostics = tx.clone();
    std::thread::spawn(move || {
        for line in BufReader::new(err).lines().map_while(|r| r.ok()) {
            if let Some(e) = event(&line) {
                let _ = diagnostics.send(e);
            }
        }
    });
    if cancel_pipe {
        std::thread::spawn(move || {
            let mut line = String::new();
            let _ = std::io::stdin().read_line(&mut line);
            let _ = tx.send(Event::Cancel);
        });
    }
    let start = Instant::now();
    let mut received = finishing;
    let mut deadline = if finishing {
        Duration::from_secs(45)
    } else {
        Duration::from_secs(600)
    };
    let mut failure = "Вход не завершён. Закрой старую вкладку и начни заново.";
    loop {
        let status = child.try_wait().map_err(|e| e.to_string())?;
        let mut stop = None;
        for e in rx.try_iter() {
            match e {
                Event::Waiting => println!("AUTH_WAIT"),
                Event::Received => {
                    if !received {
                        deadline = start.elapsed() + Duration::from_secs(45);
                    }
                    received = true;
                    println!("AUTH_RECEIVED");
                    failure = "Ответ получен, но вход не сохранён. Проверь доступ к сервису и права на запись конфигурации.";
                }
                Event::Port => {
                    failure = "Не удалось открыть 127.0.0.1:53682. Заверши другой вход в rclone и повтори попытку."
                }
                Event::Refused => {
                    failure = "Сервис отклонил вход или вкладка устарела. Начни вход заново."
                }
                Event::Exchange => {
                    failure = "Ответ браузера получен. Не удалось завершить обмен с сервисом. Проверь соединение и повтори вход."
                }
                Event::Browser => {
                    stop =
                        Some("Не удалось открыть браузер. Проверь браузер по умолчанию в Windows.")
                }
                Event::Cancel => stop = Some("Вход отменён. Закрой вкладку и запусти новый вход."),
            }
            let _ = std::io::stdout().flush();
        }
        if let Some(status) = status {
            return if status.success() {
                if let Some(reply) = reply {
                    let data = reply
                        .join()
                        .map_err(|_| "Ошибка чтения ответа Microsoft.")?
                        .map_err(|_| "Ошибка чтения ответа Microsoft.")?;
                    // Private pipe to the panel only. Never write provider responses to a log.
                    std::io::stdout()
                        .write_all(&data)
                        .map_err(|_| "Панель закрыта.")?;
                }
                Ok(())
            } else {
                Err(stop.unwrap_or(failure).into())
            };
        }
        if start.elapsed() >= deadline {
            stop = Some(if received {
                "Сервис не завершил вход вовремя. Повтори попытку."
            } else {
                "Время входа истекло. Закрой старую вкладку и нажми «Войти через браузер» ещё раз."
            });
        }
        if let Some(reason) = stop {
            let _ = child.kill();
            let _ = child.wait();
            return Err(reason.into());
        }
        std::thread::sleep(Duration::from_millis(150));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn google_client_validation() {
        let mut cmd = Command::new("rclone");
        assert!(apply_client(&mut cmd, "demo.apps.googleusercontent.com\ntest_only-123\n").is_ok());
        assert_eq!(cmd.get_args().count(), 0);
        assert!(apply_client(&mut cmd, "invalid\nvalue").is_err());
        assert!(apply_client(&mut cmd, "demo.apps.googleusercontent.com\nvalue\nmore").is_err());
        assert!(client_path("../bad").is_err());
    }
    #[test]
    fn stages() {
        assert_eq!(event("NOTICE: Waiting for code..."), Some(Event::Waiting));
        assert_eq!(event("Got code"), Some(Event::Received));
        assert_eq!(event("failed to start auth webserver"), Some(Event::Port));
        assert_eq!(event("failed to get token"), Some(Event::Exchange));
        assert_eq!(event("unexpected diagnostic"), None);
    }
    #[test]
    fn occupied_port() {
        let Some(bin) = std::env::var_os("DRIVE_MOUNT_TEST_RCLONE") else {
            return;
        };
        let _listener = std::net::TcpListener::bind("127.0.0.1:53682").unwrap();
        let mut cmd = Command::new(bin);
        cmd.args([
            "authorize",
            "yandex",
            "--auth-no-open-browser",
            "--config",
            "NUL",
        ]);
        assert!(
            supervise(&mut cmd, false, false, false)
                .unwrap_err()
                .contains("53682")
        );
    }
}
