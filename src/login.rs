use crate::{Result, engine};
use std::io::{BufRead, BufReader, Write};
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

pub fn add(name: &str, provider: &str) -> Result<()> {
    let mut cmd = engine()?;
    cmd.args([
        "config",
        "create",
        name,
        provider,
        "config_is_local=true",
        "--no-output",
        "--ask-password=false",
        "--log-level",
        "NOTICE",
    ]);
    supervise(
        &mut cmd,
        std::env::var_os("DRIVE_MOUNT_LOGIN_PIPE").is_some(),
    )
}

fn supervise(cmd: &mut Command, cancel_pipe: bool) -> Result<()> {
    let mut child = cmd
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::piped())
        .spawn()
        .map_err(|e| e.to_string())?;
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
    let mut received = false;
    let mut failure = "Вход не завершён. Закрой старую вкладку и начни заново.";
    loop {
        let status = child.try_wait().map_err(|e| e.to_string())?;
        let mut stop = None;
        for e in rx.try_iter() {
            match e {
                Event::Waiting => println!("AUTH_WAIT"),
                Event::Received => {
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
                Event::Cancel if !received => {
                    stop = Some("Вход отменён. Закрой вкладку и запусти новый вход.")
                }
                Event::Cancel => {}
            }
            let _ = std::io::stdout().flush();
        }
        if let Some(status) = status {
            return if status.success() {
                Ok(())
            } else {
                Err(stop.unwrap_or(failure).into())
            };
        }
        if (!received && start.elapsed() >= Duration::from_secs(600))
            || start.elapsed() >= Duration::from_secs(720)
        {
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
        assert!(supervise(&mut cmd, false).unwrap_err().contains("53682"));
    }
}
