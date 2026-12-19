using HakamiqChdTool.App.Services;
using System;
using System.IO;
using System.Threading;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // 7-Zip prints names in the system code page unless told otherwise, so names outside it came back as "?" and the
    // descriptor could not be read again by name.
    private static void TestArchiveEntriesKeepNonAsciiNames(string workDirectory)
    {
        string sevenZip = Path.Combine(AppContext.BaseDirectory, "Tools", "7zip", "7z.exe");
        string root = Path.Combine(workDirectory, "archive-names-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "in");
        Directory.CreateDirectory(source);
        const string name = "لعبة ゲーム é";
        string cue = $"FILE \"{name}.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n";
        File.WriteAllText(Path.Combine(source, name + ".cue"), cue);
        File.WriteAllBytes(Path.Combine(source, name + ".bin"), new byte[2352]);

        foreach (string type in new[] { "7z", "zip" })
        {
            string archive = Path.Combine(root, "أرشيف." + type);
            SevenZipProcessResult packed = SevenZipProcessRunner.RunAsync(
                sevenZip, ["a", "-t" + type, "--", archive, Path.Combine(source, "*")], false, null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(0, packed.ExitCode, $"The {type} sample is created.");

            SevenZipProcessResult listed = SevenZipProcessRunner.RunAsync(
                sevenZip, ["l", "-slt", "-ba", "--", archive], false, null, CancellationToken.None).GetAwaiter().GetResult();
            AssertTrue(listed.StandardOutput.Contains("Path = " + name + ".cue", StringComparison.Ordinal), $"The {type} listing keeps the name.");

            SevenZipArchiveInspector.SevenZipDescriptorTextResult text = SevenZipArchiveInspector.ReadDescriptorTextAsync(
                sevenZip, archive, name + ".cue", CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(cue, text.Text, $"The CUE inside the {type} archive is read unchanged.");
        }

        Directory.Delete(root, recursive: true);
    }
}
