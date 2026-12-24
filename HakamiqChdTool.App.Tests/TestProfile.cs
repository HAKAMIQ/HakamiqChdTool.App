using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HakamiqChdTool.App.Services;

namespace HakamiqChdTool.App.Tests;

/// <summary>
/// Every run of this program uses its own empty user profile. The app keeps its settings, logs and database in the
/// profile, so a test that ran in the profile of the person at the computer would change that person's data.
/// </summary>
internal static class TestProfile
{
    /// <summary>Holds the root of the test profile. The processes that a test starts inherit it.</summary>
    internal const string RootVariable = "HAKAMIQ_CHD_TEST_PROFILE";

    /// <summary>True when the settings and temporary folders that Windows gives this process are in the test profile.</summary>
    internal static bool IsActive
    {
        get
        {
            string? root = Environment.GetEnvironmentVariable(RootVariable);
            return !string.IsNullOrWhiteSpace(root)
                && IsUnder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), root)
                && IsUnder(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), root)
                && IsUnder(Path.GetTempPath(), root);
        }
    }

    /// <summary>Runs this program again inside a new profile, which is removed when the run ends.</summary>
    internal static int RunInNewProfile(string[] args)
    {
        if (Environment.GetEnvironmentVariable(RootVariable) is { Length: > 0 } broken)
        {
            Console.Error.WriteLine("The test profile is not in use although it is set: " + broken + ". No test was run.");
            return 2;
        }

        string root = Path.Combine(Path.GetTempPath(), "hqt-" + Guid.NewGuid().ToString("N")[..12]);
        string local = Path.Combine(root, "AppData", "Local");
        string roaming = Path.Combine(root, "AppData", "Roaming");
        string temp = Path.Combine(local, "Temp");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(roaming);

        try
        {
            ProcessStartInfo start = CreateSelfStart(args);
            start.Environment[RootVariable] = root;
            start.Environment["USERPROFILE"] = root;
            start.Environment["LOCALAPPDATA"] = local;
            start.Environment["APPDATA"] = roaming;
            start.Environment["TEMP"] = temp;
            start.Environment["TMP"] = temp;

            using Process child = Process.Start(start)
                ?? throw new InvalidOperationException("The test run could not be started in its own profile.");
            child.WaitForExit();
            return child.ExitCode;
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("The test profile was not removed: " + root + ". " + ex.Message);
            }
        }
    }

    internal static ProcessStartInfo CreateSelfStart(string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? "dotnet") { UseShellExecute = false };
        string testAssembly = typeof(TestProfile).Assembly.Location;
        if (!string.Equals(Path.GetFileNameWithoutExtension(start.FileName), Path.GetFileNameWithoutExtension(testAssembly), StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(testAssembly);
        }

        foreach (string argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    internal static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return (Path.GetFullPath(path) + Path.DirectorySeparatorChar).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }
}

internal static partial class Program
{
    /// <summary>Writes one settings file the way the app does and says where it went.</summary>
    private static int RunProfileProbe()
    {
        File.WriteAllText(AppPaths.ConfigFilePath, "{}");
        Console.WriteLine("CONFIG=" + AppPaths.ConfigFilePath);
        return 0;
    }

    private static void TestRunnerNeverUsesTheProfileOfTheUser(string workDirectory)
    {
        AssertTrue(TestProfile.IsActive, "The tests do not run in their own profile.");
        string root = Environment.GetEnvironmentVariable(TestProfile.RootVariable)!;
        AssertTrue(TestProfile.IsUnder(AppPaths.ConfigFilePath, root), "The settings file is outside the test profile: " + AppPaths.ConfigFilePath);
        AssertTrue(TestProfile.IsUnder(AppPaths.LogsDirectory, root), "The logs are outside the test profile: " + AppPaths.LogsDirectory);

        // Started by hand, without any script: the profile of the user must stay as it was.
        string user = Path.Combine(workDirectory, "user-profile");
        string settings = Path.Combine(user, "AppData", "Local", "HakamiqChdTool", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        Directory.CreateDirectory(Path.Combine(user, "AppData", "Local", "Temp"));
        Directory.CreateDirectory(Path.Combine(user, "AppData", "Roaming"));
        File.WriteAllText(settings, "{\"mine\":true}");

        ProcessStartInfo start = TestProfile.CreateSelfStart(["--profile-probe"]);
        start.RedirectStandardOutput = true;
        start.CreateNoWindow = true;
        start.Environment.Remove(TestProfile.RootVariable);
        start.Environment["USERPROFILE"] = user;
        start.Environment["LOCALAPPDATA"] = Path.Combine(user, "AppData", "Local");
        start.Environment["APPDATA"] = Path.Combine(user, "AppData", "Roaming");
        start.Environment["TEMP"] = start.Environment["TMP"] = Path.Combine(user, "AppData", "Local", "Temp");

        using Process probe = Process.Start(start) ?? throw new InvalidOperationException("The profile probe did not start.");
        string output = probe.StandardOutput.ReadToEnd();
        probe.WaitForExit();

        AssertEqual(0, probe.ExitCode, "The profile probe failed: " + output);
        AssertEqual("{\"mine\":true}", File.ReadAllText(settings), "A run without a script changed the settings of the user.");
        string[] files = [.. Directory.EnumerateFiles(user, "*", SearchOption.AllDirectories)];
        AssertTrue(files.SequenceEqual([settings]), "A run without a script left files in the profile of the user: " + string.Join(", ", files));
        AssertTrue(output.Contains("CONFIG=", StringComparison.Ordinal), "The profile probe did not write its settings file: " + output);

        // A profile that is named but not in use must stop the run instead of falling back to the user.
        start.Environment[TestProfile.RootVariable] = Path.Combine(workDirectory, "somewhere-else");
        start.RedirectStandardError = true;
        using Process refused = Process.Start(start) ?? throw new InvalidOperationException("The profile probe did not start.");
        refused.StandardOutput.ReadToEnd();
        refused.WaitForExit();
        AssertEqual(2, refused.ExitCode, "A run with an unused test profile was not refused.");
        AssertEqual("{\"mine\":true}", File.ReadAllText(settings), "A refused run changed the settings of the user.");
    }
}
