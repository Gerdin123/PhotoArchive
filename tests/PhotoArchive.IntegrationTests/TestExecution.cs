using Xunit;

// SQLite fixture cleanup clears process-wide pools. Classes must not invalidate
// another fixture's live handles. Explicit concurrency tests still run their tasks.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
