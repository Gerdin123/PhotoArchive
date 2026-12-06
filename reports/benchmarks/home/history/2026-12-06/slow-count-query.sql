
SELECT COUNT(*)
FROM "ArchiveFiles" AS "a"
WHERE "a"."Status" <> 'Duplicate' AND "a"."MediaKind" <> 'Duplicate' AND "a"."MediaKind" IN ('SupportedImage', 'SupportedVideo') AND "a"."Status" <> 'Deleted' AND "a"."Id" NOT IN (
    SELECT "p"."ArchiveFileId"
    FROM "PhotoMetadata" AS "p"
    WHERE "p"."TakenDateUtcTicks" IS NOT NULL
)