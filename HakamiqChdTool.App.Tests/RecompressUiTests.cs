using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Services.Recompress;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.Views;
using System.IO;
using System.Reflection;
using System.Windows;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private sealed class FakeRecompressPicker : IRecompressPicker
    {
        public IReadOnlyList<string> Files { get; set; } = [];

        public string? Folder { get; set; }

        public IReadOnlyList<string> PickChdFiles() => Files;

        public string? PickFolder(string titleKey) => Folder;
    }

    // The window's list accepts only existing CHD files once, Start needs a target, results and the summary show,
    // and Stop leaves the remaining files waiting.
    private static void TestRecompressViewModel()
    {
        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");
        string root = Path.Combine(Path.GetTempPath(), "hct-recompress-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        try
        {
            string a = Path.Combine(root, "A.chd");
            string b = Path.Combine(root, "sub", "B.chd");
            string c = Path.Combine(root, "C.chd");
            File.WriteAllBytes(a, new byte[1000]);
            File.WriteAllBytes(b, new byte[2000]);
            File.WriteAllBytes(c, new byte[3000]);
            File.WriteAllBytes(Path.Combine(root, "D.iso"), new byte[10]);

            var calls = new List<string>();
            using var gate = new SemaphoreSlim(0);
            CancellationToken seenToken = default;
            RecompressOptions? seenOptions = null;
            RecompressViewModel? vm = null;
            var working = new List<string>();
            Task<RecompressResult> Runner(string path, RecompressOptions options, IProgress<int> progress, IProgress<RecompressStage> stages, CancellationToken token)
            {
                calls.Add(path);
                seenToken = token;
                seenOptions = options;
                stages.Report(RecompressStage.Compressing);
                progress.Report(50);
                RecompressItem running = vm!.Items.Single(item => item.Path == path);
                working.Add($"{running.StateText}|{running.StatusText}|{running.Progress}|{running.ProgressText.Trim('\u200E')}|{running.IsWorking}");
                RecompressResult result = Path.GetFileName(path) switch
                {
                    "A.chd" => new(RecompressOutcome.Saved, path, Path.Combine(options.OutputDirectory!, "A.chd"), 1000, 400, ChdRecompressService.SavedKey) { Integrity = RecompressIntegrity.Matched, Elapsed = TimeSpan.FromSeconds(83) },
                    "B.chd" when options.KeepBelowMinimum => new(RecompressOutcome.KeptBelowMinimum, path, Path.Combine(options.OutputDirectory!, "B.chd"), 2000, 1990, ChdRecompressService.KeptBelowMinimumKey) { Integrity = RecompressIntegrity.Matched },
                    "B.chd" => new(RecompressOutcome.NoGain, path, null, 2000, 1990, ChdRecompressService.NoGainKey) { Integrity = RecompressIntegrity.Matched },
                    _ => new(RecompressOutcome.Failed, path, null, 3000, 0, ChdRecompressService.FailedKey) { Detail = "chdman: disk error" }
                };
                return Task.FromResult(result);
            }

            var picker = new FakeRecompressPicker { Folder = root };
            vm = new RecompressViewModel(Runner, picker, key => english[key], "preset:fast");
            AssertEqual("preset:fast", vm.SelectedPreset.Key, "The current compression setting is preselected.");
            AssertFalse(vm.StartCommand.CanExecute(null), "Start is off with an empty list.");

            vm.AddFolderCommand.Execute(null);
            AssertEqual(3, vm.Items.Count, "A folder adds its CHD files, including subfolders, and nothing else.");
            vm.AddPaths([a, Path.Combine(root, "D.iso"), Path.Combine(root, "missing.chd")]);
            AssertEqual(3, vm.Items.Count, "Duplicates, other types and missing files are not added.");

            AssertFalse(vm.StartCommand.CanExecute(null), "Start needs an output folder or Replace.");
            vm.OutputFolder = Path.Combine(root, "out");
            AssertTrue(vm.StartCommand.CanExecute(null), "Start is on with files and a folder.");
            vm.ReplaceOriginal = true;
            AssertFalse(vm.IsOutputFolderEnabled, "The folder box is off while replacing.");
            vm.ReplaceOriginal = false;

            vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertEqual(3, calls.Count, "Every file runs once.");
            RecompressItem itemA = vm.Items.Single(item => item.FileName == "A.chd");
            AssertEqual(RecompressOutcome.Saved, itemA.Outcome, "A's result is shown.");
            AssertEqual(english[ChdRecompressService.SavedKey], itemA.StatusText, "A's status text is the result text.");
            string Plain(string value) => value.Replace("\u200E", string.Empty, StringComparison.Ordinal);
            AssertEqual("Original 1000 B · New 400 B · Saved 600 B (60.0%) · Time 1:23", Plain(itemA.SizeText), "A shows both sizes, the saving, its percent and the time.");
            AssertEqual("Completed", itemA.StateText, "A's state is written in words.");
            AssertEqual(english["LocRecompress_Integrity_Matched"], itemA.IntegrityText, "A shows the integrity result.");
            AssertEqual(Path.Combine(root, "out", "A.chd"), itemA.OutputPath, "A shows the new file's path.");
            AssertTrue(working.All(line => line == $"Working|{english["LocRecompress_Stage_Compressing"]}|50|50%|True"), "A running file shows its stage and percent: " + working[0]);
            RecompressItem itemB = vm.Items.Single(item => item.FileName == "B.chd");
            AssertTrue(itemB.StateText == "Skipped" && Plain(itemB.SizeText).Contains("Saved 10 B (0.50%)", StringComparison.Ordinal) && itemB.OutputPath.Length == 0, "B tells what it would have saved: " + itemB.SizeText);
            RecompressItem itemC = vm.Items.Single(item => item.FileName == "C.chd");
            AssertTrue(itemC.StateText == "Failed" && itemC.DetailText == "chdman: disk error", "C shows the reason.");
            AssertTrue(itemC.AccessibleName.Contains("Failed", StringComparison.Ordinal), "Screen readers hear the state with the name.");
            AssertEqual("1 of 3 files are smaller · 600 B saved · 1 skipped · 1 failed · Time 0:01", Plain(vm.SummaryText), "The summary counts each outcome and shows the saved space and the time.");
            AssertEqual("<0.01%", RecompressItem.FormatPercent(1, 1_000_000), "A tiny saving is not shown as zero.");
            AssertEqual("0.99%", RecompressItem.FormatPercent(9_999, 1_000_000), "A saving below 1% is not rounded up to it.");
            AssertFalse(vm.IsRunning, "The run has ended.");

            calls.Clear();
            vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertEqual(1, calls.Count, "Running again retries only the failed file.");

            calls.Clear();
            vm.KeepBelowMinimum = true;
            vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertTrue(calls.Count == 2 && calls.Contains(b), "Turning on the opt-in runs the file without gain again.");
            AssertTrue(itemB.Outcome == RecompressOutcome.KeptBelowMinimum && itemB.StateText == "Kept" && itemB.OutputPath.Length > 0, "It is shown as kept.");
            vm.ReplaceOriginal = true;
            vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertTrue(seenOptions is { ReplaceOriginal: true, KeepBelowMinimum: false }, "The opt-in is never sent with Replace.");

            var throwing = new RecompressViewModel((_, _, _, _, _) => throw new InvalidDataException("broken"), picker, key => english[key], null) { OutputFolder = root };
            throwing.AddPaths([a]);
            throwing.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            AssertTrue(throwing.Items[0].Outcome == RecompressOutcome.Failed && throwing.Items[0].DetailText == "broken" && !throwing.IsRunning, "An unexpected error fails the file, not the app.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Every text the recompress window and service use exists in both languages, and the window's controls have names.
    private static void TestRecompressStringsAndWindow()
    {
        Dictionary<string, string> english = LoadStrings("EnglishStrings.xaml");
        Dictionary<string, string> arabic = LoadStrings("ArabicStrings.xaml");
        IEnumerable<string> serviceKeys = typeof(ChdRecompressService)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string) && field.Name.EndsWith("Key", StringComparison.Ordinal))
            .Select(field => (string)field.GetRawConstantValue()!);
        string window = File.ReadAllText(FindRepoFile(Path.Combine("Views", "RecompressWindow.xaml")));
        string model = File.ReadAllText(FindRepoFile(Path.Combine("ViewModels", "RecompressVM.cs"))) + File.ReadAllText(FindRepoFile(Path.Combine("ViewModels", "RecompressItem.cs")));
        IEnumerable<string> usedKeys = System.Text.RegularExpressions.Regex.Matches(window + model, "LocRecompress_[A-Za-z]+(?:_[A-Za-z]+)?(?![A-Za-z_])")
            .Select(match => match.Value);

        // Every stage and every integrity result has its own text; the state keys are found in the model's source above.
        string[] stageKeys = [.. Enum.GetValues<RecompressStage>().Select(RecompressItem.StageKey)];
        string[] integrityKeys = [.. Enum.GetValues<RecompressIntegrity>().Where(value => value != RecompressIntegrity.NotChecked).Select(RecompressItem.IntegrityKey)];
        AssertEqual(stageKeys.Length + integrityKeys.Length, stageKeys.Concat(integrityKeys).Distinct().Count(), "Each stage and integrity result has a text of its own.");
        AssertEqual(8, usedKeys.Where(key => key.Contains("_State_", StringComparison.Ordinal)).Distinct().Count(), "All eight states are checked.");
        foreach (string key in stageKeys.Concat(integrityKeys).Concat(serviceKeys).Concat(usedKeys).Append("LocRecompress_FileFilter").Append("LocRecompress_ToolsTitle").Distinct())
        {
            AssertTrue(english.ContainsKey(key), $"{key} has English text.");
            AssertTrue(arabic.ContainsKey(key), $"{key} has Arabic text.");
        }

        AssertTrue(english["LocRecompress_Summary"].Contains("{2}", StringComparison.Ordinal) && arabic["LocRecompress_Summary"].Contains("{2}", StringComparison.Ordinal), "The summary has all value slots in both languages.");
        AssertTrue(english["LocRecompress_FileFilter"].EndsWith("|*.chd", StringComparison.Ordinal) && arabic["LocRecompress_FileFilter"].EndsWith("|*.chd", StringComparison.Ordinal), "The file dialog filter lists CHD files.");
        foreach (string name in new[] { "LocRecompress_Start", "LocRecompress_Stop", "LocRecompress_Compression", "LocRecompress_Replace", "LocRecompress_KeepBelow", "LocRecompress_OutputFolder" })
        {
            AssertTrue(window.Contains($"AutomationProperties.Name=\"{{DynamicResource {name}}}\"", StringComparison.Ordinal), $"The control for {name} has an accessible name.");
        }

        string actions = File.ReadAllText(FindRepoFile(Path.Combine("Views", "Main", "ProcActions.xaml")));
        AssertTrue(actions.Contains("Command=\"{Binding OpenRecompressCommand}\"", StringComparison.Ordinal), "The sidebar opens the recompress window.");
    }

    // The window with every outcome in its list, for the window layout matrix.
    private static Window CreateRecompressMatrixWindow(string workDirectory)
    {
        string folder = Path.Combine(workDirectory, "recompress-matrix");
        Directory.CreateDirectory(folder);
        RecompressOutcome[] outcomes = Enum.GetValues<RecompressOutcome>();
        string[] files = [.. outcomes.Select(outcome => Path.Combine(folder, $"Some Game (Europe) (En,Fr,De,Es,It) {outcome}.chd"))];
        foreach (string file in files)
        {
            File.WriteAllBytes(file, new byte[4000]);
        }

        var window = new RecompressWindow();
        var vm = new RecompressViewModel(
            (path, _, _, _, _) =>
            {
                RecompressOutcome outcome = outcomes[Array.IndexOf(files, path)];
                bool made = outcome is RecompressOutcome.Saved or RecompressOutcome.Replaced or RecompressOutcome.KeptBelowMinimum;
                return Task.FromResult(new RecompressResult(outcome, path, made ? path : null, 4000, made ? 2500 : 0, made ? ChdRecompressService.SavedKey : ChdRecompressService.FailedKey)
                {
                    Integrity = made ? RecompressIntegrity.Matched : RecompressIntegrity.NotChecked,
                    Elapsed = TimeSpan.FromSeconds(5),
                    Detail = outcome == RecompressOutcome.Failed ? "Error opening output file" : string.Empty
                });
            },
            new FakeRecompressPicker(),
            ArabicUi.Get,
            null)
        { OutputFolder = folder };
        vm.AddPaths(files);
        vm.StartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        window.Attach(vm);
        return window;
    }
}
