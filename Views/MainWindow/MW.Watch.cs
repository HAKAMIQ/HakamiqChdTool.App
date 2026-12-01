using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Services.Watch;
using HakamiqChdTool.App.Startup;
using System;
using System.Collections.Generic;

namespace HakamiqChdTool.App;

/// <summary>
/// The watch folder: new disc images and archives in the chosen folder are converted while the app is open.
/// They go through the launch path (convert mode, start when the queue is free) without taking the focus.
/// </summary>
public partial class MainWindow
{
    private const string WatchFolderUnavailableFooterKey = "LocWatch_UnavailableFooter";
    private const string WatchFolderAddedFooterKey = "LocWatch_AddedFooter";

    private WatchFolderService? _watchFolder;

    private void ApplyWatchFolderSetting()
    {
        string? folder = _settings.WatchFolderEnabled ? _settings.WatchFolderPath : null;
        if (_watchFolder is not null && string.Equals(_watchFolder.Folder, folder?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        StopWatchFolder();
        if (!_settings.WatchFolderEnabled)
        {
            return;
        }

        // Each callback carries the watch that raised it, read when the queued work runs on the UI thread.
        WatchFolderService? started = null;
        started = WatchFolderService.TryStart(folder, files => OnWatchFolderFilesReady(() => started, files), onLost: () => OnWatchFolderLost(() => started));
        _watchFolder = started;
        if (_watchFolder is null)
        {
            SetFooterStatus(ArabicUi.Get(WatchFolderUnavailableFooterKey));
        }
    }

    // The folder was deleted or events were lost: stop watching and say so. Saving the options again
    // with the folder back in place starts watching again.
    private void OnWatchFolderLost(Func<WatchFolderService?> source)
    {
        PostIfCurrentWatch(Dispatcher, () => _watchFolder, source, () =>
        {
            if (_shutdownStarted || _shutdownCompleted)
            {
                return;
            }

            StopWatchFolder();
            SetFooterStatus(ArabicUi.Get(WatchFolderUnavailableFooterKey));
        });
    }

    /// <summary>
    /// Queues work from a watch callback on the UI thread and runs it only if, when it runs, the watch that raised
    /// it is still the current one. Work queued by a watch that has since been stopped or replaced is dropped, so
    /// it can neither add that watch's files nor stop the watch that replaced it.
    /// </summary>
    internal static void PostIfCurrentWatch(System.Windows.Threading.Dispatcher dispatcher, Func<WatchFolderService?> current, Func<WatchFolderService?> source, Action action)
    {
        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            WatchFolderService? raisedBy = source();
            if (raisedBy is not null && ReferenceEquals(current(), raisedBy))
            {
                action();
            }
        }));
    }

    private void StopWatchFolder()
    {
        _watchFolder?.Dispose();
        _watchFolder = null;
    }

    private void OnWatchFolderFilesReady(Func<WatchFolderService?> source, IReadOnlyList<string> files)
    {
        PostIfCurrentWatch(Dispatcher, () => _watchFolder, source, () =>
        {
            if (_shutdownStarted || _shutdownCompleted)
            {
                return;
            }

            SetFooterStatus(ArabicUi.Get(WatchFolderAddedFooterKey));
            HandleLaunchRequest(new LaunchRequest(LaunchMode.Convert, files, Start: true), activate: false);
        });
    }
}
