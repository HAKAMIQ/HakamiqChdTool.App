using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Recompress;
using Serilog;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HakamiqChdTool.App.ViewModels;

/// <summary>Recompresses one file; the production binding is <see cref="ChdRecompressService.RecompressAsync"/>.</summary>
public delegate Task<RecompressResult> RecompressRunner(
    string sourcePath,
    RecompressOptions options,
    IProgress<int> progress,
    IProgress<RecompressStage> stages,
    CancellationToken cancellationToken);

/// <summary>File and folder pickers, so the view model stays free of dialogs.</summary>
public interface IRecompressPicker
{
    IReadOnlyList<string> PickChdFiles();

    string? PickFolder(string titleKey);
}

public sealed record RecompressPresetOption(string Key, string Label)
{
    /// <summary>Screen readers speak this as the name of the list item.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// The Recompress CHD window: a list of CHD files, a compression choice, and either a target folder or
/// "replace the originals". Files run one at a time; Stop cancels the current file and leaves the rest waiting.
/// Start runs waiting, failed and stopped files, and files without gain when a choice changed.
/// </summary>
public sealed partial class RecompressViewModel : ObservableObject
{
    public const int MaxItems = 10_000;

    private readonly RecompressRunner _runner;
    private readonly IRecompressPicker _picker;
    private readonly Func<string, string> _text;
    private CancellationTokenSource? _cts;

    public RecompressViewModel(RecompressRunner runner, IRecompressPicker picker, Func<string, string> text, string? currentCompressionSetting)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _picker = picker ?? throw new ArgumentNullException(nameof(picker));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        PresetOptions =
        [
            new("preset:max", text("LocRecompress_PresetMax")),
            new("preset:balanced", text("LocRecompress_PresetBalanced")),
            new("preset:fast", text("LocRecompress_PresetFast")),
            new("preset:default", text("LocRecompress_PresetDefault"))
        ];
        _selectedPreset = PresetOptions.FirstOrDefault(option => string.Equals(option.Key, currentCompressionSetting, StringComparison.OrdinalIgnoreCase))
            ?? PresetOptions[0];
        _summaryText = string.Empty;
    }

    public ObservableCollection<RecompressItem> Items { get; } = [];

