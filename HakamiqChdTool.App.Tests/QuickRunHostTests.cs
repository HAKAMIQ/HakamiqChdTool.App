using System.IO;
using System.Reflection;
using System.Windows.Threading;
using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.QueueRun;
using HakamiqChdTool.App.Services.PostProcessing;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // The quick window host runs Explorer files through the normal intake, coordinator and queue: it starts on its
    // own, waits for Start when asked, runs files that arrive during a run afterwards, and reports a stopped run.
    private static void TestQuickRunHostRunsWaitsAndCancels(string workDirectory)
    {
        string root = Path.Combine(workDirectory, "quick-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string MakeIso(string name)
        {
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, new byte[64 * 1024]);
            return path;
        }

        string a = MakeIso("Game A.iso");
        string b = MakeIso("Game B.iso");
        string c = MakeIso("Game C.iso");
        string d = MakeIso("Game D.iso");

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await QuickHostAutoStartAndLateFilesAsync(dispatcher, a, b, c);
                    await QuickHostWaitsForStartAndCancelsAsync(dispatcher, d);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });

            Dispatcher.Run();
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        AssertTrue(thread.Join(TimeSpan.FromSeconds(120)), "The quick host test thread finished.");
        if (failure is not null)
        {
            throw new InvalidOperationException("Quick host scenario failed: " + failure, failure);
        }
    }

    // Like the real workflow, it reports the result through the row sink. Each item waits until released.
    private sealed class QuickTestOrchestrator : IChdWorkflowOrchestrator
    {
        private readonly SemaphoreSlim _release = new(0);
        private int _started;

        public int Started => Volatile.Read(ref _started);

        public void ReleaseOne() => _release.Release();

        public async Task<WorkflowExecutionResult> ProcessAsync(ChdTaskRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _started);
            await _release.WaitAsync(cancellationToken).ConfigureAwait(false);
            var context = (ChdWorkflowTaskContext)request.Options!;
            context.Sink.ReportTerminalSuccess(QueueItemTerminalOutcome.Healthy, "ok");
            return WorkflowExecutionResult.Success(QueueItemTerminalOutcome.Healthy, "ok", request.InputPath);
        }
    }

    private static QuickRunHost CreateQuickHost(Dispatcher dispatcher, QuickTestOrchestrator orchestrator, bool autoStart)
    {
        var queue = new QueueManager(orchestrator, AppSettings.CreateSafeDefaults, static () => string.Empty, 1);
        return new QuickRunHost(queue, AppSettings.CreateSafeDefaults, new PostConversionArtifactService(), dispatcher, static () => null, autoStart);
    }

    private static async Task<bool> WaitOnDispatcherAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return condition();
    }

    private static async Task QuickHostAutoStartAndLateFilesAsync(Dispatcher dispatcher, string a, string b, string c)
    {
        var orchestrator = new QuickTestOrchestrator();
        await using QuickRunHost host = CreateQuickHost(dispatcher, orchestrator, autoStart: true);
        var results = new List<QuickRunResult>();
        host.RunCompleted += results.Add;

        Task first = host.AddAsync(QueueExecutionProfile.QuickConvert, [a, b]);
        AssertTrue(await WaitOnDispatcherAsync(() => orchestrator.Started == 1, TimeSpan.FromSeconds(30)), "The quick window starts on its own.");
        AssertTrue(host.IsProcessing, "A run is in progress.");

        // A file chosen in Explorer during the run waits and runs after it.
        Task late = host.AddAsync(QueueExecutionProfile.QuickConvert, [c]);
        AssertEqual(2, host.Items.Count, "The late file is not added while the run is in progress.");

        for (int i = 0; i < 3; i++)
        {
            orchestrator.ReleaseOne();
        }

        AssertTrue(await WaitOnDispatcherAsync(() => first.IsCompleted, TimeSpan.FromSeconds(60)),
            $"The runs finish (started {orchestrator.Started}, results {results.Count}); a finished file is never run again.");
        await Task.WhenAll(first, late).WaitAsync(TimeSpan.FromSeconds(60));
        AssertTrue(await WaitOnDispatcherAsync(() => results.Count == 2 && !host.IsBusy, TimeSpan.FromSeconds(30)), "Both runs finished.");
        AssertEqual(3, orchestrator.Started, "Every file ran once.");
        AssertEqual(3, host.Items.Count, "The window lists every file.");
        AssertEqual(2, results[0].Metrics.Completed, "The first run converted the two selected files.");
        AssertEqual(3, results[1].Metrics.Completed, "The result after the late file covers every file in the window.");
        AssertFalse(results[1].WasCancelled, "Nothing was stopped.");
        AssertTrue(results[1].Card.Title.Length > 0 && results[1].Report.Length > 0, "The result has a title line and a report.");
        AssertEqual(0, host.UnfinishedSourcePaths().Count, "Nothing is left to open in the main window.");
    }

    private static async Task QuickHostWaitsForStartAndCancelsAsync(Dispatcher dispatcher, string d)
    {
        var orchestrator = new QuickTestOrchestrator();
        await using QuickRunHost host = CreateQuickHost(dispatcher, orchestrator, autoStart: false);
        var results = new List<QuickRunResult>();
        host.RunCompleted += results.Add;

        await host.AddAsync(QueueExecutionProfile.QuickConvert, [d]).WaitAsync(TimeSpan.FromSeconds(30));
        AssertEqual(1, host.Items.Count, "The file is listed.");
        AssertEqual(0, orchestrator.Started, "Nothing starts while the window waits for Start.");
        AssertTrue(host.HasWaitingFiles, "The file waits for Start.");

        Task run = host.StartAsync();
        AssertTrue(await WaitOnDispatcherAsync(() => orchestrator.Started == 1, TimeSpan.FromSeconds(30)), "Start runs the waiting file.");
        host.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(60));

        AssertTrue(await WaitOnDispatcherAsync(() => results.Count == 1, TimeSpan.FromSeconds(30)), "The stopped run reports a result.");
        AssertTrue(results[0].WasCancelled, "The result says the run was stopped.");
        AssertEqual(0, results[0].Metrics.Completed, "Nothing completed.");
        AssertTrue(host.UnfinishedSourcePaths().Contains(d, StringComparer.OrdinalIgnoreCase), "The stopped file can be opened in the main window.");
    }

    // Issue #64: the queue reports a stopped item on a worker thread, and the run returns to the window right after.
    // The row must already be cancelled when the report returns, not later on the UI thread, or the window still sees
    // the file as waiting and starts it again. The UI thread is held while the report runs, so nothing queued to it
    // can run first.
    private static void TestQuickRunHostMarksStoppedRowBeforeRunReturns(string workDirectory)
    {
        string root = Path.Combine(workDirectory, "quick-host-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "Game E.iso");
        File.WriteAllBytes(file, new byte[64 * 1024]);

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var queue = new QueueManager(new QuickTestOrchestrator(), AppSettings.CreateSafeDefaults, static () => string.Empty, 1);
                    await using var host = new QuickRunHost(queue, AppSettings.CreateSafeDefaults, new PostConversionArtifactService(), dispatcher, static () => null, autoStart: false);

                    await host.AddAsync(QueueExecutionProfile.QuickConvert, [file]).WaitAsync(TimeSpan.FromSeconds(30));
                    AssertEqual(1, host.Items.Count, "The file is listed.");
                    AssertTrue(host.HasWaitingFiles, "The file waits for Start.");
                    Guid id = host.Items[0].QueueItemId;

                    // Stop() reports a waiting item as cancelled on the calling thread; this thread waits without pumping.
                    AssertTrue(Task.Run(() =>
                    {
                        AssertEqual(QueueEnqueueResult.Accepted, queue.Enqueue(new ChdQueueItem { Id = id, InputPath = file }), "The item is accepted.");
                        queue.Stop();
                    }).Wait(TimeSpan.FromSeconds(30)), "The queue reported the stopped item.");

                    AssertFalse(host.HasWaitingFiles, "The stopped file is no longer waiting as soon as the queue reports it.");
                    AssertTrue(host.UnfinishedSourcePaths().Contains(file, StringComparer.OrdinalIgnoreCase), "The stopped file can still be opened in the main window.");
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });

            Dispatcher.Run();
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        AssertTrue(thread.Join(TimeSpan.FromSeconds(60)), "The quick host stop test thread finished.");
        if (failure is not null)
        {
            throw new InvalidOperationException("Quick host stop scenario failed: " + failure, failure);
        }
    }

    // Issue #64, through a real controller run: the host and the controller hear the stopped file's terminal report on
    // the same worker thread, in subscription order. The report is held right after the controller's handler until the
    // window has decided what to do next, so the run has returned while the report is still being delivered. With the
    // host's handler first or last, the stopped file must not start again; a file added afterwards still runs.
    private static void TestQuickRunHostDoesNotRestartStoppedFileInEitherHandlerOrder(string workDirectory)
    {
        QuickHostStoppedRunScenario(workDirectory, hostHandlerFirst: true);
        QuickHostStoppedRunScenario(workDirectory, hostHandlerFirst: false);
    }

    private static void QuickHostStoppedRunScenario(string workDirectory, bool hostHandlerFirst)
    {
        string root = Path.Combine(workDirectory, "quick-host-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string stopped = Path.Combine(root, "Game F.iso");
        string late = Path.Combine(root, "Game G.iso");
        File.WriteAllBytes(stopped, new byte[64 * 1024]);
        File.WriteAllBytes(late, new byte[64 * 1024]);

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await QuickHostStoppedRunAsync(dispatcher, stopped, late, hostHandlerFirst);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });

            Dispatcher.Run();
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        AssertTrue(thread.Join(TimeSpan.FromSeconds(120)), "The quick host order test thread finished.");
        if (failure is not null)
        {
            throw new InvalidOperationException($"Quick host stopped run failed (host handler first: {hostHandlerFirst}): " + failure, failure);
        }
    }

    private static async Task QuickHostStoppedRunAsync(Dispatcher dispatcher, string stopped, string late, bool hostHandlerFirst)
    {
        var orchestrator = new StopTestOrchestrator();
        var queue = new QueueManager(orchestrator, AppSettings.CreateSafeDefaults, static () => string.Empty, 1);
        await using var host = new QuickRunHost(queue, AppSettings.CreateSafeDefaults, new PostConversionArtifactService(), dispatcher, static () => null, autoStart: false);
        var results = new List<QuickRunResult>();
        var errors = new List<string>();
        host.RunCompleted += results.Add;
        host.ErrorRaised += (title, body) => errors.Add(title + ": " + body);

        await host.AddAsync(QueueExecutionProfile.QuickConvert, [stopped]).WaitAsync(TimeSpan.FromSeconds(30));
        AssertEqual(1, host.Items.Count, "The file is listed.");
        Guid stoppedId = host.Items[0].QueueItemId;

        // The window has decided once Start's pump ended, or once it started a second run.
        Task run = Task.CompletedTask;
        var secondRun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.RunCompleted += _ =>
        {
            if (results.Count > 1)
            {
                secondRun.TrySetResult();
            }
        };

        var holdDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool held = false;
        bool heldOnUiThread = false;
        bool decidedInTime = false;
        void HoldTerminalReport(ChdQueueItem item)
        {
            if (item.Id != stoppedId || !TaskQueueStateCodes.IsTerminal(item.Status) || held)
            {
                return;
            }

            held = true;
            heldOnUiThread = dispatcher.CheckAccess();
            if (!heldOnUiThread)
            {
                decidedInTime = Task.WhenAny(run, secondRun.Task).Wait(TimeSpan.FromSeconds(30));
            }

            holdDone.TrySetResult();
        }

        // Handlers in the order under test, with the hold right after the controller's.
        Action<ChdQueueItem>[] handlers = QueueItemUpdatedHandlers(queue);
        AssertEqual(2, handlers.Length, "The host and the controller listen to the queue.");
        Action<ChdQueueItem> hostHandler = handlers.Single(h => h.Target is QuickRunHost);
        Action<ChdQueueItem> controllerHandler = handlers.Single(h => h.Target is QueueController);
        foreach (Action<ChdQueueItem> handler in handlers)
        {
            queue.ItemUpdated -= handler;
        }

        Action<ChdQueueItem>[] order = hostHandlerFirst
            ? [hostHandler, controllerHandler, HoldTerminalReport]
            : [controllerHandler, HoldTerminalReport, hostHandler];
        foreach (Action<ChdQueueItem> handler in order)
        {
            queue.ItemUpdated += handler;
        }

        run = host.StartAsync();
        AssertTrue(await WaitOnDispatcherAsync(() => orchestrator.Started == 1, TimeSpan.FromSeconds(30)), "Start runs the file.");
        host.Cancel();

        // The stopped file's workflow returns on a worker thread, which then reports it.
        orchestrator.Release();
        await run.WaitAsync(TimeSpan.FromSeconds(60));
        await holdDone.Task.WaitAsync(TimeSpan.FromSeconds(60));

        AssertTrue(held, "The stopped file's terminal report was held.");
        AssertFalse(heldOnUiThread, "The terminal report came from a worker thread.");
        AssertTrue(decidedInTime, "The window decided while the report was held.");
        AssertTrue(await WaitOnDispatcherAsync(() => !host.IsBusy, TimeSpan.FromSeconds(30)), "The window is idle after the stopped run.");
        AssertEqual(1, orchestrator.Started, "The stopped file did not start again.");
        AssertEqual(1, results.Count, "One run reported a result.");
        AssertTrue(results[0].WasCancelled, "The result says the run was stopped.");
        AssertEqual(0, errors.Count, "No error was shown: " + string.Join(" | ", errors));
        AssertFalse(host.HasWaitingFiles, "The stopped file is not waiting.");
        AssertTrue(await WaitOnDispatcherAsync(() => host.Items[0].CurrentState == TaskQueueStateCodes.Cancelled, TimeSpan.FromSeconds(30)),
            "The stopped file is shown as cancelled.");

        // A file added after the stopped run still runs, once.
        await host.AddAsync(QueueExecutionProfile.QuickConvert, [late]).WaitAsync(TimeSpan.FromSeconds(60));
        AssertTrue(await WaitOnDispatcherAsync(() => results.Count == 2 && !host.IsBusy, TimeSpan.FromSeconds(30)), "The late file ran.");
        AssertEqual(2, orchestrator.Started, "Only the late file ran after the stop.");
        AssertFalse(results[1].WasCancelled, "The late run was not stopped.");
    }

    private static Action<ChdQueueItem>[] QueueItemUpdatedHandlers(QueueManager queue)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        object publisher = typeof(QueueManager).GetField("_notifications", Private)!.GetValue(queue)!;
        var handlers = (Action<ChdQueueItem>?)publisher.GetType().GetField("ItemUpdated", Private)!.GetValue(publisher);
        return handlers is null ? [] : [.. handlers.GetInvocationList().Cast<Action<ChdQueueItem>>()];
    }

    // The first file blocks until released and ignores the stop until then, so it returns on a worker thread after the
    // stop and reports itself cancelled there. Any later file completes at once.
    private sealed class StopTestOrchestrator : IChdWorkflowOrchestrator
    {
        private readonly SemaphoreSlim _release = new(0);
        private int _started;

        public int Started => Volatile.Read(ref _started);

        public void Release() => _release.Release();

        public async Task<WorkflowExecutionResult> ProcessAsync(ChdTaskRequest request, CancellationToken cancellationToken)
        {
            var context = (ChdWorkflowTaskContext)request.Options!;
            if (Interlocked.Increment(ref _started) == 1)
            {
                await _release.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            context.Sink.ReportTerminalSuccess(QueueItemTerminalOutcome.Healthy, "ok");
            return WorkflowExecutionResult.Success(QueueItemTerminalOutcome.Healthy, "ok", request.InputPath);
        }
    }
}
