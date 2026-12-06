using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace PhotoArchive.App.Localization;

/// <summary>A live display binding; translating never changes the source value or selection.</summary>
public sealed class LocExtension : MarkupExtension
{
    public string? Text { get; set; }
    public object? Value { get; set; }
    public bool Terms { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return new MultiBinding
        {
            Bindings =
            {
                new Binding(nameof(LanguageStore.Language)) { Source = LanguageStore.Current },
                Value as BindingBase ?? new Binding { Source = Value ?? Text ?? string.Empty }
            },
            Converter = TranslationConverter.Instance,
            ConverterParameter = Terms
        };
    }
}

public sealed class TranslationConverter : IMultiValueConverter
{
    public static TranslationConverter Instance { get; } = new();
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var value = values.Count > 1 ? values[1] : null;
        var source = value is null || ReferenceEquals(value, Avalonia.AvaloniaProperty.UnsetValue)
            || ReferenceEquals(value, BindingOperations.DoNothing) || value is BindingNotification
            ? string.Empty : value.ToString() ?? string.Empty;
        return parameter is true
            ? string.Join(", ", source.Split(", ").Select(LanguageStore.Current.Translate))
            : LanguageStore.Current.Translate(source);
    }
}
