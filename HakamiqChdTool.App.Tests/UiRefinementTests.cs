using HakamiqChdTool.App.ViewModels.Virtualization;
using HakamiqChdTool.App.Views.Main;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Brush.Error.Foreground is the text on a red fill (white in Light, near black in Dark): on a page it cannot be read.
    private static void TestErrorTextUsesReadableColour()
    {
        string root = Path.GetDirectoryName(FindRepoFile("App.xaml"))!;
        string[] files = [.. Directory.EnumerateFiles(Path.Combine(root, "Views"), "*.xaml", SearchOption.AllDirectories), .. Directory.EnumerateFiles(Path.Combine(root, "Resources", "Style"), "*.xaml", SearchOption.AllDirectories)];
        string[] wrong = [.. files.Where(static file => File.ReadAllText(file).Contains("\"Foreground\" Value=\"{DynamicResource Brush.Error.Foreground}\"", StringComparison.Ordinal) || File.ReadAllText(file).Contains("Foreground=\"{DynamicResource Brush.Error.Foreground}\"", StringComparison.Ordinal))];
        AssertEqual(0, wrong.Length, "Error text must use Brush.Error: " + string.Join(", ", wrong));

        // Brush.Accent and Brush.Progress.Fill are fills: as text they are 2.7:1 on the dark page. Text uses Brush.Accent.Text.
        string[] fills = ["Foreground\" Value=\"{DynamicResource Brush.Accent}\"", " Foreground=\"{DynamicResource Brush.Accent}\"", " Foreground=\"{DynamicResource Brush.Progress.Fill}\""];
        string[] dim = [.. files.Where(file => File.ReadAllLines(file).Any(line => !line.Contains("TextElement.Foreground", StringComparison.Ordinal) && fills.Any(fill => line.Contains(fill, StringComparison.Ordinal))))];
        AssertEqual(0, dim.Length, "Accent text must use Brush.Accent.Text: " + string.Join(", ", dim));
    }

    private static void RunMainWindowDetails(string workDirectory)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                var app = new global::HakamiqChdTool.App.App { IsIntegrationTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                string data = Path.Combine(workDirectory, "details-data");
                Directory.CreateDirectory(data);
                foreach (string language in new[] { "ar-SA", "en-US" })
                {
                    ApplyLayoutTestTheme(app, "Light");
                    ApplyLayoutTestLanguage(app, language);
                    CheckVerificationResultOutcome();
                    CheckMainWindowDetails(data, language);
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
        AssertTrue(failure is null, "The main window details failed: " + failure);
    }

    private static void CheckMainWindowDetails(string data, string language)
    {
        bool rightToLeft = language == "ar-SA";
        (MainWindow window, QueueRowStore store) = OpenSampleMainWindow(data, language, "-" + language + "-details-Light");
        store.AppendRange(SampleQueueRows());
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(300));
        QueueWorkspaceView view = LayoutDescendants<QueueWorkspaceView>(window).First();

        // The name starts beside the icon and the state sits at the other end, in both directions.
        DataGridRow first = LayoutDescendants<DataGridRow>(view.TaskGrid).First();
        TextBlock name = LayoutDescendants<TextBlock>(first).First(static text => text.IsVisible && text.Text.Contains("Some Game", StringComparison.Ordinal));
        Border chip = LayoutDescendants<Border>(first).First(border => border.IsVisible && ReferenceEquals(border.Style, window.FindResource("FluentQueueStatusChipBorder")));
        double nameCentre = CentreX(name, window);
        double chipCentre = CentreX(chip, window);
        AssertEqual(rightToLeft, nameCentre > chipCentre, language + ": the name must be at the start of the row (name " + nameCentre + ", state " + chipCentre + ").");
        AssertEqual(((SolidColorBrush)window.FindResource("SuccessBadgeBrush")).Color, ((SolidColorBrush)chip.Background).Color, language + ": a finished row is marked as a success.");

        // The reason of a failed or skipped file is written in its row.
        foreach (string file in new[] { "Broken Disc", "Already There" })
        {
            DataGridRow row = LayoutDescendants<DataGridRow>(view.TaskGrid).First(item => LayoutDescendants<TextBlock>(item).Any(text => text.Text.Contains(file, StringComparison.Ordinal)));
            AssertTrue(LayoutDescendants<TextBlock>(row).Any(text => text.IsVisible && text.ActualHeight > 0 && System.Windows.Data.BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == "QueueRowDisplayDetailArabic" && text.Text.Length > 3), language + ": '" + file + "' must show its reason.");
        }

        // A command that cannot be used now has the disabled colour, also in a contrast theme where it is the only difference.
        Button[] unavailable = [.. LayoutDescendants<Button>(view).Where(static button => button.IsVisible && !button.IsEnabled && LayoutAncestors(button).OfType<Border>().Any(static border => border.Name == "QueueCommands"))];
        AssertTrue(unavailable.Length > 0 && unavailable.All(button => ReferenceEquals(button.Foreground, window.FindResource("Brush.Text.Disabled"))), language + ": unavailable commands look unavailable.");

        // The smallest window keeps every command whole and leaves room for the list, with and without a finished run.
        ComboBox afterRun = LayoutDescendants<ComboBox>(view).First(static box => box.Name == "AfterRunComboBox");
        AssertTrue(afterRun.IsVisible, language + ": the choice is visible at the normal size.");
        WindowBackdrop_Constrain(window, new Rect(0, 0, 683, 364));
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
        AssertCommandsFit(view, window, language);
        AssertTrue(afterRun.IsVisible, language + ": the choice stays in the smallest window.");
        AssertTrue(view.TaskGrid.ActualHeight >= 70, language + ": room for the list in the smallest window, got " + view.TaskGrid.ActualHeight);

        view.ShowRunSummary(SampleRunSummary());
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
        AssertCommandsFit(view, window, language);
        AssertTrue(view.TaskGrid.ActualHeight >= 50, language + ": room for the list beside a finished run, got " + view.TaskGrid.ActualHeight);
        view.HideRunSummary();
        // The choice and its information mark hide and return together, so assert on the
        // cluster that ArrangeCommandBar actually collapses, not on the box inside it.
        StackPanel afterRunCluster = LayoutDescendants<StackPanel>(view).First(static panel => panel.Name == "AfterRunCluster");
        AssertEqual(Visibility.Visible, afterRunCluster.Visibility, language + ": the choice returns when the result is closed.");
        AssertTrue(afterRun.IsVisible, language + ": the choice itself is on screen again.");

        // The footer says the state once and marks it.
        FooterStatusStripView footer = LayoutDescendants<FooterStatusStripView>(window).First();
        foreach ((int done, int bad, string brush) in new[] { (3, 0, "Brush.Success"), (3, 1, "Brush.Warning"), (0, 2, "Brush.Error") })
        {
            footer.SetCompleted(done, bad, 0);
            AssertEqual(((SolidColorBrush)window.FindResource(brush)).Color, ((SolidColorBrush)footer.StateDotBorder.Background).Color, language + ": the footer mark for " + done + "/" + bad);
            // "Failed" may still name its count, further in.
            AssertFalse(footer.QueueSummaryTextBlock.Text.StartsWith(footer.StateTextBlock.Text, StringComparison.OrdinalIgnoreCase), language + ": the footer repeats its state: " + footer.StateTextBlock.Text + " | " + footer.QueueSummaryTextBlock.Text);
        }

        store.Clear();
        window.Close();
    }

    private static double CentreX(FrameworkElement element, Visual root) =>
        element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize)) is Rect bounds ? bounds.X + (bounds.Width / 2) : 0;

    private static void AssertCommandsFit(QueueWorkspaceView view, Window window, string language)
    {
        Rect frame = view.TransformToAncestor(window).TransformBounds(new Rect(view.RenderSize));
        // The information mark travels with the choice, so it has to survive the same squeeze.
        foreach (Control control in LayoutDescendants<Control>(view).Where(static control => control.IsVisible && (control is ComboBox { Name: "AfterRunComboBox" } || control is System.Windows.Controls.Primitives.ToggleButton { Name: "AfterRunInfoButton" } || (control is Button button && button.Command is not null && LayoutAncestors(button).OfType<Border>().Any(static border => border.Name == "QueueCommands")))))
        {
            Rect bounds = control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize));
            AssertTrue(bounds.Left >= frame.Left && bounds.Right <= frame.Right + 0.5 && bounds.Bottom <= frame.Bottom + 0.5 && control.DesiredSize.Width <= control.ActualWidth + control.Margin.Left + control.Margin.Right + 0.5, language + ": '" + System.Windows.Automation.AutomationProperties.GetName(control) + "' is cut off: " + bounds + " in " + frame);
        }
    }

    private static IEnumerable<DependencyObject> LayoutAncestors(DependencyObject element)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            yield return parent;
        }
    }
}
