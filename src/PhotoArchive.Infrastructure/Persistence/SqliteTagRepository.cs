using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure.Persistence;

public sealed class SqliteTagRepository(string databasePath) : ITagRepository
{
    public async Task<IReadOnlyList<Tag>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        return await context.Tags.AsNoTracking().OrderBy(tag => tag.Type).ThenBy(tag => tag.Name).ThenBy(tag => tag.Id).ToListAsync(cancellationToken);
    }

    public async Task<Tag> SaveAsync(Tag tag, CancellationToken cancellationToken = default)
    {
        var name = TagRules.NormalizeName(tag.Name, tag.Type);
        if (tag.Id == Guid.Empty) throw new ArgumentException("Tag identity must not be empty.");
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (await context.Tags.AnyAsync(existing => existing.Id != tag.Id && existing.Name == name && existing.Type == tag.Type, cancellationToken))
            throw new TagCollisionException();
        var existing = await context.Tags.FindAsync([tag.Id], cancellationToken);
        if (existing is not null && existing.Name == name && existing.Type == tag.Type) return existing;
        var before = existing is null ? null : new { existing.Name, existing.Type };
        if (existing is null) { existing = new Tag { Id = tag.Id, Name = name, Type = tag.Type }; context.Tags.Add(existing); }
        else { existing.Name = name; existing.Type = tag.Type; }
        var links = await context.PhotoTags.Where(link => link.TagId == tag.Id).Select(link => link.ArchiveFileId).ToArrayAsync(cancellationToken);
        context.OperationLogs.Add(new OperationLog { OperationType = before is null ? "TagCreated" : "TagUpdated", SourcePath = $"tag:{tag.Id}", Result = "Recorded",
            ErrorMessage = JsonSerializer.Serialize(new { Before = before, After = new { Name = name, tag.Type }, ArchiveFiles = links }) });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return existing;
    }

    public async Task<Tag> AttachAsync(Guid fileId, string name, TagType type, CancellationToken cancellationToken = default)
    {
        name = TagRules.NormalizeName(name, type);
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var file = await context.ArchiveFiles.FindAsync([fileId], cancellationToken) ?? throw new InvalidOperationException("Image was not found.");
        var tag = await context.Tags.SingleOrDefaultAsync(tag => tag.Name == name && tag.Type == type, cancellationToken);
        if (tag is null) { tag = new Tag { Name = name, Type = type }; context.Tags.Add(tag); }
        if (!await context.PhotoTags.AnyAsync(link => link.ArchiveFileId == fileId && link.TagId == tag.Id, cancellationToken))
        {
            context.PhotoTags.Add(new PhotoTag { ArchiveFileId = fileId, TagId = tag.Id });
            context.OperationLogs.Add(new OperationLog { OperationType = "TagAdded", SourcePath = file.CurrentPath ?? file.OriginalPath,
                DestinationPath = $"tag:{tag.Id}", Result = "Recorded", ErrorMessage = JsonSerializer.Serialize(new { tag.Name, tag.Type, FileId = fileId }) });
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return tag;
    }

    public async Task MergeAsync(Guid sourceId, Guid destinationId, bool confirmed, CancellationToken cancellationToken = default)
    {
        if (!confirmed) throw new InvalidOperationException("Confirm the archive-wide tag change before continuing.");
        if (sourceId == destinationId) throw new InvalidOperationException("Select two different tags to merge.");
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var source = await context.Tags.FindAsync([sourceId], cancellationToken) ?? throw new InvalidOperationException("Tag was not found.");
        var destination = await context.Tags.FindAsync([destinationId], cancellationToken) ?? throw new InvalidOperationException("Tag was not found.");
        var links = await context.PhotoTags.Where(link => link.TagId == sourceId).ToListAsync(cancellationToken);
        var destinationFiles = (await context.PhotoTags.Where(link => link.TagId == destinationId).Select(link => link.ArchiveFileId).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var link in links.Where(link => !destinationFiles.Contains(link.ArchiveFileId)))
            context.PhotoTags.Add(new PhotoTag { ArchiveFileId = link.ArchiveFileId, TagId = destinationId });
        context.PhotoTags.RemoveRange(links);
        context.Tags.Remove(source);
        context.OperationLogs.Add(new OperationLog { OperationType = "TagsMerged", SourcePath = $"tag:{sourceId}", DestinationPath = $"tag:{destinationId}", Result = "Recorded",
            ErrorMessage = JsonSerializer.Serialize(new { Source = source, Destination = destination, SourceFiles = links.Select(link => link.ArchiveFileId), DestinationFiles = destinationFiles }) });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid tagId, bool confirmed, CancellationToken cancellationToken = default)
    {
        if (!confirmed) throw new InvalidOperationException("Confirm the archive-wide tag change before continuing.");
        await using var context = PhotoArchiveDbContextFactory.Create(databasePath);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var tag = await context.Tags.FindAsync([tagId], cancellationToken) ?? throw new InvalidOperationException("Tag was not found.");
        var links = await context.PhotoTags.Where(link => link.TagId == tagId).ToListAsync(cancellationToken);
        context.PhotoTags.RemoveRange(links);
        context.Tags.Remove(tag);
        context.OperationLogs.Add(new OperationLog { OperationType = "TagDeleted", SourcePath = $"tag:{tagId}", Result = "Recorded",
            ErrorMessage = JsonSerializer.Serialize(new { Tag = tag, ArchiveFiles = links.Select(link => link.ArchiveFileId) }) });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
