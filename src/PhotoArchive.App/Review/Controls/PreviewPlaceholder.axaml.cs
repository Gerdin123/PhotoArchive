using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PhotoArchive.App.Review;

public sealed partial class PreviewPlaceholder : UserControl
{
    public PreviewPlaceholder()
        : this("No preview", string.Empty)
    {
    }

    public PreviewPlaceholder(string title, string path)
    {
        InitializeComponent();
        DataContext = new PreviewPlaceholderModel(title, Path.GetFileName(path));
    }

    private sealed record PreviewPlaceholderModel(string Title, string FileName);
}
