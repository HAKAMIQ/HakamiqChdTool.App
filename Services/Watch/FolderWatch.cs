using HakamiqChdTool.App.Core.Input;
using Serilog;
using System.IO;
using System.Threading;

namespace HakamiqChdTool.App.Services.Watch;

/// <summary>
/// Decides when a new file is complete: its size has not changed for the quiet period and it can be opened
/// with no sharing, so no other program is still writing it. A CUE, GDI or TOC sheet also waits for every
/// track file it names to be present, quiet and free. Each file is reported once until it is deleted.
/// </summary>
internal sealed class FileStabilityTracker
{
    private readonly TimeSpan _quietPeriod;
    private readonly Dictionary<string, (string? State, DateTime LastChangeUtc)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reported = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public FileStabilityTracker(TimeSpan quietPeriod) => _quietPeriod = quietPeriod;

    public int PendingCount
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    public void Observe(string path, DateTime nowUtc)
    {
        lock (_gate)
        {
            if (!_reported.Contains(path) && !_pending.ContainsKey(path))
            {
                _pending[path] = (null, nowUtc);
            }
        }
    }

    public void Forget(string path)
    {
        lock (_gate)
        {
            _pending.Remove(path);
            _reported.Remove(path);
        }
    }

    /// <param name="sizeOf">The current size, or null when the file is gone.</param>
    /// <param name="filesNeededBy">The track files a sheet names (none for other files), or null while the sheet cannot be read.</param>
    /// <param name="isTrackOfSheet">
    /// For a finished file: true when a sheet names it (it is then held back for good, its sheet converts it),
    /// false when it stands alone, null while that cannot be decided yet (it stays pending and is asked again).
    /// </param>
    public IReadOnlyList<string> TakeReady(
        DateTime nowUtc,
        Func<string, long?> sizeOf,
        Func<string, bool> canOpenExclusively,
        Func<string, IReadOnlyList<string>?>? filesNeededBy = null,
        Func<string, bool?>? isTrackOfSheet = null)
    {
        ArgumentNullException.ThrowIfNull(sizeOf);
        ArgumentNullException.ThrowIfNull(canOpenExclusively);
        var ready = new List<string>();
        lock (_gate)
        {
            foreach (string path in _pending.Keys.ToList())
            {
                (string? state, DateTime lastChange) = _pending[path];
                long? current = sizeOf(path);
                if (current is null)
                {
                    _pending.Remove(path);
                    continue;
                }

                // The state is the file's size plus each needed track and its size; any change restarts the wait.
                IReadOnlyList<string>? needed = current.Value > 0 && filesNeededBy is not null ? filesNeededBy(path) : [];
                long?[] neededSizes = needed is null ? [] : [.. needed.Select(sizeOf)];
                var builder = new System.Text.StringBuilder().Append(current.Value);
                if (needed is null)
                {
                    builder.Append("|unreadable");
                }
                else
                {
                    for (int i = 0; i < needed.Count; i++)
                    {
                        builder.Append('|').Append(needed[i]).Append('=').Append(neededSizes[i]?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "missing");
                    }
                }

                string currentState = builder.ToString();
                if (!string.Equals(currentState, state, StringComparison.Ordinal))
                {
                    _pending[path] = (currentState, nowUtc);
                    continue;
                }

                bool neededComplete = needed is not null && neededSizes.All(size => size > 0);
                if (nowUtc - lastChange >= _quietPeriod && current.Value > 0 && neededComplete
                    && canOpenExclusively(path) && needed!.All(canOpenExclusively))
                {
                    bool? isTrack = isTrackOfSheet is null ? false : isTrackOfSheet(path);
                    if (isTrack is null)
                    {
                        continue;
                    }

                    _pending.Remove(path);
                    _reported.Add(path);
                    if (isTrack == false)
                    {
                        ready.Add(path);
                    }
                }
            }
        }

        return ready;
    }
}

