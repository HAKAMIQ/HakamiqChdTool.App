namespace HakamiqChdTool.App.Core.Workflow;

internal sealed record WorkflowPreparedInput(
    string SourcePath,
    string RequestedAction,
    string DetectedPlatform,
    string? TempDirectoryToCleanup,
    double LastProgressPercent,
    string? LastOutputPath,
    string? LastLogPath)
{
    /// <summary>The source archive has files that are not part of the converted image.</summary>
    public bool ArchiveHasOtherFiles { get; init; }
}
