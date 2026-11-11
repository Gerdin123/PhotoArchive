using PhotoArchive.App.Review;
using PhotoArchive.Core.Domain;

namespace PhotoArchive.App.Tests;

public sealed class HomePageViewModelTests
{
    [Fact]
    public void SelectedTagCandidate_adds_filter_without_removing_picker_item()
    {
        var tag = new TagOption(Guid.NewGuid(), "Family", TagType.Person);
        var viewModel = CreateViewModelWithTags(tag);
        viewModel.RenderViewState();

        var candidate = Assert.Single(viewModel.AvailableTagOptions);

        viewModel.SelectedTagCandidate = candidate;

        Assert.Null(viewModel.SelectedTagCandidate);
        Assert.Equal(tag.Id, Assert.Single(viewModel.SelectedTags).Id);
        Assert.Equal("Family (Person)", Assert.Single(viewModel.SelectedTagItems).DisplayName);
        Assert.Contains(viewModel.ActiveFilterItems, item => item.Label == "Family (Person)");
        Assert.Contains(viewModel.AvailableTagOptions, item => item.Tag.Id == tag.Id);
    }

    [Fact]
    public void SelectedTagCandidate_ignores_duplicate_selection_and_clears_picker()
    {
        var tag = new TagOption(Guid.NewGuid(), "Vacation", TagType.Event);
        var viewModel = CreateViewModelWithTags(tag);
        viewModel.RenderViewState();
        var candidate = Assert.Single(viewModel.AvailableTagOptions);

        viewModel.SelectedTagCandidate = candidate;
        viewModel.SelectedTagCandidate = candidate;

        Assert.Null(viewModel.SelectedTagCandidate);
        Assert.Single(viewModel.SelectedTags);
        Assert.Single(viewModel.SelectedTagItems);
        Assert.Single(viewModel.ActiveFilterItems);
        Assert.Contains(viewModel.AvailableTagOptions, item => item.Tag.Id == tag.Id);
    }

    [Fact]
    public void Remove_tag_chip_restores_filter_state_without_controls()
    {
        var tag = new TagOption(Guid.NewGuid(), "Birthday", TagType.Event);
        var viewModel = CreateViewModelWithTags(tag);
        viewModel.RenderViewState();
        viewModel.SelectedTagCandidate = Assert.Single(viewModel.AvailableTagOptions);

        Assert.Single(viewModel.SelectedTagItems).RemoveCommand.Execute(null);

        Assert.Empty(viewModel.SelectedTags);
        Assert.Empty(viewModel.SelectedTagItems);
        Assert.Empty(viewModel.ActiveFilterItems);
        Assert.Contains(viewModel.AvailableTagOptions, item => item.Tag.Id == tag.Id);
    }

    private static HomePageViewModel CreateViewModelWithTags(params TagOption[] tags)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"photoarchive-home-vm-unit-{Guid.NewGuid():N}.db");
        var viewModel = new HomePageViewModel(new PhotoReviewRepository(databasePath));
        typeof(HomePageViewModel)
            .GetField("tagOptions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(viewModel, tags);
        return viewModel;
    }
}
