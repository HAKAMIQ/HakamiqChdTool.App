using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace HakamiqChdTool.App.Ui.Shell;

/// <summary>
/// Esc closes an open information popup instead of the window behind it.
/// The button keeps keyboard focus while its popup is open, so the key arrives here
/// first and <see cref="EscapeToClose"/>, which listens on the window, never sees it.
/// </summary>
internal static class InfoTip
{
    public static readonly DependencyProperty EscapeClosesProperty =
        DependencyProperty.RegisterAttached(
            "EscapeCloses",
            typeof(bool),
            typeof(InfoTip),
            new PropertyMetadata(false, OnEscapeClosesChanged));

    public static void SetEscapeCloses(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(EscapeClosesProperty, value);
    }

    public static bool GetEscapeCloses(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(EscapeClosesProperty);
    }

    private static void OnEscapeClosesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton button)
        {
            return;
        }

        button.KeyDown -= OnKeyDown;
        if (e.NewValue is true)
        {
            button.KeyDown += OnKeyDown;
        }
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        // Only swallow Esc while the popup is actually open; otherwise the window
        // keeps its own Esc-to-close.
        if (sender is ToggleButton { IsChecked: true } button)
        {
            button.IsChecked = false;
            e.Handled = true;
        }
    }
}
