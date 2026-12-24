using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.ViewModels.Dialogs;
using HakamiqChdTool.App.ViewModels.Virtualization;
using HakamiqChdTool.App.Views;
using HkDesignSystem.Wpf.Controls;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // The controls of HkDesignSystem.WPF in every window: each region is a named group for screen readers, values are drawn
    // left to right with Latin digits, what is selected is exactly the value, and the library's own theme stays out of the app.
    private static void RunHkControlsUi(string workDirectory)
    {
        List<string> failures = [];
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                var app = new global::HakamiqChdTool.App.App { IsIntegrationTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                object? buttonStyle = app.TryFindResource(typeof(Button));
                string data = Path.Combine(workDirectory, "data");
                Directory.CreateDirectory(data);
                foreach (string language in ResultLanguages)
                {
                    foreach (string theme in new[] { "Light", "Dark" })
                    {
                        ApplyLayoutTestTheme(app, theme);
                        ApplyLayoutTestLanguage(app, language);
                        CheckHkWindows(app, data, language, theme, failures);
                    }

                    CheckHkRedumpDetails(app, language, failures);
                }

                if (app.TryFindResource("HkTextPrimaryBrush") is not null || !ReferenceEquals(buttonStyle, app.TryFindResource(typeof(Button))))
                {
                    failures.Add("the library's theme leaked into the app");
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
        AssertTrue(thread.Join(TimeSpan.FromSeconds(240)), "The windows finished.");
        AssertTrue(failure is null, "The windows threw: " + failure);
        AssertTrue(failures.Count == 0, failures.Count + " problems with the library's controls:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(40)));
    }

    private static void CheckHkWindows(Application app, string data, string language, string theme, List<string> failures)
    {
        // Window, then the regions it must have. The factories are the ones of the layout matrix and the pictures.
        var expected = new Dictionary<string, string[]>
        {
            ["About"] = ["AboutRegion"],
            ["OrphanedCleanup-Items"] = ["CleanupSummaryRegion"],
            ["VerificationResult"] = ["VerificationRegion"],
            ["RedumpDetails"] = [],
            ["History"] = ["HistorySettingsRegion"],
            ["Recompress"] = ["RecompressSettingsRegion"],
            ["Xbox"] = ["XboxSettingsRegion"],
            ["Library"] = ["LibrarySettingsRegion"],
            ["Options-Paths"] = ["PathsRegion"],
            ["Options-Processing"] = ["ProcessingRegion"],
            ["Options-Performance"] = ["PerformanceRegion"],
            ["Options-Windows"] = ["WindowsRegion"],
            ["Options-Redump"] = ["RedumpRegion"],
            ["Options-Tools"] = ["ExternalToolsRegion"],
            ["Rename"] = [],
            ["QuickRun"] = []
        };
        var factories = CreateMatrixFactories(data).Concat(CreateExtraShotFactories(data, language)).ToDictionary(static f => f.Name, static f => f.Create);
        foreach ((string name, string[] regions) in expected)
        {
            Window window = factories[name]();
            ShowForShot(window, language);
            string at = $"{name}/{language}/{theme}";
            CheckHkRegions(window, regions, at, failures);
            if (name == "Library")
            {
                ((LibraryAnalysisViewModel)window.DataContext).SelectedRow = ((LibraryAnalysisViewModel)window.DataContext).Rows.First();
                PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(150));
            }

            HkTechnicalText[] values = [.. LayoutDescendants<HkTechnicalText>(window).Where(static t => t.IsVisible)];
            if (values.Length == 0 && name is not ("Xbox" or "RedumpDetails") && !name.StartsWith("Options-", StringComparison.Ordinal))
            {
                failures.Add($"{at}: no technical value is shown");
            }

            foreach (HkTechnicalText value in values)
            {
                CheckHkValue(value, app, $"{at}: '{value.Text}'", failures);
            }

            // Without a name the dialog shows a sentence, which must not be laid out as a technical value.
            if (name == "RedumpDetails" && (values.Any(static v => AutomationProperties.GetAutomationId(v) == "SuggestedNameValue")
                || !LayoutDescendants<TextBlock>(window).Any(t => t.IsVisible && t.Text == ArabicUi.Get("LocRedumpDetails_NoSuggestedName") && t.FlowDirection == window.FlowDirection)))
            {
                failures.Add($"{at}: the sentence about the missing name does not follow the page");
            }

            if (name == "OrphanedCleanup-Items")
            {
                string shown = string.Join(",", LayoutDescendants<HkCountBadge>(window).Select(static b => LayoutDescendants<TextBlock>(b).Single().Text));
                if (shown != "2,5")
                {
                    failures.Add($"{at}: the counts are '{shown}' instead of 2 items and 5 files");
                }
            }

            foreach (HkStatusSegment segment in LayoutDescendants<HkStatusSegment>(window).Where(static s => s.IsVisible))
            {
                TextBlock[] parts = [.. LayoutDescendants<TextBlock>(segment)];
                if (parts.Length != 2 || parts[0].Text != segment.Label || parts[1].Text != segment.Value || string.IsNullOrWhiteSpace(segment.Label))
                {
                    failures.Add($"{at}: '{segment.Label}' '{segment.Value}' is shown as '{string.Join("|", parts.Select(static p => p.Text))}'");
                }

                // The label and the value are two words: a gap between them on the screen.
                else if (parts[1].Text.Length > 0)
                {
                    Rect label = parts[0].TransformToAncestor(window).TransformBounds(new Rect(parts[0].RenderSize));
                    Rect value = parts[1].TransformToAncestor(window).TransformBounds(new Rect(parts[1].RenderSize));
                    double gap = Math.Max(value.Left - label.Right, label.Left - value.Right);
                    if (gap < 6)
                    {
                        failures.Add($"{at}: '{segment.Label}' and '{segment.Value}' are {gap:F0} pixels apart");
                    }
                }

                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(segment);
                if (!peer.GetName().Contains(segment.Label, StringComparison.Ordinal) || !peer.GetName().Contains(segment.Value, StringComparison.Ordinal))
                {
                    failures.Add($"{at}: a screen reader hears '{peer.GetName()}' for '{segment.Label}' '{segment.Value}'");
                }
            }

            window.Close();
        }

        (MainWindow main, _) = OpenSampleMainWindow(data, language, "-hk-" + language[..2] + "-" + theme);
        CheckHkRegions(main, ["HeaderRegion", "OperationModeRegion", "ToolsRegion", "QueueRegion", "FooterRegion"], $"Main/{language}/{theme}", failures);
        main.Close();
    }

    private static void CheckHkRegions(Window window, string[] regions, string at, List<string> failures)
    {
        HkRegion[] shown = [.. LayoutDescendants<HkRegion>(window).Where(static r => r.IsVisible)];
        foreach (string id in regions.Where(id => shown.All(r => AutomationProperties.GetAutomationId(r) != id)))
        {
            failures.Add($"{at}: the region {id} is missing");
        }

        foreach (HkRegion region in shown)
        {
            AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(region);
            if (peer is null || peer.GetAutomationControlType() != AutomationControlType.Group || peer.GetAutomationId().Length == 0
                || string.IsNullOrWhiteSpace(peer.GetName()) || peer.GetName().StartsWith("Loc", StringComparison.Ordinal))
            {
                failures.Add($"{at}: the region '{peer?.GetAutomationId()}' has the name '{peer?.GetName()}'");
            }
        }
    }

    private static void CheckHkValue(HkTechnicalText value, Application app, string at, List<string> failures)
    {
        FrameworkElement inner = LayoutDescendants<TextBox>(value).FirstOrDefault() as FrameworkElement ?? LayoutDescendants<TextBlock>(value).First();
        if (inner.FlowDirection != FlowDirection.LeftToRight || NumberSubstitution.GetSubstitution(inner) != NumberSubstitutionMethod.European)
        {
            failures.Add(at + " is not left to right with Latin digits");
        }

        if (inner is not TextBox box)
        {
            return;
        }

        if (!box.IsReadOnly || string.IsNullOrWhiteSpace(AutomationProperties.GetName(box)))
        {
            failures.Add(at + " can be changed or has no name");
        }

        box.SelectAll();
        if (box.SelectedText != value.Text)
        {
            failures.Add($"{at}: the selection is '{box.SelectedText}'");
        }

        box.Select(0, 0);
        var text = ((SolidColorBrush)box.Foreground).Color;
        if ((box.CaretBrush as SolidColorBrush)?.Color != text || ((SolidColorBrush)box.SelectionBrush).Color != (Color)app.FindResource("Color.Accent"))
        {
            failures.Add(at + ": the caret or the selection does not use the colours of the app");
        }

        // Mirrored letters keep the right text and direction, so compare real positions on the first line.
        int last = Math.Min(box.Text.Length, box.GetLineLength(0)) - 1;
        if (box.Text.Length > 1 && !box.Text.Any(static c => c is >= '\u0590' and <= '\u08FF')
            && box.PointToScreen(box.GetRectFromCharacterIndex(0).TopLeft).X >= box.PointToScreen(box.GetRectFromCharacterIndex(last).TopLeft).X)
        {
            failures.Add(at + " is drawn mirrored");
        }
    }

    // The hash values can be selected and give every line, and a name or a size is never cut inside the wide dialog.
    private static void CheckHkRedumpDetails(Application app, string language, List<string> failures)
    {
        DeepHashAnalysisResult result = EveryRedumpResult(app).First(static r => r.HashedFiles.Count > 1 && r.SuggestedStandardName.Length > 0);
        var item = new TaskQueueItemViewModel(NamedQueueRow("Sample Game.cue")) { DetectedPlatform = "PlayStation 2" };
        ShowRedumpResult(item, result);
        item.SuggestedStandardName = result.SuggestedStandardName;
        var view = new RedumpDetailsDialogViewModel(item, true, new NoCopy(), new NoTimer());
        var dialog = new RedumpDetailsDialog(view);
        ShowForShot(dialog, language);
        CheckHkRegions(dialog, ["RedumpResultRegion"], $"RedumpDetails with a result/{language}", failures);
        foreach ((string id, string expected) in new[] { ("HashValues", view.HashesSummary), ("SuggestedNameValue", view.SuggestedNameRaw) })
        {
            TextBox? box = LayoutDescendants<HkTechnicalText>(dialog).Where(t => AutomationProperties.GetAutomationId(t) == id).SelectMany(static t => LayoutDescendants<TextBox>(t)).FirstOrDefault();
            box?.SelectAll();
            if (box is null || !box.IsVisible || box.SelectedText != expected)
            {
                failures.Add($"RedumpDetails/{language}: {id} gives '{box?.SelectedText}' instead of '{expected}'");
            }
            else if (id == "HashValues" && box.LineCount < expected.Split('\n').Length)
            {
                failures.Add($"RedumpDetails/{language}: the hashes are on {box.LineCount} lines");
            }
        }

        if (LayoutDescendants<HkStatusSegment>(dialog).Count(static s => s.IsVisible) != 2)
        {
            failures.Add($"RedumpDetails/{language}: the console and the size are not both shown");
        }

        dialog.Close();
    }
}
