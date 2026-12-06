# Home performance

The approved Windows target is **250 ms p95** for filtering, sorting, and paging after opening a 50,000-file archive. The initial benchmark missed it: filtering 1,734 ms, sorting 1,736 ms, and adjacent paging 1,658 ms. Optimization was therefore necessary.

The completed implementation passed with filtering **218 ms**, sorting **113 ms**, and paging **231 ms** p95 on the development machine in Debug. The final workload also checks middle/last-page jumps and renders 320×240 thumbnails, making it stronger than the initial adjacent-page benchmark.

## Reproduce

Run without other builds or performance tests competing for resources:

```powershell
dotnet test tests/PhotoArchive.Gui.Tests --filter FullyQualifiedName~HomePerformanceTests
```

The test seeds 50,000 deterministic synthetic records with varied media, statuses, offsets, missing dates/metadata, and tags. Archive opening, migration, statistics collection, and the initial gallery load are excluded. Each category has five warmups and 25 measured samples. The nearest-rank p95 must meet 250 ms; failure does not relax the threshold.

The measured action includes the awaited Home command, dispatcher work, bindings, layout, and a rendered 1280×1000 Skia frame with 24 cards. Filters cycle through an unrestricted view, text search, and a calendar range. Sort samples cycle through all five modes. Paging covers next, previous, first, last, and middle positions. Results and action/render/SQL diagnostics are written to ignored `reports/benchmarks/home/latest.json`, independently of disposable build output. Curated prior runs and SQL diagnostics live under [reports](../reports/README.md); preserve that history before rerunning a benchmark.

This is a repeatable Windows headless-rendering regression workload, not a guarantee for every disk, archive distribution, screen, or concurrent system load. It does not measure archive opening or physical monitor presentation latency. Existing native Windows video tests and reviewed screenshot tests run separately.

## Implementation and parity

- SQLite applies filters, ordering, counts, and page selection. Only the visible page's full metadata and tags are materialized. Home reuses card viewmodels/controls and releases owned thumbnail bitmaps when replacing or detaching them.
- A migration backfills exact UTC ticks from existing offset dates, retaining all seven fractional digits. Every tracked metadata save maintains this derived value. The original offset date remains authoritative.
- Date-range predicates keep local-calendar semantics, including daylight-saving changes. A conservative UTC envelope narrows candidates before the exact registered local-day function runs.
- Name/path indexes use the same ordinal-ignore-case comparison as the previous reader. Binary path ordering preserves its final stable tie-break. Unknown dates remain last, and status/confidence sorts retain enum order.
- Broad date queries (at least 10,000 candidates) scan the date index explicitly; selective queries retain SQLite's normal predicate planning. This avoids a measured full-sort regression from the media-kind index. Pages nearer the end read in reverse, with the null-date segment counted before crossing into known dates.
- Archive opening refreshes SQLite statistics. Each page uses one connection and a bounded 32 MiB SQLite page cache. There is no application cache of archive rows or filter results requiring invalidation after edits.

Integration tests compare small archives' every page and large archives' boundary/middle pages against the previous ordering for all five sort modes, offsets, missing metadata, null dates, enum values, and case ties. Migration, synchronous/asynchronous index maintenance, local-calendar filters, combined filters, and out-of-range paging are covered. GUI tests verify that recycled controls display and open the new photo and reload previews after navigation.
