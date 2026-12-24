using HakamiqChdTool.App.Models;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HakamiqChdTool.App.Services;

/// <summary>
/// Finished operations, kept on this computer only: one JSON line each in <c>history.jsonl</c>, oldest first. A line is
/// flushed to the disk when its operation ends, so a crash loses at most the operation that was running, and a line cut
/// off by a crash is ignored. The oldest lines go when they are older than the chosen number of days or over
/// <see cref="MaxEntries"/>. While a queue run is active, <c>runs\*.jsonl</c> lists its items; the file is deleted when
/// the run ends, so one that nobody holds open belongs to a run that was interrupted. Turned off, nothing is written.
/// </summary>
internal sealed class OperationHistory : IOperationRecorder, IDisposable
{
    public const int MaxEntries = 10_000;
    public const int DefaultRetentionDays = 90;

    private const long TrimAboveBytes = 12L * 1024 * 1024;

    private readonly object _sync = new();
    private readonly Func<string> _directory;
    private readonly Func<bool> _isEnabled;
    private readonly Func<int> _retentionDays;
    private FileStream? _run;
    private Guid _runId;

    public OperationHistory(Func<string> directory, Func<bool> isEnabled, Func<int> retentionDays)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _retentionDays = retentionDays ?? throw new ArgumentNullException(nameof(retentionDays));
    }

    /// <summary>The history of the running app; null in tests, which then record nothing.</summary>
    public static OperationHistory? Current { get; set; }

    /// <summary>Raised after the stored operations changed, on the thread that changed them.</summary>
    public event Action? Changed;

    internal string FilePath => Path.Combine(_directory(), "history.jsonl");

    private string RunsDirectory => Path.Combine(_directory(), "runs");

    public void Append(OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!_isEnabled())
        {
            return;
        }

        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(_directory());
                using (var file = new FileStream(FilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
                {
                    // A crash can leave a cut line; the next one must not be glued to it.
                    bool cut = file.Length > 0 && file.Seek(-1, SeekOrigin.End) >= 0 && file.ReadByte() != '\n';
                    file.Seek(0, SeekOrigin.End);
                    WriteLine(file, (cut ? "\n" : string.Empty) + JsonSerializer.Serialize(result, OperationHistoryJson.Default.OperationResult));
                }

                if (new FileInfo(FilePath).Length > TrimAboveBytes)
                {
                    TrimCore();
                }
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Warning(ex, "The operation could not be added to the history.");
        }

        Changed?.Invoke();
    }

    /// <summary>Newest first, without the ones that are past the retention.</summary>
    public IReadOnlyList<OperationResult> Load()
    {
        try
        {
            lock (_sync)
            {
                return [.. Keep(ReadAll()).Reverse()];
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Warning(ex, "The operation history could not be read.");
            return [];
        }
    }

    /// <summary>Removes the oldest operations when they are past the retention or over the limit.</summary>
    public void Trim()
    {
        try
        {
            lock (_sync)
            {
                TrimCore();
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Warning(ex, "The operation history could not be shortened.");
        }
    }

    /// <summary>Deletes every stored operation. Files the operations made are not touched.</summary>
    public bool Clear()
    {
        bool cleared = true;
        try
        {
            lock (_sync)
            {
                File.Delete(FilePath);
            }
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Warning(ex, "The operation history could not be cleared.");
            cleared = false;
        }

        Changed?.Invoke();
        return cleared;
    }

    public void BeginRun(IReadOnlyList<OperationRunItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_sync)
        {
            _runId = Guid.NewGuid();
            CloseRun();
            if (!_isEnabled())
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(RunsDirectory);
                _run = new FileStream(Path.Combine(RunsDirectory, _runId.ToString("N") + ".jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                WriteLine(_run, string.Join('\n', items.Select(static item => JsonSerializer.Serialize(item, OperationHistoryJson.Default.OperationRunItem))));
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                Log.Warning(ex, "The run could not be recorded; it cannot be offered again after a crash.");
                CloseRun();
            }
        }
    }

    public void Finished(Guid itemId, OperationResult? result)
    {
        if (result is not null)
        {
            Append(result with { RunId = _runId });
        }

        lock (_sync)
        {
            try
            {
                if (_run is not null)
                {
                    WriteLine(_run, itemId.ToString("N"));
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                Log.Debug(ex, "A finished item could not be marked in the run file.");
            }
        }
    }

    public void EndRun()
    {
        lock (_sync)
        {
            CloseRun();
        }
    }

    /// <summary>Items of interrupted runs that did not finish and still exist. Their files stay until <see cref="ForgetInterruptedRuns"/>.</summary>
    public IReadOnlyList<OperationRunItem> FindInterrupted()
    {
        var unfinished = new List<OperationRunItem>();
        IReadOnlyList<OperationResult> history = Load();
        foreach (string file in EnumerateInterruptedFiles())
        {
            try
            {
                // The user, or an unattended start, may have finished some of them since.
                DateTime interrupted = File.GetLastWriteTimeUtc(file);
                HashSet<(OperationKind, string)> since = [.. history
                    .Where(result => result.Status == OperationStatus.Succeeded && result.StartedAt.UtcDateTime > interrupted)
                    .Select(static result => (result.Kind, result.SourcePath.ToUpperInvariant()))];
                var items = new List<OperationRunItem>();
                var finished = new HashSet<Guid>();
                foreach (string line in File.ReadLines(file, Encoding.UTF8))
                {
                    if (Guid.TryParseExact(line, "N", out Guid id))
                    {
                        finished.Add(id);
                    }
                    else if (TryParse(line, OperationHistoryJson.Default.OperationRunItem) is { SourcePath.Length: > 0 } item)
                    {
                        items.Add(item);
                    }
                }

                unfinished.AddRange(items.Where(item => !finished.Contains(item.Id) && !since.Contains((item.Kind, item.SourcePath.ToUpperInvariant())) && File.Exists(item.SourcePath)));
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                Log.Debug(ex, "An interrupted run could not be read.");
            }
        }

        return [.. unfinished.DistinctBy(static item => (item.Kind, item.SourcePath.ToUpperInvariant()))];
    }

    public void ForgetInterruptedRuns()
    {
        foreach (string file in EnumerateInterruptedFiles())
        {
            TryDelete(file);
        }
    }

    public void Dispose() => EndRun();

    // A run that is active, here or in another Windows session, holds its file open.
    private List<string> EnumerateInterruptedFiles()
    {
        var files = new List<string>();
        try
        {
            if (Directory.Exists(RunsDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(RunsDirectory, "*.jsonl"))
                {
                    try
                    {
                        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        {
                        }

                        files.Add(file);
                    }
                    catch (Exception ex) when (IsExpected(ex))
                    {
                        Log.Debug(ex, "Skipping a run file that is in use.");
                    }
                }
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Debug(ex, "Could not look for interrupted runs.");
        }

        return files;
    }

    private void CloseRun()
    {
        if (_run is null)
        {
            return;
        }

        string path = _run.Name;
        _run.Dispose();
        _run = null;
        TryDelete(path);
    }

    private List<OperationResult> ReadAll()
    {
        var results = new List<OperationResult>();
        if (!File.Exists(FilePath))
        {
            return results;
        }

        using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is string line)
        {
            if (TryParse(line, OperationHistoryJson.Default.OperationResult) is { } result)
            {
                results.Add(result);
            }
        }

        return results;
    }

    private IEnumerable<OperationResult> Keep(List<OperationResult> results)
    {
        int days = _retentionDays();
        DateTimeOffset oldest = days > 0 ? DateTimeOffset.Now.AddDays(-days) : DateTimeOffset.MinValue;
        return results.Where(result => result.StartedAt >= oldest).TakeLast(MaxEntries);
    }

    private void TrimCore()
    {
        List<OperationResult> all = ReadAll();
        OperationResult[] kept = [.. Keep(all)];
        if (kept.Length == all.Count)
        {
            return;
        }

        string staged = FilePath + ".tmp";
        File.WriteAllLines(staged, kept.Select(static result => JsonSerializer.Serialize(result, OperationHistoryJson.Default.OperationResult)));
        File.Move(staged, FilePath, overwrite: true);
    }

    private static T? TryParse<T>(string line, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return line.Length == 0 ? null : JsonSerializer.Deserialize(line, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteLine(FileStream file, string line)
    {
        file.Write(Encoding.UTF8.GetBytes(line + "\n"));
        file.Flush(flushToDisk: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Log.Debug(ex, "Could not delete a run file.");
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(OperationResult))]
[JsonSerializable(typeof(OperationRunItem))]
[JsonSerializable(typeof(OperationReportDocument))]
internal sealed partial class OperationHistoryJson : JsonSerializerContext;
