using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using SAV.Localization;

namespace SAV.Desktop.Services;

/// <summary>
/// Indexer source behind <see cref="LocExtension"/>. Raising the indexer's
/// change notification re-evaluates every localized binding, so the whole UI
/// switches language live — which matters here, because switching to Arabic
/// also flips the layout direction.
/// </summary>
public sealed class LocProxy : INotifyPropertyChanged
{
    public static LocProxy Instance { get; } = new();

    private LocProxy() => Strings.LanguageChanged += (_, _) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));

    public string this[string key] => Strings.Get(key);

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Usage: <c>Text="{loc:Loc Nav.AllAccounts}"</c>.</summary>
public sealed class LocExtension(string key) : MarkupExtension
{
    public LocExtension() : this(string.Empty) { }

    [ConstructorArgument("key")]
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]")
        {
            Source = LocProxy.Instance,
            Mode = BindingMode.OneWay,
        }.ProvideValue(serviceProvider);
}

/// <summary>Flips the whole visual tree for Arabic.</summary>
public sealed class FlowDirectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>
/// Direction and alignment for a piece of USER text -- an account name or
/// alias -- from its own characters (<see cref="Bidi"/>). Both take
/// <c>[text, the parent's FlowDirection]</c>, so text with no strong character
/// keeps the interface's direction and a language switch re-evaluates them.
/// Used through the <c>NameText</c> and <c>SubNameText</c> styles.
/// </summary>
public static class BidiText
{
    public static IMultiValueConverter Flow { get; } = new FlowConverter();
    public static IMultiValueConverter Align { get; } = new AlignConverter();

    private static bool InterfaceIsRtl(object?[] values) =>
        values.Length > 1 && values[1] is FlowDirection.RightToLeft;

    private sealed class FlowConverter : IMultiValueConverter
    {
        public object Convert(object?[] values, Type t, object? p, CultureInfo c) =>
            (Bidi.IsRightToLeft(values[0] as string) ?? InterfaceIsRtl(values))
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight;

        public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => [];
    }

    // TextAlignment is relative to the TextBlock's own direction, so "Right"
    // on a left-to-right name inside the Arabic interface puts it on the
    // right, where the rest of the card's text starts.
    private sealed class AlignConverter : IMultiValueConverter
    {
        public object Convert(object?[] values, Type t, object? p, CultureInfo c) =>
            Bidi.AlignsToOwnEnd(values[0] as string, InterfaceIsRtl(values))
                ? TextAlignment.Right
                : TextAlignment.Left;

        public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => [];
    }
}

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) flag = !flag;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class HexToBrush : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && hex.StartsWith('#'))
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!); }
            catch (FormatException) { /* fall through */ }
        }
        return Brushes.Gray;
    }

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>True when the bound value equals the parameter — used for nav selection and view modes.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class EqualsToVisibility : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class NullToVisibility : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is not null && !(value is string s && string.IsNullOrWhiteSpace(s));
        if (parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase)) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Verified results get the success colour; everything else is deliberately not green.</summary>
public sealed class VerifiedToBrush : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true
            ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#35C759")!)
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0B232")!);

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class NotBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is not true;
}

/// <summary>Page enum to the localized page heading.</summary>
public sealed class PageTitleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() switch
        {
            "Favorites" => Strings.Get("Nav.Favorites"),
            "Switching" => Strings.Get("Switch.Title"),
            "Diagnostics" => Strings.Get("Diag.Title"),
            "Settings" => Strings.Get("Settings.Title"),
            "Activity" => Strings.Get("Nav.Activity"),
            _ => Strings.Get("Accounts.Title"),
        };

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Step state to a Fluent icon glyph.</summary>
public sealed class StepGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() switch
        {
            "Done" => "",      // checkmark
            "Running" => "",   // sync
            "Failed" => "",    // cancel
            // Deliberately neither the checkmark nor the cancel: it happened,
            // and SAV cannot vouch for it. A green tick claimed a
            // verification that never took place; a cancel would claim a
            // failure that never took place either.
            "Unverified" => "",  // info
            _ => "",           // circle ring
        };

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class StepBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hex = value?.ToString() switch
        {
            "Done" => "#35C759",
            "Running" => "#49B2FF",
            "Failed" => "#E5484D",
            // The same amber as the Unverified card state, so the two
            // surfaces agree about what "we cannot tell" looks like.
            "Unverified" => "#D9A441",
            _ => "#3A4D70",
        };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
    }

    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Width of the filled portion of the progress bar.</summary>
public sealed class ProgressWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double pct || values[1] is not double total) return 0d;
        if (double.IsNaN(total) || total <= 0) return 0d;
        return Math.Max(0, Math.Min(total, total * (pct / 100.0)));
    }

    public object[] ConvertBack(object? value, Type[] t, object? p, CultureInfo c) => [];
}
