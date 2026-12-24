using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Library;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.Views;
using System;
using System.Windows;
using HakamiqChdTool.App.Ui.WpfAdapters;

namespace HakamiqChdTool.App;

public partial class MainWindow
{
    private OptionsWindow? _openOptionsDialog;

    // One Options window at a time: a second request (tray menu, automation) brings the open one forward.
    internal void OpenOptionsDialog(string? initialTabKey = null)
    {
        if (_openOptionsDialog is not null)
        {
            _openOptionsDialog.Activate();
            return;
        }

        OptionsWindow dialog;
        try
        {
            dialog = new OptionsWindow(_settings)
            {
                Owner = this
            };

            if (!string.IsNullOrWhiteSpace(initialTabKey))
            {
                dialog.SelectTab(initialTabKey);
            }
        }
        catch (Exception ex)
        {
            global::Serilog.Log.Error(ex, "Options window construction failed.");
            SetFooterStatus(MainWindowMessages.StartupRuntimeErrorBody(RuntimeDiagnosticFormatter.SummarizeException(ex)));
            ShowNoticeDialog(
                MainWindowMessages.StartupRuntimeErrorTitle,
                MainWindowMessages.StartupRuntimeErrorBody(RuntimeDiagnosticFormatter.SummarizeException(ex)));
            return;
        }

        bool appliedDuringDialog = false;

        void ApplySettings(AppSettings settings)
        {
            string previousLanguage = AppLanguageService.NormalizeLanguageName(_settings.UiLanguage);
            string requestedLanguage = AppLanguageService.NormalizeLanguageName(settings.UiLanguage);
            bool languageChanged = !string.Equals(previousLanguage, requestedLanguage, StringComparison.OrdinalIgnoreCase);

            bool previousExplorerMenu = _settings.ExplorerMenuEnabled;
            _settings.CopyFrom(settings);
            _queue.UpdateMaxConcurrentItems(_settings.MaxConcurrentConversions);
            HakamiqChdTool.App.Services.HelperToolPriority.Mode = _settings.ChdmanPriorityMode;
            _settings.UiLanguage = requestedLanguage;

            if (languageChanged)
            {
                AppLanguageService.Instance.SetLanguage(requestedLanguage);
                _settings.UiLanguage = AppLanguageService.Instance.CurrentLanguageName;

                ApplySettingsToUiWithoutLanguageChange();
                UpdateHeaderModeText();
                UpdateUiState();
                PersistSettings();

                global::Serilog.Log.Information(
                    "Options language changed live. PreviousLanguage={PreviousLanguage}, CurrentLanguage={CurrentLanguage}, ActiveTab={ActiveTab}",
                    previousLanguage,
                    _settings.UiLanguage,
                    dialog.ActiveTabKey);
            }
            else
            {
                ApplySettingsToUi();
                UpdateHeaderModeText();
                UpdateUiState();
                PersistSettings();
            }

            ApplyExplorerMenuSetting(previousExplorerMenu, languageChanged);
            if (_launchIntakeReady)
            {
                ApplyWatchFolderSetting();
            }
            appliedDuringDialog = true;
        }

        void Dialog_SettingsApplied(object? sender, OptionsAppliedEventArgs e)
        {
            ApplySettings(e.Settings);
        }

        dialog.SettingsApplied += Dialog_SettingsApplied;

        bool? result;
        _openOptionsDialog = dialog;
        try
        {
            result = dialog.ShowDialog();
        }
        finally
        {
            _openOptionsDialog = null;
            dialog.SettingsApplied -= Dialog_SettingsApplied;
        }

        if (result == true && !appliedDuringDialog)
        {
            ApplySettings(dialog.ResultSettings);
        }
    }

    internal void OpenAboutDialog()
    {
        var aboutInfo = AboutInfoFactory.Create(_appMetadata);
        var aboutVm = new AboutWindowViewModel(aboutInfo, _externalLinkService);
        var dialog = new AboutWindow(aboutVm)
        {
            Owner = this
        };

        dialog.ShowDialog();
    }

    private LibraryAnalysisWindow? _libraryAnalysisWindow;

    // Read-only and non-modal; one window (and so one analysis session) at a time.
    internal void OpenLibraryAnalysisDialog()
    {
        if (_libraryAnalysisWindow is not null)
        {
            _libraryAnalysisWindow.Activate();
            return;
        }

        LibraryAnalysisWindow window;
        try
        {
            var service = new LibraryAnalysisService();
            var viewModel = new LibraryAnalysisViewModel(
                service.AnalyzeAsync,
                new OptionsPickerService(),
                confirm: key => MessageBox.Show(this, (string)FindResource(key),
                    (string)FindResource("LocLib_Title"), MessageBoxButton.OKCancel, MessageBoxImage.Warning)
                    == MessageBoxResult.OK);
            window = new LibraryAnalysisWindow(viewModel)
            {
                Owner = this
            };
        }
        catch (Exception ex)
        {
            global::Serilog.Log.Error(ex, "Library analysis window construction failed.");
            ShowNoticeDialog(
                MainWindowMessages.StartupRuntimeErrorTitle,
                MainWindowMessages.StartupRuntimeErrorBody(RuntimeDiagnosticFormatter.SummarizeException(ex)));
            return;
        }

        window.Closed += (_, _) => _libraryAnalysisWindow = null;
        _libraryAnalysisWindow = window;
        window.Show();
    }
    private RecompressWindow? _recompressWindow;

