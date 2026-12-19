using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services.PostProcessing;
using HakamiqChdTool.App.Services.Storage;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // The end of a run scanned the output folder once per finished file: 400 files froze the window for 107 seconds.
    private static void TestM3uScanStaysFastForLargeBatches(string workDirectory)
    {
        string root = Path.Combine(workDirectory, "large-batch-" + Guid.NewGuid().ToString("N"));
        string games = Path.Combine(root, "games");
        string discs = Path.Combine(root, "discs");
        Directory.CreateDirectory(games);
        Directory.CreateDirectory(discs);
        string[] outputs = [.. Enumerable.Range(1, 400).Select(index => Path.Combine(games, $"Game {index:d4}.chd"))];
        foreach (string output in outputs)
        {
            File.WriteAllText(output, "x");
        }

        string first = Path.Combine(discs, "Sample (Disc 1).chd");
        File.WriteAllText(first, "x");
        File.WriteAllText(Path.Combine(discs, "Sample (Disc 2).chd"), "x");

        var watch = Stopwatch.StartNew();
        PostConversionArtifactResult result = new PostConversionArtifactService().GenerateM3uPlaylists([.. outputs, first], overwriteExisting: false);
        watch.Stop();

        AssertEqual(1, result.M3uGeneratedCount, "The disc beside the finished one is still found.");
        AssertTrue(watch.Elapsed < TimeSpan.FromSeconds(15), $"400 outputs in one folder are scanned once. Took {watch.Elapsed.TotalSeconds:F1}s.");
        Directory.Delete(root, recursive: true);
    }

    private static void TestStorageDeviceLookupIsReused(string workDirectory)
    {
        var resolver = new StorageDeviceResolver();
        StorageDeviceIdentity first = resolver.Resolve(workDirectory);
        var watch = Stopwatch.StartNew();
        for (int index = 0; index < 50; index++)
        {
            AssertEqual(first, resolver.Resolve(workDirectory), "The same folder gives the same device.");
        }

        AssertTrue(watch.Elapsed < TimeSpan.FromSeconds(3), $"The slow device query is not repeated for every file. Took {watch.Elapsed.TotalSeconds:F1}s.");
    }
}
