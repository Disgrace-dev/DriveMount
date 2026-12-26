use crate::{Result, engine, home, lock, login, remote, run};
use std::collections::HashSet;
use std::process::Stdio;

#[derive(Debug)]
pub struct Entry {
    pub name: String,
    pub kind: String,
    pub members: Vec<String>,
}

fn parse(line: &str) -> Option<Entry> {
    let mut fields = line.split_whitespace();
    let name = fields.next()?.strip_suffix(':')?;
    remote(name).ok()?;
    let kind = fields.next()?;
    let mut members = Vec::new();
    if kind == "union" {
        if let Some(csv) = fields
            .next()
            .and_then(|d| d.strip_prefix("DriveMountGroup:"))
        {
            for member in csv.split(',') {
                remote(member).ok()?;
                members.push(member.to_owned());
            }
        }
    }
    Some(Entry {
        name: name.into(),
        kind: kind.into(),
        members,
    })
}

pub fn catalog() -> Result<Vec<Entry>> {
    let output = engine()?
        .args(["listremotes", "--long", "--ask-password=false"])
        .output()
        .map_err(|e| e.to_string())?;
    if !output.status.success() {
        return Err("Не удалось прочитать список подключений.".into());
    }
    Ok(String::from_utf8_lossy(&output.stdout)
        .lines()
        .filter_map(parse)
        .collect())
}

fn validate(entries: &[Entry], name: &str, members: &[String]) -> Result<()> {
    remote(name)?;
    if members.len() < 2 {
        return Err("Выбери хотя бы два разных хранилища.".into());
    }
    if entries.iter().any(|e| e.name.eq_ignore_ascii_case(name)) {
        return Err("Это имя уже занято.".into());
    }
    let mut seen = HashSet::new();
    for member in members {
        remote(member)?;
        if !seen.insert(member.to_ascii_lowercase())
            || !entries
                .iter()
                .any(|e| e.name == *member && e.kind != "union")
        {
            return Err(
                "Выбери разные существующие подключения. Группы нельзя вкладывать друг в друга."
                    .into(),
            );
        }
    }
    Ok(())
}

pub fn create(name: &str, members: &[String]) -> Result<()> {
    let _guard = lock(&home()?)?;
    validate(&catalog()?, name, members)?;
    let mut upstreams = Vec::new();
    for member in members {
        let result = login::for_remote(member)?
            .args([
                "about",
                &format!("{member}:"),
                "--json",
                "--retries",
                "1",
                "--low-level-retries",
                "1",
                "--contimeout",
                "6s",
                "--timeout",
                "10s",
                "--ask-password=false",
            ])
            .output()
            .map_err(|e| e.to_string())?;
        let text = String::from_utf8_lossy(&result.stdout);
        let free = text
            .split_once("\"free\"")
            .and_then(|(_, v)| v.trim_start().strip_prefix(':'))
            .and_then(|v| {
                v.trim_start()
                    .split(|c: char| !c.is_ascii_digit())
                    .next()?
                    .parse::<u64>()
                    .ok()
            });
        if !result.status.success() || free.is_none() {
            return Err(format!(
                "Нет данных о свободном месте для {member}. Проверь доступ или выбери другое облако."
            ));
        }
        upstreams.push(format!("{member}:DriveMountPools/{name}"));
    }
    for (member, path) in members.iter().zip(&upstreams) {
        let status = login::for_remote(member)?
            .args([
                "mkdir",
                path,
                "--retries",
                "1",
                "--timeout",
                "15s",
                "--ask-password=false",
            ])
            .stderr(Stdio::null())
            .status()
            .map_err(|e| e.to_string())?;
        if !status.success() {
            return Err(format!(
                "Не удалось создать папку в {member}. В других облаках могли остаться пустые папки."
            ));
        }
    }
    run(engine()?.args([
        "config",
        "create",
        name,
        "union",
        "upstreams",
        &upstreams.join(" "),
        "create_policy=mfs",
        "action_policy=epff",
        "search_policy=ff",
        "cache_time=15",
        &format!("description=DriveMountGroup:{}", members.join(",")),
        "--no-output",
        "--ask-password=false",
    ]))
}

#[test]
fn rejects_aliasing_and_nested_pools() {
    let entries: Vec<_> = [
        "disk1: yandex",
        "disk2: dropbox",
        "pair: union DriveMountGroup:disk1,disk2",
    ]
    .into_iter()
    .filter_map(parse)
    .collect();
    assert_eq!(entries[2].members, ["disk1", "disk2"]);
    for (name, members) in [
        ("disk1", ["disk1", "disk2"]),
        ("other", ["disk1", "disk1"]),
        ("next", ["pair", "disk2"]),
        ("xx", ["bad:", "disk2"]),
    ] {
        assert!(validate(&entries, name, &members.map(String::from)).is_err());
    }
    assert!(validate(&entries, "mydrive", &["disk1".into(), "disk2".into()]).is_ok());
}
