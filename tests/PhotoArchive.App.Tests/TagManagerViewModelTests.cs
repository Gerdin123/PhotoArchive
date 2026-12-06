using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;
using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.App.Tests;

public sealed class TagManagerViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Feedback_distinguishes_failed_mutation_from_a_saved_change_that_could_not_refresh(bool saved)
    {
        var repository = new FixtureRepository { FailSave = !saved, FailReload = saved };
        var changed = false;
        var model = new TagManagerViewModel(repository, () => { changed = true; return Task.CompletedTask; }, () => { });
        await model.RefreshAsync();
        model.SelectedTag = Assert.Single(model.Tags);
        model.NameText = "Renamed";
        model.SaveCommand.Execute(null);
        await WaitForAsync(() => !model.IsBusy && model.Feedback.Length > 0);
        Assert.False(changed);
        Assert.Equal(saved ? "Tag changes were saved. Reopen this view to refresh its tags."
            : "Tag changes could not be saved. No archive-wide changes were applied.", model.Feedback);
        Assert.Equal(saved, repository.Saved);
    }

    [Fact]
    public async Task Clearing_or_editing_selection_invalidates_a_pending_delete_and_confirmation_cannot_be_replayed()
    {
        var repository = new FixtureRepository();
        var model = new TagManagerViewModel(repository, () => Task.CompletedTask, () => { });
        await model.RefreshAsync();
        model.SelectedTag = Assert.Single(model.Tags);
        model.RequestDeleteCommand.Execute(null);
        Assert.True(model.IsConfirmationVisible);
        model.NameText = "Changed after preview";
        Assert.False(model.IsConfirmationVisible);
        model.ConfirmChangeCommand.Execute(null);
        Assert.Equal(0, repository.DeleteCalls);
        model.RequestDeleteCommand.Execute(null);
        model.SelectedTag = null;
        Assert.False(model.IsConfirmationVisible);
        model.ConfirmChangeCommand.Execute(null);
        Assert.Equal(0, repository.DeleteCalls);
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        var until = DateTime.UtcNow.AddSeconds(3);
        while (!ready() && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.True(ready());
    }

    private sealed class FixtureRepository : ITagRepository
    {
        private readonly Tag tag = new() { Name = "Fixture", Type = TagType.Custom };
        private int listCalls;
        public bool FailSave { get; init; }
        public bool FailReload { get; init; }
        public bool Saved { get; private set; }
        public int DeleteCalls { get; private set; }
        public Task<IReadOnlyList<Tag>> ListAsync(CancellationToken cancellationToken = default)
        {
            if (++listCalls > 1 && FailReload) throw new IOException("Fixture refresh failed");
            return Task.FromResult<IReadOnlyList<Tag>>([tag]);
        }
        public Task<Tag> SaveAsync(Tag value, CancellationToken cancellationToken = default)
        {
            if (FailSave) throw new IOException("Fixture write failed");
            Saved = true;
            return Task.FromResult(value);
        }
        public Task MergeAsync(Guid sourceId, Guid destinationId, bool confirmed, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid tagId, bool confirmed, CancellationToken cancellationToken = default) { DeleteCalls++; return Task.CompletedTask; }
    }
}
