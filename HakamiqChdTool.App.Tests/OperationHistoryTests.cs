using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Core.Session;
using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Recompress;
using HakamiqChdTool.App.Services.Xbox;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Five operations and four outcomes: each gives the same record, with the reason, sizes, integrity and SHA-1 it knows.
    private static void TestEveryOperationGivesOneKindOfResult()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-result-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string cue = CreateCueBin(Path.Combine(root, "src"), "Game", 0x11);
            string chd = Path.Combine(root, "Game.chd");
            WriteFakeChd(chd, 0xAB);
            string sha1 = string.Concat(Enumerable.Repeat("ab", 20));
            long cueBytes = new FileInfo(cue).Length + new FileInfo(Path.ChangeExtension(cue, ".bin")).Length;
            long chdBytes = new FileInfo(chd).Length;

            var seen = new HashSet<(OperationKind, OperationStatus)>();
            void Check(OperationResult result, OperationKind kind, OperationStatus status, string reason, OperationIntegrity integrity, string output, string hash)
            {
                string name = kind + "/" + status;
                AssertTrue(result.Kind == kind && result.Status == status, name + " has its operation and status: " + result);
                AssertEqual(reason, result.Reason, name + " keeps the reason.");
                AssertEqual(integrity, result.Integrity, name + " says what was proved.");
                AssertEqual(output, result.OutputPath, name + " has an output only when one was made.");
                AssertEqual(hash, result.Sha1, name + " has the SHA-1 of a good CHD.");
                AssertTrue(result.SourceBytes > 0 && result.OutputBytes > 0 == output.Length > 0, name + " has the sizes: " + result);
                AssertTrue(result.StartedAt <= DateTimeOffset.Now && result.Elapsed >= TimeSpan.Zero, name + " has the time.");
                AssertTrue(seen.Add((kind, status)), name + " is checked once.");
            }

            foreach ((OperationKind kind, string source, string output, QueueItemTerminalOutcome good, OperationIntegrity proved, string hash) in new[]
            {
                (OperationKind.Convert, cue, chd, QueueItemTerminalOutcome.Healthy, OperationIntegrity.Verified, sha1),
                (OperationKind.Verify, chd, string.Empty, QueueItemTerminalOutcome.Healthy, OperationIntegrity.Verified, sha1),
                (OperationKind.Extract, chd, cue, QueueItemTerminalOutcome.Extracted, OperationIntegrity.Verified, sha1)
            })
            {
                OperationResult Finish(WorkflowExecutionResult result) => OperationMeasure.Start(kind, source).Finish(result, verified: true);
                Check(Finish(WorkflowExecutionResult.Success(good, "LocA", output.Length == 0 ? source : output)), kind, OperationStatus.Succeeded, "LocA", proved, output, hash);
                Check(Finish(WorkflowExecutionResult.Skipped(QueueItemTerminalOutcome.SkippedExists, "LocB", output)), kind, OperationStatus.Skipped, "LocB", OperationIntegrity.NotChecked, string.Empty, string.Empty);
                Check(Finish(WorkflowExecutionResult.Failure(QueueItemFailureKind.FailedVerify, "LocC", output)), kind, OperationStatus.Failed, "LocC", OperationIntegrity.CheckFailed, string.Empty, string.Empty);
                Check(Finish(WorkflowExecutionResult.Cancelled("LocD", output)), kind, OperationStatus.Stopped, "LocD", OperationIntegrity.NotChecked, string.Empty, string.Empty);
            }

            OperationMeasure convert = OperationMeasure.Start(OperationKind.Convert, cue);
            AssertEqual(cueBytes, convert.Finish(WorkflowExecutionResult.Cancelled(), false).SourceBytes, "The size of a CUE includes its tracks.");
            AssertEqual(OperationIntegrity.MatchesSource, convert.Finish(WorkflowExecutionResult.Success(QueueItemTerminalOutcome.Healthy, "LocA", chd).WithSourceDeletionProofVerified(), true).Integrity, "A conversion that was compared says so.");
            AssertEqual(OperationIntegrity.Different, convert.Finish(WorkflowExecutionResult.Success(QueueItemTerminalOutcome.Healthy, "LocConversion_SourceKept_Different", chd), true).Integrity, "A conversion that differs from its source says so.");
            AssertEqual(OperationIntegrity.NotChecked, convert.Finish(WorkflowExecutionResult.Success(QueueItemTerminalOutcome.Healthy, "LocA", chd), false).Integrity, "A conversion without verify proves nothing.");

            OperationResult Recompressed(RecompressOutcome outcome, string? output, string key, RecompressIntegrity integrity = RecompressIntegrity.NotChecked, string detail = "") =>
                OperationMeasure.Start(OperationKind.Recompress, chd).Finish(new RecompressResult(outcome, chd, output, chdBytes, chdBytes, key) { Integrity = integrity, Detail = detail });
            Check(Recompressed(RecompressOutcome.Saved, chd, "LocE", RecompressIntegrity.Matched), OperationKind.Recompress, OperationStatus.Succeeded, "LocE", OperationIntegrity.MatchesSource, chd, sha1);
            Check(Recompressed(RecompressOutcome.NoGain, null, "LocF"), OperationKind.Recompress, OperationStatus.Skipped, "LocF", OperationIntegrity.NotChecked, string.Empty, string.Empty);
            Check(Recompressed(RecompressOutcome.Failed, null, "LocG", RecompressIntegrity.Mismatch), OperationKind.Recompress, OperationStatus.Failed, "LocG", OperationIntegrity.Different, string.Empty, string.Empty);
            Check(Recompressed(RecompressOutcome.Cancelled, null, "LocH"), OperationKind.Recompress, OperationStatus.Stopped, "LocH", OperationIntegrity.NotChecked, string.Empty, string.Empty);
            AssertEqual("chdman: disk error", Recompressed(RecompressOutcome.Failed, null, "LocG", detail: "chdman: disk error").Detail, "The technical reason is kept.");

            OperationResult Xbox(XboxConvertOutcome outcome, string key) =>
                OperationMeasure.Start(OperationKind.Xbox, chd).Finish(new XboxConvertResult(outcome, key, outcome == XboxConvertOutcome.Done ? cue : null, chdBytes, 77));
            Check(Xbox(XboxConvertOutcome.Done, XboxConvertService.DoneKey), OperationKind.Xbox, OperationStatus.Succeeded, XboxConvertService.DoneKey, OperationIntegrity.Verified, cue, string.Empty);
            Check(Xbox(XboxConvertOutcome.Skipped, XboxConvertService.ExistsKey), OperationKind.Xbox, OperationStatus.Skipped, XboxConvertService.ExistsKey, OperationIntegrity.NotChecked, string.Empty, string.Empty);
            Check(Xbox(XboxConvertOutcome.Failed, XboxConvertService.CheckFailedKey), OperationKind.Xbox, OperationStatus.Failed, XboxConvertService.CheckFailedKey, OperationIntegrity.CheckFailed, string.Empty, string.Empty);
            Check(Xbox(XboxConvertOutcome.Cancelled, XboxConvertService.CancelledKey), OperationKind.Xbox, OperationStatus.Stopped, XboxConvertService.CancelledKey, OperationIntegrity.NotChecked, string.Empty, string.Empty);
            AssertEqual(20, seen.Count, "Five operations with four outcomes were checked.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A real queue run: every item is recorded before the run ends, and nothing is left to offer again.
    private static void TestQueueRunIsRecorded()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-history-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string[] files = [.. Enumerable.Range(1, 3).Select(i => Path.Combine(root, $"Game {i}.iso"))];
            foreach (string file in files)
            {
                File.WriteAllBytes(file, new byte[2048]);
            }

            using var history = new OperationHistory(() => Path.Combine(root, "data"), static () => true, static () => 0);
            var orchestrator = new QuickTestOrchestrator();
            var queue = new QueueManager(orchestrator, AppSettings.CreateSafeDefaults, static () => string.Empty, 1);
            ChdQueueItem[] items = [.. files.Select(file => new ChdQueueItem { InputPath = file })];
            queue.ConfigureUiBindings(
                id => items.First(item => item.Id == id) is { } item
                    ? new QueueItemSnapshot { ItemId = id, OriginalPath = item.InputPath, SourcePath = item.InputPath, FileName = Path.GetFileName(item.InputPath), DetectedPlatform = string.Empty, RequestedAction = TaskActionCodes.ConvertToChd }
                    : null,
                static _ => NoOpQueueItemStateSink.Instance,
                static () => { });
            using (var controller = new QueueController(queue, history))
            {
                Task<bool> run = controller.RunBatchAsync(items, CancellationToken.None);
                orchestrator.ReleaseOne();
                AssertTrue(SpinWait.SpinUntil(() => history.Load().Count == 1, TimeSpan.FromSeconds(30)), "The first item is recorded while the run goes on.");
                AssertEqual(0, history.FindInterrupted().Count, "A run that is active is not offered.");
                orchestrator.ReleaseOne();
                orchestrator.ReleaseOne();
                AssertFalse(run.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult(), "The run was not stopped.");
                IReadOnlyList<OperationResult> all = history.Load();
                AssertTrue(all.Select(result => result.SourcePath).Reverse().SequenceEqual(files), "Every item is in the history, newest first.");
                AssertTrue(all.All(result => result.RunId == all[0].RunId && result.RunId != Guid.Empty), "Items of one run share its id.");
                AssertEqual(0, Directory.GetFiles(Path.Combine(root, "data", "runs")).Length, "The run file is gone after the run.");
            }

            queue.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void TestOperationHistoryKeepsLimitsAndPrivacy()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            bool enabled = false;
            int days = 0;
            OperationHistory Open() => new(() => root, () => enabled, () => days);
            using (OperationHistory off = Open())
            {
                off.BeginRun([new(Guid.NewGuid(), OperationKind.Convert, root)]);
                off.Finished(Guid.NewGuid(), SampleOperation(1));
                off.EndRun();
                AssertFalse(Directory.Exists(root), "Turned off, nothing at all is written.");
            }

            enabled = true;
            using (OperationHistory history = Open())
            {
                history.Append(SampleOperation(1) with { SourcePath = @"C:\ألعاب\لعبة.cue", StartedAt = DateTimeOffset.Now.AddDays(-40) });
                history.Append(SampleOperation(2));
            }

            using OperationHistory again = Open();
            AssertEqual(2, again.Load().Count, "The history is there after a restart.");
            AssertEqual(@"C:\ألعاب\لعبة.cue", again.Load()[1].SourcePath, "Arabic paths are kept.");
            AssertEqual(SampleOperation(2) with { StartedAt = again.Load()[0].StartedAt }, again.Load()[0], "Every value is kept.");

            // A crash in the middle of a line loses that line only.
            File.AppendAllText(again.FilePath, "{\"kind\":\"Convert\",\"status\":\"Suc");
            again.Append(SampleOperation(3));
            AssertEqual(3, again.Load().Count, "A cut line is skipped and does not spoil the next one.");

            days = 30;
            AssertEqual(2, again.Load().Count, "Operations past the retention are not shown.");
            again.Trim();
            days = 0;
            AssertEqual(2, again.Load().Count, "They are removed from the file.");

            File.WriteAllLines(again.FilePath, Enumerable.Range(1, OperationHistory.MaxEntries + 50).Select(i => JsonSerializer.Serialize(SampleOperation(i), OperationHistoryJson.Default.OperationResult)));
            var watch = Stopwatch.StartNew();
            IReadOnlyList<OperationResult> many = again.Load();
            AssertTrue(watch.ElapsedMilliseconds < 1000, $"10,000 operations load within a second ({watch.ElapsedMilliseconds} ms).");
            AssertTrue(many.Count == OperationHistory.MaxEntries && many[0].SourceBytes == OperationHistory.MaxEntries + 50, "The newest are kept when there are too many.");
            again.Trim();
            AssertEqual(OperationHistory.MaxEntries, File.ReadLines(again.FilePath).Count(), "The oldest leave the file.");

            AssertTrue(again.Clear() && again.Load().Count == 0 && !File.Exists(again.FilePath), "Clear deletes the history.");
            AssertTrue(again.Clear(), "Clearing an empty history is fine.");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // Kills a process that writes the history, twenty times at different points.
    private static void TestKilledRunLosesOnlyTheRunningOperation()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-history-kill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string runner = typeof(Program).Assembly.Location;
            Parallel.For(0, 20, new ParallelOptions { MaxDegreeOfParallelism = 4 }, attempt =>
            {
                string directory = Path.Combine(root, attempt.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using Process writer = Process.Start(new ProcessStartInfo("dotnet", [runner, "--history-writer", directory]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
                int written = 0;
                while (written < 3 + (attempt * 2) && writer.StandardOutput.ReadLine() is string line)
                {
                    written = int.Parse(line, System.Globalization.CultureInfo.InvariantCulture);
                }

                writer.Kill();
                writer.WaitForExit();
                while (writer.StandardOutput.ReadLine() is string line)
                {
                    written = int.TryParse(line, out int number) ? number : written;
                }

                using var history = new OperationHistory(() => directory, static () => true, static () => 0);
                int stored = history.Load().Count;
                AssertTrue(written > 0 && stored >= written && stored <= written + 1, $"Attempt {attempt}: {written} operations ended before the kill, {stored} are stored.");
                int open = history.FindInterrupted().Count;
                AssertTrue(open >= HistoryWriterItems - written - 1 && open <= HistoryWriterItems - written, $"Attempt {attempt}: {open} of {HistoryWriterItems} items are offered after {written} ended.");
                history.Append(SampleOperation(1) with { SourcePath = history.FindInterrupted()[0].SourcePath, StartedAt = DateTimeOffset.Now.AddSeconds(1) });
                AssertEqual(open - 1, history.FindInterrupted().Count, "A file that was finished since is not offered.");
                history.ForgetInterruptedRuns();
                AssertEqual(0, history.FindInterrupted().Count, "An answered offer does not come back.");
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const int HistoryWriterItems = 500;

    private static int RunHistoryWriter(string directory)
    {
        Directory.CreateDirectory(directory);
        using var history = new OperationHistory(() => directory, static () => true, static () => 0);
        OperationRunItem[] items = [.. Enumerable.Range(1, HistoryWriterItems).Select(i => new OperationRunItem(Guid.NewGuid(), OperationKind.Convert, Path.Combine(directory, i + ".iso")))];
        foreach (OperationRunItem item in items)
        {
            File.WriteAllBytes(item.SourcePath, []);
        }

        history.BeginRun(items);
        for (int i = 0; i < items.Length; i++)
        {
            history.Finished(items[i].Id, SampleOperation(i + 1));
            Console.WriteLine(i + 1);
        }

        return 0;
    }

    private static void TestOperationReports()
    {
        Dictionary<string, string> arabic = LoadStrings("ArabicStrings.xaml");
        OperationResult[] results =
        [
            SampleOperation(1000) with { SourcePath = @"C:\ألعاب\لعبة; خاصة.cue", OutputPath = @"D:\CHD\لعبة.chd", OutputBytes = 400, Reason = "LocConversion_Success" },
            SampleOperation(500) with { SourcePath = @"C:\Games\=cmd|calc.iso", OutputPath = @"D:\CHD\two.chd", OutputBytes = 700 },
            SampleOperation(300) with { Status = OperationStatus.Failed, OutputPath = "", OutputBytes = 0, Reason = @"Could not open 'C:\Games\secret\x.iso'", Detail = @"C:\Users\someone\file" },
            SampleOperation(200) with { Status = OperationStatus.Skipped, OutputPath = "", OutputBytes = 0 },
            SampleOperation(100) with { Status = OperationStatus.Stopped, OutputPath = "", OutputBytes = 0 }
        ];

        byte[] Csv(bool hide)
        {
            using var stream = new MemoryStream();
            OperationReport.WriteCsv(stream, results, hide, key => arabic[key], ";");
            return stream.ToArray();
        }

        byte[] csv = Csv(hide: false);
        AssertTrue(csv.AsSpan().StartsWith(Encoding.UTF8.Preamble), "Excel needs the byte order mark to read Arabic.");
        string text = Encoding.UTF8.GetString(csv);
        string[] lines = text.TrimStart('\uFEFF').Split("\r\n");
        AssertEqual(11, lines[0].Split(';').Length, "The header has every column.");
        AssertTrue(lines[1].Contains("\"C:\\ألعاب\\لعبة; خاصة.cue\"", StringComparison.Ordinal), "A separator inside a name does not split the row: " + lines[1]);
        AssertTrue(lines[1].Contains(arabic["LocConversion_Success"], StringComparison.Ordinal), "The reason is written in words.");

        using var json = new MemoryStream();
        OperationReport.WriteJson(json, results, hideFolders: false, key => arabic[key], "3.0.0");
        using JsonDocument document = JsonDocument.Parse(json.ToArray());
        JsonElement totals = document.RootElement.GetProperty("totals");
        AssertEqual(5, document.RootElement.GetProperty("operations").GetArrayLength(), "JSON has every operation.");
        AssertEqual("Failed", document.RootElement.GetProperty("operations")[2].GetProperty("status").GetString(), "JSON has fixed status names.");

        // The same operations as the summary card counts them.
        SessionRunMetrics metrics = SessionRunMetricsCalculator.ComputeMetrics([.. results.Select(result => new SessionRunSummaryItem(
            result.Status == OperationStatus.Succeeded, result.Status == OperationStatus.Failed, result.Status == OperationStatus.Skipped, result.Status == OperationStatus.Stopped,
            false, false, false, 0, 0, 0, result.SourceBytes, result.OutputBytes, null, "x", ""))]);
        AssertTrue(totals.GetProperty("total").GetInt32() == metrics.Total
            && totals.GetProperty("succeeded").GetInt32() == metrics.Completed
            && totals.GetProperty("failed").GetInt32() == metrics.Failed
            && totals.GetProperty("skipped").GetInt32() == metrics.Skipped
            && totals.GetProperty("stopped").GetInt32() == metrics.Cancelled, "The totals are those of the run summary.");
        AssertEqual(1500L, totals.GetProperty("sourceBytes").GetInt64(), "Sizes count finished work.");
        AssertTrue(lines.Any(line => line.StartsWith(arabic["LocHistory_Total"] + ";5;", StringComparison.Ordinal) && line.EndsWith(";1500;1100", StringComparison.Ordinal)), "The CSV has the same totals.");

        using var hiddenJson = new MemoryStream();
        OperationReport.WriteJson(hiddenJson, results, hideFolders: true, key => arabic[key], "3.0.0");
        foreach (string hidden in new[] { Encoding.UTF8.GetString(Csv(hide: true)), Encoding.UTF8.GetString(hiddenJson.ToArray()) })
        {
            AssertFalse(hidden.Contains(":\\", StringComparison.Ordinal) || hidden.Contains("secret", StringComparison.Ordinal) || hidden.Contains("someone", StringComparison.Ordinal) || hidden.Contains("ألعاب", StringComparison.Ordinal), "Without folders no path is left.");
            AssertTrue(hidden.Contains("two.chd", StringComparison.Ordinal), "File names stay.");
        }

        AssertTrue(Encoding.UTF8.GetString(Csv(hide: true)).Contains(";'=cmd|calc.iso;", StringComparison.Ordinal), "A name that looks like a formula stays text.");
    }

    private static OperationResult SampleOperation(int number) => new()
    {
        Kind = OperationKind.Convert,
        Status = OperationStatus.Succeeded,
        Reason = "LocConversion_Success",
        SourcePath = $@"C:\Games\Game {number}.cue",
        OutputPath = $@"C:\CHD\Game {number}.chd",
        SourceBytes = number,
        OutputBytes = 1,
        StartedAt = DateTimeOffset.Now,
        Elapsed = TimeSpan.FromSeconds(83.5),
        Integrity = OperationIntegrity.Verified,
        Sha1 = "0123456789abcdef0123456789abcdef01234567"
    };

    private static void WriteFakeChd(string path, byte sha1Byte)
    {
        byte[] data = new byte[200];
        "MComprHD"u8.CopyTo(data);
        data[11] = 124;
        data[15] = 5;
        data.AsSpan(84, 20).Fill(sha1Byte);
        File.WriteAllBytes(path, data);
    }
}
