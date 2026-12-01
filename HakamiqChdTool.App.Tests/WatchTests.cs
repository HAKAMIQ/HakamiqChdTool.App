using HakamiqChdTool.App.Services.Watch;
using System.IO;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // A file is reported once, only after its size stays the same for the quiet period and no one is writing it.
    private static void TestWatchStabilityTracker()
    {
        var tracker = new FileStabilityTracker(TimeSpan.FromSeconds(5));
        DateTime t0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        long size = 100;
        bool locked = false;
        bool exists = true;
        long? SizeOf(string _) => exists ? size : null;
        bool CanOpen(string _) => !locked;

        tracker.Observe(@"C:\w\a.iso", t0);
        AssertEqual(0, tracker.TakeReady(t0, SizeOf, CanOpen).Count, "The first look only records the size.");
        size = 200;
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(6), SizeOf, CanOpen).Count, "A growing file is not ready.");
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(9), SizeOf, CanOpen).Count, "The quiet period restarts after a change.");
        locked = true;
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(12), SizeOf, CanOpen).Count, "A file another program holds is not ready.");
        locked = false;
        IReadOnlyList<string> ready = tracker.TakeReady(t0.AddSeconds(13), SizeOf, CanOpen);
        AssertEqual(1, ready.Count, "A quiet, free file is ready.");
        tracker.Observe(@"C:\w\a.iso", t0.AddSeconds(14));
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(30), SizeOf, CanOpen).Count, "A reported file is not reported again.");
        tracker.Forget(@"C:\w\a.iso");
        tracker.Observe(@"C:\w\a.iso", t0.AddSeconds(31));
        tracker.TakeReady(t0.AddSeconds(31), SizeOf, CanOpen);
        AssertEqual(1, tracker.TakeReady(t0.AddSeconds(40), SizeOf, CanOpen).Count, "A file deleted and added again is reported again.");

        tracker.Observe(@"C:\w\b.iso", t0);
        exists = false;
        tracker.TakeReady(t0.AddSeconds(1), SizeOf, CanOpen);
        AssertEqual(0, tracker.PendingCount, "A file that disappears is dropped.");
        exists = true;
        size = 0;
        tracker.Observe(@"C:\w\c.iso", t0);
        tracker.TakeReady(t0, SizeOf, CanOpen);
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(60), SizeOf, CanOpen).Count, "An empty file is never ready.");

        foreach ((string name, bool watched) in new[]
        {
            ("Game.iso", true), ("Game.cue", true), ("Set.zip", true), ("Game.chd", false), ("notes.txt", false),
            ("~Game.iso", false), (".Game.iso", false), ("Game.iso.part", false), ("Game.zip.crdownload", false), ("Game.iso.tmp", false)
        })
        {
            AssertEqual(watched, WatchFolderService.IsWatchedInput(Path.Combine(@"C:\w", name)), $"{name} watched: {watched}.");
        }
    }

    // A sheet waits for every track it names: missing, growing or still open tracks hold it back, and the
    // quiet period restarts when a track changes.
    private static void TestWatchSheetWaitsForItsTracks()
    {
        var tracker = new FileStabilityTracker(TimeSpan.FromSeconds(5));
        DateTime t0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const string cue = @"C:\w\Game.cue";
        const string bin = @"C:\w\Game.bin";
        long? binSize = null;
        bool binLocked = false;
        long? SizeOf(string path) => path == cue ? 80 : binSize;
        bool CanOpen(string path) => path != bin || !binLocked;
        IReadOnlyList<string>? Needed(string path) => path == cue ? [bin] : [];

        tracker.Observe(cue, t0);
        tracker.TakeReady(t0, SizeOf, CanOpen, Needed);
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(10), SizeOf, CanOpen, Needed).Count, "A sheet whose track is missing is not ready.");
        binSize = 1000;
        binLocked = true;
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(11), SizeOf, CanOpen, Needed).Count, "A track that appears restarts the wait.");
        binSize = 5000;
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(15), SizeOf, CanOpen, Needed).Count, "A growing track restarts the wait.");
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(21), SizeOf, CanOpen, Needed).Count, "A track still open for writing holds the sheet.");
        binLocked = false;
        AssertEqual(1, tracker.TakeReady(t0.AddSeconds(22), SizeOf, CanOpen, Needed).Count, "The sheet is ready once its track is quiet and free.");

        var unreadable = new FileStabilityTracker(TimeSpan.FromSeconds(5));
        unreadable.Observe(cue, t0);
        unreadable.TakeReady(t0, SizeOf, CanOpen, _ => null);
        AssertEqual(0, unreadable.TakeReady(t0.AddSeconds(60), SizeOf, CanOpen, _ => null).Count, "A sheet that cannot be read is not ready.");

        string root = Path.Combine(Path.GetTempPath(), "hct-watch-sheet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sheet = Path.Combine(root, "Game.cue");
            File.WriteAllText(sheet, "FILE \"Game (Track 1).bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\nFILE \"Game (Track 2).bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00\r\n");
            IReadOnlyList<string>? needed = WatchFolderService.FilesNeededBy(sheet);
            AssertEqual(2, needed?.Count ?? -1, "The sheet names two tracks.");
            AssertTrue(needed!.Contains(Path.Combine(root, "Game (Track 2).bin"), StringComparer.OrdinalIgnoreCase), "Track paths are full paths in the sheet's folder.");
            AssertEqual(0, WatchFolderService.FilesNeededBy(Path.Combine(root, "Game.iso"))?.Count ?? -1, "An ISO needs no other file.");

            File.WriteAllBytes(Path.Combine(root, "Game (Track 1).bin"), new byte[16]);
            File.WriteAllBytes(Path.Combine(root, "Loose.bin"), new byte[16]);
            AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(Path.Combine(root, "Game (Track 1).bin")) == true, "A track named by a sheet is not converted on its own.");
            AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(Path.Combine(root, "Loose.bin")) == false, "A BIN no sheet names stays a standalone file.");
            AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(sheet) == false, "A sheet is never a track.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A timer callback can still run after Timer.Dispose returns. A poll that runs after the watch is stopped
    // must not report files or a lost folder, or the old watch would queue files or stop the next watch.
    private static void TestWatchPollAfterDisposeReportsNothing()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-watch-dispose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var reported = new List<string>();
        int lost = 0;
        try
        {
            WatchFolderService? watch = WatchFolderService.TryStart(
                root,
                files => { lock (reported) { reported.AddRange(files); } },
                TimeSpan.Zero,
                TimeSpan.FromHours(1),
                () => Interlocked.Increment(ref lost));
            AssertTrue(watch is not null, "The folder is watched.");

            File.WriteAllBytes(Path.Combine(root, "First.iso"), new byte[2048]);
            Thread.Sleep(1000);
            watch!.PollNow();
            watch.PollNow();
            lock (reported)
            {
                AssertEqual(1, reported.Count, "A poll while watching reports a finished file.");
            }

            File.WriteAllBytes(Path.Combine(root, "Second.iso"), new byte[2048]);
            Thread.Sleep(1000);
            watch.PollNow();
            watch.Dispose();
            watch.PollNow();
            lock (reported)
            {
                AssertEqual(1, reported.Count, "A poll after the watch is stopped reports no file.");
            }

            Directory.Delete(root, recursive: true);
            watch.PollNow();
            AssertEqual(0, Volatile.Read(ref lost), "A poll after the watch is stopped does not report the folder lost.");
            watch.Dispose();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // Races between a poll and Dispose, ordered with events, not sleeps: a poll that found files before Dispose
    // but reports after it reports nothing; Dispose waits for a callback already running and does not deadlock,
    // also when the callback itself stops the watch.
    private static void TestWatchPollRacingDispose()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-watch-race-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        TimeSpan limit = TimeSpan.FromSeconds(15);
        try
        {
            // 1. The poll has taken the file and is about to report it when the watch is stopped.
            int reported = 0;
            WatchFolderService watch = WatchFolderService.TryStart(root, _ => Interlocked.Increment(ref reported), TimeSpan.Zero, TimeSpan.FromHours(1))
                ?? throw new InvalidOperationException("The folder is watched.");
            using var atReport = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            watch.BeforeReportForTests = () =>
            {
                atReport.Set();
                resume.Wait();
            };
            File.WriteAllBytes(Path.Combine(root, "One.iso"), new byte[2048]);
            var poller = new Thread(() => SpinWait.SpinUntil(() =>
            {
                watch.PollNow();
                return atReport.IsSet;
            }, limit)) { IsBackground = true };
            poller.Start();
            AssertTrue(atReport.Wait(limit), "The poll reaches the point of reporting.");
            watch.Dispose();
            resume.Set();
            AssertTrue(poller.Join(limit), "The poll ends.");
            AssertEqual(0, Volatile.Read(ref reported), "A poll that reports after Dispose reports nothing.");

            // 2. A callback is running when Dispose is called on another thread: Dispose returns only after it.
            using var inCallback = new ManualResetEventSlim();
            using var leaveCallback = new ManualResetEventSlim();
            int calls = 0;
            WatchFolderService second = WatchFolderService.TryStart(root, _ =>
            {
                Interlocked.Increment(ref calls);
                inCallback.Set();
                leaveCallback.Wait();
            }, TimeSpan.Zero, TimeSpan.FromHours(1)) ?? throw new InvalidOperationException("The folder is watched.");
            File.WriteAllBytes(Path.Combine(root, "Two.iso"), new byte[2048]);
            var secondPoller = new Thread(() => SpinWait.SpinUntil(() =>
            {
                second.PollNow();
                return inCallback.IsSet;
            }, limit)) { IsBackground = true };
            secondPoller.Start();
            AssertTrue(inCallback.Wait(limit), "The callback starts.");
            using var disposed = new ManualResetEventSlim();
            var disposer = new Thread(() =>
            {
                second.Dispose();
                disposed.Set();
            }) { IsBackground = true };
            disposer.Start();
            AssertFalse(disposed.Wait(TimeSpan.FromMilliseconds(300)), "Dispose waits for the running callback.");
            leaveCallback.Set();
            AssertTrue(disposed.Wait(limit), "Dispose returns once the callback ends (no deadlock).");
            AssertTrue(secondPoller.Join(limit), "The poll ends.");
            File.WriteAllBytes(Path.Combine(root, "Three.iso"), new byte[2048]);
            second.PollNow();
            second.PollNow();
            AssertEqual(1, Volatile.Read(ref calls), "No callback runs after Dispose returns.");

            // 3. The callback stops the watch itself, as the lost-folder path does on the same thread: no deadlock.
            WatchFolderService? third = null;
            using var selfStopped = new ManualResetEventSlim();
            third = WatchFolderService.TryStart(root, _ =>
            {
                third!.Dispose();
                selfStopped.Set();
            }, TimeSpan.Zero, TimeSpan.FromHours(1)) ?? throw new InvalidOperationException("The folder is watched.");
            File.WriteAllBytes(Path.Combine(root, "Four.iso"), new byte[2048]);
            var thirdPoller = new Thread(() => SpinWait.SpinUntil(() =>
            {
                third.PollNow();
                return selfStopped.IsSet;
            }, limit)) { IsBackground = true };
            thirdPoller.Start();
            AssertTrue(selfStopped.Wait(limit) && thirdPoller.Join(limit), "A callback that stops its own watch does not deadlock.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // UI side: work a watch queued on the dispatcher runs only if that watch is still the current one when the
    // work runs. The dispatcher is held busy (as while the options switch the folder) so the stale work is
    // queued before the switch and runs after it, every time.
    private static void TestWatchDispatchDropsWorkFromReplacedWatch()
    {
        string oldRoot = Path.Combine(Path.GetTempPath(), "hct-watch-old-" + Guid.NewGuid().ToString("N"));
        string newRoot = Path.Combine(Path.GetTempPath(), "hct-watch-new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(oldRoot);
        Directory.CreateDirectory(newRoot);
        System.Windows.Threading.Dispatcher? dispatcher = null;
        using var started = new ManualResetEventSlim();
        var ui = new Thread(() =>
        {
            dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            started.Set();
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        TimeSpan limit = TimeSpan.FromSeconds(15);
        try
        {
            AssertTrue(started.Wait(limit), "The UI thread starts.");
            WatchFolderService oldWatch = WatchFolderService.TryStart(oldRoot, _ => { }, pollInterval: TimeSpan.FromHours(1))
                ?? throw new InvalidOperationException("The old folder is watched.");
            WatchFolderService newWatch = WatchFolderService.TryStart(newRoot, _ => { }, pollInterval: TimeSpan.FromHours(1))
                ?? throw new InvalidOperationException("The new folder is watched.");
            WatchFolderService? current = oldWatch;

            bool currentRan = false;
            dispatcher!.Invoke(() => MainWindow.PostIfCurrentWatch(dispatcher, () => current, () => oldWatch, () => currentRan = true));
            dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            AssertTrue(currentRan, "Work from the current watch runs.");

            using var busy = new ManualResetEventSlim();
            using var switchNow = new ManualResetEventSlim();
            _ = dispatcher.BeginInvoke(new Action(() =>
            {
                busy.Set();
                switchNow.Wait();
                oldWatch.Dispose();
                current = newWatch;
            }));
            AssertTrue(busy.Wait(limit), "The UI thread is busy switching.");
            bool staleFiles = false;
            bool staleStop = false;
            bool freshRan = false;
            MainWindow.PostIfCurrentWatch(dispatcher, () => current, () => oldWatch, () => staleFiles = true);
            MainWindow.PostIfCurrentWatch(dispatcher, () => current, () => oldWatch, () =>
            {
                staleStop = true;
                current = null;
            });
            MainWindow.PostIfCurrentWatch(dispatcher, () => current, () => newWatch, () => freshRan = true);
            switchNow.Set();
            dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            AssertFalse(staleFiles, "Files queued by the replaced watch are not added.");
            AssertFalse(staleStop, "A lost report queued by the replaced watch does not stop the new watch.");
            AssertTrue(ReferenceEquals(newWatch, dispatcher.Invoke(() => current, System.Windows.Threading.DispatcherPriority.Background)), "The new watch stays current.");
            AssertTrue(freshRan, "Work from the new watch runs.");

            bool unknownRan = false;
            dispatcher.Invoke(() => MainWindow.PostIfCurrentWatch(dispatcher, () => current, () => null, () => unknownRan = true));
            dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            AssertFalse(unknownRan, "Work with no known source does not run.");
            newWatch.Dispose();
        }
        finally
        {
            dispatcher?.InvokeShutdown();
            ui.Join(limit);
            Directory.Delete(oldRoot, recursive: true);
            Directory.Delete(newRoot, recursive: true);
        }
    }

    // A finished BIN is held while a sheet in its folder is busy, is dropped for good once a sheet
    // names it, and is reported when no sheet does, also beside 300 sheets or a sheet access is denied to.
    private static void TestWatchTrackDecisionWaitsForUnreadableSheet()
    {
        DateTime t0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const string bin = @"C:\w\Game.bin";
        bool? verdict = null;
        int asked = 0;
        bool? IsTrack(string _)
        {
            asked++;
            return verdict;
        }

        var tracker = new FileStabilityTracker(TimeSpan.FromSeconds(5));
        tracker.Observe(bin, t0);
        tracker.TakeReady(t0, _ => 100, _ => true, null, IsTrack);
        AssertEqual(0, asked, "A file that is not finished is not checked against sheets.");
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(6), _ => 100, _ => true, null, IsTrack).Count, "An undecided BIN is not reported.");
        AssertEqual(1, tracker.PendingCount, "An undecided BIN stays pending.");
        verdict = true;
        AssertEqual(0, tracker.TakeReady(t0.AddSeconds(8), _ => 100, _ => true, null, IsTrack).Count, "A BIN a sheet names is not reported.");
        AssertEqual(0, tracker.PendingCount, "A BIN a sheet names is no longer pending.");
        tracker.Observe(bin, t0.AddSeconds(9));
        AssertEqual(0, tracker.PendingCount, "A BIN a sheet names is not watched again until it is deleted.");

        var standalone = new FileStabilityTracker(TimeSpan.FromSeconds(5));
        verdict = null;
        standalone.Observe(bin, t0);
        standalone.TakeReady(t0, _ => 100, _ => true, null, IsTrack);
        standalone.TakeReady(t0.AddSeconds(6), _ => 100, _ => true, null, IsTrack);
        verdict = false;
        AssertEqual(1, standalone.TakeReady(t0.AddSeconds(8), _ => 100, _ => true, null, IsTrack).Count, "A held BIN no sheet names is reported once decided.");

        string root = Path.Combine(Path.GetTempPath(), "hct-watch-track-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string loose = Path.Combine(root, "Game.bin");
            File.WriteAllBytes(loose, new byte[16]);
            string cue = Path.Combine(root, "Game.cue");
            using (var writer = new FileStream(cue, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(loose) is null, "A BIN is undecided while a sheet in its folder cannot be read.");
                writer.Write(System.Text.Encoding.UTF8.GetBytes("FILE \"Game.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n"));
            }

            AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(loose) == true, "Once the sheet is readable and names the BIN, the BIN is its track.");

            // Every sheet is read, so a track named by the 300th sheet is found (the old check stopped at 256).
            string many = Path.Combine(root, "many");
            Directory.CreateDirectory(many);
            string other = Path.Combine(many, "Other.bin");
            string last = Path.Combine(many, "Disc 299.bin");
            File.WriteAllBytes(other, new byte[16]);
            File.WriteAllBytes(last, new byte[16]);
            for (int i = 0; i < 300; i++)
            {
                File.WriteAllText(Path.Combine(many, $"Disc {i:D3}.cue"), $"FILE \"Disc {i:D3}.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n");
            }

            WatchFolderService.SheetTracks index = WatchFolderService.ReadSheetTracks(many);
            AssertTrue(index.Decide(last) == true, "A track named by a sheet past the old limit of 256 is held for its sheet.");
            AssertTrue(index.Decide(other) == false, "A standalone BIN beside 300 sheets is still reported.");
            AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(last) == true, "The single-file check finds the same track.");

            // A sheet access is denied to for good does not hold a standalone BIN forever, and the sheet itself is
            // reported so conversion can say it cannot be read.
            string denied = Path.Combine(root, "denied");
            Directory.CreateDirectory(denied);
            string deniedSheet = Path.Combine(denied, "Locked.cue");
            string deniedLoose = Path.Combine(denied, "Loose.bin");
            File.WriteAllText(deniedSheet, "FILE \"Loose.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n");
            File.WriteAllBytes(deniedLoose, new byte[16]);
            var info = new FileInfo(deniedSheet);
            System.Security.AccessControl.FileSecurity acl = info.GetAccessControl();
            var deny = new System.Security.AccessControl.FileSystemAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.ReadData,
                System.Security.AccessControl.AccessControlType.Deny);
            acl.AddAccessRule(deny);
            info.SetAccessControl(acl);
            try
            {
                AssertEqual(0, WatchFolderService.FilesNeededBy(deniedSheet)?.Count ?? -1, "A sheet access is denied to names nothing and is not waited for.");
                AssertTrue(WatchFolderService.IsTrackOfSheetInFolder(deniedLoose) == false, "A BIN beside a sheet access is denied to is reported, not held forever.");
            }
            finally
            {
                acl.RemoveAccessRule(deny);
                info.SetAccessControl(acl);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Real FileSystemWatcher: a CUE copied before its BIN is reported only after the BIN is finished, and the
    // BIN is not reported on its own.
    private static void TestWatchFolderWaitsForCueTracks()
    {
        string root = Path.Combine(Path.GetTempPath(), "hct-watch-cue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var reported = new List<string>();
        using var arrived = new SemaphoreSlim(0);
        try
        {
            using (WatchFolderService? watch = WatchFolderService.TryStart(root, files =>
            {
                lock (reported)
                {
                    reported.AddRange(files);
                }

                arrived.Release();
            }, TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(200)))
            {
                AssertTrue(watch is not null, "The folder is watched.");
                string cue = Path.Combine(root, "Game.cue");
                File.WriteAllText(cue, "FILE \"Game.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n");
                AssertFalse(arrived.Wait(TimeSpan.FromSeconds(2)), "A CUE whose BIN is missing is not reported.");
                using (var writer = new FileStream(Path.Combine(root, "Game.bin"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    writer.Write(new byte[2352 * 4]);
                    writer.Flush();
                    AssertFalse(arrived.Wait(TimeSpan.FromSeconds(2)), "A CUE whose BIN is still being copied is not reported.");
                }

                AssertTrue(arrived.Wait(TimeSpan.FromSeconds(10)), "The CUE is reported once its BIN is finished.");
                AssertFalse(arrived.Wait(TimeSpan.FromSeconds(2)), "Nothing else is reported.");
                lock (reported)
                {
                    AssertEqual(1, reported.Count, "Only the CUE is reported.");
                    AssertEqual(cue, reported[0], "The CUE carries its BIN.");
                }
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Real FileSystemWatcher: a file still open for writing is not reported; once closed it is, once; CHD files
    // and files in subfolders are ignored; a missing folder cannot be watched.
    private static void TestWatchFolderWithRealFiles()
    {
        AssertTrue(WatchFolderService.TryStart(Path.Combine(Path.GetTempPath(), "hct-missing-" + Guid.NewGuid().ToString("N")), _ => { }) is null, "A missing folder is not watched.");

        string root = Path.Combine(Path.GetTempPath(), "hct-watch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        var reported = new List<string>();
        using var arrived = new SemaphoreSlim(0);
        try
        {
            using (WatchFolderService? watch = WatchFolderService.TryStart(root, files =>
            {
                lock (reported)
                {
                    reported.AddRange(files);
                }

                arrived.Release();
            }, TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(200)))
            {
                AssertTrue(watch is not null, "The folder is watched.");
                string game = Path.Combine(root, "Game.iso");
                using (var writer = new FileStream(game, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    writer.Write(new byte[4096]);
                    writer.Flush();
                    AssertFalse(arrived.Wait(TimeSpan.FromSeconds(2)), "A file still open for writing is not reported.");
                }

                File.WriteAllBytes(Path.Combine(root, "Game.chd"), new byte[4096]);
                File.WriteAllBytes(Path.Combine(root, "sub", "Other.iso"), new byte[4096]);
                AssertTrue(arrived.Wait(TimeSpan.FromSeconds(10)), "The finished file is reported.");
                AssertFalse(arrived.Wait(TimeSpan.FromSeconds(2)), "Nothing else is reported.");
                AssertEqual(1, reported.Count, "One file is reported.");
                AssertEqual(game, reported[0], "The finished disc image is the one reported.");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
