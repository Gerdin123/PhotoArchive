# Archive-wide tags

Open **Manage tags** beside the current photo's tags in Edit. The manager lists every archive tag, including tags not assigned to the current photo. Selecting a tag copies its name and type into editable fields; **Save tag** changes that tag everywhere without changing its identity or photo assignments.

Names are trimmed and must contain text. Tag identity retains the existing SQLite rules: the name and type pair is unique, names are case-sensitive, and the same name can exist for different types. A conflicting rename or type change is rejected; use an explicit merge to combine those tags.

**Merge tags...** previews the source and destination and requires confirmation. All source assignments transfer to the destination, overlapping assignments are retained once, and the source tag is removed. Merging across types keeps the destination type and shows that rule before confirmation. **Delete tag...** also requires confirmation and removes the tag's assignments across the archive. Changing the selection or editing a field invalidates a pending confirmation.

Tag mutations run in SQLite transactions with operation records containing the previous names/types and affected file IDs. A failure to save the audit rolls back tag and assignment changes. Attaching a tag to a photo is also transactional and idempotent. Photo files, originals, and exported metadata remain unchanged until a separate metadata write-back action.

Closing the manager preserves the Edit preview and unsaved photo title, date, and tag input. Home refreshes selected-tag names and types when returning from Edit and removes filters for tags that no longer exist. Other Home filters remain selected.

Tests cover collisions, same-type and cross-type merges, overlapping links, confirmation/cancellation, global deletion, idempotent attachment, missing records, transaction rollback, refreshed Home filters, localization, and keyboard interaction at narrow and wide sizes. Reviewed screenshots cover the manager and cross-type confirmation.
