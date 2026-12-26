mod login;
mod plan;
mod speed;
#[cfg(windows)]
mod windows;

use plan::{Profile, letter, options, remote};
use std::env;
use std::ffi::OsString;
use std::fs::{self, File};
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::process::{Command, ExitCode};

const BANNER: &str = "Drive Mount 0.5  /  Windows\nWinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos\nhttps://github.com/winfsp/winfsp  •  rclone https://rclone.org";
const HELP: &str = r#"drive-mount doctor
drive-mount setup
drive-mount add NAME yandex|drive|dropbox
drive-mount list
drive-mount check NAME [--root]
drive-mount speed NAME
drive-mount init NAME
drive-mount mount NAME [G] [auto|game|fast] [--root] [--read-only]
drive-mount demo [G] [auto|game|fast] [--read-only]
drive-mount plan NAME [G] [auto|game|fast] [--root] [--read-only]

setup     Настроить подключение в мастере rclone.
init      Создать папку DriveMount в указанном облаке.
mount     Подключить папку DriveMount или всё облако с --root. Отключение через Ctrl+C.
demo      Вместо облака использовать локальную тестовую папку.
plan      Показать план без запуска rclone.
auto      Приоритет ниже обычного, низкий при сигнале Windows о полном экране.
game      Низкий приоритет, одна передача, отдача до 512 КиБ/с.
fast      До четырёх передач, больше памяти для чтения."#;
type Result<T> = std::result::Result<T, String>;

