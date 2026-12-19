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

        foreach (string suffix in new[] { ".cue", ".gdi", ".iso", " raw.iso" })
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
        Directory.Delete(root, recursive: true);
    }
}
