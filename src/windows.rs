use crate::plan::Profile;
use std::ffi::c_void;
use std::os::windows::io::AsRawHandle;
use std::process::Child;

type Handle = *mut c_void;
const IDLE_PRIORITY_CLASS: u32 = 0x40;
const BELOW_NORMAL_PRIORITY_CLASS: u32 = 0x4000;
const WAIT_TIMEOUT: u32 = 258;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLogicalDrives() -> u32;
    fn SetPriorityClass(process: Handle, priority: u32) -> i32;
    fn WaitForSingleObject(handle: Handle, millis: u32) -> u32;
    fn SetConsoleCtrlHandler(handler: Option<extern "system" fn(u32) -> i32>, add: i32) -> i32;
}
#[link(name = "shell32")]
unsafe extern "system" {
    fn SHQueryUserNotificationState(state: *mut i32) -> i32;
}

pub fn occupied(letter: char) -> Result<bool, String> {
    // SAFETY: no pointer arguments. The drive mask includes disconnected mapped letters.
    let mask = unsafe { GetLogicalDrives() };
    if mask == 0 {
        return Err(std::io::Error::last_os_error().to_string());
    }
    Ok(mask & (1u32 << (letter as u8 - b'A')) != 0)
}

fn fullscreen() -> bool {
    let mut state = 0;
    // SAFETY: Windows writes one QUERY_USER_NOTIFICATION_STATE to a live i32.
    let hr = unsafe { SHQueryUserNotificationState(&mut state) };
    hr == 0 && matches!(state, 3 | 4)
}

// Ctrl+C is delivered separately to both processes sharing the console.
// Keep the supervisor alive until rclone finishes its own cleanup.
extern "system" fn console_event(code: u32) -> i32 {
    i32::from(matches!(code, 0 | 1))
}
pub fn monitor(child: &mut Child, profile: Profile) -> Result<(), String> {
    let handle = child.as_raw_handle();
    // SAFETY: child owns the handle throughout this function. The callback has static lifetime.
    unsafe { SetConsoleCtrlHandler(Some(console_event), 1) };
    let mut previous = None;
    loop {
        let quiet = profile.quiet(profile == Profile::Auto && fullscreen());
        if previous != Some(quiet) {
            let class = if quiet {
                IDLE_PRIORITY_CLASS
            } else {
                BELOW_NORMAL_PRIORITY_CLASS
            };
            // SAFETY: process handle is valid, class is a documented Win32 constant.
            if unsafe { SetPriorityClass(handle, class) } == 0 {
                eprintln!(
                    "Не удалось понизить приоритет: {}",
                    std::io::Error::last_os_error()
                );
            } else {
                println!(
                    "Приоритет процесса rclone: {}",
                    if quiet {
                        "низкий"
                    } else {
                        "ниже обычного"
                    }
                );
            }
            previous = Some(quiet);
        }
        // A single blocking wait, no polling of directories or running processes.
        if profile != Profile::Auto || unsafe { WaitForSingleObject(handle, 5000) } != WAIT_TIMEOUT
        {
            break;
        }
    }
    let result = child.wait();
    unsafe { SetConsoleCtrlHandler(Some(console_event), 0) };
    let status = result.map_err(|e| e.to_string())?;
    if status.success() {
        Ok(())
    } else {
        Err(format!(
            "rclone завершился ({status}). Не удаляй кэш до проверки синхронизации."
        ))
    }
}

#[test]
fn game_lowers_child_priority() {
    let shell = std::path::PathBuf::from(std::env::var_os("SystemRoot").unwrap())
        .join(r"System32\WindowsPowerShell\v1.0\powershell.exe");
    let mut child = std::process::Command::new(shell)
        .args(["-NoProfile", "-NonInteractive", "-Command",
               "Start-Sleep -Milliseconds 250; if ([Diagnostics.Process]::GetCurrentProcess().PriorityClass -ne 'Idle'){exit 1}"])
        .spawn().unwrap();
    monitor(&mut child, Profile::Game).unwrap();
}

pub fn winfsp_registered() -> bool {
    #[link(name = "advapi32")]
    unsafe extern "system" {
        fn RegGetValueW(
            key: isize,
            sub: *const u16,
            name: *const u16,
            flags: u32,
            kind: *mut u32,
            data: *mut u16,
            size: *mut u32,
        ) -> i32;
    }
    use std::{ffi::OsString, os::windows::ffi::OsStringExt, path::PathBuf};
    let key: Vec<u16> = "SOFTWARE\\WinFsp\0".encode_utf16().collect();
    let value: Vec<u16> = "InstallDir\0".encode_utf16().collect();
    [0x20000, 0x10000].into_iter().any(|view| {
        let mut buf = vec![0u16; 32768];
        let mut size = (buf.len() * 2) as u32;
        // SAFETY: NUL terminated strings and writable buffer with byte size.
        let result = unsafe {
            RegGetValueW(
                0x80000002u32 as i32 as isize,
                key.as_ptr(),
                value.as_ptr(),
                view | 2,
                std::ptr::null_mut(),
                buf.as_mut_ptr(),
                &mut size,
            )
        };
        if result != 0 {
            return false;
        }
        let n = buf.iter().position(|v| *v == 0).unwrap_or(buf.len());
        let path = PathBuf::from(OsString::from_wide(&buf[..n]));
        path.is_absolute() && path.join("bin/winfsp-x64.dll").is_file()
    })
}
