using HakamiqChdTool.App.Core.Workflow.Paths;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HakamiqChdTool.App.Services;

/// <summary>
/// Remembers where job folders were created. They sit beside the output folder, so after a crash the next start has no
/// queue to tell it where to look and unfinished output of several gigabytes would stay there unnoticed. This only tells
/// the startup scan where to look: the folder name, the ownership marker, the age and the user's answer still decide.
/// </summary>
internal static class PendingWorkspaceHistory
{
    private const int MaxRoots = 50;
    private const long MaxFileBytes = 256 * 1024;

    private static readonly object Sync = new();

    internal static string FilePath => Path.Combine(AppPaths.ActiveDataRoot, "workspaces.txt");

    public static void Remember(string workspaceRoot)
    {
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
            if (!IsLocal(root))
            {
                return;
            }

            lock (Sync)
            {
                List<string> roots = Read();
                if (roots.Count > 0 && string.Equals(roots[^1], root, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                roots.RemoveAll(known => string.Equals(known, root, StringComparison.OrdinalIgnoreCase));
                roots.Add(root);
                string staged = FilePath + ".tmp";
                File.WriteAllLines(staged, roots.TakeLast(MaxRoots));
                File.Move(staged, FilePath, overwrite: true);
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Debug(ex, "Could not remember the pending workspace folder.");
        }
    }

    /// <summary>The remembered folders that still exist and still have the shape of an app workspace.</summary>
    public static IReadOnlyList<string> Load()
    {
        try
        {
            lock (Sync)
            {
                return [.. Read().Where(static root => IsLocal(root)
                    && PendingWorkspacePathPolicy.IsKnownWorkspaceRoot(root, settings: null)
                    && Directory.Exists(root))];
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Debug(ex, "Could not read the remembered pending workspace folders.");
            return [];
        }
    }

    private static List<string> Read()
    {
        var info = new FileInfo(FilePath);
        return info.Exists && info.Length <= MaxFileBytes
            ? [.. File.ReadAllLines(FilePath).Where(static line => Path.IsPathFullyQualified(line))]
            : [];
    }

    // Startup must not wait for a network location that is offline.
    private static bool IsLocal(string path)
    {
        string? drive = Path.GetPathRoot(path);
        return drive is { Length: 3 } && new DriveInfo(drive).DriveType is (DriveType.Fixed or DriveType.Removable);
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException;
}
