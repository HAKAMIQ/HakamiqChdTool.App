using System;
using System.Collections.Generic;

namespace HakamiqChdTool.App.Models;

public enum OperationKind
{
    Convert = 0,
    Verify = 1,
    Extract = 2,
    Recompress = 3,
    Xbox = 4
}

public enum OperationStatus
{
    Succeeded = 0,
    Skipped = 1,
    Failed = 2,
    Stopped = 3
}

/// <summary>What the operation proved about the data in its result.</summary>
public enum OperationIntegrity
{
    NotChecked = 0,

    /// <summary>The CHD failed its own check.</summary>
    CheckFailed = 1,

    /// <summary>The result was compared with the source and differs.</summary>
    Different = 2,

    /// <summary>The CHD passed its own check; it was not compared with the source.</summary>
    Verified = 3,

    /// <summary>The data was compared with the source and is the same.</summary>
    MatchesSource = 4
}

/// <summary>One finished operation, whatever produced it: the queue, the Recompress window or the Xbox window.</summary>
public sealed record OperationResult
{
    public required OperationKind Kind { get; init; }

    public required OperationStatus Status { get; init; }

    /// <summary>A text resource key, or text as the operation reported it.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>The technical line from the tool or Windows, when there is one.</summary>
    public string Detail { get; init; } = string.Empty;

    public required string SourcePath { get; init; }

    public string OutputPath { get; init; } = string.Empty;

    /// <summary>All files of the source or the result; 0 when unknown.</summary>
    public long SourceBytes { get; init; }

    public long OutputBytes { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public TimeSpan Elapsed { get; init; }

    public OperationIntegrity Integrity { get; init; }

    /// <summary>The SHA-1 stored in the CHD that was made or read; empty when there is none.</summary>
    public string Sha1 { get; init; } = string.Empty;

    /// <summary>Operations started together have the same value.</summary>
    public Guid RunId { get; init; }
}

/// <summary>One item of a run that is about to start.</summary>
public sealed record OperationRunItem(Guid Id, OperationKind Kind, string SourcePath);

/// <summary>Receives a queue run: its items, each finished one, and its end.</summary>
public interface IOperationRecorder
{
    void BeginRun(IReadOnlyList<OperationRunItem> items);

    void Finished(Guid itemId, OperationResult? result);

    void EndRun();
}
