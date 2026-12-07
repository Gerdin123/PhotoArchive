using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PhotoArchive.App.Review;

public sealed partial class UpdatesWindow : Window
{
    public UpdatesWindow() : this(new UpdatesViewModel(VelopackUpdateService.Create(), ArchiveActivityCoordinator.Current, [])) { }

    public UpdatesWindow(UpdatesViewModel viewModel)
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = viewModel;
        void CloseRequested(object? sender, EventArgs args) => Close();
        viewModel.CloseRequested += CloseRequested;
        Closed += (_, _) => { viewModel.CloseRequested -= CloseRequested; viewModel.Dispose(); };
    }
}
