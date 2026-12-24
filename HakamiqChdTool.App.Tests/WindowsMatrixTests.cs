using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Ui.Shell;
using HakamiqChdTool.App.Ui.WpfAdapters;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using HakamiqChdTool.App.ViewModels.Dialogs;
using HakamiqChdTool.App.ViewModels.Virtualization;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Every secondary window with content that shows its layout, for the layout matrix and the screenshots.
    private static (string Name, Func<Window> Create)[] CreateMatrixFactories(string workDirectory)
    {
        return new (string Name, Func<Window> Create)[]
        {
            ("About", () => new AboutWindow(new AboutWindowViewModel(AboutInfoFactory.Create(AppMetadata.CreateDefault()), new ExternalLinkService()))),
            ("ClearLog", () => new ClearTaskLogConfirmationDialog("Title", "Body text for the confirmation dialog.", "Confirm", "Cancel")),
            ("InterruptedRun", () => new ClearTaskLogConfirmationDialog("Title", "Body text for a question that deletes nothing.", "Add to the list", "Ignore", isDestructive: false)),
            ("OrphanedCleanup", () => new OrphanedCleanupDialog(OrphanedWorkItemScanResult.Empty, "1.5 GB", "C:/Users/Someone/AppData/Local/Temp/HakamiqChdTool")),
            ("RedumpNotice", () => new RedumpNoticeDialog("Notice", "A fairly long notice message that has to wrap inside the dialog without being clipped at any size.")),
            ("Rename", () => new RenameConfirmationDialog(new RenameConfirmationViewModel("Some Game (Europe) (En,Fr,De,Es,It).chd"))),
            ("Options", () => new OptionsWindow(AppSettings.CreateSafeDefaults())),
            ("Options-Processing", () => CreateOptionsMatrixWindow(OptionsWindow.ProcessingTabKey)),
            ("Options-Paths", () => CreateOptionsMatrixWindow(OptionsWindow.PathsTabKey)),
            ("Options-Redump", () => CreateOptionsMatrixWindow(OptionsWindow.RedumpTabKey)),
            ("Options-Performance", () => CreateOptionsMatrixWindow(OptionsWindow.PerformanceTabKey)),
            ("Options-Windows", () => CreateOptionsMatrixWindow(OptionsWindow.WindowsTabKey)),
            ("Options-Tools", () => CreateOptionsMatrixWindow(OptionsWindow.ExternalToolsTabKey)),
            ("VerificationResult", () => new VerificationResultDialog(new QueueVerifyView(
                "Verification result", "The file was verified.", "File", "Some Game (Europe) (En,Fr,De,Es,It).chd",
                "Status", "Verified", "Details", "All hunks match. SHA-1 matches the CHD header.",
                "Note", "This does not prove the image equals the original disc.", "Next step", "No action needed.",
                new ChdProbeReportView("CHD report", [new ChdLogicalProbeReportMetric("Logical size", "700 MiB"), new ChdLogicalProbeReportMetric("Compression", "cdlz, cdzl, cdfl")])))),
            ("RedumpDetails", () => new RedumpDetailsDialog(new RedumpDetailsDialogViewModel(
                new TaskQueueItemViewModel(NamedQueueRow("Some Game (Europe) (En,Fr,De,Es,It).chd")), true, new NoCopy(), new NoTimer()))),
            ("QuickRun", () => CreateQuickRunMatrixWindow(workDirectory)),
            ("Xbox", CreateXboxMatrixWindow),
            ("History", () => CreateHistoryMatrixWindow(workDirectory)),
            ("Recompress", () => CreateRecompressMatrixWindow(workDirectory))
        };
    }

    // Dialog matrix: every secondary window, both languages, both themes, several work areas that stand in for
    // 100/125/150/200 percent DPI on common displays (the logical work area is the pixel size divided by the scale).
    // Reported per case: clipped buttons/text, enabled controls that cannot take keyboard focus, input controls with
    // no accessible name, and windows larger than the logical work area.
    private static void RunWindowsMatrixLayout(string workDirectory)
    {
        List<string> findings = [];
        List<string> notes = [];
        Exception? failure = null;

        Thread thread = new(() =>
        {
            try
            {
                var app = new global::HakamiqChdTool.App.App
                {
                    IsIntegrationTestHost = true,
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };
                app.InitializeComponent();

                (string Name, Func<Window> Create)[] factories = CreateMatrixFactories(workDirectory);

                (double Scale, double W, double H)[] displays =
                [
                    (1.0, 1920, 1040), (1.25, 1920, 1040), (1.5, 1920, 1040), (2.0, 1920, 1040),
                    (1.0, 1366, 728), (1.5, 1366, 728), (2.0, 1366, 728)
                ];

                foreach (string language in new[] { "ar-SA", "en-US" })
                {
                    foreach (string theme in new[] { "Light", "Dark" })
                    {
                        ApplyLayoutTestTheme(app, theme);
                        ApplyLayoutTestLanguage(app, language);

                        foreach ((string name, Func<Window> create) in factories)
                        {
                            Window window;
                            try
                            {
                                window = create();
                                if (name == "Options" && window is OptionsWindow optionsWindow)
                                {
                                    optionsWindow.SelectTab(OptionsWindow.ExternalToolsTabKey);
                                }
                            }
                            catch (Exception ex)
                            {
                                findings.Add($"{name}/{language}/{theme}: construction failed: {ex.GetType().Name}: {ex.Message}");
                                continue;
                            }

                            window.ShowInTaskbar = false;
                            window.Left = -32000;
                            window.Top = -32000;
                            window.FlowDirection = language == "ar-SA" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                            window.Show();
                            PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(80));
                            if (window is AboutWindow)
                            {
                                CheckAboutSdkPilot(app, window, $"{name}/{language}/{theme}", findings);
                            }
                            if (window is VerificationResultDialog)
                            {
                                CheckVerificationRegion(window, $"{name}/{language}/{theme}");
                                CheckVerificationTechnicalText(app, window, $"{name}/{language}/{theme}");
                                if (theme == "Light")
                                {
                                    CheckVerificationPaletteSwitch(app, window, language);
                                }
                            }

                            if (name == "Options-Performance" && window is OptionsWindow searchWindow)
                            {
                                CheckOptionsSearch(searchWindow, $"{name}/{language}/{theme}", findings);
                            }

                            foreach ((double scale, double w, double h) in displays)
                            {
                                double logicalW = w / scale;
                                double logicalH = h / scale;
                                WindowBackdrop.ConstrainToWorkArea(window, new Rect(0, 0, logicalW, logicalH));
                                PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(40));
                                window.UpdateLayout();

                                string context = $"{name}/{language}/{theme}/{scale * 100:F0}%@{w}x{h}";
                                CollectLayoutFindings(window, context, findings, notes);
                                CollectAccessibilityFindings(window, context, findings);

                                if (window.ActualWidth > logicalW + 1 || window.ActualHeight > logicalH + 1)
                                {
                                    findings.Add($"{context}: window {window.ActualWidth:F0}x{window.ActualHeight:F0} exceeds the {logicalW:F0}x{logicalH:F0} logical work area.");
                                }
                            }

                            window.Close();
                        }
                    }
                }

                CheckContrastThemes(app, findings);
                app.Shutdown();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        AssertTrue(thread.Join(TimeSpan.FromSeconds(240)), "The window matrix finished.");
        AssertTrue(failure is null, "The window matrix threw: " + failure);

        Console.WriteLine($"[LAYOUT-NOTE] dialog matrix cases measured: {notes.Count}; sample: {notes.FirstOrDefault()} | {notes.LastOrDefault()}");
        foreach (string finding in findings.Distinct())
        {
            Console.WriteLine("[LAYOUT] " + finding);
        }

        AssertEqual(0, findings.Distinct().Count(), "The dialogs have no clipped, unreachable or unnamed controls.");
    }

    private static void CheckAboutSdkPilot(Application app, Window window, string context, List<string> findings)
    {
        if (window.FindName("AboutRegion") is not HkDesignSystem.Wpf.Controls.HkRegion region
            || UIElementAutomationPeer.CreatePeerForElement(region) is not AutomationPeer peer
            || peer.GetAutomationControlType() != AutomationControlType.Group
            || peer.GetAutomationId() != "AboutRegion"
            || peer.GetName() != window.TryFindResource("LocAbout_WindowTitle") as string
            || region.FlowDirection != window.FlowDirection
            || window.FindName("AboutHeader") is not Border header
            || header.BorderThickness != new Thickness(0, 0, 0, 1)
            || app.TryFindResource("HkHairlineBottom") is not null
            || !ReferenceEquals(app.TryFindResource(typeof(Button)), window.TryFindResource(typeof(Button))))
        {
            findings.Add($"{context}: About region, layout token, or resource scope changed unexpectedly.");
        }
    }

    private static void CheckVerificationPaletteSwitch(Application app, Window window, string language)
    {
        var label = (TextBlock)window.FindName("ResultStatusLabel");
        var value = (TextBlock)window.FindName("ResultStatusValue");
        TextBox fileName = VisibleTextBox((HkDesignSystem.Wpf.Controls.HkTechnicalText)window.FindName("VerifiedFileName"));
        var originalStyle = app.TryFindResource(typeof(Button));
        var light = ((SolidColorBrush)value.Foreground).Color;
        try
        {
            foreach (string theme in new[] { "Light", "Dark", "Light" })
            {
                ApplyLayoutTestTheme(app, theme);
                PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(40));
                AssertEqual(((SolidColorBrush)app.FindResource("Brush.Success")).Color, ((SolidColorBrush)value.Foreground).Color,
                    $"{language}/{theme}: the result of a sound file has the success colour of the active app palette.");
                AssertEqual((Color)app.FindResource("Color.Text.Primary"), ((SolidColorBrush)fileName.Foreground).Color,
                    $"{language}/{theme}: the primary text follows the active app palette.");
                AssertEqual((Color)app.FindResource("Color.Text.Secondary"), ((SolidColorBrush)label.Foreground).Color,
                    $"{language}/{theme}: the secondary text follows the active app palette.");
                AssertTrue(theme != "Dark" || light != ((SolidColorBrush)value.Foreground).Color,
                    "The dark palette must not leave light text colors in the dialog.");
                AssertTrue(app.TryFindResource("HkTextPrimaryBrush") is null && app.TryFindResource("HkTextSecondaryBrush") is null,
                    "The library's own brushes must not leak into the app.");
                AssertTrue(ReferenceEquals(originalStyle, window.TryFindResource(typeof(Button))),
                    "The dialog must continue to resolve the app's existing implicit Button style.");
            }
        }
        finally
        {
            ApplyLayoutTestTheme(app, "Light");
        }
    }

    // The file name and the CHD report values can be selected, and selecting all gives exactly the original text.
    private static void CheckVerificationTechnicalText(Application app, Window window, string context)
    {
        var view = (QueueVerifyView)window.DataContext;
        var fileName = (HkDesignSystem.Wpf.Controls.HkTechnicalText)window.FindName("VerifiedFileName");
        AssertTrue(fileName.OverridesDefaultStyle, $"{context}: the library's default style would load its whole theme with the first dialog.");
        TextBox fileBox = VisibleTextBox(fileName);
        fileBox.SelectAll();
        AssertEqual(view.FileName, fileBox.SelectedText, $"{context}: the selected file name must equal the original text.");
        AssertTrue(fileBox.IsReadOnly && KeyboardNavigation.GetIsTabStop(fileBox), $"{context}: the file name must be read-only and reachable with Tab.");
        AssertTrue(!fileName.Focusable, $"{context}: the control around the text must not take a second Tab press.");
        fileBox.Select(0, 0);
        EditingCommands.MoveToLineEnd.Execute(null, fileBox);
        AssertEqual(view.FileName.Length, fileBox.CaretIndex, $"{context}: the End key must reach the end of the file name.");
        fileBox.SelectAll();
        AssertEqual(FlowDirection.LeftToRight, fileBox.FlowDirection, $"{context}: the file name must stay left-to-right.");
        AssertEqual(view.FileName, fileName.ToolTip as string, $"{context}: the tooltip must show the full file name.");
        AssertEqual((Color)app.FindResource("Color.Text.Primary"), ((SolidColorBrush)fileBox.Foreground).Color, $"{context}: the file name must use the app palette.");
        // Without a caret brush WPF paints the inverse of the transparent background: black, also on the dark contrast themes.
        AssertEqual((Color)app.FindResource("Color.Text.Primary"), (fileBox.CaretBrush as SolidColorBrush)?.Color, $"{context}: the caret must have the colour of the text.");
        var selectionBrush = (SolidColorBrush)fileBox.SelectionBrush;
        Color selection = selectionBrush.Color;
        AssertEqual((Color)app.FindResource("Color.Accent"), selection, $"{context}: the selection must use the app palette.");
        // WPF paints the selection over the text, so compare the colors that end up on screen.
        double cover = selectionBrush.Opacity * fileBox.SelectionOpacity;
        Color card = (Color)app.FindResource("Color.Layer.Card");
        Color selectedCard = Blend(card, selection, cover);
        Color selectedText = Blend(((SolidColorBrush)fileBox.Foreground).Color, selection, cover);
        AssertTrue(ContrastRatio(selectedText, selectedCard) >= 4.5, $"{context}: selected text must stay readable under the selection.");
        AssertTrue(ContrastRatio(selectedCard, card) >= 1.5, $"{context}: the selection must be visible on the card.");
        AutomationPeer filePeer = UIElementAutomationPeer.CreatePeerForElement(fileBox);
        AssertEqual(view.FileLabel, filePeer.GetName(), $"{context}: the file name must be announced with its label.");
        fileBox.Select(0, 0);

        Expander report = VisualChildren<Expander>(window).Single();
        ScrollViewer scroller = VisualChildren<ScrollViewer>(window).First(viewer => viewer.MaxHeight == 330);

        // The fields share one card and one label column, so the dialog in its default state
        // shows every field at once: no scrollbar, and nothing cut off at the bottom.
        window.UpdateLayout();
        AssertEqual(0d, Math.Round(scroller.ScrollableHeight),
            $"{context}: the dialog must show every field without scrolling.");

        report.IsExpanded = true;
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(60));
        window.UpdateLayout();
        TextBox[] values = [.. VisualChildren<HkDesignSystem.Wpf.Controls.HkTechnicalText>(report).Select(VisibleTextBox)];
        foreach (TextBox value in values)
        {
            value.SelectAll();
        }

        foreach (TextBox box in values.Prepend(fileBox))
        {
            // Mirrored letters keep the right text and FlowDirection, so compare real screen positions.
            double first = box.PointToScreen(box.GetRectFromCharacterIndex(0).TopLeft).X;
            double last = box.PointToScreen(box.GetRectFromCharacterIndex(box.Text.Length - 1).TopLeft).X;
            AssertTrue(first < last, $"{context}: '{box.Text}' must not be drawn mirrored (first letter at {first:F0}, last at {last:F0}).");
        }

        AssertTrue(values.Select(value => value.SelectedText).SequenceEqual(view.ChdLogicalReport!.Metrics.Select(metric => metric.Value)),
            $"{context}: the selected report values must equal the original values.");

        // What matters here is that a selectable value does not swallow the wheel, not how tall
        // the dialog happens to be. The dense layout can fit even the expanded report, so cap the
        // viewport to guarantee something to scroll instead of relying on the content overflowing.
        double viewportLimit = scroller.MaxHeight;
        try
        {
            if (scroller.ScrollableHeight <= 0)
            {
                scroller.MaxHeight = Math.Max(40, scroller.ActualHeight - 60);
                window.UpdateLayout();
            }

            AssertTrue(scroller.ScrollableHeight > 0, $"{context}: the capped viewport must leave something to scroll for this check.");
            scroller.ScrollToTop();
            window.UpdateLayout();
            fileBox.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.MouseWheelEvent });
            window.UpdateLayout();
            AssertTrue(scroller.VerticalOffset > 0, $"{context}: the mouse wheel over a selectable value must still scroll the dialog.");
            scroller.ScrollToTop();
        }
        finally
        {
            scroller.MaxHeight = viewportLimit;
            window.UpdateLayout();
        }

        report.IsExpanded = false;
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(60));
    }

    private static Color Blend(Color under, Color over, double opacity)
    {
        byte Mix(byte low, byte high) => (byte)Math.Round((low * (1 - opacity)) + (high * opacity));
        return Color.FromRgb(Mix(under.R, over.R), Mix(under.G, over.G), Mix(under.B, over.B));
    }

    private static double ContrastRatio(Color first, Color second)
    {
        static double Channel(byte value)
        {
            double part = value / 255d;
            return part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color color) => (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
        double one = Luminance(first);
        double two = Luminance(second);
        return (Math.Max(one, two) + 0.05) / (Math.Min(one, two) + 0.05);
    }

    private static TextBox VisibleTextBox(HkDesignSystem.Wpf.Controls.HkTechnicalText text) =>
        VisualChildren<TextBox>(text).Single(box => box.IsVisible);

    private static IEnumerable<T> VisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T nested in VisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void CheckVerificationRegion(Window window, string context)
    {
        var region = (HkDesignSystem.Wpf.Controls.HkRegion)window.FindName("VerificationRegion");
        var label = (TextBlock)window.FindName("ResultStatusLabel");
        var close = (Button)window.FindName("CloseButton");
        var peer = UIElementAutomationPeer.CreatePeerForElement(region);
        AssertTrue(peer is not null && peer.GetAutomationControlType() == AutomationControlType.Group
            && peer.GetAutomationId() == "VerificationRegion" && peer.GetName() == label.Text,
            $"{context}: the result status must expose its existing label as an automation group.");
        AssertEqual(window.FlowDirection, region.FlowDirection, $"{context}: the region must inherit dialog direction.");
        AssertEqual(32d, close.Width, $"{context}: the SDK token must retain the existing close-button width.");
        AssertEqual(32d, close.Height, $"{context}: the SDK token must retain the existing close-button height.");
    }

    // The Options search, in the real window with the app's resources: it shows only matching rows in every tab, opens
    // a tab that has a match, reports no matches, and shows everything again when cleared.
    private static void CheckOptionsSearch(OptionsWindow window, string context, List<string> findings)
    {
        static IEnumerable<HakamiqChdTool.App.Views.Options.OptRow> Rows(DependencyObject parent)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(parent))
            {
                if (child is DependencyObject node)
                {
                    if (node is HakamiqChdTool.App.Views.Options.OptRow row)
                    {
                        yield return row;
                    }

                    foreach (var nested in Rows(node))
                    {
                        yield return nested;
                    }
                }
            }
        }

        var rows = Rows(window).ToList();
        int matches = window.FilterOptions("M3U");
        if (matches < 1 || window.ActiveTabKey != OptionsWindow.PathsTabKey)
        {
            findings.Add($"{context}: search 'M3U' found {matches} rows and opened {window.ActiveTabKey}, expected the M3U row in the General tab.");
        }

        if (!rows.Any(r => r.IsFilteredOut) || rows.Count(r => !r.IsFilteredOut) != matches)
        {
            findings.Add($"{context}: search did not hide the rows that do not match.");
        }

        if (window.FilterOptions("zzzz-no-such-option") != 0 || !window.ViewModel.SearchHasNoResults)
        {
            findings.Add($"{context}: a search with no match did not report it.");
        }

        // A match inside the folded Advanced section opens it.
        window.ViewModel.IsConversionAdvancedExpanded = false;
        window.SelectTab(OptionsWindow.PathsTabKey);
        if (window.FilterOptions("chdman.exe") < 1 || window.ActiveTabKey != OptionsWindow.ProcessingTabKey || !window.ViewModel.IsConversionAdvancedExpanded)
        {
            findings.Add($"{context}: a search matching the Advanced section did not open it (tab {window.ActiveTabKey}).");
        }

        window.FilterOptions(string.Empty);
        if (rows.Any(r => r.IsFilteredOut) || window.ViewModel.SearchHasNoResults)
        {
            findings.Add($"{context}: clearing the search did not show every row again.");
        }

        window.SelectTab(OptionsWindow.PerformanceTabKey);
    }
    // Options with every optional row visible (custom folders, external chdman, watch folder, Redump sections), so the
    // matrix measures the path boxes and the rows that only appear when an option is on.
    private static Window CreateOptionsMatrixWindow(string tabKey)
    {
        var settings = AppSettings.CreateSafeDefaults();
        settings.UseBundledChdman = false;
        settings.ExternalChdmanPath = @"C:\Tools\MAME\chdman.exe";
        settings.UseCustomOutputRoot = true;
        settings.CustomOutputRoot = @"D:\Converted Games\CHD";
        settings.UseCustomPendingWorkspace = true;
        settings.PendingWorkspaceCustomRoot = @"D:\Work";
        settings.ExplorerMenuEnabled = true;
        settings.WatchFolderEnabled = true;
        settings.WatchFolderPath = @"D:\Incoming";
        settings.EnableDeepIntegrityCheck = true;
        var window = new OptionsWindow(settings);
        window.SelectTab(tabKey);
        return window;
    }

    private static void CollectAccessibilityFindings(Window window, string context, List<string> findings)
    {
        foreach (FrameworkElement element in LayoutDescendants<FrameworkElement>(window))
        {
            if (!element.IsVisible || element.TemplatedParent is not null || element is not (Button or CheckBox or ComboBox or TextBox or RadioButton or Slider))
            {
                continue;
            }

            AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
            string name = peer?.GetName() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name) && peer?.GetLabeledBy() is null)
            {
                findings.Add($"{context}: {element.GetType().Name} '{LayoutName(element)}' has no accessible name.");
            }
        }

        // A screen reader names a list item by its container, and by the item's own text when the container has no name.
        foreach (ItemsControl list in LayoutDescendants<ItemsControl>(window))
        {
            if (list.TemplatedParent is not null)
            {
                continue;
            }

            if (list.GetType() == typeof(ItemsControl) && list.IsVisible && list.Focusable)
            {
                findings.Add($"{context}: the list '{LayoutName(list)}' is a keyboard stop without a use.");
            }

            foreach (object? item in list.Items)
            {
                if (IsInternalText(item?.ToString()))
                {
                    findings.Add($"{context}: a {item?.GetType().Name} in '{LayoutName(list)}' is read as '{item}'.");
                    break;
                }
            }
        }
    }

    // The contrast themes Windows ships: every text must be readable on every surface it is used on, and leaving the theme
    // must bring the app's own colours back.
    private static void CheckContrastThemes(Application app, List<string> findings)
    {
        static Color Hex(string value) => (Color)ColorConverter.ConvertFromString(value);
        var themes = new (string Name, ContrastColors Colors)[]
        {
            ("Black", new(Hex("#000000"), Hex("#FFFFFF"), Hex("#1AEBFF"), Hex("#000000"), Hex("#3FF23F"))),
            ("White", new(Hex("#FFFFFF"), Hex("#000000"), Hex("#37006E"), Hex("#FFFFFF"), Hex("#600000"))),
            ("Aquatic", new(Hex("#202020"), Hex("#FFFFFF"), Hex("#8EE3F0"), Hex("#263B50"), Hex("#A6A6A6"))),
            ("Desert", new(Hex("#FFFAEF"), Hex("#3D3D3D"), Hex("#903909"), Hex("#FFF5E3"), Hex("#676767"))),
            ("Dusk", new(Hex("#2D3236"), Hex("#FFFFFF"), Hex("#A1BFDE"), Hex("#212D3B"), Hex("#A6A6A6"))),
        };
        string[] texts = ["Text.Primary", "Text.Secondary", "Text.Muted", "Accent.Text", "Accent.SelectedForeground", "Success", "Warning"];
        string[] surfaces = ["Background", "Surface", "Card", "Layer.Canvas", "Layer.Surface", "Layer.Card", "Layer.Elevated", "Control.Fill.Rest", "Control.Fill.Hover", "Control.Fill.Pressed", "HoverSurface", "PressedSurface", "Accent.Subtle", "Accent.SelectedBackground"];
        string[] fills = ["Accent", "Accent.Hover", "Accent.Pressed", "Error", "CheckBox.Fill.Checked", "CheckBox.Fill.Checked.Hover"];
        string[] strokes = ["Control.Stroke.Default", "Control.Stroke.Strong", "Control.Stroke.Focus", "Border.Default", "Accent.SelectedBorder", "CheckBox.Stroke.Rest", "Accent", "Progress.Fill"];

        ThemeService service = ThemeService.Instance;
        Func<ContrastColors?> original = service.ReadContrast;
        Color Brush(string key) => ((SolidColorBrush)app.FindResource("Brush." + key)).Color;
        try
        {
            service.Initialize(ThemeService.LightThemeName);
            Color ownText = Brush("Text.Primary");
            Color ownCard = Brush("Layer.Card");
            foreach ((string name, ContrastColors colors) in themes)
            {
                service.ReadContrast = () => colors;
                service.RefreshContrast();
                void Need(string over, string under, double least)
                {
                    double ratio = ContrastRatio(Brush(over), Brush(under));
                    if (ratio < least)
                    {
                        findings.Add($"High Contrast {name}: {over} on {under} is {ratio:F1}:1, needs {least}:1.");
                    }
                }

                foreach (string surface in surfaces)
                {
                    foreach (string text in texts)
                    {
                        Need(text, surface, 7);
                    }
                }

                foreach (string fill in fills)
                {
                    Need("Foreground.OnAccent", fill, 4.5);
                    Need("Error.Foreground", fill, 4.5);
                }

                foreach (string stroke in strokes)
                {
                    Need(stroke, "Layer.Card", 3);
                }

                if (Brush("Accent.SelectedBackground") == Brush("Layer.Card"))
                {
                    findings.Add($"High Contrast {name}: a selected item looks like any other.");
                }

                AssertEqual(colors.WindowText, Brush("Text.Primary"), $"{name}: text uses the colour Windows asks for.");
            }

            service.ReadContrast = () => null;
            service.RefreshContrast();
            AssertEqual(ownText, Brush("Text.Primary"), "The app's own text colour returns.");
            AssertEqual(ownCard, Brush("Layer.Card"), "The app's own card colour returns.");
        }
        finally
        {
            service.ReadContrast = original;
        }
    }

    private static bool IsInternalText(string? text) =>
        string.IsNullOrWhiteSpace(text) || text.StartsWith("HakamiqChdTool.", StringComparison.Ordinal) || text.Contains(" { ", StringComparison.Ordinal);

    // The lists of the windows the matrix does not open, or opens empty.
    private static void TestListItemsHaveReadableNames()
    {
        object[] items =
        [
            new AboutLinkInfo { DisplayName = "Site" },
            new AboutCreditInfo { DisplayName = "Name" },
            new ChoiceOption("k", "Label", "Text"),
            new ProcessorOption(2, "2"),
            new BundledToolRow("Tool", "Purpose", "State", true),
            new LibraryStatusFilter(null, "All"),
            new LibraryResultRow("a.chd", default, "Matched", "", "", "", "", "", "", "", "", "", "", ""),
            new RecompressPresetOption("k", "Label"),
            new RecompressItem("C:/Games/a.chd", 1, key => key),
            new XboxFormatOption(default, "Label"),
            new HistoryOption<int>(1, "Label"),
            new HistoryRow(SampleOperation(1), key => key),
            new XboxItem("C:/Games/a.iso", default, "Xbox"),
            new HakamiqChdTool.App.Services.ChdLogicalProbeReportMetric("Label", "Value"),
        ];
        foreach (object item in items)
        {
            AssertFalse(IsInternalText(item.ToString()), $"{item.GetType().Name} is read as '{item}'.");
        }
    }

    private sealed class NoCopy : IRedumpDetailsTextCopyService
    {
        public bool TrySetText(string text) => true;
    }

    private sealed class NoTimer : IRedumpDetailsFeedbackTimer
    {
        public void Restart(Action elapsed) { }

        public void Stop() { }

        public void Dispose() { }
    }
}
