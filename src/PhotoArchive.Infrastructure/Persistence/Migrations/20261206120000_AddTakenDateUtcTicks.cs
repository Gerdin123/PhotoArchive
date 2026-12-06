using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PhotoArchive.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PhotoArchiveDbContext))]
[Migration("20261206120000_AddTakenDateUtcTicks")]
public sealed class AddTakenDateUtcTicks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(name: "TakenDateUtcTicks", table: "PhotoMetadata", type: "INTEGER", nullable: true);
        // The app registers the same invariant parser used by the provider; integer ticks retain sub-millisecond precision.
        migrationBuilder.Sql("UPDATE PhotoMetadata SET TakenDateUtcTicks = photoarchive_utc_ticks(InferredTakenDate)");
        migrationBuilder.CreateIndex(name: "IX_PhotoMetadata_TakenDateUtcTicks_ArchiveFileId", table: "PhotoMetadata", columns: ["TakenDateUtcTicks", "ArchiveFileId"]);
        migrationBuilder.CreateIndex(name: "IX_PhotoMetadata_ArchiveFileId_TakenDateUtcTicks_DateConfidence", table: "PhotoMetadata", columns: ["ArchiveFileId", "TakenDateUtcTicks", "DateConfidence"]);
        migrationBuilder.CreateIndex(name: "IX_ArchiveFiles_MediaKind_Status", table: "ArchiveFiles", columns: ["MediaKind", "Status"]);
        // SQLite index collations are explicit SQL because EF's index model cannot describe per-key collations.
        migrationBuilder.Sql("CREATE INDEX IX_ArchiveFiles_ReviewName ON ArchiveFiles (OriginalFileName COLLATE photoarchive_ordinal_ignore_case, OriginalPath COLLATE photoarchive_ordinal_ignore_case, OriginalPath COLLATE BINARY)");
        migrationBuilder.Sql("CREATE INDEX IX_ArchiveFiles_ReviewPath ON ArchiveFiles (OriginalPath COLLATE photoarchive_ordinal_ignore_case, OriginalPath COLLATE BINARY)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_PhotoMetadata_TakenDateUtcTicks_ArchiveFileId", table: "PhotoMetadata");
        migrationBuilder.DropIndex(name: "IX_PhotoMetadata_ArchiveFileId_TakenDateUtcTicks_DateConfidence", table: "PhotoMetadata");
        migrationBuilder.DropIndex(name: "IX_ArchiveFiles_MediaKind_Status", table: "ArchiveFiles");
        migrationBuilder.Sql("DROP INDEX IX_ArchiveFiles_ReviewName");
        migrationBuilder.Sql("DROP INDEX IX_ArchiveFiles_ReviewPath");
        migrationBuilder.DropColumn(name: "TakenDateUtcTicks", table: "PhotoMetadata");
    }
}
