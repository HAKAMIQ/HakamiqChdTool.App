using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.PostProcessing;
using HakamiqChdTool.App.Services.Recompress;
using Serilog;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private const string ChdmanStubDescriptorName = "chdman-stub.txt";

    /// <summary>Stands in for chdman verify. The name of the file says how it behaves.</summary>
    private static int RunChdmanStub(string[] args)
    {
        string file = args[^1];
        string kind = Path.GetFileNameWithoutExtension(file).Split(' ')[0];
        var clock = Stopwatch.StartNew();
        using FileStream input = new(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);

        void Progress(double percent) => Console.Error.Write(FormattableString.Invariant($"Verifying, {percent:0.0}% complete... \r"));
        void Burn(double seconds)
        {
            TimeSpan until = Process.GetCurrentProcess().TotalProcessorTime + TimeSpan.FromSeconds(seconds);
            while (Process.GetCurrentProcess().TotalProcessorTime < until)
            {
                Thread.SpinWait(200_000);
            }
        }

        Progress(10);
        switch (kind)
        {
            case "hang":
                while (clock.Elapsed < TimeSpan.FromMinutes(5))
                {
                    Thread.SpinWait(1_000_000);
                }

                return 3;

            // A disc that answers once in a while: no work, no progress, almost no processor time.
            case "slow":
                for (int i = 0; i < 3; i++)
                {
                    Thread.Sleep(2500);
                    input.ReadByte();
                }

                break;

            // Hard to unpack: a lot of processor time, and data is still being read.
            case "reading":
                for (int i = 0; i < 12; i++)
                {
                    Burn(0.5);
                    input.ReadByte();
                }

                break;

            // Repeated blocks: a lot of processor time without a byte read, and the progress goes on.
            case "progress":
                for (int i = 0; i < 12; i++)
                {
                    Burn(0.5);
                    Progress(10 + i);
                }

                break;

            case "damaged":
                Console.Error.WriteLine("Error verifying: invalid data");
                return 1;
        }

        Console.WriteLine("Overall SHA1 verification successful!");
        return 0;
    }

    private static string CreateChdmanStub(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            File.Copy(source, Path.Combine(directory, Path.GetFileName(source)), overwrite: true);
        }

        string stub = Path.Combine(directory, "chdman.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "HakamiqChdTool.App.Tests.exe"), stub, overwrite: true);
        File.WriteAllText(Path.Combine(directory, ChdmanStubDescriptorName), string.Empty);
        return stub;
    }

    private static string FileHash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // A stub chdman stops moving in one file and is only slow in the others.
    private static void TestStuckVerifyIsStoppedAndSlowOnesAreNot(string workDirectory)
    {
        string root = Path.Combine(workDirectory, "stall");
        string stub = CreateChdmanStub(Path.Combine(root, "tool"));
        string File_(string name)
        {
            string path = Path.Combine(root, name + ".chd");
            File.WriteAllBytes(path, new byte[64]);
            return path;
        }

        SetStallBudget(TimeSpan.FromSeconds(2));
        try
        {
            var service = new ChdVerificationService();
            using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(40));

            // Not started by the app: whatever happens to its own check, this one goes on.
            using Process stranger = Process.Start(new ProcessStartInfo(stub) { ArgumentList = { "verify", "-i", File_("hang other") }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
            try
            {
                int hangId = 0;
                string hang = File_("hang");
                string before = FileHash(hang);
                Task<ChdVerificationResult> stuck = service.VerifyAsync(stub, hang, onProcessStarted: id => hangId = id, cancellationToken: giveUp.Token);
                var others = new Dictionary<string, Task<ChdVerificationResult>>
                {
                    ["slow"] = service.VerifyAsync(stub, File_("slow"), cancellationToken: giveUp.Token),
                    ["reading"] = service.VerifyAsync(stub, File_("reading"), cancellationToken: giveUp.Token),
                    ["progress"] = service.VerifyAsync(stub, File_("progress"), cancellationToken: giveUp.Token),
                    ["damaged"] = service.VerifyAsync(stub, File_("damaged"), cancellationToken: giveUp.Token)
                };

                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
                ChdVerificationResult stopped = service.VerifyAsync(stub, File_("hang stopped"), cancellationToken: stop.Token).GetAwaiter().GetResult();
                AssertEqual(ChdVerificationStatus.Cancelled, stopped.Status, "Stopping by hand stays a stop.");
                AssertTrue(stopped.WasCancelled, "Stopping by hand stays a stop.");

                ChdVerificationResult result = stuck.GetAwaiter().GetResult();
                AssertTrue(IsStalled(result), "The stuck check ends by itself. Status=" + result.Status);
                AssertFalse(result.IsSuccess || result.WasCancelled, "It is neither good nor stopped by the user.");
                AssertEqual(StalledDetailKey, result.Message, "The reason is named.");
                AssertTrue(result.Error.Contains("without reading data or reporting progress", StringComparison.Ordinal), "The log has the measurements: " + result.Error);
                AssertTrue(File.ReadAllText(result.LogPath).Contains("Status: Stalled", StringComparison.Ordinal), "The log of the file says so.");
                AssertTrue(result.Duration < TimeSpan.FromSeconds(30), "It was stopped soon after the budget: " + result.Duration);
                AssertTrue(!ProcessRuns(hangId), "Its process is gone.");
                AssertEqual(before, FileHash(hang), "The file is untouched.");

                foreach ((string name, Task<ChdVerificationResult> task) in others)
                {
                    ChdVerificationResult other = task.GetAwaiter().GetResult();
                    AssertEqual(name == "damaged" ? ChdVerificationStatus.Invalid : ChdVerificationStatus.Valid, other.Status, "The check of '" + name + "' ends in its own way. " + other.Error);
                }

                AssertFalse(stranger.HasExited, "A chdman that the app did not start is left alone.");
            }
            finally
            {
                stranger.Kill();
            }
        }
        finally
        {
            SetStallBudget(null);
        }

        static bool ProcessRuns(int id)
        {
            try
            {
                using Process process = Process.GetProcessById(id);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    // A CHD with FLAC data, damaged so that the bundled chdman never ends. Found by a sweep over offsets; the file is made
    // by the pinned chdman from fixed data, so it is the same every time.
    private static string CreateHangingChd(string chdman, string directory, string stem)
    {
        Directory.CreateDirectory(Path.Combine(directory, "raw"));
        string iso = Path.Combine(directory, "raw", stem + ".iso");
        var data = new byte[2048 * 2048];
        for (int i = 0; i + 3 < data.Length; i += 4)
        {
            short left = (short)(9000 * Math.Sin(i / 180.0));
            short right = (short)(7000 * Math.Sin(i / 260.0));
            BitConverter.TryWriteBytes(data.AsSpan(i), left);
            BitConverter.TryWriteBytes(data.AsSpan(i + 2), right);
        }

        File.WriteAllBytes(iso, data);
        string chd = Path.Combine(directory, stem + ".chd");
        ChdmanCliRunner.Result made = ChdmanCliRunner.ExecuteAsync(chdman, ["createdvd", "-c", "flac", "-i", iso, "-o", chd], false, null, null).GetAwaiter().GetResult();
        AssertEqual(0, made.ExitCode, "Test setup: createdvd with FLAC. " + made.StandardError);
        byte[] bytes = File.ReadAllBytes(chd);
        for (int i = bytes.Length / 2; i < (bytes.Length / 2) + 64; i++)
        {
            bytes[i] ^= 0x5A;
        }

        File.WriteAllBytes(chd, bytes);
        return chd;
    }

    /// <summary>The orchestrator of the app; it only notes the results.</summary>
    private sealed class RecordingOrchestrator : IChdWorkflowOrchestrator
    {
        private readonly ChdWorkflowOrchestrator _inner = new(
            new ChdConversionService(),
            new ArchiveExtractionService(),
            new ChdVerificationService(),
            new ChdInfoService(),
            new PostConversionArtifactService(),
            new LoggerConfiguration().CreateLogger());

        public Dictionary<string, WorkflowExecutionResult> Results { get; } = [];

        public async Task<WorkflowExecutionResult> ProcessAsync(ChdTaskRequest request, CancellationToken cancellationToken)
        {
            WorkflowExecutionResult result = await _inner.ProcessAsync(request, cancellationToken).ConfigureAwait(false);
            lock (Results)
            {
                Results[request.InputPath] = result;
            }

            return result;
        }
    }

    // Real chdman, real queue: a damaged file that hangs it, then two good ones.
    private static void TestStuckVerifyDoesNotStopTheBatch(string workDirectory)
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(workDirectory, "stall-batch");
        string bad = CreateHangingChd(chdman, root, "Bad");
        string[] files = [CreateChd(chdman, root, "First", 0x21), bad, CreateChd(chdman, root, "Last", 0x42)];
        string[] before = [.. files.Select(FileHash)];

        SetStallBudget(TimeSpan.FromSeconds(4));
        try
        {
            var orchestrator = new RecordingOrchestrator();
            var queue = new QueueManager(orchestrator, AppSettings.CreateSafeDefaults, () => chdman, 1);
            ChdQueueItem[] items = [.. files.Select(file => new ChdQueueItem { InputPath = file, Mode = "Verify" })];
            queue.ConfigureUiBindings(
                id => items.First(item => item.Id == id) is { } item
                    ? new QueueItemSnapshot { ItemId = id, OriginalPath = item.InputPath, SourcePath = item.InputPath, FileName = Path.GetFileName(item.InputPath), DetectedPlatform = string.Empty, RequestedAction = TaskActionCodes.VerifyChd }
                    : null,
                static _ => NoOpQueueItemStateSink.Instance,
                static () => { });
            using (var controller = new QueueController(queue))
            {
                AssertFalse(controller.RunBatchAsync(items, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult(), "The run was not stopped.");
            }

            queue.DisposeAsync().AsTask().GetAwaiter().GetResult();
            AssertEqual(3, orchestrator.Results.Count, "Every file of the batch was checked.");
            WorkflowExecutionResult stuck = orchestrator.Results[bad];
            AssertEqual(QueueItemFailureKind.FailedVerify, stuck.TerminalFailureKind, "The damaged file has no good result.");
            AssertEqual(StalledDetailKey, stuck.StatusDetail, "It says that the check did not finish, not that the file is damaged.");
            foreach (string good in new[] { files[0], files[2] })
            {
                AssertEqual(QueueItemTerminalOutcome.Healthy, orchestrator.Results[good].TerminalSuccessOutcome, "The other files are checked as usual.");
            }

            AssertTrue(files.Select(FileHash).SequenceEqual(before), "No file was changed.");
            AssertEqual(0, Process.GetProcessesByName("chdman").Count(p => IsFrom(p, chdman)), "No chdman is left behind.");
        }
        finally
        {
            SetStallBudget(null);
        }

        static bool IsFrom(Process process, string path)
        {
            try
            {
                return string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }
    }

    // With no budget at all every check counts as stuck at once. Nothing may be deleted or replaced then.
    private static void TestUnfinishedVerifyNeverRemovesTheSource(string workDirectory)
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(workDirectory, "stall-source");
        string source = Path.Combine(root, "source");
        WriteProofSource(source, [("disc.iso", 2048 * 60_000)]);
        string iso = Path.Combine(source, "disc.iso");
        string isoHash = FileHash(iso);

        string old = Path.Combine(root, "Old.chd");
        ChdmanCliRunner.Result made = ChdmanCliRunner.ExecuteAsync(chdman, ["createdvd", "-c", "none", "-i", iso, "-o", old], false, null, null).GetAwaiter().GetResult();
        AssertEqual(0, made.ExitCode, "Test setup: createdvd. " + made.StandardError);
        string oldHash = FileHash(old);

        SetStallBudget(TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
        try
        {
            WorkflowExecutionResult converted = RunWorkflow(chdman, ProofSettings(root), iso, TaskActionCodes.ConvertToChd);
            AssertEqual(StalledDetailKey, converted.StatusDetail, "The conversion ends because its check did not finish.");
            AssertEqual(QueueItemFailureKind.FailedVerify, converted.TerminalFailureKind, "It is not a success.");
            AssertEqual(isoHash, FileHash(iso), "The source is kept although deletion is on.");
            AssertFalse(Directory.Exists(Path.Combine(root, "out")) && Directory.EnumerateFiles(Path.Combine(root, "out"), "*.chd", SearchOption.AllDirectories).Any(), "An unchecked CHD is not handed over.");

            var service = new ChdRecompressService(chdman, new ChdInfoService(), new ChdVerificationService());
            RecompressResult replaced = service.RecompressAsync(old, new("preset:fast", true, null), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.Failed, replaced.Outcome, "The replacement does not happen: " + replaced.MessageKey);
            AssertEqual("LocRecompress_VerifyStalled", replaced.MessageKey, "The reason is named.");
            AssertEqual(RecompressIntegrity.NotChecked, replaced.Integrity, "It is not called a failed check.");
            AssertEqual(oldHash, FileHash(old), "The original is untouched.");
            AssertEqual(1, Directory.GetFiles(root).Length, "No temporary file is left.");
        }
        finally
        {
            SetStallBudget(null);
        }
    }
}
