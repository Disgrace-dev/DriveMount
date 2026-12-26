use std::ffi::OsString;
use std::path::Path;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Profile {
    Auto,
    Game,
    Fast,
}

impl Profile {
    pub fn parse(name: &str) -> Result<Self, String> {
        match name {
            "auto" => Ok(Self::Auto),
            "game" => Ok(Self::Game),
            "fast" => Ok(Self::Fast),
            _ => Err("Профиль должен быть auto, game или fast.".into()),
        }
    }
    pub fn quiet(self, fullscreen: bool) -> bool {
        self == Self::Game || (self == Self::Auto && fullscreen)
    }
}

pub fn letter(raw: &str) -> Result<char, String> {
    let s = raw.strip_suffix(':').unwrap_or(raw).to_ascii_uppercase();
    match s.as_bytes() {
        [c @ b'D'..=b'Z'] => Ok(*c as char),
        _ => Err("Выбери одну букву от D до Z.".into()),
    }
}
pub fn remote(raw: &str) -> Result<String, String> {
    let valid = raw.len() >= 2
        && raw.len() <= 48
        && raw.as_bytes()[0].is_ascii_alphanumeric()
        && raw
            .bytes()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'_'));
    if !valid {
        return Err("Имя подключения должно содержать 2–48 латинских букв, цифр, - или _ и начинаться с буквы или цифры.".into());
    }
    Ok(format!("{raw}:DriveMount"))
}

pub fn scope(name: &str, whole: bool) -> Result<String, String> {
    let folder = remote(name)?;
    Ok(if whole { format!("{name}:") } else { folder })
}

pub fn options(profile: Profile, cache: &Path, read_only: bool) -> Vec<OsString> {
    let game = profile == Profile::Game;
    let fast = profile == Profile::Fast;
    let flags = [
        "--volname",
        "Drive Mount",
        "--vfs-cache-mode",
        "full",
        "--vfs-cache-max-size",
        "2G",
        "--vfs-cache-min-free-space",
        "2G",
        "--vfs-cache-max-age",
        "24h",
        "--vfs-cache-poll-interval",
        "2m",
        "--dir-cache-time",
        "2m",
        "--poll-interval",
        "0",
        "--vfs-write-back",
        "5s",
        "--buffer-size",
        if fast { "4M" } else { "1M" },
        "--vfs-read-ahead",
        if fast { "8M" } else { "0" },
        "--vfs-read-chunk-size",
        "4M",
        "--vfs-read-chunk-size-limit",
        "32M",
        "--transfers",
        if fast { "4" } else { "1" },
        "--checkers",
        if fast { "4" } else { "2" },
        "--multi-thread-streams",
        "0",
        "--max-buffer-memory",
        if fast { "64M" } else { "16M" },
        "--file-perms",
        "0600",
        "--dir-perms",
        "0700",
        "--log-level",
        "NOTICE",
        "--stats",
        "0",
        "--cache-dir",
    ];
    let mut args: Vec<_> = flags.into_iter().map(OsString::from).collect();
    args.push(cache.as_os_str().to_owned());
    if game {
        args.extend(["--bwlimit".into(), "512K:off".into()]);
    }
    if read_only {
        args.push("--read-only".into());
    }
    args
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn safe_names() {
        for n in [
            "", "a", "-flag", "--config", "drive:", "x:/", "../x", "a,b", "yo\n",
        ] {
            assert!(remote(n).is_err(), "{n}");
        }
        assert!(scope("bad:", true).is_err());
        assert_eq!(scope("ya_1", true).unwrap(), "ya_1:");
        assert_eq!(remote("ya_1").unwrap(), "ya_1:DriveMount");
    }
    #[test]
    fn safe_letter() {
        for n in ["C:", "g::", "*", "G:\\", "xy", ""] {
            assert!(letter(n).is_err());
        }
        assert_eq!(letter("g:").unwrap(), 'G');
    }
    #[test]
    fn quiet_only_when_expected() {
        assert!(!Profile::Auto.quiet(false));
        assert!(Profile::Auto.quiet(true));
        assert!(Profile::Game.quiet(false));
        assert!(!Profile::Fast.quiet(true));
        assert!(Profile::parse("turbo").is_err());
    }
    #[test]
    fn gaming_limits_upload_not_download() {
        let a = options(Profile::Game, Path::new("кэш 1"), false);
        for (k, v) in [
            ("--bwlimit", "512K:off"),
            ("--transfers", "1"),
            ("--cache-dir", "кэш 1"),
            ("--poll-interval", "0"),
        ] {
            assert!(a.windows(2).any(|p| p[0] == k && p[1] == v));
        }
    }
    #[test]
    fn read_only_is_explicit() {
        for p in [Profile::Auto, Profile::Fast, Profile::Game] {
            let a = options(p, Path::new("cache"), true);
            assert!(a.iter().any(|s| s == "--read-only"));
            assert!(!a.iter().any(|s| s == "--rc" || s == "--allow-other"));
            assert!(
                !options(p, Path::new("cache"), false)
                    .iter()
                    .any(|s| s == "--read-only")
            );
        }
    }
}
