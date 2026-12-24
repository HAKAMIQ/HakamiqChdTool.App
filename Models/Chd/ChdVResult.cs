using System;

namespace HakamiqChdTool.App.Models.Chd;

public enum ChdVerificationStatus
{
    Valid,
    Invalid,
    Cancelled,
    ToolStartFailed,
    ToolExecutionFailed,

    /// <summary>chdman stopped making progress and was ended. This proves nothing about the file.</summary>
    Stalled,
}

public sealed class ChdVerificationResult
{
    public ChdVerificationStatus Status { get; init; }

    public bool IsSuccess { get; init; }

    public bool WasCancelled { get; init; }

    public int ExitCode { get; init; }

    public string CommandLine { get; init; } = string.Empty;

    public string Output { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public string LogPath { get; init; } = string.Empty;

    public TimeSpan Duration { get; init; }
}