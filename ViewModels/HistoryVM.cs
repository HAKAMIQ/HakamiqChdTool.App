using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using Serilog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace HakamiqChdTool.App.ViewModels;

/// <summary>What the history window asks the user or Windows for, so the view model stays free of dialogs.</summary>
internal interface IHistoryDialogs
{
    bool ConfirmClear();

    /// <summary>The chosen .csv or .json path, or null.</summary>
    string? PickReportFile(string suggestedName);

    bool ShowInFolder(string path);
}

internal enum HistoryFilter
{
    All,
    LastRun,
    Unsuccessful
}

internal sealed record HistoryOption<T>(T Value, string Label)
{
    /// <summary>Screen readers speak this as the name of the list item.</summary>
    public override string ToString() => Label;
}

/// <summary>One operation as the list shows it.</summary>
internal sealed class HistoryRow
{
    private readonly Func<string, string> _text;

    public HistoryRow(OperationResult result, Func<string, string> text)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        Result = result ?? throw new ArgumentNullException(nameof(result));
    }

    public OperationResult Result { get; }

    public string FileName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Result.SourcePath));

    public string SourcePath => Result.SourcePath;

    public string OutputPath => Result.OutputPath;

    public string StateText => _text(OperationReport.StatusKey(Result.Status));

    public RecompressTone Tone => Result.Status switch
    {
        OperationStatus.Succeeded => Result.Integrity == OperationIntegrity.Different ? RecompressTone.Skipped : RecompressTone.Success,
        OperationStatus.Failed => RecompressTone.Failed,
        OperationStatus.Skipped => RecompressTone.Skipped,
        _ => RecompressTone.Neutral
    };

    /// <summary>Operation, date and duration. WPF turns a date with hyphens around in Arabic text, so it has slashes.</summary>
    public string SummaryText => string.Join(
        RecompressItem.Separator(_text),
        _text(OperationReport.KindKey(Result.Kind)),
        BidiText.Words(Result.StartedAt.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)),
        BidiText.Words(RunSummaryCardBuilder.FormatElapsed(Result.Elapsed)));

    public string ReasonText => OperationReport.ReasonText(Result, hideFolders: false, _text);

    /// <summary>Sizes and the data check; empty when neither is known.</summary>
    public string SizeText
    {
        get
        {
            var parts = new List<string>();
            if (Result.SourceBytes > 0)
            {
                string source = RecompressItem.FormatSize(Result.SourceBytes);
                parts.Add(BidiText.Words(Result.OutputBytes > 0 ? source + " → " + RecompressItem.FormatSize(Result.OutputBytes) : source));
            }

            if (Result.Integrity != OperationIntegrity.NotChecked)
            {
                parts.Add(_text(OperationReport.IntegrityKey(Result.Integrity)));
            }

            return string.Join(RecompressItem.Separator(_text), parts);
        }
    }

    public string AccessibleName => string.Join(". ", new[] { FileName, StateText, SummaryText, ReasonText, SizeText }.Where(static part => part.Length > 0).Select(static part => part.TrimEnd('.')));

    public override string ToString() => AccessibleName;
}

/// <summary>The history window: finished operations, a filter, a report of what is shown, and how long operations are kept.</summary>
internal sealed partial class HistoryViewModel : ObservableObject
{
    private readonly OperationHistory _history;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly IHistoryDialogs _dialogs;
    private readonly Func<string, string> _text;
    private readonly string _version;
    private IReadOnlyList<HistoryRow> _all = [];

