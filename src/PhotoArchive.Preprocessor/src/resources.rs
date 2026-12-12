use std::sync::{Condvar, Mutex};

pub struct Slots {
    available: Mutex<usize>,
    ready: Condvar,
}
impl Slots {
    pub const fn new(count: usize) -> Self {
        Self {
            available: Mutex::new(count),
            ready: Condvar::new(),
        }
    }
    pub fn acquire(&self) -> Permit<'_> {
        let mut available = self.available.lock().unwrap();
        while *available == 0 {
            available = self.ready.wait(available).unwrap();
        }
        *available -= 1;
        Permit(self)
    }
}
pub struct Permit<'a>(&'a Slots);
impl Drop for Permit<'_> {
    fn drop(&mut self) {
        *self.0.available.lock().unwrap() += 1;
        self.0.ready.notify_one();
    }
}

pub struct Resources {
    processors: usize,
    workers: usize,
    previous: Option<(u64, u64, u64)>,
    initial_memory: u64,
}
impl Resources {
    pub fn new() -> Self {
        let processors = std::thread::available_parallelism().map_or(1, usize::from);
        Self {
            processors,
            workers: (processors * 3 / 4).max(1),
            previous: cpu(),
            initial_memory: memory(),
        }
    }
    pub fn workers(&mut self) -> usize {
        if let (Some(previous), Some(current)) = (self.previous, cpu()) {
            let elapsed = current.1.saturating_sub(previous.1);
            if elapsed >= 10_000_000 * self.processors as u64 {
                let idle = current.0.saturating_sub(previous.0);
                let own = current.2.saturating_sub(previous.2);
                let other =
                    elapsed.saturating_sub(idle).saturating_sub(own) as f64 / elapsed as f64;
                let target = ((self.processors as f64 * (1.0 - other.clamp(0.0, 1.0)) * 0.75)
                    as usize)
                    .max(1);
                self.workers = target.min(self.workers + 1);
                self.previous = Some(current);
            }
        }
        self.workers
    }
    pub fn memory(&self) -> u64 {
        self.initial_memory.min(memory())
    }
}

#[cfg(windows)]
mod windows {
    #[repr(C)]
    #[derive(Default)]
    pub struct Status {
        length: u32,
        load: u32,
        total: u64,
        pub available: u64,
        page_total: u64,
        page_available: u64,
        virtual_total: u64,
        virtual_available: u64,
        extended: u64,
    }
    #[link(name = "kernel32")]
    unsafe extern "system" {
        pub fn GetSystemTimes(idle: *mut u64, kernel: *mut u64, user: *mut u64) -> i32;
        pub fn GetCurrentProcess() -> *mut std::ffi::c_void;
        pub fn GetProcessTimes(
            process: *mut std::ffi::c_void,
            creation: *mut u64,
            exit: *mut u64,
            kernel: *mut u64,
            user: *mut u64,
        ) -> i32;
        fn GlobalMemoryStatusEx(status: *mut Status) -> i32;
    }
    pub fn available() -> Option<u64> {
        let mut status = Status {
            length: std::mem::size_of::<Status>() as u32,
            ..Status::default()
        };
        // Status has the Windows MEMORYSTATUSEX layout and remains live for the call.
        (unsafe { GlobalMemoryStatusEx(&mut status) } != 0).then_some(status.available * 3 / 4)
    }
}
fn memory() -> u64 {
    #[cfg(windows)]
    if let Some(value) = windows::available() {
        return value;
    }
    // A single conservative decode reservation when physical memory cannot be queried.
    1024 * 1024 * 1024
}
fn cpu() -> Option<(u64, u64, u64)> {
    #[cfg(windows)]
    {
        let (mut idle, mut kernel, mut user, mut creation, mut exit, mut own_kernel, mut own_user) =
            (0, 0, 0, 0, 0, 0, 0);
        // All FILETIME outputs are aligned, writable u64 storage valid for these calls.
        unsafe {
            if windows::GetSystemTimes(&mut idle, &mut kernel, &mut user) != 0
                && windows::GetProcessTimes(
                    windows::GetCurrentProcess(),
                    &mut creation,
                    &mut exit,
                    &mut own_kernel,
                    &mut own_user,
                ) != 0
            {
                return Some((idle, kernel + user, own_kernel + own_user));
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};
    #[test]
    fn slots_bound_concurrency_and_release_after_errors() {
        let slots = Slots::new(2);
        let active = AtomicUsize::new(0);
        let maximum = AtomicUsize::new(0);
        std::thread::scope(|scope| {
            for _ in 0..12 {
                scope.spawn(|| {
                    let _permit = slots.acquire();
                    let current = active.fetch_add(1, Ordering::SeqCst) + 1;
                    maximum.fetch_max(current, Ordering::SeqCst);
                    std::thread::sleep(std::time::Duration::from_millis(5));
                    active.fetch_sub(1, Ordering::SeqCst);
                });
            }
        });
        assert_eq!(maximum.load(Ordering::SeqCst), 2);
        assert_eq!(active.load(Ordering::SeqCst), 0);
        let _first = slots.acquire();
        let _second = slots.acquire();
    }
}
