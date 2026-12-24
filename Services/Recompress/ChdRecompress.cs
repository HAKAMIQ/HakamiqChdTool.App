using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services.Conversion;
using Serilog;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HakamiqChdTool.App.Services.Recompress;

public enum RecompressOutcome
{
    Saved = 0,
    Replaced = 1,
    NoGain = 2,
    SkippedExists = 3,
    Failed = 4,
    Cancelled = 5,

    /// <summary>Saved although it saves less than 1%, because the caller asked for it.</summary>
    KeptBelowMinimum = 6
}

public enum RecompressStage
{
    Reading = 0,
    Compressing = 1,
    Verifying = 2,
    Comparing = 3,
    Saving = 4
}

/// <summary>What is known about the data in the new file.</summary>
public enum RecompressIntegrity
{
    NotChecked = 0,
    VerifyFailed = 1,
    Mismatch = 2,

    /// <summary>Verified, and its SHA-1 values are the ones stored in the source.</summary>
    Matched = 3,

    /// <summary>Verified; the source is an uncompressed CHD that stores no SHA-1 values to compare with.</summary>
    Verified = 4
}

/// <param name="CompressionPreset"><c>preset:default|fast|balanced|max</c>, like the conversion setting.</param>
/// <param name="ReplaceOriginal">Replace the source after the new file is verified, has the same data and is smaller.</param>
/// <param name="OutputDirectory">Where new files go when <paramref name="ReplaceOriginal"/> is off. In the source's own folder
/// the new file gets another name; see <see cref="ChdRecompressService.RecompressedSuffix"/>.</param>
/// <param name="KeepBelowMinimum">Keep a verified new file even if it saves less than 1%. Never applies to a replacement.</param>
public sealed record RecompressOptions(string CompressionPreset, bool ReplaceOriginal, string? OutputDirectory, bool KeepBelowMinimum = false);

