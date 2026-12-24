using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services.Conversion;
using HakamiqChdTool.App.Services.Recompress;
using HakamiqChdTool.App.Services.Xbox;
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace HakamiqChdTool.App.Services;

/// <summary>
/// Turns the result of each operation into one <see cref="OperationResult"/>. It is created before the operation starts,
/// because the source can be gone when it ends.
/// </summary>
internal sealed class OperationMeasure
{
    private readonly OperationKind _kind;
    private readonly string _sourcePath;
    private readonly long _sourceBytes;
    private readonly string _sourceSha1;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly long _started = Stopwatch.GetTimestamp();

    private OperationMeasure(OperationKind kind, string sourcePath)
    {
        _kind = kind;
        _sourcePath = sourcePath;
        _sourceBytes = MeasureBytes(sourcePath);
        _sourceSha1 = ReadChdSha1(sourcePath);
    }

    public static OperationMeasure Start(OperationKind kind, string sourcePath) => new(kind, sourcePath);

    /// <param name="verified">chdman verify was part of the operation.</param>
    public OperationResult Finish(WorkflowExecutionResult result, bool verified)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool succeeded = result.Outcome == WorkflowExecutionOutcome.Success;
        string output = _kind == OperationKind.Verify || !succeeded ? string.Empty : result.OutputPath ?? string.Empty;
        return Create(
            result.Outcome switch
            {
                WorkflowExecutionOutcome.Success => OperationStatus.Succeeded,
                WorkflowExecutionOutcome.Skipped => OperationStatus.Skipped,
                WorkflowExecutionOutcome.Cancelled => OperationStatus.Stopped,
                _ => OperationStatus.Failed
            },
            result.StatusDetail) with
        {
            OutputPath = output,
            OutputBytes = MeasureBytes(output),
            Integrity = result.TerminalFailureKind == QueueItemFailureKind.FailedVerify && result.StatusDetail != ChdVerificationService.StalledMessageKey
                ? OperationIntegrity.CheckFailed
                : !succeeded ? OperationIntegrity.NotChecked
                : result.SourceDeletionProofVerified ? OperationIntegrity.MatchesSource
                : result.StatusDetail == ConversionProof.SourceKeptKey(SourceProofState.Different) ? OperationIntegrity.Different
                : verified ? OperationIntegrity.Verified
                : OperationIntegrity.NotChecked,
            Sha1 = !succeeded ? string.Empty : _kind == OperationKind.Convert ? ReadChdSha1(output) : _sourceSha1
        };
    }

    public OperationResult Finish(RecompressResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        string output = result.OutputPath ?? string.Empty;
        return Create(
            result.Outcome switch
            {
                RecompressOutcome.Saved or RecompressOutcome.Replaced or RecompressOutcome.KeptBelowMinimum => OperationStatus.Succeeded,
                RecompressOutcome.NoGain or RecompressOutcome.SkippedExists => OperationStatus.Skipped,
                RecompressOutcome.Cancelled => OperationStatus.Stopped,
                _ => OperationStatus.Failed
            },
            result.MessageKey) with
        {
            Detail = result.Detail,
            OutputPath = output,
            SourceBytes = result.OriginalBytes,
            OutputBytes = output.Length == 0 ? 0 : result.NewBytes,
            Integrity = result.Integrity switch
            {
                RecompressIntegrity.VerifyFailed => OperationIntegrity.CheckFailed,
                RecompressIntegrity.Mismatch => OperationIntegrity.Different,
                RecompressIntegrity.Matched => OperationIntegrity.MatchesSource,
                RecompressIntegrity.Verified => OperationIntegrity.Verified,
                _ => OperationIntegrity.NotChecked
            },
            Sha1 = ReadChdSha1(output)
        };
    }

    /// <summary>A finished Xbox conversion was compared with its source; see <see cref="XboxConvertService"/>.</summary>
    public OperationResult Finish(XboxConvertResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool done = result.Outcome == XboxConvertOutcome.Done;
        return Create(
            result.Outcome switch
            {
                XboxConvertOutcome.Done => OperationStatus.Succeeded,
                XboxConvertOutcome.Skipped => OperationStatus.Skipped,
                XboxConvertOutcome.Cancelled => OperationStatus.Stopped,
                _ => OperationStatus.Failed
            },
            result.MessageKey) with
        {
            OutputPath = done ? result.OutputPath ?? string.Empty : string.Empty,
            SourceBytes = result.SourceBytes > 0 ? result.SourceBytes : _sourceBytes,
            OutputBytes = done ? result.OutputBytes : 0,
            Integrity = done ? OperationIntegrity.Verified
                : result.MessageKey == XboxConvertService.CheckFailedKey ? OperationIntegrity.CheckFailed
                : OperationIntegrity.NotChecked
        };
    }

    private OperationResult Create(OperationStatus status, string? reason) => new()
    {
        Kind = _kind,
        Status = status,
        Reason = reason ?? string.Empty,
        SourcePath = _sourcePath,
        SourceBytes = _sourceBytes,
        StartedAt = _startedAt,
        Elapsed = Stopwatch.GetElapsedTime(_started)
    };

    /// <summary>The file and, for a CUE, GDI or similar, the files it names.</summary>
    private static long MeasureBytes(string path)
    {
        try
        {
            return File.Exists(path) ? SourceDependencySet.Resolve(path).Sum(static file => new FileInfo(file).Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    // CHD v5 header: tag, header length, version, ... SHA-1 of data and metadata at offset 84.
    internal static string ReadChdSha1(string path)
    {
        try
        {
            if (!string.Equals(Path.GetExtension(path), ".chd", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                return string.Empty;
            }

            Span<byte> header = stackalloc byte[104];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.ReadExactly(header);
            ReadOnlySpan<byte> sha1 = header[84..];
            return header[..8].SequenceEqual("MComprHD"u8)
                && BinaryPrimitives.ReadInt32BigEndian(header[12..]) == 5
                && sha1.ContainsAnyExcept((byte)0)
                    ? Convert.ToHexStringLower(sha1)
                    : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return string.Empty;
        }
    }
}
