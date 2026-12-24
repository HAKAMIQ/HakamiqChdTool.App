using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Configuration;
using HakamiqChdTool.App.Services.Power;
using HakamiqChdTool.App.Startup;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.ViewModels.Virtualization;
using HakamiqChdTool.App.Views;
using HakamiqChdTool.App.Views.Main;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Not a test: "--ui-test shots --work-dir <folder>" writes a picture of every window and of the main window's states,
    // in both languages and themes, off screen. Two builds can be compared picture by picture.
    private static void RunScreenshots(string workDirectory)
    {
        string output = Path.Combine(workDirectory, "shots");
        Directory.CreateDirectory(output);
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                var app = new global::HakamiqChdTool.App.App { IsIntegrationTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                string data = Path.Combine(workDirectory, "data");
                Directory.CreateDirectory(data);
                foreach (string language in new[] { "ar-SA", "en-US" })
                {
                    foreach (string theme in new[] { "Light", "Dark" })
                    {
                        ApplyLayoutTestTheme(app, theme);
                        ApplyLayoutTestLanguage(app, language);
                        string suffix = "-" + language[..2] + "-" + theme;
                        foreach ((string name, Func<Window> create) in CreateMatrixFactories(data).Concat(CreateExtraShotFactories(data, language)))
                        {
                            Window window = create();
                            ShowForShot(window, language);
                            SaveShot(window, Path.Combine(output, name + suffix + ".png"));
                            if (name == "VerificationResult")
                            {
                                LayoutDescendants<System.Windows.Controls.Expander>(window).First().IsExpanded = true;
                                PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(150));
                                SaveShot(window, Path.Combine(output, name + "-Expanded" + suffix + ".png"));
                            }

                            window.Close();
                        }

                        ShootMainWindow(data, output, language, suffix);
                    }
                }

                app.Shutdown();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        AssertTrue(failure is null, "The screenshots failed: " + failure);
    }

    private static IEnumerable<(string Name, Func<Window> Create)> CreateExtraShotFactories(string data, string language)
    {
        yield return ("AfterRun", () => new AfterRunCountdownDialog(AfterRunAction.Shutdown, TimeSpan.FromSeconds(60)));
        yield return ("OrphanedCleanup-Items", () => new OrphanedCleanupDialog(
            new OrphanedWorkItemScanResult(
                [new OrphanedWorkItem(@"D:\CHD\.hakamiq-pending\job-1", OrphanedWorkItemKind.PendingDirectory, 1_610_612_736, 3, DateTimeOffset.UtcNow.AddHours(-3)), new OrphanedWorkItem(@"D:\CHD\.hakamiq-pending\job-2", OrphanedWorkItemKind.PendingDirectory, 52_428_800, 2, DateTimeOffset.UtcNow.AddHours(-3))],
                [@"D:\CHD\.hakamiq-pending"]),
            "1.55 GB",
            @"D:\CHD\.hakamiq-pending"));
        yield return ("VerificationResult-Failed", () => new VerificationResultDialog(new QueueVerifyView(
            ArabicUi.Get("LocQueue_VerificationResultDialogTitle"), "", ArabicUi.Get("LocQueue_VerificationResultFileLabel"),
            "لعبة تجريبية طويلة الاسم Some Very Long Game Name - The Complete Edition (Europe) (En,Fr,De,Es,It) (Disc 2).chd",
            ArabicUi.Get("LocHistory_ColumnStatus"), ArabicUi.Get("LocHistory_Status_Failed"), ArabicUi.Get("LocHistory_ColumnReason"), ArabicUi.Get("LocChdVerify_Invalid"),
            string.Empty, string.Empty, string.Empty, string.Empty, null, QueueVerifyOutcome.Failed)));
        yield return ("History-Empty", () =>
        {
            var history = new OperationHistory(() => Path.Combine(data, "none"), static () => true, static () => 0);
            var window = new HistoryWindow();
            window.Attach(new HistoryViewModel(history, new AppSettings(), static () => { }, new FakeHistoryDialogs(), ArabicUi.Get, "3.0.0"), history);
            return window;
        });
        yield return ("Recompress-Empty", static () =>
        {
            var window = new RecompressWindow();
            window.Attach(new RecompressViewModel(static (_, _, _, _, _) => throw new NotSupportedException(), new FakeRecompressPicker(), ArabicUi.Get, null));
            return window;
        });
        yield return ("InterruptedRun-Real", static () => new ClearTaskLogConfirmationDialog(
            ArabicUi.Get("LocHistory_InterruptedTitle"), ArabicUi.Get("LocHistory_InterruptedBody").Replace("{0}", BidiText.Words("3"), StringComparison.Ordinal),
            ArabicUi.Get("LocHistory_InterruptedAdd"), ArabicUi.Get("LocHistory_InterruptedIgnore"), isDestructive: false));
        yield return ("ClearHistory", static () => new ClearTaskLogConfirmationDialog(
            ArabicUi.Get("LocHistory_ClearTitle"), ArabicUi.Get("LocHistory_ClearBody"), ArabicUi.Get("LocHistory_Clear"), ArabicUi.Get("LocCommon_Cancel")));
        yield return ("Library", () => CreateLibraryShotWindow(data, language, analyze: true));
        yield return ("Library-Empty", () => CreateLibraryShotWindow(data, language, analyze: false));
    }

    private static Window CreateLibraryShotWindow(string data, string language, bool analyze)
    {
        Dictionary<string, string> strings = LoadStrings(language == "ar-SA" ? "ArabicStrings.xaml" : "EnglishStrings.xaml");
        var vm = new LibraryAnalysisViewModel(RealRunner(), new FakePicker(), key => strings.TryGetValue(key, out string? value) ? value : key, static action => action());
        var window = new LibraryAnalysisWindow(vm);
        if (analyze)
        {
            string id = Guid.NewGuid().ToString("N")[..6];
            vm.LibraryRoot = AnalysisLibrary(data, "lib-" + id, ("Some Game (USA).bin", [1, 2]), ("Another Game (Europe) (En,Fr,De).iso", [3, 4, 5]), ("لعبة.chd", [6]));
            vm.OutputRoot = Path.Combine(data, "lib-out");
            vm.AddDatPath(WriteDat(Path.Combine(data, "dats-" + id), "l.dat", "Sony - PlayStation", new DatGameSpec("A", "USA", new DatRomSpec("Some Game (USA).bin", 2))));
            _ = window.Dispatcher.InvokeAsync(async () => await vm.StartCommand.ExecuteAsync(null));
            PumpUntil(window.Dispatcher, () => vm.HasOutcome && !vm.IsRunning, TimeSpan.FromSeconds(20));
        }

        return window;
    }

    // The main window: empty, a queue with every kind of row, a run in progress, a finished run, and its smallest size.
    private static void ShootMainWindow(string data, string output, string language, string suffix)
    {
        (MainWindow window, QueueRowStore store) = OpenSampleMainWindow(data, language, suffix);
        FooterStatusStripView footer = LayoutDescendants<FooterStatusStripView>(window).First();
        footer.SetReady();
        SaveShot(window, Path.Combine(output, "Main-Empty" + suffix + ".png"));

        store.AppendRange(SampleQueueRows());
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(300));
        footer.SetQueuedReady(1, 5);
        SaveShot(window, Path.Combine(output, "Main-Queue" + suffix + ".png"));

        QueueWorkspaceView view = LayoutDescendants<QueueWorkspaceView>(window).First();
        view.ShowRunSummary(SampleRunSummary());
        footer.SetCompleted(3, 1, 1);
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
        SaveShot(window, Path.Combine(output, "Main-Result" + suffix + ".png"));

        WindowBackdrop_Constrain(window, new Rect(0, 0, 683, 364));
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
        SaveShot(window, Path.Combine(output, "Main-Small" + suffix + ".png"));

        view.HideRunSummary();
        footer.SetQueuedReady(1, 5);
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
        SaveShot(window, Path.Combine(output, "Main-Small-Queue" + suffix + ".png"));

        store.Clear();
        footer.SetReady();
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(200));
        SaveShot(window, Path.Combine(output, "Main-Small-Empty" + suffix + ".png"));
        window.Close();
    }

    private static (MainWindow Window, QueueRowStore Store) OpenSampleMainWindow(string data, string language, string suffix)
    {
        AppSettings settings = AppSettings.CreateSafeDefaults();
        settings.UiLanguage = language;
        settings.Theme = suffix.EndsWith("Dark", StringComparison.Ordinal) ? "Dark" : "Light";
        string settingsPath = Path.Combine(data, "settings-" + suffix, "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        MainWindowBootstrap bootstrap = MainWindowBootstrap.CreateDefault(new AppSettingsService(settingsPath), settings, AppMetadata.CreateDefault(), RuntimeToolService.Instance);
        var queue = new QueueManager(bootstrap.WorkflowOrchestrator, () => settings, static () => string.Empty, maxConcurrentItems: 1);
        var window = new MainWindow(bootstrap, queue);
        window.Loaded -= (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), window, typeof(MainWindow).GetMethod("MainWindow_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        ShowForShot(window, language);
        return (window, (QueueRowStore)typeof(MainWindow).GetField("_queueRowStore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!);
    }

    private static QueueRowData[] SampleQueueRows()
    {
        static QueueRowData Row(string name, string state, string result = TaskFinalResultCodes.None, string detail = "", double progress = 0, string action = TaskActionCodes.ConvertToChd, long output = 0) => new()
        {
            ItemId = Guid.NewGuid(),
            OriginalPath = @"D:\Games\" + name,
            SourcePath = @"D:\Games\" + name,
            FileName = name,
            InputType = Path.GetExtension(name).TrimStart('.').ToUpperInvariant(),
            DetectedPlatform = "Sony PlayStation 2",
            RequestedAction = action,
            CurrentState = state,
            FinalResult = result,
            StatusDetail = detail,
            Progress = progress,
            IsProgressActive = progress is > 0 and < 100,
            InputBytes = 734_003_200,
            OutputBytes = output,
            OutputPath = output > 0 ? @"D:\CHD\" + Path.ChangeExtension(name, ".chd") : string.Empty
        };
        return
        [
            Row("Some Game (Europe) (En,Fr,De,Es,It).iso", TaskQueueStateCodes.Completed, TaskFinalResultCodes.Healthy, "LocConversion_Success", 100, output: 402_653_184),
            Row("لعبة عربية (Disc 1).cue", TaskQueueStateCodes.Converting, detail: "LocStatus_ConvertingSource", progress: 42),
            Row("Broken Disc (USA).iso", TaskQueueStateCodes.Failed, TaskFinalResultCodes.FailedConvert, "LocConversion_Failed", 100),
            Row("Already There (Japan).iso", TaskQueueStateCodes.Skipped, TaskFinalResultCodes.SkippedExists, "LocStatus_FinalOutputExists", 100),
            Row("A Very Long Game Name - The Complete Collectors Edition With Every Extra (Europe) (En,Fr,De,Es,It,Nl,Pt,Sv,No,Da) (Rev 2).iso", TaskQueueStateCodes.Pending)
        ];
    }

    private static RunSummaryCard SampleRunSummary()
    {
        HakamiqChdTool.App.Core.Session.SessionRunSummaryItem Item(bool done, bool failed, bool skipped) => new(done, failed, skipped, false, false, true, false, 0, 0, 0, 734_003_200, 402_653_184, null, "Game.iso", string.Empty);
        HakamiqChdTool.App.Core.Session.SessionRunMetrics metrics = HakamiqChdTool.App.Core.Session.SessionRunMetricsCalculator.ComputeMetrics([Item(true, false, false), Item(true, false, false), Item(true, false, false), Item(false, true, false), Item(false, false, true)]);
        return RunSummaryCardBuilder.Build(metrics, wasCancelled: false, TimeSpan.FromSeconds(754), ArabicUi.Get);
    }

    private static void ShowForShot(Window window, string language)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Left = -32000;
        window.Top = -32000;
        window.FlowDirection = language == "ar-SA" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        window.Show();
        PumpDispatcher(window.Dispatcher, TimeSpan.FromMilliseconds(window is HistoryWindow ? 900 : 350));
        window.UpdateLayout();
    }

    // At 150 percent, so small misalignments show.
    private static void SaveShot(Window window, string path)
    {
        const double scale = 1.5;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * scale), (int)Math.Ceiling(window.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(path);
        encoder.Save(file);
    }
}
