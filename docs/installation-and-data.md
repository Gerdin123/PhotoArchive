# Installation and user data

## Storage contract

Use the stable per-user Velopack package ID `PhotoArchive.Desktop`, product/publisher `PhotoArchive`, and the default installation root `%LocalAppData%\PhotoArchive.Desktop`. Keep the existing `%LocalAppData%\PhotoArchive` settings, logs, and fallback database paths unchanged. User-selected archive/database paths stay where the user placed them. Installer/update code may replace its program files; it must never move, erase, or reset user data. Do not add a custom uninstall data-cleanup hook. Reinstall uses the same package identity and existing data.

The [Windows layout](https://docs.velopack.io/packaging/operating-systems/windows) contains a replaceable `current` directory and updater/launcher files at the installation root. Database and preprocessing output paths must be outside both the running program directory/installation root and the default package root. Use the same path guard from app, C# runners/CLI, and the database factory; reject ambiguous linked database/backup paths before mutation. Installation to a custom directory must obey the same boundary. Actual installer/uninstall retention is verified in REL-08, using disposable data.

## Database upgrade contract

All production EF schema initialization/migration goes through `DatabaseUpgradeService`. Inspect an existing database read-only first. Its migration history must be an exact prefix of this version's known migrations. Refuse a newer/unknown/gapped history, unversioned user tables, corrupt database, or an unfinished upgrade record. Do not run automatic downgrades or silently rewrite these files. A current schema requires no backup or migration write.

Serialize upgrades between app/CLI processes with an adjacent exclusive lock. Before migrating an existing versioned database, write a permanent prepared record under `DatabaseBackups/<database-file-name>/`, create a unique SQLite online-backup snapshot (including committed WAL data), flush it, run integrity validation, and record its SHA-256. Check free space first. Only a verified backup may precede schema changes. The record identifies the source, application version, applied/target migrations, backup path/hash, and result. Publish record updates durably. A successful upgrade adds an `OperationLog` entry linking that record and backup; initial schema creation is also audited.

If migration/audit publication fails or the process is interrupted, preserve the database, verified backup, and recovery record. Block further normal opening until recovery is explicitly resolved; do not overwrite the database with an old snapshot or guess whether partially applied migrations completed. The external record remains authoritative when an old/damaged schema cannot accept an audit row. No archive media is changed by schema initialization or recovery.

## Recovery procedure

1. Close PhotoArchive and its CLI; preserve the current database, any `-wal`/`-shm` files, upgrade record, and verified backup. Keep the failed database available for diagnosis.
2. Verify the backup SHA-256 against its record and SQLite integrity. A backup is a snapshot from before migration; later edits must be reconciled deliberately.
3. Restore by copying the verified snapshot to a **new database path** outside the program/failed database directories. Open that copy with the compatible application version. Do not overwrite or delete the failed database or its recovery evidence.
4. If choosing a repaired/current database instead, preserve the failed attempt's record and use a new verified database copy. A binary rollback alone never authorizes a database downgrade.

Acceptance coverage includes initial/current schema, old-schema data/corrections/tags/audits, WAL snapshot content, backup/hash/integrity, future/gapped schema refusal before writes, occupied/linked backup paths, insufficient space, failed/interrupted upgrade, exclusive locking, and installation/data path separation. Tests mutate generated database/media fixtures only.
