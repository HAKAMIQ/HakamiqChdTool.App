using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Recompress;
using System.IO;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Codec families follow the CHD media type, and output planning never targets an existing file. In the source's own
    // folder the new file gets a name of its own; in another folder it keeps the name.
    private static void TestRecompressPlanning()
    {
        AssertTrue(ChdRecompressService.TryResolveCodecs("CD-ROM", "preset:max", out string cd) && cd == "cdlz,cdzl,cdfl", "CD CHDs use CD codecs.");
        AssertTrue(ChdRecompressService.TryResolveCodecs("GD-ROM", "preset:fast", out string gd) && gd == "cdzs,cdfl", "GD-ROM CHDs use CD codecs.");
        AssertTrue(ChdRecompressService.TryResolveCodecs("DVD-ROM", "preset:default", out string dvd) && dvd == "lzma,zlib,huff,flac", "The default for DVD is chdman's createdvd default.");
        AssertTrue(ChdRecompressService.TryResolveCodecs("HD-ROM", "preset:fast", out string hd) && hd == "zstd,flac", "Hard-disk CHDs use the general codecs.");
        AssertFalse(ChdRecompressService.TryResolveCodecs("Unknown", "preset:max", out _), "An unknown media type is refused.");
        AssertTrue(ChdRecompressService.IsWorthKeeping(1000, 990), "Saving 1% keeps the copy.");
        AssertFalse(ChdRecompressService.IsWorthKeeping(46_751_401, 46_747_231), "A few kilobytes on a large file is not worth keeping.");
        AssertFalse(ChdRecompressService.IsWorthKeeping(1000, 1000), "The same size is not kept.");
        AssertFalse(ChdRecompressService.IsWorthKeeping(1000, 0), "An empty result is not kept.");

        string root = Path.Combine(Path.GetTempPath(), "hct-recompress-plan-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            Directory.CreateDirectory(Path.Combine(root, "out"));
            string source = Path.Combine(root, "src", "Game.chd");
            File.WriteAllBytes(source, [1]);

            // v2.0.1 refused the source folder and reported the file as failed.
            string src = Path.Combine(root, "src");
            string PlanBeside(string from, string folder)
            {
                AssertEqual(null, ChdRecompressService.PlanOutput(from, new("preset:max", false, folder), out string beside, out string besidePending), "The source folder is accepted.");
                AssertTrue(Path.GetDirectoryName(besidePending) == src && besidePending != beside, "The temporary file sits in the source folder under another name.");
                return Path.GetFileName(beside);
            }

            AssertEqual("Game (Recompressed).chd", PlanBeside(source, src), "Beside its source the new file gets the suffix.");
            AssertEqual("Game (Recompressed).chd", PlanBeside(source, src.ToUpperInvariant() + "\\"), "Case and a trailing separator do not hide that it is the same folder.");
            AssertEqual("Game (Recompressed).chd", PlanBeside(source, Path.Combine(root, "out", "..", "src")), "A relative spelling does not hide it either.");
            string first = Path.Combine(src, "Game (Recompressed).chd");
            File.WriteAllBytes(first, [3]);
            AssertEqual("Game (Recompressed) (2).chd", PlanBeside(source, src), "A taken name gets a number.");
            Directory.CreateDirectory(Path.Combine(src, "Game (Recompressed) (2).chd"));
            AssertEqual("Game (Recompressed) (3).chd", PlanBeside(source, src), "A folder with the name counts as taken.");
            AssertEqual("Game (Recompressed) (3).chd", PlanBeside(first, src), "The suffix is not added twice.");
            string disc = Path.Combine(src, "لعبة (Europe) (Disc 2).chd");
            File.WriteAllBytes(disc, [1]);
            AssertEqual("لعبة (Europe) (Disc 2) (Recompressed).chd", PlanBeside(disc, src), "The game's own name and tags stay.");

            AssertEqual(ChdRecompressService.BadFolderKey, ChdRecompressService.PlanOutput(source, new("preset:max", false, null), out _, out _), "A missing output folder is refused.");
            AssertEqual(null, ChdRecompressService.PlanOutput(source, new("preset:max", false, Path.Combine(root, "out")), out string final, out string pending), "Another folder is accepted.");
            AssertEqual(Path.Combine(root, "out", "Game.chd"), final, "The new file keeps the name.");
            AssertTrue(Path.GetDirectoryName(pending) == Path.Combine(root, "out") && pending.EndsWith(".chd", StringComparison.Ordinal) && pending != final, "The temporary file sits beside the final path under another name.");

            File.WriteAllBytes(final, [2]);
            AssertEqual(ChdRecompressService.ExistsKey, ChdRecompressService.PlanOutput(source, new("preset:max", false, Path.Combine(root, "out")), out _, out _), "An existing file is never overwritten.");
            AssertEqual(null, ChdRecompressService.PlanOutput(source, new("preset:max", true, null), out string replaceFinal, out string replacePending), "Replacing plans in the source folder.");
            AssertEqual(source, replaceFinal, "Replacing targets the source.");
            AssertEqual("chdman: disk error", ChdRecompressService.ErrorLine("Compressing, 12.0% complete... \rCompressing, 13.0% complete... \r\nchdman: disk error\r\n"), "The reason is the line that is not progress.");
            AssertEqual(Path.Combine(root, "src"), Path.GetDirectoryName(replacePending), "The temporary file is on the source's volume.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Real chdman: an uncompressed CHD is recompressed smaller with the same SHA-1; the no-gain, replace, exists and
    // not-a-CHD cases keep the user's files and leave no temporary files.
    private static void TestRecompressWithRealChdman()
    {
        string chdman = Path.Combine(AppContext.BaseDirectory, "Tools", "chdman.exe");
        if (!File.Exists(chdman))
        {
            throw new TestSkippedException("Bundled chdman is not available next to the test runner.");
        }

        string root = Path.Combine(Path.GetTempPath(), "hct-recompress-" + Guid.NewGuid().ToString("N"));
        try
        {
            string raw = Path.Combine(root, "raw");
            string src = Path.Combine(root, "src");
            string output = Path.Combine(root, "out");
            Directory.CreateDirectory(raw);
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(output);

            string cue = Path.Combine(raw, "Disc.cue");
            File.WriteAllBytes(Path.Combine(raw, "Disc.bin"), Enumerable.Range(0, 2352 * 400).Select(i => (byte)(i % 7 == 0 ? i % 251 : 0x22)).ToArray());
            File.WriteAllText(cue, "FILE \"Disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n");
            string cdChd = Path.Combine(src, "Disc.chd");
            ChdmanCliRunner.Result create = ChdmanCliRunner.ExecuteAsync(chdman, ["createcd", "-i", cue, "-o", cdChd, "-c", "none"], false, null, null).GetAwaiter().GetResult();
            AssertEqual(0, create.ExitCode, "Test setup: uncompressed createcd succeeded. " + create.StandardError);

            string iso = Path.Combine(raw, "Disc.iso");
            File.WriteAllBytes(iso, Enumerable.Range(0, 2048 * 600).Select(i => (byte)(i % 13 == 0 ? i % 241 : 0x33)).ToArray());
            string dvdChd = Path.Combine(src, "Dvd.chd");
            create = ChdmanCliRunner.ExecuteAsync(chdman, ["createdvd", "-i", iso, "-o", dvdChd, "-c", "none"], false, null, null).GetAwaiter().GetResult();
            AssertEqual(0, create.ExitCode, "Test setup: uncompressed createdvd succeeded. " + create.StandardError);

            var info = new ChdInfoService();
            var service = new ChdRecompressService(chdman, info, new ChdVerificationService());
            AssertEqual(string.Empty, info.ReadInfoAsync(chdman, cdChd).GetAwaiter().GetResult().Sha1, "Test setup: an uncompressed CHD stores no SHA-1.");
            long cdBefore = new FileInfo(cdChd).Length;

            RecompressResult saved = service.RecompressAsync(cdChd, new("preset:max", false, output), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.Saved, saved.Outcome, "The CD CHD is recompressed: " + saved.MessageKey);
            AssertTrue(saved.NewBytes > 0 && saved.NewBytes < cdBefore, "The new file is smaller.");
            AssertEqual(cdBefore, new FileInfo(cdChd).Length, "The source is untouched when not replacing.");
            ChdInfoResult savedInfo = info.ReadInfoAsync(chdman, saved.OutputPath!).GetAwaiter().GetResult();
            AssertTrue(savedInfo.Sha1.Length == 40, "The new file carries the SHA-1 chdman computed from the source data.");
            // A compressed source stores SHA-1 values; the copy must match them (a mismatch would fail before the size check).
            RecompressResult again = service.RecompressAsync(saved.OutputPath!, new("preset:fast", false, Path.Combine(root, "out2")), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertTrue(again.Outcome is RecompressOutcome.Saved or RecompressOutcome.NoGain, "A compressed CHD recompresses with matching SHA-1 values: " + again.MessageKey);
            if (again.Outcome == RecompressOutcome.Saved)
            {
                AssertEqual(savedInfo.Sha1, info.ReadInfoAsync(chdman, again.OutputPath!).GetAwaiter().GetResult().Sha1, "The second copy has the same SHA-1.");
            }
            AssertEqual("CD-ROM", savedInfo.MediaType, "The new file is still a CD CHD.");

            RecompressResult exists = service.RecompressAsync(cdChd, new("preset:max", false, output), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.SkippedExists, exists.Outcome, "An existing output is skipped.");

            RecompressResult noGain = service.RecompressAsync(saved.OutputPath!, new("preset:max", true, null), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.NoGain, noGain.Outcome, "Recompressing an already compressed file with the same codecs gains nothing.");
            AssertEqual(saved.NewBytes, new FileInfo(saved.OutputPath!).Length, "A file without gain is left as it was.");
            AssertTrue(noGain.NewBytes > 0 && noGain.Integrity == RecompressIntegrity.Matched, "The result without gain still tells the measured size and the check.");
            noGain = service.RecompressAsync(saved.OutputPath!, new("preset:max", true, null, KeepBelowMinimum: true), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.NoGain, noGain.Outcome, "Keeping small gains never applies to a replacement.");

            long dvdBefore = new FileInfo(dvdChd).Length;
            string isoSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(iso)));
            RecompressResult replaced = service.RecompressAsync(dvdChd, new("preset:fast", true, null), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.Replaced, replaced.Outcome, "The DVD CHD is replaced: " + replaced.MessageKey);
            AssertTrue(new FileInfo(dvdChd).Length < dvdBefore, "The replaced file is smaller.");
            AssertEqual(isoSha1, info.ReadInfoAsync(chdman, dvdChd).GetAwaiter().GetResult().DataSha1.ToUpperInvariant(), "The replaced file's data is the original ISO, byte for byte.");

            TestRecompressBesideSource(service, info, chdman, cdChd, dvdChd, root);

            string fake = Path.Combine(src, "Fake.chd");
            File.WriteAllBytes(fake, new byte[4096]);
            RecompressResult notChd = service.RecompressAsync(fake, new("preset:max", false, output), null, CancellationToken.None).GetAwaiter().GetResult();
            AssertEqual(RecompressOutcome.Failed, notChd.Outcome, "A file that is not a CHD fails.");
            AssertEqual(4096L, new FileInfo(fake).Length, "The failed source is untouched.");

            string[] leftovers = [.. Directory.EnumerateFiles(root, "*.recompress-*", SearchOption.AllDirectories), .. Directory.EnumerateFiles(root, "*.bak", SearchOption.AllDirectories)];
            AssertEqual(0, leftovers.Length, "No temporary or backup files are left: " + string.Join(", ", leftovers));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The owner's report: output folder = source folder, Replace off. Also the stages, the name race and the opt-in below 1%.
    private static void TestRecompressBesideSource(ChdRecompressService service, ChdInfoService info, string chdman, string cdChd, string dvdChd, string root)
    {
        string folder = Path.Combine(root, "مجلد واحد");
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "لعبة (Europe).chd");
        File.Copy(cdChd, source);
        byte[] before = File.ReadAllBytes(source);

        var stages = new List<RecompressStage>();
        int lastPercent = 0;
        RecompressResult beside = service.RecompressAsync(
            source,
            new("preset:max", false, folder),
            new InlineProgress<int>(value => lastPercent = value),
            CancellationToken.None,
            new InlineProgress<RecompressStage>(stages.Add)).GetAwaiter().GetResult();
        AssertEqual(RecompressOutcome.Saved, beside.Outcome, "Recompressing into the source folder works: " + beside.MessageKey + " " + beside.Detail);
        AssertEqual(Path.Combine(folder, "لعبة (Europe) (Recompressed).chd"), beside.OutputPath, "The new file is beside the source under its own name.");
        AssertTrue(before.AsSpan().SequenceEqual(File.ReadAllBytes(source)), "The source is unchanged, byte for byte.");
        AssertEqual(new FileInfo(beside.OutputPath!).Length, beside.NewBytes, "The reported size is the size on disk.");
        AssertEqual(RecompressIntegrity.Verified, beside.Integrity, "An uncompressed source has no checksum, and the result says so.");
        AssertTrue(beside.Elapsed > TimeSpan.Zero, "The time is measured.");
        AssertEqual("Reading,Compressing,Verifying,Comparing,Saving", string.Join(',', stages), "The stages are reported in order.");
        AssertTrue(lastPercent > 0, "The percent is reported.");

        // Already compressed with the same codecs: nothing to gain, so only the opt-in keeps it.
        RecompressResult refused = service.RecompressAsync(beside.OutputPath!, new("preset:max", false, folder), null, CancellationToken.None).GetAwaiter().GetResult();
        AssertEqual(RecompressOutcome.NoGain, refused.Outcome, "The 1% minimum still applies by default.");
        AssertEqual(2, Directory.GetFiles(folder).Length, "A file without gain is deleted.");
        RecompressResult kept = service.RecompressAsync(beside.OutputPath!, new("preset:max", false, folder, KeepBelowMinimum: true), null, CancellationToken.None).GetAwaiter().GetResult();
        AssertEqual(RecompressOutcome.KeptBelowMinimum, kept.Outcome, "The opt-in keeps it.");
        AssertEqual(Path.Combine(folder, "لعبة (Europe) (Recompressed) (2).chd"), kept.OutputPath, "It gets the next free name.");
        AssertEqual(RecompressIntegrity.Matched, kept.Integrity, "It is verified and matched before it is kept.");
        AssertEqual(info.ReadInfoAsync(chdman, beside.OutputPath!).GetAwaiter().GetResult().DataSha1, info.ReadInfoAsync(chdman, kept.OutputPath!).GetAwaiter().GetResult().DataSha1, "The data is the same.");

        // Another program takes the planned name just before the new file is saved.
        string dvd = Path.Combine(folder, "Dvd.chd");
        File.Copy(dvdChd, dvd);
        string taken = Path.Combine(folder, "Dvd (Recompressed).chd");
        RecompressResult raced = service.RecompressAsync(
            dvd,
            new("preset:max", false, folder, KeepBelowMinimum: true),
            null,
            CancellationToken.None,
            new InlineProgress<RecompressStage>(stage =>
            {
                if (stage == RecompressStage.Saving)
                {
                    File.WriteAllText(taken, "other");
                }
            })).GetAwaiter().GetResult();
        AssertEqual(Path.Combine(folder, "Dvd (Recompressed) (2).chd"), raced.OutputPath, "A name taken during the run is not overwritten.");
        AssertEqual("other", File.ReadAllText(taken), "The other program's file is untouched.");

        string blocked = Path.Combine(root, "a-file");
        File.WriteAllText(blocked, "x");
        RecompressResult badFolder = service.RecompressAsync(source, new("preset:max", false, Path.Combine(blocked, "out")), null, CancellationToken.None).GetAwaiter().GetResult();
        AssertEqual(ChdRecompressService.BadFolderKey, badFolder.MessageKey, "A folder that cannot be used is named as the reason.");
        AssertTrue(badFolder.Outcome == RecompressOutcome.Failed && badFolder.Detail.Length > 0, "It fails with the Windows reason.");

        using var cancelled = new CancellationTokenSource();
        RecompressResult stopped = service.RecompressAsync(
            source,
            new("preset:max", false, folder),
            null,
            cancelled.Token,
            new InlineProgress<RecompressStage>(stage =>
            {
                if (stage == RecompressStage.Verifying)
                {
                    cancelled.Cancel();
                }
            })).GetAwaiter().GetResult();
        AssertEqual(RecompressOutcome.Cancelled, stopped.Outcome, "Stopping during the check stops the file.");
        AssertEqual(6, Directory.GetFiles(folder).Length, "A stopped file leaves nothing behind: " + string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName)));
    }
}
