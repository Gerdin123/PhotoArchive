using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace PhotoArchive.App.Review;

public sealed partial class ReviewPanel : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<ReviewPanel, string?>(nameof(Title));
    public static readonly StyledProperty<string?> DescriptionProperty = AvaloniaProperty.Register<ReviewPanel, string?>(nameof(Description));
    public static readonly StyledProperty<ICommand?> CollapseCommandProperty = AvaloniaProperty.Register<ReviewPanel, ICommand?>(nameof(CollapseCommand));
    public static readonly StyledProperty<Control?> BodyProperty = AvaloniaProperty.Register<ReviewPanel, Control?>(nameof(Body));

    public ReviewPanel() => InitializeComponent();
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Description { get => GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public ICommand? CollapseCommand { get => GetValue(CollapseCommandProperty); set => SetValue(CollapseCommandProperty, value); }
    public Control? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
}
