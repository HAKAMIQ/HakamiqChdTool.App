using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace HakamiqChdTool.App.Ui.WpfAdapters;

/// <summary>The colours Windows uses for the active contrast theme.</summary>
internal sealed record ContrastColors(Color Window, Color WindowText, Color Highlight, Color HighlightText, Color GrayText)
{
    public static ContrastColors FromSystem() => new(
        SystemColors.WindowColor,
        SystemColors.WindowTextColor,
        SystemColors.HighlightColor,
        SystemColors.HighlightTextColor,
        SystemColors.GrayTextColor);
}

/// <summary>
/// Windows High Contrast support. Every colour of the app is a named entry in Light.xaml or Dark.xaml, so a contrast theme
/// only replaces those entries by the role their name states: text, stroke, filled control or background. Templates and
/// layouts stay as they are. Filled controls use the Windows selection pair, and soft states (hover, selected, badges) are
/// a light mix that keeps normal text readable.
/// </summary>
internal static partial class HighContrastPalette
{
    private const double MinimumTextContrast = 7.0;

    public static void Apply(ResourceDictionary palette, ContrastColors system)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(system);

        Color soft = Soft(system);
        List<string> keys = [.. palette.Keys.OfType<string>().Where(key => key.StartsWith("Color.", StringComparison.Ordinal))];
        foreach (string key in keys)
        {
            if (palette[key] is Color current)
            {
                palette[key] = Map(key, current, system, soft);
            }
        }
    }

    internal static Color Map(string key, Color current, ContrastColors system, Color soft)
    {
        // The light theme hides the border of a selected item; a contrast theme needs it to show the selection.
        bool hidden = current.A == 0 && !key.EndsWith("SelectedBorder", StringComparison.Ordinal);
        if (hidden || key.EndsWith("Shadow", StringComparison.Ordinal))
        {
            return Colors.Transparent;
        }

        if (RampRegex().IsMatch(key))
        {
            return current;
        }

        bool disabled = key.EndsWith("Disabled", StringComparison.Ordinal);
        if (OnFillRegex().IsMatch(key))
        {
            return system.HighlightText;
        }

        if (TextRegex().IsMatch(key))
        {
            return disabled ? system.GrayText : system.WindowText;
        }

        if (StrokeRegex().IsMatch(key))
        {
            return disabled || FaintRegex().IsMatch(key) ? system.GrayText : system.WindowText;
        }

        if (disabled)
        {
            return system.Window;
        }

        return FillRegex().IsMatch(key) ? system.Highlight
            : SoftRegex().IsMatch(key) ? soft
            : system.Window;
    }

    /// <summary>The strongest mix of the selection colour into the background that keeps normal text easy to read.</summary>
    internal static Color Soft(ContrastColors system)
    {
        for (int percent = 35; percent > 0; percent -= 5)
        {
            Color mix = Mix(system.Window, system.Highlight, percent / 100.0);
            if (Contrast(mix, system.WindowText) >= MinimumTextContrast)
            {
                return mix;
            }
        }

        return system.Window;
    }

    internal static double Contrast(Color first, Color second)
    {
        double a = Luminance(first);
        double b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static Color Mix(Color under, Color over, double amount)
    {
        byte Channel(byte from, byte to) => (byte)Math.Round(from + ((to - from) * amount));
        return Color.FromRgb(Channel(under.R, over.R), Channel(under.G, over.G), Channel(under.B, over.B));
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double part = value / 255.0;
            return part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    // Raw steps the named colours were picked from; no view uses them.
    [GeneratedRegex("^Color\\.Fluent\\.(White|Black|Grey.*|Brand\\.(\\d+|Tint\\d+|Shade\\d+))$", RegexOptions.CultureInvariant)]
    private static partial Regex RampRegex();

    // Text and marks drawn on a filled control.
    [GeneratedRegex("(OnBrand|OnAccent|\\.Accent\\.Foreground|\\.AccentForeground|\\.Error\\.Foreground|ButtonPrimaryForeground|ButtonDangerForeground|CheckBox\\.Glyph\\.Checked)$", RegexOptions.CultureInvariant)]
    private static partial Regex OnFillRegex();

    [GeneratedRegex("(Text(\\.|$)|Foreground|Glyph|BrandChdTitle|Status\\.(Success|Warning)$|Color\\.(Success|Warning)$)", RegexOptions.CultureInvariant)]
    private static partial Regex TextRegex();

    [GeneratedRegex("(Border|Stroke|Divider|Separator|CheckBox\\.Focus$|ScrollBarThumb$|AccentLine$)", RegexOptions.CultureInvariant)]
    private static partial Regex StrokeRegex();

    [GeneratedRegex("(Subtle|Divider|Separator)", RegexOptions.CultureInvariant)]
    private static partial Regex FaintRegex();

    [GeneratedRegex("(Color\\.Accent(\\.Hover|\\.Pressed)?|Color\\.Brand|Brand\\.Primary|Brand\\.Accent(\\.Hover|\\.Pressed)?|BrandAccent|Fluent\\.Brand\\.Background(\\.(Hover|Pressed|Selected))?|(Status\\.|Color\\.)Error(\\.Hover|\\.Pressed)?|ButtonPrimary\\w*|ButtonDanger\\w*|CheckBox\\.Fill\\.Checked.*|Progress\\.Fill|QueueProgressFill|ScrollBarThumb\\w+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FillRegex();

    [GeneratedRegex("(Hover|Pressed|Select|Subtle$|Soft|Badge|Pill|Track$|Status\\.\\w+\\.Background|Fluent\\.Brand\\.Background\\.2$)", RegexOptions.CultureInvariant)]
    private static partial Regex SoftRegex();
}
