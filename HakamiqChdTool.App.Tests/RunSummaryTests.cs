using HakamiqChdTool.App.Core.Session;
using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services;
using System.IO;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private static SessionRunMetrics Metrics(int completed, int failed = 0, int skipped = 0, int cancelled = 0, long savedBytes = 0) =>
        new(completed + failed + skipped + cancelled, completed, failed, skipped, cancelled, 0, 0, 0, 0, savedBytes, 0, 0, 0, 0, 0,
            Array.Empty<ConversionPerformanceReport>(), Array.Empty<SessionRunFailedItem>());

    // The run summary shows the outcome, non-zero counts, space saved and time, in both languages.
    private static void TestRunSummaryCardContent()
    {
        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");
        Dictionary<string, string> arabic = LoadStrings("ArabicStrings.xaml");
        string En(string key) => english[key];
        static string Plain(string value) => value.Replace("\u200E", string.Empty, StringComparison.Ordinal).Replace("\u200F", string.Empty, StringComparison.Ordinal);

        RunSummaryCard done = RunSummaryCardBuilder.Build(Metrics(12, savedBytes: 4_521_000_000), false, TimeSpan.FromSeconds(1085), En);
        AssertEqual(RunSummaryOutcome.Success, done.Outcome, "A run without failures is a success.");
        AssertEqual("Finished", done.Title, "The success title is shown.");
        AssertEqual("12 done · 4.21 GB saved · took 18:05", Plain(done.Message), "Zero counts are left out; saved space and time are shown.");

        RunSummaryCard problems = RunSummaryCardBuilder.Build(Metrics(3, failed: 1, skipped: 2), false, TimeSpan.FromSeconds(3725), En);
        AssertEqual(RunSummaryOutcome.WithProblems, problems.Outcome, "A failure marks the run as having problems.");
        AssertEqual("3 done · 1 failed · 2 skipped · took 1:02:05", Plain(problems.Message), "Failed and skipped counts are shown; no saving means no saved part.");

        RunSummaryCard stopped = RunSummaryCardBuilder.Build(Metrics(0, cancelled: 4), true, TimeSpan.Zero, En);
        AssertEqual(RunSummaryOutcome.Stopped, stopped.Outcome, "A cancelled run is stopped.");
        AssertEqual("0 done · 4 cancelled", Plain(stopped.Message), "Done is always shown and an empty time is left out.");

        RunSummaryCard arabicCard = RunSummaryCardBuilder.Build(Metrics(5, savedBytes: 300 * 1024 * 1024), false, TimeSpan.FromSeconds(42), key => arabic[key]);
        AssertEqual("اكتملت المعالجة", arabicCard.Title, "The Arabic title is used.");
        AssertEqual("5 ناجح · وفرت 300.0 MB · استغرقت 0:42", Plain(arabicCard.Message), "The Arabic line is built from Arabic text.");
        AssertTrue(arabicCard.Message.Contains("\u200E300.0\u200E \u200EMB\u200E \u200F· ", StringComparison.Ordinal), "Every word of a size is kept left-to-right and the separator right-to-left inside Arabic text.");

        foreach (string key in new[]
        {
            "LocRunSummary_TitleDone", "LocRunSummary_TitleWithProblems", "LocRunSummary_TitleStopped", "LocRunSummary_Done",
            "LocRunSummary_Failed", "LocRunSummary_Skipped", "LocRunSummary_Cancelled", "LocRunSummary_Saved", "LocRunSummary_Time",
            "LocRunSummary_Separator", "LocRunSummary_Details", "LocRunSummary_Close"
        })
        {
            AssertTrue(english.ContainsKey(key) && arabic.ContainsKey(key), $"{key} exists in both languages.");
            if (key is not ("LocRunSummary_Separator" or "LocRunSummary_TitleDone" or "LocRunSummary_TitleWithProblems" or "LocRunSummary_TitleStopped" or "LocRunSummary_Details" or "LocRunSummary_Close"))
            {
                AssertTrue(english[key].Contains("{0}", StringComparison.Ordinal) && arabic[key].Contains("{0}", StringComparison.Ordinal), $"{key} has a value slot in both languages.");
            }
        }

        string view = File.ReadAllText(FindRepoFile(Path.Combine("Views", "Main", "QueueView.xaml")));
        AssertTrue(view.Contains("x:Name=\"RunSummaryBar\"", StringComparison.Ordinal), "The queue view has the summary bar.");
        AssertTrue(view.Contains("AutomationProperties.LiveSetting=\"Polite\"", StringComparison.Ordinal), "Screen readers announce the summary.");
        AssertTrue(view.Contains("AutomationProperties.Name=\"{DynamicResource LocRunSummary_Details}\"", StringComparison.Ordinal)
            && view.Contains("AutomationProperties.Name=\"{DynamicResource LocRunSummary_Close}\"", StringComparison.Ordinal), "The bar's buttons have accessible names.");
    }

    // The tray balloon after a run shows the same title and line as the bar, so it includes the space saved.
    private static void TestTrayBalloonUsesRunSummary()
    {
        string tray = File.ReadAllText(FindRepoFile(Path.Combine("Views", "MainWindow", "MW.Tray.cs")));
        AssertTrue(tray.Contains("ShowBalloonTip(runSummary.Title, runSummary.Message, BalloonIcon.Info)", StringComparison.Ordinal),
            "The balloon shows the run summary title and line.");
        AssertTrue(tray.Contains("if (processedSelectionOnly || _shutdownStarted || _shutdownCompleted)", StringComparison.Ordinal)
            && tray.Contains("if (IsVisible && WindowState != WindowState.Minimized && IsActive)", StringComparison.Ordinal),
            "The balloon still stays quiet for selection-only runs, during shutdown and while the window is in front.");

        string uiState = File.ReadAllText(FindRepoFile(Path.Combine("Views", "MainWindow", "MW.UiState.cs")));
        int build = uiState.IndexOf("RunSummaryCard runSummaryCard = RunSummaryCardBuilder.Build(", StringComparison.Ordinal);
        AssertTrue(build >= 0
            && uiState.IndexOf("QueueWorkspace.ShowRunSummary(runSummaryCard);", build, StringComparison.Ordinal) > build
            && uiState.IndexOf("runSummaryCard);", uiState.IndexOf("TryNotifyTrayForBatchCompletion(", build, StringComparison.Ordinal), StringComparison.Ordinal) > build,
            "The bar and the balloon get the same summary.");

        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");
        string saved = RunSummaryCardBuilder.Build(Metrics(2, savedBytes: 2L * 1024 * 1024 * 1024), false, TimeSpan.FromSeconds(30), key => english[key]).Message;
        AssertTrue(saved.Replace("\u200E", string.Empty, StringComparison.Ordinal).Contains("2.00 GB", StringComparison.Ordinal), "The line given to the balloon carries the space saved.");
    }
}
