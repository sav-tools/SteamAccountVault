using System.Windows;

namespace SAV.Desktop.Services;

public enum AppTheme { Dark, Light }

/// <summary>
/// Swaps the colour palette at runtime.
///
/// <para>The palettes hold only brushes, under identical keys, and every style
/// and view references them with <c>DynamicResource</c>. Replacing the palette
/// dictionary therefore re-evaluates the whole visual tree without a restart.
/// A <c>StaticResource</c> reference anywhere would silently keep the old
/// colour, which is why the conversion was done across every view.</para>
/// </summary>
public static class ThemeManager
{
    private const string DarkUri = "Themes/Palette.Dark.xaml";
    private const string LightUri = "Themes/Palette.Light.xaml";

    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    public static event EventHandler? ThemeChanged;

    public static void Apply(AppTheme theme)
    {
        var app = Application.Current;
        if (app is null) return;

        var uri = new Uri(theme == AppTheme.Light ? LightUri : DarkUri, UriKind.Relative);
        var next = new ResourceDictionary { Source = uri };

        // Replace the existing palette in place, so merge order (and therefore
        // which dictionary wins) does not change.
        var merged = app.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.EndsWith("Palette.Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.EndsWith("Palette.Light.xaml", StringComparison.OrdinalIgnoreCase)));

        if (existing is null) merged.Insert(0, next);
        else merged[merged.IndexOf(existing)] = next;

        Current = theme;
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void Toggle() => Apply(Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);
}
