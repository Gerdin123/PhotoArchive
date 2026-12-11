using Avalonia.Controls;

namespace PhotoArchive.App.Review;

public sealed partial class UpdatesWindow : Window
{
    public UpdatesWindow() : this(new UpdatesViewModel(VelopackUpdateService.Create(), ArchiveActivityCoordinator.Current, [])) { }

    private void RestoreInstallFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => InstallUpdateButton.Focus());

    public UpdatesWindow(UpdatesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        void CloseRequested(object? sender, EventArgs args) => Close();
        viewModel.CloseRequested += CloseRequested;
        Closed += (_, _) => { viewModel.CloseRequested -= CloseRequested; viewModel.Dispose(); };
    }
}
