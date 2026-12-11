# Settings persistence and recovery

New settings documents use a version 1 envelope with a complete `Settings` payload. Missing fields, duplicate properties, invalid values, unsupported versions, malformed JSON, and documents over one megabyte trigger recovery. Earlier flat documents remain readable, including byte-order-mark encodings and omitted optional preferences. Legacy timeout normalization remains compatible with earlier releases.

A save writes a unique temporary file beside the primary document and flushes it to disk. When the primary is valid, its settings are first published as a flushed backup. The complete temporary document then replaces the primary. A corrupt primary never replaces a valid backup. The first successful save also creates a backup. Temporary files left by an interrupted process are ignored on load; a failed publish removes its own temporary file and leaves valid copies available. Windows readers may briefly find a replaced filename unavailable, so the valid backup is published before primary replacement.

Loading does not rewrite a corrupt file. It returns a valid primary, then a valid backup, or defaults. Recovery is logged once per distinct failure and appears in a dismissible localized banner shared by the shell. Dismissing an incident keeps it dismissed until another recovery incident occurs. Saving after recovery repairs the primary through the normal publish path.

The application shares one default settings store across startup, setup, language preferences, and the settings menu. Updates preserve unrelated preferences. Tests can use isolated stores and loggers.

Gallery appearance applies across archives. Earlier settings files default to 100% photo cards, a collapsed archive panel, and an expanded search and filters panel.

The [installation/data contract](installation-and-data.md) keeps these settings and logs in the existing `PhotoArchive` data directory, separate from the `PhotoArchive.Desktop` program installation. Database migrations use their own verified snapshot and recovery records; settings recovery never substitutes for database recovery.

If the normal log directory is unavailable, the file logger tries a temporary log directory. The notice shows the actual recovery log location. If both locations are unavailable, logging falls back to diagnostic tracing, and the recovery notice states that no persistent recovery log could be written. Settings recovery can still open the app with recovered preferences or defaults.

Regression coverage includes backup rotation, failed and interrupted writes, concurrent readers, missing and corrupt copies, incomplete versioned payloads, legacy migration and Unicode encodings, unavailable log locations, and localized notice dismissal. Archive databases and source media are not changed by settings recovery.
