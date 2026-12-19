using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Core.Workflow.Paths;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using System;
using System.IO;
using System.Linq;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // After a crash the next start must find the unfinished job beside the output folder, and only that.
    private static void TestStartupScanFindsCrashedJob(string workDirectory)
    {
        string output = Path.Combine(workDirectory, "crashed-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(output, PendingWorkspacePathPolicy.WorkspaceDirectoryName, PendingWorkspacePathPolicy.WorkspaceOperationsDirectoryName);
        string job = Path.Combine(root, "Operation_20260101000000000_Sample_000000000000");
        string unmarked = Path.Combine(root, "Operation_user_folder");
        Directory.CreateDirectory(job);
        Directory.CreateDirectory(unmarked);
        File.WriteAllText(Path.Combine(job, "output.chd"), "partial");
        File.WriteAllText(Path.Combine(unmarked, "note.txt"), "user data");
        PendingWorkspacePathPolicy.WriteJobMarker(job);

        bool Finds(string path) => new OrphanedWorkItemScanner(AppSettings.CreateSafeDefaults())
        {
            OwnActiveWorkflows = ActiveWorkflowRegistry.ActiveCount,
            IgnoreOtherProcesses = true
        }.ScanAtStartup().Items.Any(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));

        byte[]? before = File.Exists(PendingWorkspaceHistory.FilePath) ? File.ReadAllBytes(PendingWorkspaceHistory.FilePath) : null;
        try
        {
            Directory.SetLastWriteTimeUtc(job, DateTime.UtcNow.AddHours(-1));
            Directory.SetLastWriteTimeUtc(unmarked, DateTime.UtcNow.AddHours(-1));
            AssertFalse(Finds(job), "Precondition: an unknown output folder is not searched.");
            PendingWorkspaceHistory.Remember(root);
            PendingWorkspaceHistory.Remember(root);
            AssertEqual(1, PendingWorkspaceHistory.Load().Count(known => string.Equals(known, root, StringComparison.OrdinalIgnoreCase)), "A folder is remembered once.");
            AssertTrue(Finds(job), "The unfinished job is offered for cleanup.");
            AssertFalse(Finds(unmarked), "A folder without the app's marker is never offered.");
            Directory.SetLastWriteTimeUtc(job, DateTime.UtcNow);
            AssertFalse(Finds(job), "A job that may still be running is left alone.");

            PendingWorkspaceHistory.Remember(output);
            AssertFalse(PendingWorkspaceHistory.Load().Contains(output, StringComparer.OrdinalIgnoreCase), "Only app workspace folders are returned.");
        }
        finally
        {
            if (before is null) { File.Delete(PendingWorkspaceHistory.FilePath); } else { File.WriteAllBytes(PendingWorkspaceHistory.FilePath, before); }
            Directory.Delete(output, recursive: true);
        }
    }
}