    public HistoryViewModel(OperationHistory history, AppSettings settings, Action saveSettings, IHistoryDialogs dialogs, Func<string, string> text, string version)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _saveSettings = saveSettings ?? throw new ArgumentNullException(nameof(saveSettings));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _version = version ?? string.Empty;
        FilterOptions =
        [
            new(HistoryFilter.All, text("LocHistory_FilterAll")),
            new(HistoryFilter.LastRun, text("LocHistory_FilterLastRun")),
            new(HistoryFilter.Unsuccessful, text("LocHistory_FilterUnsuccessful"))
        ];
        _selectedFilter = FilterOptions[0];
        RetentionOptions =
        [
            new(30, text("LocHistory_Keep30")),
            new(90, text("LocHistory_Keep90")),
            new(365, text("LocHistory_Keep365")),
            new(0, text("LocHistory_KeepAll"))
        ];
        _selectedRetention = RetentionOptions.FirstOrDefault(option => option.Value == settings.OperationHistoryDays) ?? RetentionOptions[1];
        _isRecording = settings.OperationHistoryEnabled;
    }

    public IReadOnlyList<HistoryOption<HistoryFilter>> FilterOptions { get; }

    public IReadOnlyList<HistoryOption<int>> RetentionOptions { get; }

    [ObservableProperty]
    private IReadOnlyList<HistoryRow> _rows = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand))]
    private HistoryRow? _selectedRow;

    [ObservableProperty]
    private HistoryOption<HistoryFilter> _selectedFilter;

    [ObservableProperty]
    private HistoryOption<int> _selectedRetention;

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private bool _hideFolders;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    /// <summary>Reads the file away from the window's thread and keeps the filter.</summary>
    public async Task RefreshAsync()
    {
        IReadOnlyList<OperationResult> results = await Task.Run(_history.Load).ConfigureAwait(true);
        _all = [.. results.Select(result => new HistoryRow(result, _text))];
        ApplyFilter();
    }

    partial void OnSelectedFilterChanged(HistoryOption<HistoryFilter> value) => ApplyFilter();

    partial void OnIsRecordingChanged(bool value)
    {
        _settings.OperationHistoryEnabled = value;
        _saveSettings();
    }

    partial void OnSelectedRetentionChanged(HistoryOption<int> value)
    {
        _settings.OperationHistoryDays = value.Value;
        _saveSettings();
        _ = TrimAndRefreshAsync();
    }

    private async Task TrimAndRefreshAsync()
    {
        await Task.Run(_history.Trim).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    private void ApplyFilter()
    {
        Rows = SelectedFilter.Value switch
        {
            HistoryFilter.LastRun when _all.Count > 0 => [.. _all.Where(row => row.Result.RunId == _all[0].Result.RunId)],
            HistoryFilter.Unsuccessful => [.. _all.Where(static row => row.Result.Status is OperationStatus.Failed or OperationStatus.Stopped)],
            _ => _all
        };
        SummaryText = BuildSummary();
        ExportCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    /// <summary>"12 completed · 1 failed": only the results that occur.</summary>
    private string BuildSummary() => string.Join(
        RecompressItem.Separator(_text),
        Enum.GetValues<OperationStatus>()
            .Select(status => (Status: status, Count: Rows.Count(row => row.Result.Status == status)))
            .Where(static entry => entry.Count > 0)
            .Select(entry => BidiText.Words(entry.Count.ToString(CultureInfo.InvariantCulture)) + " " + _text(OperationReport.StatusKey(entry.Status))));

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        string? path = _dialogs.PickReportFile("CHD Tool " + DateTime.Now.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture));
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        OperationResult[] results = [.. Rows.Select(static row => row.Result)];
        bool hide = HideFolders;
        try
        {
            await Task.Run(() => WriteReport(path, results, hide)).ConfigureAwait(true);
            SummaryText = _text("LocHistory_Exported");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Warning(ex, "The history report could not be written.");
            SummaryText = _text("LocHistory_ExportFailed");
        }
    }

    // Written beside the target first, so a full disk does not leave half a report under the chosen name.
    private void WriteReport(string path, OperationResult[] results, bool hideFolders)
    {
        string staged = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
            {
                if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    OperationReport.WriteJson(stream, results, hideFolders, _text, _version);
                }
                else
                {
                    OperationReport.WriteCsv(stream, results, hideFolders, _text, WindowsRegion.ListSeparator());
                }
            }

            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private async Task ClearAsync()
    {
        if (!_dialogs.ConfirmClear())
        {
            return;
        }

        bool cleared = await Task.Run(_history.Clear).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
        if (!cleared)
        {
            SummaryText = _text("LocHistory_ClearFailed");
        }
    }

    [RelayCommand(CanExecute = nameof(CanShowInFolder))]
    private void ShowInFolder()
    {
        string? path = new[] { SelectedRow!.OutputPath, SelectedRow.SourcePath }.FirstOrDefault(static path => path.Length > 0 && Path.Exists(path));
        if (path is null || !_dialogs.ShowInFolder(path))
        {
            SummaryText = _text("LocHistory_FileGone");
        }
    }

    private bool CanExport() => Rows.Count > 0;

    private bool CanClear() => _all.Count > 0;

    private bool CanShowInFolder() => SelectedRow is not null;
}
