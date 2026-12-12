use crate::{
    AnalysisMode,
    analysis::{AnalyzedFile, analyze_group},
    progress,
    resources::Resources,
};
use std::{
    io,
    path::PathBuf,
    sync::{Mutex, mpsc::sync_channel},
    thread,
};

const GROUP: usize = 8;

pub fn run(paths: &[PathBuf], mode: AnalysisMode) -> io::Result<Vec<AnalyzedFile>> {
    let workers = Resources::new().workers().min(4);
    let mut slots: Vec<_> = (0..paths.len().div_ceil(GROUP)).map(|_| None).collect();
    let mut completed = 0;
    let mut collect = |index: usize, files: Vec<AnalyzedFile>| {
        completed += files.len();
        slots[index] = Some(files);
        progress("Analyzing", completed, paths.len(), "Files analyzed.");
    };
    if mode == AnalysisMode::B {
        for (wave, paths) in paths.chunks(workers * GROUP).enumerate() {
            thread::scope(|scope| {
                let handles: Vec<_> = paths
                    .chunks(GROUP)
                    .map(|job| scope.spawn(|| analyze_group(job)))
                    .collect();
                for (offset, handle) in handles.into_iter().enumerate() {
                    collect(
                        wave * workers + offset,
                        handle.join().expect("analysis worker panicked")?,
                    );
                }
                Ok::<_, io::Error>(())
            })?;
        }
    } else {
        thread::scope(|scope| {
            let (send_jobs, jobs) = sync_channel(workers * 2);
            let jobs = Mutex::new(jobs);
            let (send_results, results) = sync_channel(workers * 2);
            scope.spawn(move || {
                for job in paths.chunks(GROUP).enumerate() {
                    if send_jobs.send(job).is_err() {
                        break;
                    }
                }
            });
            thread::scope(|workers_scope| {
                for _ in 0..workers {
                    let jobs = &jobs;
                    let reply = send_results.clone();
                    workers_scope.spawn(move || {
                        loop {
                            let job = jobs.lock().expect("job receiver poisoned").recv();
                            let Ok((index, paths)) = job else { break };
                            if reply.send((index, analyze_group(paths))).is_err() {
                                break;
                            }
                        }
                    });
                }
                drop(send_results);
                let mut first_error = None;
                for (index, result) in results {
                    match result {
                        Ok(files) => collect(index, files),
                        Err(error) => {
                            first_error.get_or_insert(error);
                        }
                    }
                }
                first_error.map_or(Ok(()), Err)
            })
        })?;
    }
    Ok(slots.into_iter().flatten().flatten().collect())
}
