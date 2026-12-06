---
name: photoarchive-verify
description: Select and run relevant PhotoArchive checks after code changes or for an explicit build, test, or release verification request. Covers C#, Rust, manifests, Avalonia, and packaging; ordinary documentation edits need only document checks.
---

# PhotoArchive verification

Work sequentially in one agent. This skill does not authorize delegation, edits to personal archives, destructive cleanup, or unexplained snapshot regeneration.

1. Identify changed files and observable behavior from the task and diff. Reuse established scope rather than exploring the entire repository again.
2. Read the applicable rows and commands in [verification guidance](../../../docs/verification.md). Follow links for GUI baselines, Rust packaging, or benchmarks only when affected. Existing task acceptance criteria and safety contracts still apply.
3. Run the smallest meaningful set of affected tests, adding broader checks for shared contracts, cross-layer behavior, dependencies, or packaging. Add coverage for newly exposed failures/edge cases; use disposable fixture copies for file and metadata mutations.
4. Retain verbose logs under ignored `reports/verification/runs/<task>/` when useful. Check exit codes, warnings, skips, and that selected tests actually ran. Fix failures and rerun invalidated checks. Do not repeat successful checks without a changed input or unresolved concern.
5. Review the final diff for scope, originals/provenance, manifests/audits, and accidental private fixture data. Report what passed, what remains blocked/untested, and any material limitations. Record date/commit and dirty-tree context only when a durable checkpoint is needed; do not rewrite it for every small task.

For documentation/skill-only changes, check whitespace, local links, frontmatter, and consistency instead of running unrelated application/media suites. Validate this skill with the installed skill-creator's `quick_validate.py` when available.
