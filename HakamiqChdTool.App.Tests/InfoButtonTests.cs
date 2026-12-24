using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.Views;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // An explanation is shown on a deliberate click, never on hover. These checks run on the
    // real control in both directions and both themes: the popup opens, says the text it was
    // given, stays on the screen, and gives Esc back to the window once it is closed.
    // Hosting an Application and showing real windows is done in a child process, as the other
    // window tests do: an Application left half shut down in this one breaks whatever runs next.
    private static void TestInformationMarkOpensReadsAndCloses(string workDirectory) =>
        RunIsolatedUiChild("info-mark", workDirectory);

    private static void RunInformationMarkUi()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new global::HakamiqChdTool.App.App { IsIntegrationTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                foreach (string language in new[] { "ar-SA", "en-US" })
                {
                    foreach (string theme in new[] { "Light", "Dark" })
                    {
                        ApplyLayoutTestTheme(app, theme);
                        ApplyLayoutTestLanguage(app, language);
                        CheckInformationMark(language, theme);
                    }
                }

                app.Shutdown();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        AssertTrue(failure is null, "The information mark failed: " + failure);
    }

    private static void CheckInformationMark(string language, string theme)
    {
        string context = language + "/" + theme;
        var window = new RecompressWindow();
        window.Attach(new RecompressViewModel(static (_, _, _, _, _) => throw new NotSupportedException(), new FakeRecompressPicker(), ArabicUi.Get, null));
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;

        // On the screen, not at -32000 like a screenshot: the bounds check below is the point.
        window.Left = SystemParameters.WorkArea.Left + 80;
        window.Top = SystemParameters.WorkArea.Top + 60;
        window.FlowDirection = language == "ar-SA" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        try
        {
            window.Show();
            PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(350));
            window.UpdateLayout();

            ToggleButton[] marks = [.. LayoutDescendants<ToggleButton>(window)
                .Where(static mark => AutomationProperties.GetAutomationId(mark).EndsWith("InfoButton", StringComparison.Ordinal))];
            AssertEqual(2, marks.Length, context + ": the recompress options carry their two marks.");

            foreach (ToggleButton mark in marks)
            {
                string id = AutomationProperties.GetAutomationId(mark);
                string expected = (string)mark.Tag;
                AssertTrue(!string.IsNullOrWhiteSpace(expected), context + "/" + id + ": the mark carries text to show.");

                mark.ApplyTemplate();
                var popup = (Popup)mark.Template.FindName("PART_InfoPopup", mark);

                // Nothing is shown until it is asked for.
                AssertFalse(popup.IsOpen, context + "/" + id + ": the explanation is closed until it is clicked.");
                AssertFalse(mark.IsChecked == true, context + "/" + id + ": the mark starts unpressed.");

                mark.IsChecked = true;
                PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
                AssertTrue(popup.IsOpen, context + "/" + id + ": a click opens the explanation.");

                var surface = (FrameworkElement)popup.Child;
                surface.UpdateLayout();
                TextBlock text = LayoutDescendants<TextBlock>(surface).Single();
                AssertEqual(expected, StripBidiMarks(text.Text), context + "/" + id + ": the popup says exactly the text it was given.");
                AssertTrue(surface.ActualWidth > 0 && surface.ActualHeight > 0, context + "/" + id + ": the popup has a size.");

                // Nothing is cut off: the wrapped text fits the surface it was measured for.
                AssertTrue(text.DesiredSize.Height <= surface.ActualHeight + 0.5,
                    context + "/" + id + ": the text fits the popup (" + text.DesiredSize.Height + " in " + surface.ActualHeight + ").");

                // The popup stays on the screen the window is on.
                Point topLeft = surface.PointToScreen(new Point(0, 0));
                Point bottomRight = surface.PointToScreen(new Point(surface.ActualWidth, surface.ActualHeight));
                double left = Math.Min(topLeft.X, bottomRight.X);
                double right = Math.Max(topLeft.X, bottomRight.X);
                AssertTrue(left >= SystemParameters.VirtualScreenLeft - 0.5
                    && right <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 0.5
                    && topLeft.Y >= SystemParameters.VirtualScreenTop - 0.5
                    && bottomRight.Y <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight + 0.5,
                    context + "/" + id + ": the popup stays on the screen, got " + left + ".." + right + " x " + topLeft.Y + ".." + bottomRight.Y);

                // Esc closes the explanation and is swallowed, so the window behind stays open.
                KeyEventArgs escape = RaiseEscape(mark);
                PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(150));
                AssertTrue(escape.Handled, context + "/" + id + ": Esc on an open explanation must not reach the window.");
                AssertFalse(popup.IsOpen, context + "/" + id + ": Esc closes the explanation.");
                AssertFalse(mark.IsChecked == true, context + "/" + id + ": the mark is unpressed again.");
                AssertTrue(window.IsVisible, context + "/" + id + ": closing an explanation must not close the window.");

                // The mark is reachable by keyboard and names itself for a screen reader.
                AssertTrue(mark.Focusable && KeyboardNavigation.GetIsTabStop(mark), context + "/" + id + ": the mark is reachable by Tab.");
                AssertTrue(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(mark)), context + "/" + id + ": the mark has an accessible name.");
            }

            // With every explanation closed, Esc belongs to the window again: it reaches
            // EscapeToClose on the window and closes it, exactly as before the marks existed.
            RaiseEscape(marks[0]);
            PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(250));
            AssertFalse(window.IsVisible, context + ": a closed mark leaves Esc to the window, which closes.");
        }
        finally
        {
            window.Close();
            PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(100));
        }
    }

    private static KeyEventArgs RaiseEscape(ToggleButton mark)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(mark), 0, Key.Escape)
        {
            RoutedEvent = Keyboard.KeyDownEvent,
        };
        mark.RaiseEvent(args);
        return args;
    }

    private static string StripBidiMarks(string value) =>
        new([.. value.Where(static c => c is not ('\u200E' or '\u200F' or '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E' or '\u2066' or '\u2067' or '\u2068' or '\u2069'))]);

    // A hover tooltip may name a button or show a value in full; it may not hold a paragraph.
    // The explanations this app used to hover ran to 165 characters; they live behind a mark now.
    private static void TestHoverTooltipsAreLabelsNotParagraphs()
    {
        const int longest = 80;
        string root = Path.GetDirectoryName(FindRepoFile("App.xaml"))!;
        Dictionary<string, string> arabic = LoadStrings("ArabicStrings.xaml");
        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            string content = File.ReadAllText(file);
            foreach (string key in TooltipStringKeys(content))
            {
                int length = Math.Max(
                    arabic.TryGetValue(key, out string? ar) ? ar.Length : 0,
                    english.TryGetValue(key, out string? en) ? en.Length : 0);
                if (length > longest)
                {
                    offenders.Add($"{Path.GetFileName(file)}:{key} ({length})");
                }
            }
        }

        AssertEqual(0, offenders.Count,
            $"A tooltip longer than {longest} characters belongs behind an information mark: " + string.Join(", ", offenders));
    }

    private static IEnumerable<string> TooltipStringKeys(string xaml)
    {
        foreach (Match match in Regex.Matches(xaml, @"ToolTip=""\{(?:Dynamic|Static)Resource (Loc[A-Za-z0-9_]+)\}"""))
        {
            yield return match.Groups[1].Value;
        }

        // A ToolTip declared as a resource carries its text in Content.
        foreach (Match block in Regex.Matches(xaml, @"<ToolTip x:Key=""AppTip\.[^""]+""(.*?)</ToolTip>", RegexOptions.Singleline))
        {
            Match content = Regex.Match(block.Groups[1].Value, @"Content=""\{DynamicResource (Loc[A-Za-z0-9_]+)\}""");
            if (content.Success)
            {
                yield return content.Groups[1].Value;
            }
        }
    }
}
