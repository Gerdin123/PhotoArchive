using Avalonia.Controls;

namespace PhotoArchive.App.Review;

public sealed partial class TagManagerControl : UserControl
{
    public TagManagerControl() => InitializeComponent();

    private void RestoreMergeFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (DataContext is TagManagerViewModel { IsMergeConfirmation: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(() => MergeActionButton.Focus());
    }
}