    public IReadOnlyList<RecompressPresetOption> PresetOptions { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private RecompressPresetOption _selectedPreset;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyPropertyChangedFor(nameof(IsOutputFolderEnabled))]
    private bool _replaceOriginal;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _keepBelowMinimum;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _outputFolder = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(AddFilesCommand), nameof(AddFolderCommand), nameof(ClearCommand), nameof(BrowseOutputCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditOptions), nameof(IsOutputFolderEnabled))]
    private bool _isRunning;

    public bool CanEditOptions => !IsRunning;

    public bool IsOutputFolderEnabled => !IsRunning && !ReplaceOriginal;

    [ObservableProperty]
    private string _summaryText;

    /// <summary>The file that runs now; the list scrolls to it.</summary>
    [ObservableProperty]
    private RecompressItem? _currentItem;

    public void AddPaths(IEnumerable<string> paths)
    {
        var known = new HashSet<string>(Items.Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (Items.Count >= MaxItems)
            {
                break;
            }

            string full;
            try
            {
                full = System.IO.Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!string.Equals(System.IO.Path.GetExtension(full), ".chd", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(full)
                || !known.Add(full))
            {
                continue;
            }

            long size;
            try
            {
                size = new FileInfo(full).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Items.Add(new RecompressItem(full, size, _text));
        }

        StartCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    public static IEnumerable<string> EnumerateChdFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*.chd", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        });

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddFiles() => AddPaths(_picker.PickChdFiles());

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddFolder()
    {
        string? folder = _picker.PickFolder("LocRecompress_PickSourceFolder");
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            AddPaths(EnumerateChdFiles(folder));
        }
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        Items.Clear();
        SummaryText = string.Empty;
        StartCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void BrowseOutput()
    {
        string? folder = _picker.PickFolder("LocRecompress_PickOutputFolder");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OutputFolder = folder;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        RecompressOptions options = CurrentOptions();
        RecompressItem[] queue = [.. Items.Where(item => item.ShouldRun(options))];
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var elapsed = Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < queue.Length && !_cts.IsCancellationRequested; i++)
            {
                RecompressItem item = queue[i];
                SummaryText = Fill("LocRecompress_RunPosition", Number(i + 1), Number(queue.Length));
                item.Begin(options);
                CurrentItem = item;
                item.Finish(await RunOneAsync(item, options, _cts.Token).ConfigureAwait(true));
            }
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            CurrentItem = null;
            IsRunning = false;
            SummaryText = BuildSummary() + RecompressItem.Separator(_text) + Fill("LocRecompress_Time", RunSummaryCardBuilder.FormatElapsed(elapsed.Elapsed));
        }
    }

    private async Task<RecompressResult> RunOneAsync(RecompressItem item, RecompressOptions options, CancellationToken token)
    {
        try
        {
            return await _runner(item.Path, options, new UiProgress<int>(item.ReportProgress), new UiProgress<RecompressStage>(item.ReportStage), token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return new RecompressResult(RecompressOutcome.Cancelled, item.Path, null, item.OriginalBytes, 0, ChdRecompressService.CancelledKey);
        }
        catch (Exception ex)
        {
            // One file must not end the run or the app; the row shows the reason.
            Log.Error(ex, "Recompressing {Source} failed unexpectedly.", item.Path);
            return new RecompressResult(RecompressOutcome.Failed, item.Path, null, item.OriginalBytes, 0, ChdRecompressService.FailedKey) { Detail = ex.Message };
        }
    }

    /// <summary>Posts to the window's thread in order; without one (tests) it runs at once.</summary>
    private sealed class UiProgress<T>(Action<T> handler) : IProgress<T>
    {
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public void Report(T value)
        {
            if (_context is null)
            {
                handler(value);
            }
            else
            {
                _context.Post(_ => handler(value), null);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _cts?.Cancel();

    /// <summary>"{0} of {1} files are smaller · {2} saved", then the other outcomes that occurred.</summary>
    public string BuildSummary()
    {
        RecompressItem[] smaller = [.. Items.Where(item => item.Outcome is RecompressOutcome.Saved or RecompressOutcome.Replaced)];
        long saved = smaller.Sum(item => Math.Max(0, item.OriginalBytes - item.NewBytes));
        string summary = Fill(
            "LocRecompress_Summary",
            Number(smaller.Length),
            Number(Items.Count(item => item.Outcome is not null)),
            RecompressItem.FormatSize(saved));
        return summary
            + Count("LocRecompress_SummaryKept", RecompressOutcome.KeptBelowMinimum)
            + Count("LocRecompress_SummarySkipped", RecompressOutcome.NoGain, RecompressOutcome.SkippedExists)
            + Count("LocRecompress_SummaryStopped", RecompressOutcome.Cancelled)
            + Count("LocRecompress_SummaryFailed", RecompressOutcome.Failed);
    }

    private string Count(string key, params RecompressOutcome[] outcomes)
    {
        int count = Items.Count(item => item.Outcome is RecompressOutcome outcome && outcomes.Contains(outcome));
        return count > 0 ? RecompressItem.Separator(_text) + Fill(key, Number(count)) : string.Empty;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private string Fill(string key, params string[] values)
    {
        string text = _text(key);
        for (int i = 0; i < values.Length; i++)
        {
            text = text.Replace("{" + Number(i) + "}", RecompressItem.Ltr(values[i]), StringComparison.Ordinal);
        }

        return text;
    }

    private RecompressOptions CurrentOptions() => new(
        SelectedPreset.Key,
        ReplaceOriginal,
        ReplaceOriginal ? null : OutputFolder.Trim(),
        KeepBelowMinimum && !ReplaceOriginal);

    private bool CanEdit() => !IsRunning;

    public void CancelRun() => _cts?.Cancel();

    private bool CanClear() => !IsRunning && Items.Count > 0;

    private bool CanStart() =>
        !IsRunning
        && (ReplaceOriginal || !string.IsNullOrWhiteSpace(OutputFolder))
        && CurrentOptions() is var options
        && Items.Any(item => item.ShouldRun(options));
}
