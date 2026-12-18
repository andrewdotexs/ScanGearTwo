// Proxy for the CanoScan 4200F low-level driver (CNQL3203.DLL, x64).
//
// The vendor DLL is renamed CNQL3203_orig.dll and this one takes its name in System32. Every export
// except DoCalibration is a linker forwarder to the original (proxy.def). DoCalibration is wrapped:
// for a flatbed calibration (source 0) the original's USB control pointer (DAT_00442b80, set by
// exOpen) is replaced with a hook that keeps the lamp bits 0x0c set in every write to the lamp GPIO
// register 0xFFB1. The original switches the lamp off for the dark shading read and back on for the
// white read; on this unit the re-lit lamp no longer lights the scan line past ~8 cm, so shading
// fails. With the lamp kept on the whole line is lit. The dark read then sees the lamp too, so
// CNQL3203.ini must set [Calib_Parm] PixelDarkEnable=0 (dark reference = 0).
//
// Build: build.ps1 (rustc staticlib + MSVC linker + rc.exe for the version resource that
// InitializeDriver checks against [RunTime] DriverVersion, "1, 0, 0, 6").

use std::fs::OpenOptions;
use std::io::Write;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};

#[link(name = "kernel32")]
extern "system" {
    fn LoadLibraryW(name: *const u16) -> usize;
    fn GetProcAddress(module: usize, name: *const u8) -> usize;
    fn GetSystemDirectoryW(buf: *mut u16, len: u32) -> u32;
}

// Addresses in the original image (Ghidra base 0x400000), sha256 4a432373…
const IMAGE_BASE: usize = 0x400000;
const CTRL_SLOT: usize = 0x442b80;
const LAMP_GPIO: usize = 0xffb1;
const LAMP_BITS: u8 = 0x0c;
const LOG_PATH: &str = r"C:\AC301 Debug\CNQL3203_proxy.log";

// FUN_00409ef0: ctrl(h, req, dir, index, out, outLen, in, inLen); dir 0 = write.
type CtrlFn = unsafe extern "system" fn(usize, usize, usize, usize, *mut u8, usize, usize, usize) -> i32;
type DoCalibrationFn = unsafe extern "system" fn(usize, usize, usize, usize) -> u64;

static ORIG_MODULE: AtomicUsize = AtomicUsize::new(0);
static ORIG_CTRL: AtomicUsize = AtomicUsize::new(0);
static KEEP_LAMP_ON: AtomicBool = AtomicBool::new(false);

fn log(msg: &str) {
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(LOG_PATH) {
        let _ = writeln!(f, "{}", msg);
    }
}

fn orig_module() -> usize {
    let m = ORIG_MODULE.load(Ordering::Acquire);
    if m != 0 {
        return m;
    }
    let mut dir = [0u16; 260];
    let n = unsafe { GetSystemDirectoryW(dir.as_mut_ptr(), dir.len() as u32) } as usize;
    let mut path: Vec<u16> = dir[..n].to_vec();
    path.extend("\\CNQL3203_orig.dll".encode_utf16());
    path.push(0);
    let m = unsafe { LoadLibraryW(path.as_ptr()) };
    if m == 0 {
        log("cannot load CNQL3203_orig.dll");
    }
    ORIG_MODULE.store(m, Ordering::Release);
    m
}

unsafe fn image_size(module: usize) -> usize {
    let pe = *((module + 0x3c) as *const u32) as usize;
    *((module + pe + 24 + 56) as *const u32) as usize // OptionalHeader.SizeOfImage
}

unsafe extern "system" fn ctrl_hook(h: usize, req: usize, dir: usize, index: usize, out: *mut u8, out_len: usize,
                                    inp: usize, in_len: usize) -> i32 {
    if KEEP_LAMP_ON.load(Ordering::Relaxed) && req & 0xff == 0xe0 && dir as u32 == 0 && index & 0xffff == LAMP_GPIO
        && out_len as u32 >= 1 && !out.is_null() && *out & LAMP_BITS != LAMP_BITS
    {
        log(&format!("lamp GPIO 0xffb1={:02x} sent as {:02x}", *out, *out | LAMP_BITS));
        *out |= LAMP_BITS;
    }
    let orig: CtrlFn = std::mem::transmute(ORIG_CTRL.load(Ordering::Acquire));
    orig(h, req, dir, index, out, out_len, inp, in_len)
}

// exOpen sets the slot; reinstall whenever it holds something other than the hook.
unsafe fn install_hook(module: usize) -> bool {
    let slot = (module + CTRL_SLOT - IMAGE_BASE) as *mut usize;
    let cur = *slot;
    let hook = ctrl_hook as *const () as usize;
    if cur == hook {
        return true;
    }
    if cur < module || cur >= module + image_size(module) {
        log(&format!("ctrl slot holds {:#x}, outside the original image: not hooking", cur));
        return false;
    }
    ORIG_CTRL.store(cur, Ordering::Release);
    *slot = hook;
    log(&format!("ctrl hook installed (original {:#x})", cur - module + IMAGE_BASE));
    true
}

// DoCalibration(char source, byte mode, ulonglong dpi, ptr); source 0 = flatbed.
#[no_mangle]
pub unsafe extern "system" fn DoCalibration(source: usize, mode: usize, dpi: usize, p4: usize) -> u64 {
    let module = orig_module();
    let target = if module == 0 { 0 } else { GetProcAddress(module, b"DoCalibration\0".as_ptr()) };
    if target == 0 {
        return 0;
    }
    let orig: DoCalibrationFn = std::mem::transmute(target);
    let flatbed = source & 0xff == 0;
    let hooked = flatbed && install_hook(module);
    log(&format!("DoCalibration(source={}, mode={}, dpi={}) keep lamp on: {}", source & 0xff, mode & 0xff, dpi, hooked));
    KEEP_LAMP_ON.store(hooked, Ordering::Relaxed);
    let r = orig(source, mode, dpi, p4);
    KEEP_LAMP_ON.store(false, Ordering::Relaxed);
    log(&format!("DoCalibration -> {}", r));
    r
}