    // Non-modal; one window at a time. Runs on its own, outside the queue.
    internal void OpenRecompressWindow()
    {
        if (_recompressWindow is not null)
        {
            _recompressWindow.Activate();
            return;
        }

        RecompressWindow window;
        try
        {
            string chdman = _chdmanPathResolver.ResolvePath(_settings);
            window = new RecompressWindow { Owner = this };
            var runId = Guid.NewGuid();
            var viewModel = new RecompressViewModel(
                async (path, options, progress, stages, token) =>
                {
                    OperationMeasure measure = OperationMeasure.Start(OperationKind.Recompress, path);
                    var result = await new HakamiqChdTool.App.Services.Recompress.ChdRecompressService(chdman, new ChdInfoService(), new ChdVerificationService())
                        .RecompressAsync(path, options, progress, token, stages)
                        .ConfigureAwait(false);
                    OperationHistory.Current?.Append(measure.Finish(result) with { RunId = runId });
                    return result;
                },
                window,
                ArabicUi.Get,
                _settings.CompressionCodecs);
            window.Attach(viewModel);
        }
        catch (Exception ex)
        {
            global::Serilog.Log.Error(ex, "Recompress window construction failed.");
            ShowNoticeDialog(
                MainWindowMessages.StartupRuntimeErrorTitle,
                MainWindowMessages.StartupRuntimeErrorBody(RuntimeDiagnosticFormatter.SummarizeException(ex)));
            return;
        }

        window.Closed += (_, _) => _recompressWindow = null;
        _recompressWindow = window;
        window.Show();
    }

    private XboxWindow? _xboxWindow;

    // Non-modal; one window at a time. Runs the pinned Xbox tools on its own, outside the queue and CHD.
    internal void OpenXboxWindow()
    {
        if (_xboxWindow is not null)
        {
            _xboxWindow.Activate();
            return;
        }

        XboxWindow window;
        try
        {
            var service = new HakamiqChdTool.App.Services.Xbox.XboxConvertService(new ExternalToolProcessRunner());
            window = new XboxWindow { Owner = this };
            var runId = Guid.NewGuid();
            var viewModel = new XboxViewModel(
                service.DetectAsync,
                async (path, output, format, token) =>
                {
                    OperationMeasure measure = OperationMeasure.Start(OperationKind.Xbox, path);
                    var result = await service.ConvertAsync(path, output, format, token).ConfigureAwait(false);
                    OperationHistory.Current?.Append(measure.Finish(result) with { RunId = runId });
                    return result;
                },
                window,
                ArabicUi.Get,
                HakamiqChdTool.App.Services.Xbox.XboxFormats.Parse(_settings.Xbox360Format),
                format =>
                {
                    _settings.Xbox360Format = HakamiqChdTool.App.Services.Xbox.XboxFormats.ToSetting(format);
                    PersistSettings();
                });
            window.Attach(viewModel);
        }
        catch (Exception ex)
        {
            global::Serilog.Log.Error(ex, "Xbox window construction failed.");
            ShowNoticeDialog(
                MainWindowMessages.StartupRuntimeErrorTitle,
                MainWindowMessages.StartupRuntimeErrorBody(RuntimeDiagnosticFormatter.SummarizeException(ex)));
            return;
        }

        window.Closed += (_, _) => _xboxWindow = null;
        _xboxWindow = window;
        window.Show();
    }

    private HistoryWindow? _historyWindow;

    internal void OpenHistoryWindow()
    {
        if (_historyWindow is not null)
        {
            _historyWindow.Activate();
            return;
        }

        if (OperationHistory.Current is not { } history)
        {
            return;
        }

        HistoryWindow window;
        try
        {
            window = new HistoryWindow { Owner = this };
            window.Attach(new HistoryViewModel(history, _settings, PersistSettings, window, ArabicUi.Get, typeof(App).Assembly.GetName().Version?.ToString(3) ?? string.Empty), history);
        }
        catch (Exception ex)
        {
            global::Serilog.Log.Error(ex, "History window construction failed.");
            ShowNoticeDialog(
                MainWindowMessages.StartupRuntimeErrorTitle,
                MainWindowMessages.StartupRuntimeErrorBody(RuntimeDiagnosticFormatter.SummarizeException(ex)));
            return;
        }

        window.Closed += (_, _) => _historyWindow = null;
        _historyWindow = window;
        window.Show();
    }
}
