using System;
using System.Windows;
using System.Windows.Input;

namespace HakamiqChdTool.App.Ui.Shell;

/// <summary>
/// Esc closes the window, as in every dialog, but only while nothing runs in it: a key press must not stop a conversion.
/// A control that uses Esc itself, such as an open list, handles the key first.
/// </summary>
internal static class EscapeToClose
{
    public static void Attach(Window window, Func<bool> isBusy)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(isBusy);
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && Keyboard.Modifiers == ModifierKeys.None && !isBusy())
            {
                e.Handled = true;
                window.Close();
            }
        };
    }
}
