using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PhotoArchive.App.Review;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = new AboutViewModel(Close);
    }
}
