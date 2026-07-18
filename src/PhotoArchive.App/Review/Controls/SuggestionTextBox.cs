using Avalonia;
using Avalonia.Controls;

namespace PhotoArchive.App.Review;

public sealed partial class SuggestionTextBox : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<SuggestionTextBox, string?>(nameof(Text));

    private IReadOnlyList<string> values = [];
    private bool syncingText;

    public SuggestionTextBox()
    {
        InitializeComponent();
        InputBox.TextChanged += (_, _) =>
        {
            if (!syncingText)
            {
                SetCurrentValue(TextProperty, InputBox.Text);
            }

            UpdateSuggestions();
        };
        SuggestionsListBox.SelectionChanged += (_, _) =>
        {
            if (SuggestionsListBox.SelectedItem is string selected)
            {
                Text = selected;
                InputBox.CaretIndex = selected.Length;
                SuggestionsListBox.SelectedItem = null;
                SuggestionsListBox.IsVisible = false;
            }
        };
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            syncingText = true;
            try
            {
                InputBox.Text = change.NewValue as string;
                UpdateSuggestions();
            }
            finally
            {
                syncingText = false;
            }
        }
    }

    public string? PlaceholderText
    {
        get => InputBox.PlaceholderText;
        set => InputBox.PlaceholderText = value;
    }

    public void SetValues(IEnumerable<int> newValues)
    {
        values = newValues
            .Select(value => value.ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        UpdateSuggestions();
    }

    private void UpdateSuggestions()
    {
        var text = InputBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            SuggestionsListBox.IsVisible = false;
            SuggestionsListBox.ItemsSource = null;
            return;
        }

        var matches = values
            .Where(value => value.StartsWith(text, StringComparison.OrdinalIgnoreCase) && !value.Equals(text, StringComparison.OrdinalIgnoreCase))
            .Take(20)
            .ToList();
        SuggestionsListBox.ItemsSource = matches;
        SuggestionsListBox.IsVisible = matches.Count > 0;
    }

}
