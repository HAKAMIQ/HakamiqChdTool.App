using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services.Configuration;
using HakamiqChdTool.App.Services.ExternalTools;
using System;
using System.Diagnostics;
using System.IO;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Closing the job is what Windows does when the app ends in any way, including a crash or a forced close.
    private static void TestExternalToolsEndWithTheApp()
    {
        string ping = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "PING.EXE");
        using ChildProcessJob job = ChildProcessJob.TryCreate() ?? throw new InvalidOperationException("The job for external tools could not be created.");
        using Process tool = Process.Start(new ProcessStartInfo(ping, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            AssertTrue(job.TryAssign(tool), "A running tool joins the job.");
            AssertFalse(tool.WaitForExit(300), "Joining the job does not stop the tool.");
            job.Dispose();
            AssertTrue(tool.WaitForExit(5000), "The tool ends when the job closes.");
        }
        finally
        {
            if (!tool.HasExited)
            {
                tool.Kill();
            }
        }
    }

    private static void TestUnreadableSettingsAreKept(string workDirectory)
    {
        string root = Path.Combine(workDirectory, "unreadable-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string config = Path.Combine(root, "config.json");
        string kept = config + ".unreadable";
        const string damaged = "{ \"Theme\": \"Dark\", \"CustomOutputRoot\": ";
        File.WriteAllText(config, damaged);

        using (var service = new AppSettingsService(config))
        {
            AppSettings settings = service.Load();
            AssertFalse(File.Exists(kept), "Loading alone changes nothing on disk.");
            service.Save(settings);
            AssertEqual(damaged, File.ReadAllText(kept), "The damaged settings file is kept as it was.");
            File.Delete(kept);
            service.Save(settings);
            AssertFalse(File.Exists(kept), "Later saves of good settings keep no copy.");
        }

        using (var service = new AppSettingsService(config))
        {
            service.Save(service.Load());
            AssertFalse(File.Exists(kept), "Readable settings are never copied.");
        }

        Directory.Delete(root, recursive: true);
    }
}
