using Avalonia.Controls;
using Avalonia.Data;

namespace PhotoArchive.App.Localization;

internal static class LocalizedText
{
    public static void Set(TextBlock target, string source) =>
        target.Bind(TextBlock.TextProperty, (BindingBase)new LocExtension { Text = source }.ProvideValue(null!));
}
