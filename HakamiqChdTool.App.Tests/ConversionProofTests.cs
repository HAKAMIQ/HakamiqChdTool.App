using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Conversion;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Real chdman and orchestrator. Each source is converted with deletion on; it goes only when every byte and the track
    // list were read back from the CHD, and the row says why a source was kept.
    private static void TestSourceIsDeletedOnlyWhenItsDataIsInTheChd()
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(Path.GetTempPath(), "hct-proof-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string twoFiles = "FILE \"t1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\nFILE \"t2.bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 00 00:00:00\r\n    INDEX 01 00:02:00\r\n";
            const string oneFile = "FILE \"one.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n  TRACK 02 AUDIO\r\n    INDEX 00 00:04:01\r\n    INDEX 01 00:06:01\r\n  TRACK 03 AUDIO\r\n    PREGAP 00:02:00\r\n    INDEX 01 00:09:29\r\n";
            const string gdi = "3\r\n1 0 4 2048 g1.iso 0\r\n2 756 0 2352 g2.raw 0\r\n3 45000 4 2352 g3.bin 0\r\n";
            (string Name, string Sheet, (string Name, int Bytes)[] Files, string Kept)[] cases =
            [
                ("files.cue", twoFiles, [("t1.bin", 2352 * 301), ("t2.bin", 2352 * 403)], ""),
                ("one.cue", oneFile, [("one.bin", 2352 * 1100)], ""),
                ("mixed.cue", twoFiles.Replace("MODE2/2352", "MODE1/2048", StringComparison.Ordinal), [("t1.bin", 2048 * 333), ("t2.bin", 2352 * 403)], ""),
                ("disc.gdi", gdi, [("g1.iso", 2048 * 600), ("g2.raw", 2352 * 400), ("g3.bin", 2352 * 500)], ""),
                ("dvd.iso", "", [("dvd.iso", 2048 * 700)], ""),
                ("catalog.cue", "CATALOG 1234567890123\r\n" + twoFiles, [("t1.bin", 2352 * 301), ("t2.bin", 2352 * 403)], "LocConversion_SourceKept_ExtraDetails"),
                ("index2.cue", twoFiles + "    INDEX 02 00:03:00\r\n", [("t1.bin", 2352 * 301), ("t2.bin", 2352 * 403)], "LocConversion_SourceKept_ExtraDetails"),
                // chdman ignores the bytes after the last whole sector.
                ("tail.cue", twoFiles, [("t1.bin", 2352 * 301), ("t2.bin", (2352 * 403) + 100)], "LocConversion_SourceKept_Different"),
            ];

            foreach ((string name, string sheet, (string Name, int Bytes)[] files, string kept) in cases)
            {
                string directory = Path.Combine(root, Path.GetFileNameWithoutExtension(name));
                string source = Path.Combine(directory, name);
                WriteProofSource(directory, files);
                if (sheet.Length > 0)
                {
                    File.WriteAllText(source, sheet);
                }

                WorkflowExecutionResult result = RunWorkflow(chdman, ProofSettings(root), source, TaskActionCodes.ConvertToChd);
                AssertEqual(QueueItemTerminalOutcome.Healthy, result.TerminalSuccessOutcome, name + " converted. Detail=" + result.StatusDetail);
                AssertEqual(kept.Length == 0 ? "LocConversion_Success" : kept, result.StatusDetail, name + ": the row says what happened to the source.");
                int left = Directory.GetFiles(directory).Length;
                AssertEqual(kept.Length == 0 ? 0 : files.Length + 1, left, name + ": the source is deleted only after a full comparison.");
            }

            foreach (bool readme in new[] { false, true })
            {
                string directory = Path.Combine(root, "zip" + readme);
                WriteProofSource(directory, [("t1.bin", 2352 * 301), ("t2.bin", 2352 * 403)]);
                File.WriteAllText(Path.Combine(directory, "disc.cue"), twoFiles);
                if (readme)
                {
                    File.WriteAllText(Path.Combine(directory, "notes.txt"), "translation notes");
                }

                string zip = Path.Combine(root, "archive" + readme + ".zip");
                ZipFile.CreateFromDirectory(directory, zip);
                WorkflowExecutionResult result = RunWorkflow(chdman, ProofSettings(root), zip, TaskActionCodes.StageArchiveForConversion);
                AssertEqual(QueueItemTerminalOutcome.Healthy, result.TerminalSuccessOutcome, "The archive converted. Detail=" + result.StatusDetail);
                AssertEqual(readme, File.Exists(zip), "An archive is kept when it has files that were not converted.");
                AssertEqual(readme, result.StatusDetail == "LocConversion_SourceKept_ArchiveHasOtherFiles", "The row says why the archive was kept. Detail=" + result.StatusDetail);
            }

            // Without the option nothing is compared, so the conversion costs nothing extra.
            string plain = CreateCueBin(Path.Combine(root, "plain"), "Plain", 0x44);
            ChdConversionResult notAsked = new ChdConversionService().ConvertToChdAsync(chdman, plain, Path.Combine(root, "plain.chd")).GetAwaiter().GetResult();
            AssertTrue(notAsked.IsSuccess && notAsked.SourceProof == SourceProofState.NotRequested, "No comparison runs unless it is asked for.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // chdman is given a sheet without the last track, which is what a misread descriptor looks like: it exits with 0 and
    // the CHD passes chdman verify. Before 3.0.0 this deleted the source.
    private static void TestVerifiedChdWithMissingTrackKeepsTheSource()
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(Path.GetTempPath(), "hct-proof-lost-" + Guid.NewGuid().ToString("N"));
        try
        {
            string directory = Path.Combine(root, "src");
            WriteProofSource(directory, [("t1.bin", 2352 * 301), ("t2.bin", 2352 * 403)]);
            string first = "FILE \"t1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n";
            string cue = Path.Combine(directory, "disc.cue");
            string broken = Path.Combine(directory, "broken.txt.cue");
            File.WriteAllText(cue, first + "FILE \"t2.bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00\r\n");
            File.WriteAllText(broken, first);

            var conversion = new ChdConversionService(new ChdCommandPreparationService(), new MisreadingExecution(broken), new ChdResultMappingService(), new ChdVerificationBridge());
            WorkflowExecutionResult result = RunWorkflow(chdman, ProofSettings(root), cue, TaskActionCodes.ConvertToChd, conversion);
            AssertEqual(QueueItemTerminalOutcome.Healthy, result.TerminalSuccessOutcome, "Test setup: chdman and chdman verify accept the CHD. Detail=" + result.StatusDetail);
            AssertEqual("LocConversion_SourceKept_Different", result.StatusDetail, "The row says that the data differs.");
            AssertTrue(File.Exists(cue) && File.Exists(Path.Combine(directory, "t1.bin")) && File.Exists(Path.Combine(directory, "t2.bin")), "The whole source is kept.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void TestTocAndNrgAreComparedWithTheirChd()
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(Path.GetTempPath(), "hct-proof-toc-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteProofSource(root, [("t1.bin", 2352 * 301), ("t2.bin", 2352 * 403)]);
            string toc = Path.Combine(root, "disc.toc");
            File.WriteAllText(toc, "CD_ROM_XA\r\nTRACK MODE2_RAW\r\nNO COPY\r\nDATAFILE \"t1.bin\"\r\nTRACK AUDIO\r\nNO COPY\r\nFILE \"t2.bin\" 0 00:05:28\r\nSTART 00:02:00\r\n");
            AssertEqual(SourceProofState.Proven, Convert(toc, "toc.chd"), "A TOC is compared with its tracks in cdrdao byte order.");

            // chdman alone stores the first track of this TOC empty and reports success.
            string lost = Path.Combine(root, "lost.chd");
            using (Process process = Process.Start(new ProcessStartInfo(chdman, ["createcd", "-i", toc, "-o", lost]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!)
            {
                process.OutputDataReceived += static (_, _) => { };
                process.BeginOutputReadLine();
                process.StandardError.ReadToEnd();
                process.WaitForExit();
                AssertEqual(0, process.ExitCode, "Test setup: chdman accepts the TOC.");
            }

            AssertEqual(SourceProofState.Different, ConversionProof.CompareAsync(chdman, toc, lost, ChdmanProcessPriorityMode.Quiet, CancellationToken.None).GetAwaiter().GetResult(), "The empty track is found.");
            AssertEqual(SourceProofState.Failed, ConversionProof.CompareAsync(chdman, toc, lost, ChdmanProcessPriorityMode.Quiet, new CancellationToken(true)).GetAwaiter().GetResult(), "A cancelled comparison proves nothing.");

            File.WriteAllText(toc, File.ReadAllText(toc) + "ISRC \"USABC1234567\"\r\n");
            AssertEqual(SourceProofState.ExtraDetails, Convert(toc, "isrc.chd"), "An ISRC code is not in the CHD.");

            string nrg = Path.Combine(root, "disc.nrg");
            WriteProofNrg(nrg, sectors: 600);
            AssertEqual(SourceProofState.Proven, Convert(nrg, "nrg.chd"), "An NRG is compared up to its chunk list.");

            SourceProofState Convert(string source, string chd)
            {
                ChdConversionResult result = new ChdConversionService()
                    .ConvertToChdAsync(chdman, source, Path.Combine(root, chd), onSourceComparison: static () => { })
                    .GetAwaiter().GetResult();
                AssertTrue(result.IsSuccess, Path.GetFileName(source) + " converted. " + result.Message + result.Error);
                return result.SourceProof;
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static AppSettings ProofSettings(string root) => new()
    {
        UseCustomOutputRoot = true,
        CustomOutputRoot = Path.Combine(root, "out"),
        OrganizeByPlatform = false,
        OrganizeByRegion = false,
        VerifyAfterConversion = true,
        DeleteSourceAfterVerifiedConversion = true
    };

    private static void WriteProofSource(string directory, (string Name, int Bytes)[] files)
    {
        Directory.CreateDirectory(directory);
        var random = new Random(5);
        foreach ((string name, int bytes) in files)
        {
            byte[] data = new byte[bytes];
            random.NextBytes(data);
            File.WriteAllBytes(Path.Combine(directory, name), data);
        }
    }

    // Nero v2 disc-at-once image with one MODE2/2352 track.
    private static void WriteProofNrg(string path, int sectors)
    {
        byte[] data = new byte[sectors * 2352];
        new Random(6).NextBytes(data);
        using var file = new BinaryWriter(File.Create(path));
        file.Write(data);
        void Big32(int value) => file.Write(BinaryPrimitives.ReverseEndianness(value));
        void Big64(long value) => file.Write(BinaryPrimitives.ReverseEndianness(value));

        file.Write("CUEX"u8);
        Big32(32);
        foreach ((byte track, byte index, int lba) in new (byte, byte, int)[] { (0, 0, -150), (1, 0, -150), (1, 1, 0), (0xAA, 1, sectors) })
        {
            file.Write([0x41, track, index, 0]);
            Big32(lba);
        }

        file.Write("DAOX"u8);
        Big32(22 + 42);
        file.Write(new byte[18]);
        file.Write([0x20, 0, 1, 1]);
        file.Write(new byte[12]);
        file.Write([0x09, 0x30, 0x06, 0x00, 0, 1]);
        Big64(0);
        Big64(0);
        Big64(data.Length);
        file.Write("END!"u8);
        Big32(0);
        file.Write("NER5"u8);
        Big64(data.Length);
    }

    private sealed class MisreadingExecution(string brokenSheet) : IChdProcessExecutionService
    {
        private readonly ChdProcessExecutionService _inner = new();

        public string FormatCommandLineForDisplay(string executablePath, IReadOnlyList<string> arguments) => _inner.FormatCommandLineForDisplay(executablePath, arguments);

        public Task<ChdmanCliRunner.Result> ExecuteAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            bool parseProgressPercent,
            IProgress<int>? progress,
            Action<int>? onProcessStarted,
            CancellationToken cancellationToken,
            string? exclusiveFileAccessPath,
            string? monitoredOutputPath,
            IProgress<PerformanceSample>? performanceProgress,
            ChdmanProcessPriorityMode priorityMode)
        {
            string[] changed = [.. arguments];
            changed[Array.IndexOf(changed, "-i") + 1] = brokenSheet;
            return _inner.ExecuteAsync(executablePath, changed, parseProgressPercent, progress, onProcessStarted, cancellationToken, exclusiveFileAccessPath, monitoredOutputPath, performanceProgress, priorityMode);
        }

        public bool IsCreateCdHunkSizeMultipleError(ChdmanCliRunner.Result run, out int rejectedHunkSize, out int requiredSectorSize) =>
            _inner.IsCreateCdHunkSizeMultipleError(run, out rejectedHunkSize, out requiredSectorSize);
    }
}
