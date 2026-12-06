using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace PhotoArchive.Infrastructure.Persistence;

public static class PhotoArchiveDbContextFactory
{
    public const string PathCollation = "photoarchive_ordinal_ignore_case";

    public static PhotoArchiveDbContext Create(string databasePath, TimeZoneInfo? localTimeZone = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        var zone = localTimeZone ?? TimeZoneInfo.Local;
        connection.CreateCollation(PathCollation, StringComparer.OrdinalIgnoreCase.Compare);
        connection.CreateFunction<string?, long?>("photoarchive_utc_ticks", text => text is null ? null : DateTimeOffset.Parse(text, CultureInfo.InvariantCulture).UtcTicks, isDeterministic: true);
        connection.CreateFunction<long?, int?>("photoarchive_local_day", ticks => ticks is null ? null
            : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(ticks.Value, TimeSpan.Zero), zone).DateTime).DayNumber, isDeterministic: true);
        var options = new DbContextOptionsBuilder<PhotoArchiveDbContext>()
            .UseSqlite(connection, contextOwnsConnection: true)
            .Options;

        return new PhotoArchiveDbContext(options);
    }
}
