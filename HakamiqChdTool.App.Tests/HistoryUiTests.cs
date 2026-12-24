using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Recompress;
using HakamiqChdTool.App.Ui.Shell;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.Views;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private sealed class FakeHistoryDialogs : IHistoryDialogs
    {
        public bool Confirms { get; set; }

        public string? ReportPath { get; set; }

        public string? Shown { get; private set; }

        public bool ConfirmClear() => Confirms;

        public string? PickReportFile(string suggestedName) => ReportPath;

        public bool ShowInFolder(string path)
        {
            Shown = path;
            return true;
        }
    }

    private static void TestHistoryViewModel()
    {
        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");
        string root = Path.Combine(Path.GetTempPath(), "hct-history-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new AppSettings();
            int saves = 0;
            using var history = new OperationHistory(() => Path.Combine(root, "data"), () => settings.OperationHistoryEnabled, () => settings.OperationHistoryDays);
            Guid lastRun = Guid.NewGuid();
            string output = Path.Combine(root, "Two.chd");
            File.WriteAllBytes(output, [1]);
            history.Append(SampleOperation(1) with { StartedAt = DateTimeOffset.Now.AddDays(-60) });
            history.Append(SampleOperation(2) with { RunId = lastRun, OutputPath = output, OutputBytes = 1024, SourceBytes = 2048 });
            history.Append(SampleOperation(3) with { RunId = lastRun, Status = OperationStatus.Failed, Reason = "LocRecompress_Failed", Detail = "chdman: disk error", OutputPath = "", Integrity = OperationIntegrity.NotChecked });

            var dialogs = new FakeHistoryDialogs();
            var vm = new HistoryViewModel(history, settings, () => saves++, dialogs, key => english[key], "3.0.0");
            AssertFalse(vm.ExportCommand.CanExecute(null) || vm.ClearCommand.CanExecute(null) || vm.ShowInFolderCommand.CanExecute(null), "Nothing can be done with an empty list.");
            vm.RefreshAsync().GetAwaiter().GetResult();
            string Plain(string value) => value.Replace("\u200E", string.Empty, StringComparison.Ordinal);
            AssertEqual("Game 3.cue", vm.Rows[0].FileName, "The newest operation is first.");
            AssertEqual(english["LocRecompress_Failed"] + " chdman: disk error", vm.Rows[0].ReasonText, "A failure shows its reason and the technical line.");
            AssertEqual("2.0 KB → 1.0 KB · Verified", Plain(vm.Rows[1].SizeText), "Sizes and the data check are on one line.");
            AssertTrue(Plain(vm.Rows[1].SummaryText).StartsWith("Convert to CHD · 20", StringComparison.Ordinal) && Plain(vm.Rows[1].SummaryText).EndsWith(" · 1:24", StringComparison.Ordinal), "Operation, date and duration: " + Plain(vm.Rows[1].SummaryText));
            AssertTrue(vm.Rows[0].AccessibleName.StartsWith("Game 3.cue. Failed. ", StringComparison.Ordinal), "Screen readers hear the name and the result first.");
            AssertFalse(vm.Rows.Any(row => row.AccessibleName.Contains("..", StringComparison.Ordinal)), "No doubled full stops: " + vm.Rows[1].AccessibleName);
            AssertEqual("2 Completed · 1 Failed", Plain(vm.SummaryText), "The summary counts what is shown.");

            vm.SelectedFilter = vm.FilterOptions.Single(option => option.Value == HistoryFilter.LastRun);
            AssertEqual(2, vm.Rows.Count, "Last run shows its two operations.");
            vm.SelectedFilter = vm.FilterOptions.Single(option => option.Value == HistoryFilter.Unsuccessful);
            AssertEqual(1, vm.Rows.Count, "The failed operation.");

            dialogs.ReportPath = Path.Combine(root, "report.json");
            vm.HideFolders = true;
            vm.ExportCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            using (JsonDocument report = JsonDocument.Parse(File.ReadAllText(dialogs.ReportPath)))
            {
                AssertEqual(1, report.RootElement.GetProperty("operations").GetArrayLength(), "The report has what the list shows.");
                AssertEqual("Game 3.cue", report.RootElement.GetProperty("operations")[0].GetProperty("source").GetString(), "Folders are left out when asked.");
            }

            AssertEqual(english["LocHistory_Exported"], vm.SummaryText, "The window says that the report was saved.");
            dialogs.ReportPath = Path.Combine(root, "missing", "report.csv");
            vm.ExportCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertEqual(english["LocHistory_ExportFailed"], vm.SummaryText, "A report that cannot be written is reported.");
            AssertEqual(0, Directory.GetFiles(root, "*.tmp").Length, "No partial report is left.");

            vm.SelectedFilter = vm.FilterOptions[0];
            vm.SelectedRow = vm.Rows[1];
            vm.ShowInFolderCommand.Execute(null);
            AssertEqual(output, dialogs.Shown, "The new file is shown when it exists.");
            vm.SelectedRow = vm.Rows[0];
            vm.ShowInFolderCommand.Execute(null);
            AssertEqual(english["LocHistory_FileGone"], vm.SummaryText, "A file that is gone is reported.");

            vm.SelectedRetention = vm.RetentionOptions.Single(option => option.Value == 30);
            AssertTrue(SpinWait.SpinUntil(() => vm.Rows.Count == 2, TimeSpan.FromSeconds(10)), "A shorter retention hides older operations.");
            AssertEqual(2, File.ReadLines(history.FilePath).Count(), "They leave the file too.");
            AssertTrue(settings.OperationHistoryDays == 30 && saves == 1, "The retention is saved.");
            vm.IsRecording = false;
            AssertTrue(!settings.OperationHistoryEnabled && saves == 2, "Recording can be turned off.");
            history.Append(SampleOperation(9));
            vm.RefreshAsync().GetAwaiter().GetResult();
            AssertEqual(2, vm.Rows.Count, "Nothing is recorded while it is off; what was recorded stays.");

            vm.ClearCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertEqual(2, vm.Rows.Count, "Clear asks first.");
            dialogs.Confirms = true;
            vm.ClearCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertTrue(vm.Rows.Count == 0 && File.Exists(output), "Clear empties the list and touches no file.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void TestHistoryStringsAndWindow()
    {
        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");
        Dictionary<string, string> arabic = LoadStrings("ArabicStrings.xaml");
        string sources = string.Concat(new[]
        {
            Path.Combine("Views", "HistoryWindow.xaml"), Path.Combine("Views", "HistoryWindow.xaml.cs"), Path.Combine("ViewModels", "HistoryVM.cs"),
            Path.Combine("Services", "History", "OperationReport.cs"), Path.Combine("Views", "MainWindow", "MW.Launch.cs")
        }.Select(path => File.ReadAllText(FindRepoFile(path))));
        IEnumerable<string> keys = System.Text.RegularExpressions.Regex.Matches(sources, "\\bLocHistory_[A-Za-z0-9]+\\b").Select(match => match.Value)
            .Concat(Enum.GetValues<OperationKind>().Select(OperationReport.KindKey))
            .Concat(Enum.GetValues<OperationStatus>().Select(OperationReport.StatusKey))
            .Concat(Enum.GetValues<OperationIntegrity>().Select(OperationReport.IntegrityKey))
            .Concat(Enum.GetValues<HakamiqChdTool.App.Models.Chd.SourceProofState>().Skip(2).Select(HakamiqChdTool.App.Services.Conversion.ConversionProof.SourceKeptKey));
        AssertEqual(6, Enum.GetValues<HakamiqChdTool.App.Models.Chd.SourceProofState>().Skip(2).Select(HakamiqChdTool.App.Services.Conversion.ConversionProof.SourceKeptKey).Distinct().Count(), "Every reason for keeping a source has its own text.");
        AssertEqual(14, Enum.GetValues<OperationKind>().Select(OperationReport.KindKey).Concat(Enum.GetValues<OperationStatus>().Select(OperationReport.StatusKey)).Concat(Enum.GetValues<OperationIntegrity>().Select(OperationReport.IntegrityKey)).Distinct().Count(), "Every operation, result and data check has its own text.");
        foreach (string key in keys.Distinct())
        {
            AssertTrue(english.ContainsKey(key) && arabic.ContainsKey(key), key + " has English and Arabic text.");
        }

        string actions = File.ReadAllText(FindRepoFile(Path.Combine("Views", "Main", "ProcActions.xaml")));
        AssertTrue(actions.Contains("Command=\"{Binding OpenHistoryCommand}\"", StringComparison.Ordinal), "The sidebar opens the history.");
        AssertEqual(1, System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(FindRepoFile(Path.Combine("QueueRun", "QuickRunHost.cs"))), "OperationHistory\\.Current").Count, "The quick window records its runs too.");
    }

    // Esc closes an idle window and leaves a working one alone; an open list takes the key first.
    private static void TestEscapeClosesIdleWindows()
    {
        foreach (string file in new[] { "AboutWindow", "HistoryWindow", "LibraryAnalysisWindow", "OptionsWindow", "QuickRunWindow", "RecompressWindow", "XboxWindow" })
        {
            AssertTrue(File.ReadAllText(FindRepoFile(Path.Combine("Views", file + ".xaml.cs"))).Contains("EscapeToClose.Attach(this", StringComparison.Ordinal), file + " closes with Esc.");
        }

        foreach (string file in Directory.GetFiles(Path.GetDirectoryName(FindRepoFile(Path.Combine("Views", "AboutWindow.xaml")))!, "*.xaml"))
        {
            AssertTrue(File.ReadAllText(file).Contains("IsCancel=\"True\"", StringComparison.Ordinal) || File.ReadAllText(file + ".cs").Contains("EscapeToClose", StringComparison.Ordinal), Path.GetFileName(file) + " has a way to close with the keyboard.");
        }

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                bool busy = true;
                bool closed = false;
                var window = new Window { Left = -32000, Top = -32000, Width = 100, Height = 100, ShowInTaskbar = false, ShowActivated = false };
                window.Closed += (_, _) => closed = true;
                EscapeToClose.Attach(window, () => busy);
                window.Show();
                void Press() => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, (HwndSource)PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
                Press();
                AssertFalse(closed, "Esc does not stop work.");
                busy = false;
                Press();
                AssertTrue(closed, "Esc closes an idle window.");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        AssertTrue(thread.Join(TimeSpan.FromSeconds(30)) && failure is null, "Esc works in a real window. " + failure);
    }

    private static Window CreateHistoryMatrixWindow(string workDirectory)
    {
        string folder = Path.Combine(workDirectory, "history-matrix-" + Guid.NewGuid().ToString("N"));
        var history = new OperationHistory(() => folder, static () => true, static () => 0);
        foreach (OperationKind kind in Enum.GetValues<OperationKind>())
        {
            foreach (OperationStatus status in Enum.GetValues<OperationStatus>())
            {
                history.Append(SampleOperation(1 + (int)kind) with
                {
                    Kind = kind,
                    Status = status,
                    SourcePath = @"C:\Games\Some Game (Europe) (En,Fr,De,Es,It).cue",
                    OutputPath = status == OperationStatus.Succeeded ? @"C:\CHD\Some Game (Europe) (En,Fr,De,Es,It).chd" : string.Empty,
                    Reason = status == OperationStatus.Failed ? ChdRecompressService.FailedKey : "LocConversion_Success",
                    Integrity = (OperationIntegrity)(int)kind
                });
            }
        }

        var window = new HistoryWindow();
        var vm = new HistoryViewModel(history, new AppSettings(), static () => { }, new FakeHistoryDialogs(), ArabicUi.Get, "3.0.0");
        window.Attach(vm, history);
        return window;
    }
}
