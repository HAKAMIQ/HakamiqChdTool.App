using HakamiqChdTool.App.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.Services.Recompress;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace HakamiqChdTool.App.ViewModels;

/// <summary>How a row looks; the state is also written in words.</summary>
public enum RecompressTone
{
    Neutral = 0,
    Working = 1,
    Success = 2,
    Skipped = 3,
    Failed = 4
}

/// <summary>One CHD in the Recompress window: its state, current step, sizes, saving, time, integrity and new file.</summary>
public sealed partial class RecompressItem : ObservableObject
{
    private readonly Func<string, string> _text;
    private RecompressStage _stage;

    public RecompressItem(string path, long originalBytes, Func<string, string> text)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        OriginalBytes = originalBytes;
        _stateText = text("LocRecompress_State_Waiting");
        _sizeText = Fill("LocRecompress_Original", FormatSize(originalBytes));
    }

    public string Path { get; }

    public string FileName { get; }

    public long OriginalBytes { get; }

    public long NewBytes { get; private set; }

    /// <summary>The choices of the last run; a file without gain runs again only when they change.</summary>
    public RecompressOptions? LastOptions { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string _stateText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string _sizeText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string _integrityText = string.Empty;

    [ObservableProperty]
    private string _outputPath = string.Empty;

    [ObservableProperty]
    private string _detailText = string.Empty;

    [ObservableProperty]
    private RecompressTone _tone;

    [ObservableProperty]
    private int _progress;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private bool _isWorking;

    [ObservableProperty]
    private RecompressOutcome? _outcome;

    /// <summary>Screen readers speak this as the name of the list item.</summary>
    public override string ToString() => FileName;

    public string AccessibleName => string.Join(", ", NonEmpty(FileName, StateText, IsWorking ? string.Empty : StatusText, SizeText, IntegrityText));

    public bool ShouldRun(RecompressOptions options) => Outcome switch
    {
        null or RecompressOutcome.Cancelled or RecompressOutcome.Failed or RecompressOutcome.SkippedExists => true,
        RecompressOutcome.NoGain => options != LastOptions,
        _ => false
    };

    public void Begin(RecompressOptions options)
    {
        LastOptions = options;
        Outcome = null;
        NewBytes = 0;
        IntegrityText = OutputPath = DetailText = string.Empty;
        SizeText = Fill("LocRecompress_Original", FormatSize(OriginalBytes));
        Tone = RecompressTone.Working;
        IsWorking = true;
        StateText = _text("LocRecompress_State_Working");
        ReportStage(RecompressStage.Reading);
    }

    public void ReportStage(RecompressStage stage)
    {
        if (!IsWorking)
        {
            return;
        }

        _stage = stage;
        StatusText = _text(StageKey(stage));
        Progress = 0;
        ProgressText = HasPercent(stage) ? Ltr("0%") : string.Empty;
    }

    public void ReportProgress(int percent)
    {
        if (!IsWorking || !HasPercent(_stage))
        {
            return;
        }

        Progress = Math.Clamp(percent, 0, 100);
        ProgressText = Ltr(Progress.ToString(CultureInfo.InvariantCulture) + "%");
    }

    public void Finish(RecompressResult result)
    {
        IsWorking = false;
        ProgressText = string.Empty;
        Outcome = result.Outcome;
        NewBytes = result.NewBytes;
        (string stateKey, Tone) = result.Outcome switch
        {
            RecompressOutcome.Saved => ("LocRecompress_State_Saved", RecompressTone.Success),
            RecompressOutcome.Replaced => ("LocRecompress_State_Replaced", RecompressTone.Success),
            RecompressOutcome.KeptBelowMinimum => ("LocRecompress_State_Kept", RecompressTone.Success),
            RecompressOutcome.NoGain or RecompressOutcome.SkippedExists => ("LocRecompress_State_Skipped", RecompressTone.Skipped),
            RecompressOutcome.Cancelled => ("LocRecompress_State_Stopped", RecompressTone.Neutral),
            _ => ("LocRecompress_State_Failed", RecompressTone.Failed)
        };
        StateText = _text(stateKey);
        StatusText = _text(result.MessageKey);
        IntegrityText = result.Integrity == RecompressIntegrity.NotChecked ? string.Empty : _text(IntegrityKey(result.Integrity));
        OutputPath = result.OutputPath ?? string.Empty;
        DetailText = result.Detail;
        SizeText = BuildSizeText(result);
    }

    private string BuildSizeText(RecompressResult result)
    {
        var parts = new List<string> { Fill("LocRecompress_Original", FormatSize(OriginalBytes)) };
        if (result.NewBytes > 0)
        {
            parts.Add(Fill("LocRecompress_New", FormatSize(result.NewBytes)));
            long saved = OriginalBytes - result.NewBytes;
            parts.Add(saved == 0
                ? _text("LocRecompress_SameSize")
                : Fill(saved > 0 ? "LocRecompress_SavedAmount" : "LocRecompress_LargerAmount", FormatSize(Math.Abs(saved)), FormatPercent(Math.Abs(saved), OriginalBytes)));
        }

        if (result.Elapsed > TimeSpan.Zero)
        {
            parts.Add(Fill("LocRecompress_Time", RunSummaryCardBuilder.FormatElapsed(result.Elapsed)));
        }

        return string.Join(Separator(_text), parts);
    }

    internal static string StageKey(RecompressStage stage) => stage switch
    {
        RecompressStage.Reading => "LocRecompress_Stage_Reading",
        RecompressStage.Compressing => "LocRecompress_Stage_Compressing",
        RecompressStage.Verifying => "LocRecompress_Stage_Verifying",
        RecompressStage.Comparing => "LocRecompress_Stage_Comparing",
        RecompressStage.Saving => "LocRecompress_Stage_Saving",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    internal static string IntegrityKey(RecompressIntegrity integrity) => integrity switch
    {
        RecompressIntegrity.VerifyFailed => "LocRecompress_Integrity_VerifyFailed",
        RecompressIntegrity.Mismatch => "LocRecompress_Integrity_Mismatch",
        RecompressIntegrity.Matched => "LocRecompress_Integrity_Matched",
        RecompressIntegrity.Verified => "LocRecompress_Integrity_Verified",
        _ => throw new ArgumentOutOfRangeException(nameof(integrity))
    };

    private static bool HasPercent(RecompressStage stage) => stage is RecompressStage.Compressing or RecompressStage.Verifying;

    private string Fill(string key, params string[] values)
    {
        string text = _text(key);
        for (int i = 0; i < values.Length; i++)
        {
            text = text.Replace("{" + i.ToString(CultureInfo.InvariantCulture) + "}", Ltr(values[i]), StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>In Arabic it carries a right-to-left mark, or a size and the count after it would swap places.</summary>
    internal static string Separator(Func<string, string> text) => " " + text("LocRunSummary_Separator").Trim() + " ";

    internal static string Ltr(string value) => BidiText.Words(value);

    /// <summary>Like the run summary, but a small difference is shown in KB or bytes instead of "0.0 MB".</summary>
    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => RunSummaryCardBuilder.FormatBytes(bytes),
        >= 1024 => string.Format(CultureInfo.InvariantCulture, "{0:0.0} KB", bytes / 1024d),
        _ => string.Format(CultureInfo.InvariantCulture, "{0} B", bytes)
    };

    /// <summary>Rounded down, so 0.999% is never shown as the 1% it did not reach.</summary>
    internal static string FormatPercent(long part, long whole)
    {
        double percent = whole > 0 ? part * 100d / whole : 0;
        return percent < 0.01
            ? "<0.01%"
            : string.Format(CultureInfo.InvariantCulture, percent < 1 ? "{0:0.00}%" : "{0:0.0}%", percent < 1 ? Math.Floor(percent * 100) / 100 : Math.Floor(percent * 10) / 10);
    }

    private static IEnumerable<string> NonEmpty(params string[] values)
    {
        foreach (string value in values)
        {
            if (!string.IsNullOrEmpty(value))
            {
                yield return value;
            }
        }
    }
}