fn home() -> Result<PathBuf> {
    let p = env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .filter(|p| p.is_absolute())
        .ok_or("LOCALAPPDATA не задан.")?;
    Ok(p.join("DriveMount"))
}
fn binary() -> Result<PathBuf> {
    if let Some(p) = env::var_os("DRIVE_MOUNT_RCLONE") {
        let path = PathBuf::from(p);
        if path.is_absolute() && path.is_file() {
            return Ok(path);
        }
        return Err("DRIVE_MOUNT_RCLONE должен указывать на полный путь к rclone.exe".into());
    }
    let exe = env::current_exe()
        .map_err(|e| e.to_string())?
        .with_file_name("rclone.exe");
    if exe.is_file() {
        return Ok(exe);
    }
    if let Some(path) = env::var_os("PATH") {
        for d in env::split_paths(&path).filter(|d| d.is_absolute()) {
            let candidate = d.join("rclone.exe");
            if candidate.is_file() {
                return Ok(candidate);
            }
        }
    }
    Err("Установи rclone с https://rclone.org/downloads/ и добавь в PATH или положи rclone.exe рядом с drive-mount.exe.".into())
}
fn engine() -> Result<Command> {
    let mut cmd = Command::new(binary()?);
    let root = home()?;
    fs::create_dir_all(&root).map_err(|e| e.to_string())?;
    // Never use the user's global rclone configuration or inherit remote-control flags.
    for (name, _) in env::vars_os() {
        if name
            .to_string_lossy()
            .to_ascii_uppercase()
            .starts_with("RCLONE_")
        {
            cmd.env_remove(name);
        }
    }
    cmd.arg("--config").arg(root.join("rclone.conf"));
    if env::var_os("DRIVE_MOUNT_BATCH").is_some() {
        cmd.arg("--ask-password=false");
    }
    Ok(cmd)
}
fn run(cmd: &mut Command) -> Result<()> {
    let status = cmd.status().map_err(|e| e.to_string())?;
    if status.success() {
        Ok(())
    } else {
        Err(format!("Ошибка rclone: {status}"))
    }
}
fn winfsp() -> bool {
    #[cfg(windows)]
    if windows::winfsp_registered() {
        return true;
    }
    ["ProgramFiles(x86)", "ProgramFiles"]
        .iter()
        .filter_map(env::var_os)
        .any(|d| PathBuf::from(d).join("WinFsp/bin/winfsp-x64.dll").is_file())
}
fn lock(root: &Path) -> Result<File> {
    fs::create_dir_all(root).map_err(|e| e.to_string())?;
    let f = File::options()
        .create(true)
        .truncate(false)
        .read(true)
        .write(true)
        .open(root.join("session.lock"))
        .map_err(|e| e.to_string())?;
    f.try_lock().map_err(|_| {
        "Другая сессия Drive Mount уже активна или блокировка недоступна.".to_string()
    })?;
    Ok(f)
}
fn prompt(s: &str) -> Result<String> {
    print!("{s}");
    io::stdout().flush().map_err(|e| e.to_string())?;
    let mut line = String::new();
    if io::stdin()
        .read_line(&mut line)
        .map_err(|e| e.to_string())?
        == 0
    {
        return Ok(String::new());
    }
    Ok(line.trim().into())
}
fn menu() -> Result<()> {
    loop {
        println!(
            "\n1  Диагностика       2  Настроить облако       3  Список облаков\n4  Создать папку     5  Подключить диск        6  Локальное демо\n7  Только чтение     8  Проверка облака        0  Выход"
        );
        let choice = prompt("> ")?;
        let mut args = match choice.as_str() {
            "1" => vec!["doctor".into()],
            "2" => vec!["setup".into()],
            "3" => vec!["list".into()],
            "4" => vec!["init".into(), prompt("Имя облака: ")?],
            "5" | "7" => vec!["mount".into(), prompt("Имя облака: ")?],
            "8" => vec!["check".into(), prompt("Имя облака: ")?],
            "6" => vec!["demo".into()],
            "0" | "" => return Ok(()),
            _ => continue,
        };
        if matches!(choice.as_str(), "5" | "6" | "7") {
            let drive = prompt("Буква [G]: ")?;
            let mode = prompt("Профиль auto / game / fast [auto]: ")?;
            args.push(if drive.is_empty() { "G".into() } else { drive });
            args.push(if mode.is_empty() { "auto".into() } else { mode });
            if choice == "7" {
                args.push("--read-only".into())
            }
        }
        if let Err(e) = dispatch(&args) {
            eprintln!("{e}")
        }
    }
}
fn dispatch(args: &[String]) -> Result<()> {
    let verb = args.first().map(String::as_str).unwrap_or("help");
    match verb {
        "help" | "--help" | "-h" => {
            println!("{HELP}");
            return Ok(());
        }
        "doctor" if args.len() == 1 => {
            println!("Данные: {}", home()?.display());
            println!(
                "WinFsp: {}",
                if winfsp() {
                    "DLL найдена"
                } else {
                    "не найден в реестре и стандартных папках. https://winfsp.dev/"
                }
            );
            println!("rclone: {}", binary()?.display());
            return run(engine()?.arg("version"));
        }
        "list" if args.len() == 1 => return run(engine()?.arg("listremotes")),
        "add" if args.len() == 3 => {
            let name = &args[1];
            remote(name)?;
            if !matches!(args[2].as_str(), "yandex" | "drive" | "dropbox") {
                return Err("Неизвестный сервис".into());
            }
            let _session = lock(&home()?)?;
            let list = engine()?
                .args(["listremotes", "--ask-password=false"])
                .output()
                .map_err(|e| e.to_string())?;
            if !list.status.success() {
                return Err(
                    "Не удалось открыть настройки. Для защищённой конфигурации используй консоль."
                        .into(),
                );
            }
            if String::from_utf8_lossy(&list.stdout)
                .lines()
                .any(|line| line.trim_end_matches(':').eq_ignore_ascii_case(name))
            {
                return Err("Это имя уже занято. Выбери другое.".into());
            }
            return login::add(name, &args[2]);
        }
        "setup" if args.len() == 1 => {
            let _session = lock(&home()?)?;
            println!(
                "Укажи уникальное имя, например disk1. Используй OAuth провайдера. Не передавай файл конфигурации другим."
            );
            return run(engine()?.arg("config"));
        }
        "speed" if args.len() == 2 => return speed::measure(&args[1]),
        "check" if args.len() == 2 || (args.len() == 3 && args[2] == "--root") => {
            let source = plan::scope(&args[1], args.len() == 3)?;
            let _session = lock(&home()?)?;
            let mut cmd = engine()?;
            cmd.args([
                "lsf",
                &source,
                "--max-depth",
                "1",
                "--retries",
                "1",
                "--contimeout",
                "10s",
                "--timeout",
                "20s",
            ]);
            cmd.stdout(std::process::Stdio::null());
            let start = std::time::Instant::now();
            run(&mut cmd)?;
            println!(
                "Список корневой папки получен за {} мс, включая запуск rclone.",
                start.elapsed().as_millis()
            );
            return Ok(());
        }
        "init" if args.len() == 2 => {
            let source = remote(&args[1])?;
            let _session = lock(&home()?)?;
            return run(engine()?.args(["mkdir", &source]));
        }
        "mount" | "plan" | "demo" => {}
        _ => return Err(HELP.into()),
    }
    let root = home()?;
    let demo = verb == "demo";
    if !demo && args.len() < 2 {
        return Err(HELP.into());
    }
    let mut rest = &args[if demo { 1 } else { 2 }..];
    let read_only = rest.last().is_some_and(|s| s == "--read-only");
    if read_only {
        rest = &rest[..rest.len() - 1]
    }
    let whole = !demo && rest.last().is_some_and(|s| s == "--root");
    if whole {
        rest = &rest[..rest.len() - 1];
    }
    let source = if demo {
        root.join("Demo").into_os_string()
    } else {
        OsString::from(plan::scope(&args[1], whole)?)
    };
    if rest.len() > 2 {
        return Err(HELP.into());
    }
    let drive = letter(rest.first().map(String::as_str).unwrap_or("G"))?;
    let profile = Profile::parse(rest.get(1).map(String::as_str).unwrap_or("auto"))?;
    let cache = root.join("Cache").join(if demo {
        "demo".to_owned()
    } else if whole {
        format!("whole-{}", args[1])
    } else {
        format!("remote-{}", args[1])
    });
    let cache = cache.join(if read_only { "ro" } else { "rw" });
    let flags = options(profile, &cache, read_only);
    println!(
        "{} → {drive}:  /  {profile:?}  /  {}",
        source.to_string_lossy(),
        if read_only {
            "только чтение"
        } else {
            "чтение и запись"
        }
    );
    if verb == "plan" {
        println!("{flags:?}");
        return Ok(());
    }
    #[cfg(windows)]
    if windows::occupied(drive)? {
        return Err(format!("Буква {drive}: уже занята. Выбери другую."));
    }
    if !winfsp() {
        return Err(
            "Нет WinFsp в реестре и стандартных папках. Установи официальный WinFsp с https://winfsp.dev/"
                .into(),
        );
    }
    let _session = lock(&root)?;
    if demo {
        fs::create_dir_all(&source).map_err(|e| e.to_string())?;
    }
    let mut cmd = engine()?;
    cmd.arg("mount")
        .arg(&source)
        .arg(format!("{drive}:"))
        .args(flags);
    println!(
        "Запуск. Дождись появления диска в Проводнике.\nДо Ctrl+C закрой открытые файлы и проверь загрузку в облаке. Не удаляй кэш с неотправленными данными."
    );
    #[cfg(windows)]
    {
        let mut child = cmd.spawn().map_err(|e| e.to_string())?;
        windows::monitor(&mut child, profile)
    }
    #[cfg(not(windows))]
    {
        Err("Требуется Windows".into())
    }
}

fn main() -> ExitCode {
    println!("{BANNER}");
    let args: Vec<_> = env::args().skip(1).collect();
    let result = if args.is_empty() {
        menu()
    } else {
        dispatch(&args)
    };
    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("{e}");
            ExitCode::FAILURE
        }
    }
}
