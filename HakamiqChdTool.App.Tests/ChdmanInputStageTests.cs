using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Conversion;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // The same discs under an ASCII and an Arabic path must give byte-identical CHDs with the bundled chdman.
    private static void TestCreateCdAcceptsNonAsciiPaths(string workDirectory)
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(workDirectory, "unicode-input-" + Guid.NewGuid().ToString("N"));
        string plain = Path.Combine(root, "plain");
        string arabic = Path.Combine(root, "مجلد تجريبي é");
        Directory.CreateDirectory(Path.Combine(plain, "sub"));
        Directory.CreateDirectory(Path.Combine(arabic, "sub"));
        var random = new Random(7);
        byte[] raw = new byte[2352 * 301];
        byte[] cooked = new byte[2048 * 300];
        random.NextBytes(raw);
        random.NextBytes(cooked);

        void Write(string folder, string stem, string track)
        {
            File.WriteAllBytes(Path.Combine(folder, track + ".bin"), raw);
            File.WriteAllBytes(Path.Combine(folder, "sub", track + ".bin"), raw);
            File.WriteAllText(Path.Combine(folder, stem + ".cue"),
                $"REM test\r\nFILE \"{track}.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\nFILE \"sub\\{track}.bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 00 00:00:00\r\n    INDEX 01 00:02:00\r\n");
            File.WriteAllText(Path.Combine(folder, stem + ".gdi"),
                $"3\r\n1 0 4 2352 \"{track}.bin\" 0\r\n2 600 0 2352 \"{track}.bin\" 0\r\n3 45000 4 2352 \"{track}.bin\" 0\r\n");
            File.WriteAllText(Path.Combine(folder, stem + ".toc"),
                $"CD_ROM_XA\n\n// test\nTRACK MODE2_RAW\nDATAFILE \"{track}.bin\" 00:04:01\nTRACK AUDIO\nFILE \"sub\\{track}.bin\" 0 00:04:01\n");
            WriteNrg(Path.Combine(folder, stem + ".nrg"), raw);
            File.WriteAllBytes(Path.Combine(folder, stem + ".iso"), cooked);
            File.WriteAllBytes(Path.Combine(folder, stem + " raw.iso"), raw);
        }

        Write(plain, "disc", "track one");
        Write(arabic, "قرص", "مسار ١");

        byte[] Convert(string input, string name)
        {
            string output = Path.Combine(root, name + ".chd");
            ChdmanCliRunner.Result result = ChdmanCliRunner.ExecuteAsync(
                chdman, ["createcd", "-i", input, "-o", output], false, null, null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(0, result.ExitCode, $"chdman converts {Path.GetFileName(input)}. {result.StandardError}");
            return File.ReadAllBytes(output);
        }

        string[] suffixes = [".cue", ".gdi", ".toc", ".iso", " raw.iso", .. HasShortName(Path.Combine(arabic, "قرص.nrg")) ? new[] { ".nrg" } : []];
        foreach (string suffix in suffixes)
        {
            byte[] expected = Convert(Path.Combine(plain, "disc" + suffix), "plain" + suffix.Trim());
            byte[] actual = Convert(Path.Combine(arabic, "قرص" + suffix), "arabic" + suffix.Trim());
            AssertTrue(expected.AsSpan().SequenceEqual(actual), $"The Arabic path gives the same CHD for '{suffix}'.");
        }

        string cue = Path.Combine(arabic, "قرص.cue");
        List<string> arguments = ["createcd", "-i", cue, "-o", "x.chd"];
        string stageDirectory;
        using (ChdmanInputStage stage = ChdmanInputStage.TryCreate(arguments) ?? throw new InvalidOperationException("An Arabic CUE path needs a stage."))
        {
            stageDirectory = stage.WorkingDirectory;
            AssertEqual("input.cue", stage.Arguments[2], "chdman gets an ASCII name.");
            AssertEqual(cue, arguments[2], "The caller's arguments are not changed.");
            AssertTrue(Directory.Exists(stageDirectory), "The stage exists while chdman runs.");
        }

        AssertFalse(Directory.Exists(stageDirectory), "The stage is removed afterwards.");
        AssertTrue(ChdmanInputStage.TryCreate(["createcd", "-i", Path.Combine(plain, "disc.cue"), "-o", "x.chd"]) is null, "ASCII paths are passed as they are.");
        AssertTrue(ChdmanInputStage.TryCreate(["verify", "-i", cue]) is null, "Only createcd needs a stage.");

        string outside = Path.Combine(arabic, "خارج.cue");
        File.WriteAllText(outside, "FILE \"..\\plain\\track one.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.UTF8);
        AssertTrue(ChdmanInputStage.TryCreate(["createcd", "-i", outside, "-o", "x.chd"]) is null, "A track outside the CUE folder is never staged.");
        string outsideToc = Path.Combine(arabic, "خارج.toc");
        File.WriteAllText(outsideToc, "CD_ROM\nTRACK MODE1_RAW\nDATAFILE \"..\\plain\\track one.bin\"\n");
        AssertTrue(ChdmanInputStage.TryCreate(["createcd", "-i", outsideToc, "-o", "x.chd"]) is null, "A track outside the TOC folder is never staged.");
        Directory.Delete(root, recursive: true);
    }

    // chdman never finishes a TOC without a track length, and stores a later DATAFILE track with a length alone as empty.
    private static void TestTocTracksKeepTheirLength(string workDirectory)
    {
        string chdman = RequireBundledChdman();
        string root = Path.Combine(workDirectory, "toc-length-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        byte[] raw = new byte[2352 * 300];
        new Random(9).NextBytes(raw);
        File.WriteAllBytes(Path.Combine(root, "a.bin"), raw);
        File.WriteAllBytes(Path.Combine(root, "b.bin"), raw);
        File.WriteAllBytes(Path.Combine(root, "cooked.bin"), raw[..(2048 * 300)]);

        ChdmanInputStage? Stage(string name, string body)
        {
            string path = Path.Combine(root, name + ".toc");
            File.WriteAllText(path, body);
            return ChdmanInputStage.TryCreate(["createcd", "-i", path, "-o", "x.chd"]);
        }

        byte[] Convert(string name, string body)
        {
            File.WriteAllText(Path.Combine(root, name + ".toc"), body);
            string output = Path.Combine(root, name + ".chd");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            ChdmanCliRunner.Result result = ChdmanCliRunner.ExecuteAsync(
                chdman, ["createcd", "-i", Path.Combine(root, name + ".toc"), "-o", output], false, null, null, timeout.Token).GetAwaiter().GetResult();
            AssertEqual(0, result.ExitCode, $"chdman converts {name}. {result.StandardError}");
            return File.ReadAllBytes(output);
        }

        const string Complete = "CD_ROM\n\nTRACK MODE1_RAW\nDATAFILE \"a.bin\" 00:00:00 00:04:00\n\nTRACK MODE1_RAW\nDATAFILE \"b.bin\" 00:00:00 00:04:00\n\nTRACK AUDIO\nFILE \"b.bin\" 00:01:00 00:03:00\n";
        byte[] expected = Convert("complete", Complete);
        byte[] lengthAlone = Convert("length-alone", "CD_ROM\n\nTRACK MODE1_RAW\nDATAFILE \"a.bin\" 00:04:00\n\nTRACK MODE1_RAW\nDATAFILE \"b.bin\" 00:04:00 // length in bytes: 705600\n\nTRACK AUDIO\nFILE \"b.bin\" 00:01:00 00:03:00\n");
        byte[] noLength = Convert("no-length", "CD_ROM\n\nTRACK MODE1_RAW\nDATAFILE \"a.bin\"\n\nTRACK MODE1_RAW\nDATAFILE \"b.bin\"\n\nTRACK AUDIO\nFILE \"b.bin\" 00:01:00\n");
        AssertTrue(expected.AsSpan().SequenceEqual(lengthAlone), "A DATAFILE with its length alone keeps every track.");
        AssertTrue(expected.AsSpan().SequenceEqual(noLength), "A missing length means the rest of the file.");

        AssertTrue(Stage("plain", Complete) is null, "A TOC chdman reads correctly is passed as it is.");
        AssertTrue(Stage("offset", "CD_ROM\nTRACK MODE1_RAW\nDATAFILE \"a.bin\" #2352 00:03:74\n") is null, "An offset with a length is read correctly.");
        AssertTrue(Stage("wave", "CD_DA\nTRACK AUDIO\nFILE \"a.wav\" 0\n") is null, "A missing track file is left for the usual error.");

        string Rewritten(string name, string body)
        {
            using ChdmanInputStage stage = Stage(name, body) ?? throw new InvalidOperationException($"'{name}' needs a stage.");
            return File.ReadAllText(Path.Combine(stage.WorkingDirectory, stage.Arguments[2]));
        }

        AssertTrue(Rewritten("cooked", "CD_ROM\nTRACK MODE1\nDATAFILE \"cooked.bin\"\n").Contains("cooked.bin\" 00:00:00 00:04:00", StringComparison.Ordinal), "The length follows the track's sector size.");
        AssertTrue(Rewritten("swap", "CD_DA\nTRACK AUDIO\nFILE \"a.bin\" SWAP #2352 0\n").Contains("a.bin\" SWAP #2352 00:00:00 00:03:74", StringComparison.Ordinal), "SWAP and the byte offset are kept.");
        Directory.Delete(root, recursive: true);
    }

    private static bool HasShortName(string path) =>
        ChdmanInputStage.TryCreate(["createcd", "-i", path, "-o", "x.chd"]) is { } stage && DisposeStage(stage);

    private static bool DisposeStage(ChdmanInputStage stage)
    {
        stage.Dispose();
        return true;
    }

    // One MODE2/2352 track in the Nero 5.5 disc-at-once layout chdman reads.
    private static void WriteNrg(string path, byte[] track)
    {
        using var writer = new BinaryWriter(File.Create(path));
        void Number(long value, int size)
        {
            for (int shift = (size - 1) * 8; shift >= 0; shift -= 8)
            {
                writer.Write((byte)(value >> shift));
            }
        }

        void Index(int number, int index, int position)
        {
            writer.Write((byte)0x41);
            writer.Write((byte)number);
            writer.Write((byte)index);
            writer.Write((byte)0);
            Number(position, 4);
        }

        writer.Write(track);
        writer.Write("CUEX"u8);
        Number(32, 4);
        Index(0, 0, -150);
        Index(1, 0, -150);
        Index(1, 1, 0);
        Index(0xAA, 1, track.Length / 2352);
        writer.Write("DAOX"u8);
        Number(64, 4);
        writer.Write(new byte[18]);
        writer.Write(new byte[] { 0x20, 0, 1, 1 });
        writer.Write(new byte[12]);
        Number(2352, 2);
        Number(0x0600, 2);
        Number(1, 2);
        Number(0, 8);
        Number(0, 8);
        Number(track.Length, 8);
        writer.Write("END!"u8);
        Number(0, 4);
        writer.Write("NER5"u8);
        Number(track.Length, 8);
    }
}