public sealed record RecompressResult(
    RecompressOutcome Outcome,
    string SourcePath,
    string? OutputPath,
    long OriginalBytes,
    long NewBytes,
    string MessageKey)
{
    public RecompressIntegrity Integrity { get; init; }

    public TimeSpan Elapsed { get; init; }

    /// <summary>The technical reason of a failure, from chdman or Windows; empty when there is none.</summary>
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// Recompresses an existing CHD with <c>chdman copy</c>. The new file is written beside its final path under
/// a temporary name, checked with <c>chdman verify</c>, and compared with the source by the SHA-1 values
/// chdman reports (overall and data). It is kept only if it saves at least 1%, unless the caller asks to keep it anyway.
/// The source is replaced only when the caller asks for it; otherwise the new file never overwrites an existing file.
/// In another folder it keeps the source's name; in the source's folder it gets " (Recompressed)" and, if needed, a number.
/// The source stays open for reading (no writers, no rename or delete) until the result is decided.
/// </summary>
internal sealed class ChdRecompressService
{
    public const string FailedKey = "LocRecompress_Failed";
    public const string NotChdKey = "LocRecompress_NotChd";
    public const string UnknownMediaKey = "LocRecompress_UnknownMedia";
    public const string BadFolderKey = "LocRecompress_BadFolder";
    public const string DiskFullKey = "LocRecompress_DiskFull";
    public const string ExistsKey = "LocRecompress_Exists";
    public const string VerifyFailedKey = "LocRecompress_VerifyFailed";
    public const string VerifyStalledKey = "LocRecompress_VerifyStalled";
    public const string HashMismatchKey = "LocRecompress_HashMismatch";
    public const string NoGainKey = "LocRecompress_NoGain";
    public const string SavedKey = "LocRecompress_Saved";
    public const string ReplacedKey = "LocRecompress_Replaced";
    public const string CancelledKey = "LocRecompress_Cancelled";
    public const string KeptBelowMinimumKey = "LocRecompress_KeptBelowMinimum";
    public const string KeptLargerKey = "LocRecompress_KeptLarger";
    public const string SourceBusyKey = "LocConversion_SourceNotStable";

    /// <summary>Marks a new file saved beside its source. Parentheses follow the tags game names already use.</summary>
    public const string RecompressedSuffix = " (Recompressed)";

    private const int MaxNameAttempts = 9_999;
    private const long DiskFullThresholdBytes = 16L * 1024 * 1024;

    private readonly string _chdmanPath;
    private readonly ChdInfoService _info;
    private readonly ChdVerificationService _verify;

    public ChdRecompressService(string chdmanPath, ChdInfoService info, ChdVerificationService verify)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chdmanPath);
        _chdmanPath = chdmanPath;
        _info = info ?? throw new ArgumentNullException(nameof(info));
        _verify = verify ?? throw new ArgumentNullException(nameof(verify));
    }

    /// <summary>CD and GD-ROM CHDs take CD codecs; DVD, hard-disk and raw CHDs take the general codecs.</summary>
    public static bool TryResolveCodecs(string mediaType, string compressionPreset, out string codecs)
    {
        codecs = string.Empty;
        bool isCd = string.Equals(mediaType, "CD-ROM", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "GD-ROM", StringComparison.OrdinalIgnoreCase);
        bool isOther = string.Equals(mediaType, "DVD-ROM", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "HD-ROM", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "Raw", StringComparison.OrdinalIgnoreCase);
        if (!isCd && !isOther)
        {
            return false;
        }

        ChdCompressionResolution resolution = ChdCompressionPresetResolver.ResolveWithTruth(compressionPreset, isCd);
        codecs = string.IsNullOrWhiteSpace(resolution.ResolvedCompression)
            ? (isCd ? ChdCompressionResolution.MameCreateCdDefaultCompression : "lzma,zlib,huff,flac")
            : resolution.ResolvedCompression;
        return true;
    }

    /// <summary>Plans the final and temporary paths. Returns a message key when the plan is refused.</summary>
    public static string? PlanOutput(string sourcePath, RecompressOptions options, out string finalPath, out string pendingPath)
    {
        ArgumentNullException.ThrowIfNull(options);
        string source = Path.GetFullPath(sourcePath);
        string sourceDirectory = Path.GetDirectoryName(source)!;
        string fileName = Path.GetFileName(source);
        finalPath = string.Empty;
        pendingPath = string.Empty;

        string targetDirectory;
        if (options.ReplaceOriginal)
        {
            targetDirectory = sourceDirectory;
            finalPath = source;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(options.OutputDirectory))
            {
                return BadFolderKey;
            }

            try
            {
                targetDirectory = Path.GetFullPath(options.OutputDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                return BadFolderKey;
            }

            if (IsSameDirectory(targetDirectory, sourceDirectory))
            {
                string? free = FindFreeName(sourceDirectory, fileName);
                if (free is null)
                {
                    return ExistsKey;
                }

                targetDirectory = sourceDirectory;
                finalPath = free;
            }
            else
            {
                finalPath = Path.Combine(targetDirectory, fileName);
                if (Path.Exists(finalPath))
                {
                    return ExistsKey;
                }
            }
        }

        pendingPath = Path.Combine(targetDirectory, $"{Path.GetFileNameWithoutExtension(fileName)}.recompress-{Guid.NewGuid().ToString("N")[..8]}.chd");
        return null;
    }

    private static bool IsSameDirectory(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>"Game (Recompressed).chd", then "Game (Recompressed) (2).chd" and so on. A source that already has the
    /// suffix does not get a second one.</summary>
    private static string? FindFreeName(string directory, string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        int suffix = name.LastIndexOf(RecompressedSuffix, StringComparison.OrdinalIgnoreCase);
        if (suffix > 0 && IsNumberTagOrEmpty(name.AsSpan(suffix + RecompressedSuffix.Length)))
        {
            name = name[..suffix];
        }

        for (int number = 1; number <= MaxNameAttempts; number++)
        {
            string candidate = Path.Combine(directory, $"{name}{RecompressedSuffix}{(number == 1 ? string.Empty : $" ({number})")}.chd");
            if (!Path.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsNumberTagOrEmpty(ReadOnlySpan<char> tail) =>
        tail.IsEmpty
        || (tail.Length > 3 && tail.StartsWith(" (") && tail[^1] == ')' && !tail[2..^1].ContainsAnyExceptInRange('0', '9'));

    /// <param name="progress">Percent of the current stage.</param>
    /// <param name="stages">The stage that starts now; the percent starts again with it.</param>
    public async Task<RecompressResult> RecompressAsync(
        string sourcePath,
        RecompressOptions options,
        IProgress<int>? progress,
        CancellationToken cancellationToken,
        IProgress<RecompressStage>? stages = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(options);
        string source = Path.GetFullPath(sourcePath);
        long originalBytes = TryGetLength(source);
        var stopwatch = Stopwatch.StartNew();
        var integrity = RecompressIntegrity.NotChecked;

        RecompressResult Result(RecompressOutcome outcome, string key, string? output = null, long newBytes = 0, string detail = "") =>
            new(outcome, source, output, originalBytes, newBytes, key) { Integrity = integrity, Elapsed = stopwatch.Elapsed, Detail = detail };

        if (!string.Equals(Path.GetExtension(source), ".chd", StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
        {
            return Result(RecompressOutcome.Failed, NotChdKey);
        }

        string? planError = PlanOutput(source, options, out string finalPath, out string pendingPath);
        if (planError is not null)
        {
            return Result(planError == ExistsKey ? RecompressOutcome.SkippedExists : RecompressOutcome.Failed, planError);
        }

        if (!SourceFileLease.TryAcquire([source], out SourceFileLease? lease, out _) || lease is null)
        {
            return Result(RecompressOutcome.Failed, SourceBusyKey);
        }

        bool keepPending = false;
        try
        {
            stages?.Report(RecompressStage.Reading);
            ConversionPathValidator.ThrowIfUnsafeForChdman(source, nameof(sourcePath));
            ConversionPathValidator.ThrowIfUnsafeForChdman(pendingPath, nameof(options));

            ChdInfoResult sourceInfo = await _info
                .ReadInfoAsync(_chdmanPath, source, cancellationToken: cancellationToken, callerHoldsExclusiveFileLease: true)
                .ConfigureAwait(false);
            if (sourceInfo.WasCancelled)
            {
                return Result(RecompressOutcome.Cancelled, CancelledKey);
            }

            if (!sourceInfo.IsSuccess)
            {
                return Result(RecompressOutcome.Failed, NotChdKey);
            }

            if (!TryResolveCodecs(sourceInfo.MediaType, options.CompressionPreset, out string codecs))
            {
                return Result(RecompressOutcome.Failed, UnknownMediaKey);
            }

            string? folderError = TryPrepareFolder(pendingPath);
            if (folderError is not null)
            {
                return Result(RecompressOutcome.Failed, BadFolderKey, detail: folderError);
            }

            stages?.Report(RecompressStage.Compressing);
            ChdmanCliRunner.Result copy = await ChdmanCliRunner.ExecuteAsync(
                    _chdmanPath,
                    ["copy", "-i", source, "-o", pendingPath, "-c", codecs],
                    parseProgressPercent: true,
                    progress,
                    onProcessStarted: null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (copy.WasCancelled || cancellationToken.IsCancellationRequested)
            {
                return Result(RecompressOutcome.Cancelled, CancelledKey);
            }

            if (copy.ExitCode != 0 || !File.Exists(pendingPath))
            {
                Log.Warning("chdman copy failed for {Source}: exit {ExitCode}. {Error}", source, copy.ExitCode, copy.StandardError);
                return Result(RecompressOutcome.Failed, IsDiskFull(pendingPath) ? DiskFullKey : FailedKey, detail: ErrorLine(copy.StandardError));
            }

            stages?.Report(RecompressStage.Verifying);
            ChdVerificationResult verify = await _verify
                .VerifyAsync(_chdmanPath, pendingPath, progress, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (verify.WasCancelled)
            {
                return Result(RecompressOutcome.Cancelled, CancelledKey);
            }

            if (verify.Status == ChdVerificationStatus.Stalled)
            {
                return Result(RecompressOutcome.Failed, VerifyStalledKey);
            }

            if (!verify.IsSuccess)
            {
                integrity = RecompressIntegrity.VerifyFailed;
                return Result(RecompressOutcome.Failed, VerifyFailedKey);
            }

            stages?.Report(RecompressStage.Comparing);
            ChdInfoResult newInfo = await _info
                .ReadInfoAsync(_chdmanPath, pendingPath, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (newInfo.WasCancelled)
            {
                return Result(RecompressOutcome.Cancelled, CancelledKey);
            }

            // A compressed source stores its SHA-1 values and the new file must match them. An uncompressed source
            // stores none; then chdman computed the new file's values from the source data during the copy, and
            // the verify above proved the new file decodes to them.
            bool sourceHasHashes = !string.IsNullOrWhiteSpace(sourceInfo.Sha1);
            if (!newInfo.IsSuccess
                || string.IsNullOrWhiteSpace(newInfo.Sha1)
                || (sourceHasHashes && !string.Equals(newInfo.Sha1, sourceInfo.Sha1, StringComparison.OrdinalIgnoreCase))
                || (sourceHasHashes && !string.Equals(newInfo.DataSha1, sourceInfo.DataSha1, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Warning("Recompressed CHD does not match its source: {Source}", source);
                integrity = RecompressIntegrity.Mismatch;
                return Result(RecompressOutcome.Failed, HashMismatchKey);
            }

            integrity = sourceHasHashes ? RecompressIntegrity.Matched : RecompressIntegrity.Verified;
            long newBytes = TryGetLength(pendingPath);
            bool worthKeeping = IsWorthKeeping(originalBytes, newBytes);
            if (!worthKeeping && (options.ReplaceOriginal || !options.KeepBelowMinimum || newBytes <= 0))
            {
                return Result(RecompressOutcome.NoGain, NoGainKey, newBytes: newBytes);
            }

            stages?.Report(RecompressStage.Saving);
            if (!options.ReplaceOriginal)
            {
                // Another program may have taken the name during the run; plan again rather than overwrite.
                if (Path.Exists(finalPath) && PlanOutput(source, options, out finalPath, out _) is string nameError)
                {
                    return Result(RecompressOutcome.SkippedExists, nameError, newBytes: newBytes);
                }

                File.Move(pendingPath, finalPath, overwrite: false);
                keepPending = true;
                return worthKeeping
                    ? Result(RecompressOutcome.Saved, SavedKey, finalPath, newBytes)
                    : Result(RecompressOutcome.KeptBelowMinimum, newBytes < originalBytes ? KeptBelowMinimumKey : KeptLargerKey, finalPath, newBytes);
            }

            // The lease must close before the source can be replaced. File.Replace swaps the files in one step
            // and keeps the old file as a backup until the swap has succeeded.
            lease.Dispose();
            string backupPath = pendingPath + ".bak";
            File.Replace(pendingPath, source, backupPath, ignoreMetadataErrors: true);
            keepPending = true;
            TryDelete(backupPath);
            return Result(RecompressOutcome.Replaced, ReplacedKey, source, newBytes);
        }
        catch (OperationCanceledException)
        {
            return Result(RecompressOutcome.Cancelled, CancelledKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            Log.Warning(ex, "Recompressing {Source} failed.", source);
            return Result(RecompressOutcome.Failed, FailedKey, detail: ex.Message);
        }
        finally
        {
            lease.Dispose();
            if (!keepPending)
            {
                TryDelete(pendingPath);
            }
        }
    }

    /// <summary>A copy is kept only when it saves at least 1%; files already made with strong compression
    /// usually gain a few kilobytes, which is not worth a second file or a replacement.</summary>
    public static bool IsWorthKeeping(long originalBytes, long newBytes) =>
        newBytes > 0 && originalBytes > 0 && newBytes <= originalBytes - Math.Max(1, originalBytes / 100);

    /// <summary>Creates the folder and proves a file can be written there. Returns the reason when it cannot.</summary>
    private static string? TryPrepareFolder(string pendingPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pendingPath)!);
            using var probe = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warning(ex, "The recompress output folder cannot be used.");
            return ex.Message;
        }
    }

    private static bool IsDiskFull(string pendingPath)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(pendingPath)!).AvailableFreeSpace < DiskFullThresholdBytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The last line chdman wrote that is not a progress line.</summary>
    internal static string ErrorLine(string standardError) =>
        (standardError ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(line => !line.Contains("% complete", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;

    private static long TryGetLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Could not delete temporary recompress file {Path}.", path);
        }
    }
}