/// <summary>
/// Watches one folder (not its subfolders) for new disc images and archives and reports each once it is
/// complete. CHD files, hidden or system files and partial downloads are ignored, so the app's own output in
/// that folder is never picked up again.
/// </summary>
internal sealed class WatchFolderService : IDisposable
{
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly string[] PartialSuffixes = [".tmp", ".part", ".partial", ".crdownload", ".download", ".!qb"];
    private static readonly string[] SheetExtensions = [".cue", ".gdi", ".toc"];
    private const long MaxSheetBytes = 4L * 1024L * 1024L;

    private readonly FileSystemWatcher _watcher;
    private readonly FileStabilityTracker _tracker;
    private readonly Action<IReadOnlyList<string>> _onReady;
    private readonly Action? _onLost;
    private readonly Timer _timer;
    private readonly object _callbackGate = new();
    private bool _disposed;
    private int _lostReported;

    private WatchFolderService(string folder, Action<IReadOnlyList<string>> onReady, Action? onLost, TimeSpan quietPeriod, TimeSpan pollInterval)
    {
        Folder = folder;
        _onReady = onReady;
        _onLost = onLost;
        _tracker = new FileStabilityTracker(quietPeriod);
        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite
        };
        _watcher.Created += (_, e) => Observe(e.FullPath);
        _watcher.Changed += (_, e) => Observe(e.FullPath);
        _watcher.Renamed += (_, e) =>
        {
            _tracker.Forget(e.OldFullPath);
            Observe(e.FullPath);
        };
        _watcher.Deleted += (_, e) => _tracker.Forget(e.FullPath);
        _watcher.Error += (_, e) =>
        {
            Log.Warning(e.GetException(), "Watch folder events were lost for {Folder}.", folder);
            ReportLost();
        };
        _timer = new Timer(_ => Poll(), null, pollInterval, pollInterval);
        _watcher.EnableRaisingEvents = true;
    }

    public string Folder { get; }

    /// <summary>Starts watching, or returns null when the folder is missing or not a plain folder.</summary>
    /// <param name="onLost">Called once when the folder disappears or events are lost, so the user can be told watching stopped.</param>
    public static WatchFolderService? TryStart(string? folder, Action<IReadOnlyList<string>> onReady, TimeSpan? quietPeriod = null, TimeSpan? pollInterval = null, Action? onLost = null)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        try
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return null;
            }

            string full = Path.GetFullPath(folder.Trim());
            var info = new DirectoryInfo(full);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            return new WatchFolderService(full, onReady, onLost, quietPeriod ?? QuietPeriod, pollInterval ?? PollInterval);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            Log.Warning(ex, "Could not watch {Folder}.", folder);
            return null;
        }
    }

    public static bool IsWatchedInput(string path)
    {
        string name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name) || name.StartsWith('.') || name.StartsWith('~')
            || PartialSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        string extension = Path.GetExtension(name);
        return !string.Equals(extension, ".chd", StringComparison.OrdinalIgnoreCase)
            && QueueInputClassifier.IsSupportedExtension(extension);
    }

    /// <summary>
    /// Stops watching. A timer callback may still run after the timer is disposed, so once this returns no
    /// callback is invoked; a callback must not block on the thread that calls this.
    /// </summary>
    public void Dispose()
    {
        lock (_callbackGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _timer.Dispose();
    }

    private void Observe(string path)
    {
        if (!IsWatchedInput(path))
        {
            return;
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        _tracker.Observe(path, DateTime.UtcNow);
    }

    /// <summary>Runs one poll now, as the timer would; for tests.</summary>
    internal void PollNow() => Poll();

    /// <summary>For tests: runs when a poll has files to report, before it reports them. Null in the app.</summary>
    internal Action? BeforeReportForTests { get; set; }

    private void Poll()
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        if (!Directory.Exists(Folder))
        {
            Log.Warning("Watch folder is gone: {Folder}.", Folder);
            ReportLost();
            return;
        }

        // A track a sheet names is converted through that sheet, never on its own. The folder's sheets are read
        // at most once per poll, and only when a finished track has to be decided.
        SheetTracks? sheets = null;
        bool? IsTrack(string path) => IsDependentTrack(path) ? (sheets ??= ReadSheetTracks(Folder)).Decide(path) : false;
        IReadOnlyList<string> ready = _tracker.TakeReady(DateTime.UtcNow, SizeOf, CanOpenExclusively, FilesNeededBy, IsTrack);
        if (ready.Count == 0)
        {
            return;
        }

        BeforeReportForTests?.Invoke();

        // Checked and invoked under the gate Dispose takes, so a poll that was already running when the watch
        // stopped cannot report afterwards.
        lock (_callbackGate)
        {
            if (_disposed)
            {
                return;
            }

            Log.Information("Watch folder found {Count} new file(s) in {Folder}.", ready.Count, Folder);
            _onReady(ready);
        }
    }

    private void ReportLost()
    {
        lock (_callbackGate)
        {
            if (!_disposed && Interlocked.Exchange(ref _lostReported, 1) == 0)
            {
                _onLost?.Invoke();
            }
        }
    }

    /// <summary>
    /// The track files a CUE, GDI or TOC sheet names, as full paths in the sheet's folder; none for other files
    /// and for sheets with no usable reference or that access is denied to (conversion reports those); null while
    /// the sheet cannot be read because another program holds it.
    /// </summary>
    internal static IReadOnlyList<string>? FilesNeededBy(string path)
    {
        string extension = Path.GetExtension(path);
        if (!SheetExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return [];
        }

        string? folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
        {
            return [];
        }

        string text;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxSheetBytes)
            {
                return [];
            }

            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (UnauthorizedAccessException)
        {
            // Denied for good, not busy: waiting would never end and conversion cannot read it either.
            return [];
        }
        catch (IOException)
        {
            return null;
        }

        try
        {
            HashSet<string> keys = extension.ToLowerInvariant() switch
            {
                ".cue" => ArchiveCandidateDiscovery.ParseCueReferencedKeys(text, string.Empty),
                ".gdi" => ArchiveCandidateDiscovery.ParseGdiReferencedKeys(text, string.Empty),
                _ => ArchiveCandidateDiscovery.ParseTocReferencedKeys(text, string.Empty)
            };
            return [.. keys.Select(key => Path.GetFullPath(Path.Combine(folder, key.Replace('/', Path.DirectorySeparatorChar))))];
        }
        catch (Exception ex) when (ex is System.Text.RegularExpressions.RegexMatchTimeoutException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return [];
        }
    }

    /// <summary>
    /// True when a .bin, .raw or .wav is named by a CUE, GDI or TOC sheet in the same folder; null while a sheet
    /// there is held by another program, so it may still name the file; false otherwise.
    /// </summary>
    internal static bool? IsTrackOfSheetInFolder(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        return !IsDependentTrack(path) || string.IsNullOrEmpty(folder) ? false : ReadSheetTracks(folder).Decide(path);
    }

    private static bool IsDependentTrack(string path) => ArchiveCandidateDiscovery.IsDependentTrackExtension(Path.GetExtension(path));

    /// <summary>Reads every sheet in the folder (not its subfolders) once, each within the sheet size limit.</summary>
    internal static SheetTracks ReadSheetTracks(string folder)
    {
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool busy = false;
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Directory };
            foreach (string sheet in Directory.EnumerateFiles(folder, "*", options))
            {
                if (!SheetExtensions.Contains(Path.GetExtension(sheet), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                IReadOnlyList<string>? tracks = FilesNeededBy(sheet);
                if (tracks is null)
                {
                    busy = true;
                }
                else
                {
                    named.UnionWith(tracks);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The folder could not be listed in full, so no file can be proven to stand alone this time.
            busy = true;
        }

        return new SheetTracks(named, busy);
    }

    /// <summary>The track files the sheets of one folder name, and whether a sheet there could not be read yet.</summary>
    internal sealed class SheetTracks(HashSet<string> named, bool busy)
    {
        public bool? Decide(string path)
        {
            if (named.Contains(Path.GetFullPath(path)))
            {
                return true;
            }

            return busy ? null : false;
        }
    }

    private static long? SizeOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
