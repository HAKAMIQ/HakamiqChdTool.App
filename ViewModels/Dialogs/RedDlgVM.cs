using CommunityToolkit.Mvvm.Input;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace HakamiqChdTool.App.ViewModels.Dialogs;

public sealed partial class RedumpDetailsDialogViewModel : INotifyPropertyChanged
{
    private const string UnknownKey = "LocRedumpDetails_Value_Unknown";
    private const string UnavailableKey = "LocRedumpDetails_Value_Unavailable";
    private const string NoSuggestedNameKey = "LocRedumpDetails_NoSuggestedName";
    private const string NoUsefulHashesKey = "LocRedumpDetails_NoUsefulHashes";
    private const string HashesPendingKey = "LocRedumpDetails_HashesPending";
    private const string StatusNoteMatchedKey = "LocRedumpDetails_StatusNoteMatched";
    private const string StatusNotePartialKey = "LocRedumpDetails_StatusNotePartial";
    private const string StatusNoteNoDatabaseKey = "LocRedumpDetails_StatusNoteNoDatabase";
    private const string StatusNoteConflictedKey = "LocRedumpDetails_StatusNoteConflicted";
    private const string StatusNoteModifiedOrCorruptKey = "LocRedumpDetails_StatusNoteModifiedOrCorrupt";
    private const string StatusNoteGenericKey = "LocRedumpDetails_StatusNoteGeneric";
    private const string StatusIncompleteKey = "LocDeepHash_StatusIncomplete";
    private const string StatusNoDatabaseKey = "LocDeepHash_StatusNoDatabase";
    private const string StatusConflictingMatchKey = "LocDeepHash_StatusConflictingMatch";
    private const string StatusModifiedKey = "LocDeepHash_StatusModified";
    private const string Ps3DecryptedNotOriginalKey = "LocRedumpV2_Ps3DecryptedNotOriginal";
    private const string CopyNameUnavailableKey = "LocRedumpDetails_CopyNameUnavailable";
    private const string CopyNameSuccessKey = "LocRedumpDetails_CopyNameSuccess";
    private const string CopyNameFailedKey = "LocRedumpDetails_CopyNameFailed";
    private const string CopyHashesUnavailableKey = "LocRedumpDetails_CopyHashesUnavailable";
    private const string CopyHashesSuccessKey = "LocRedumpDetails_CopyHashesSuccess";
    private const string CopyHashesFailedKey = "LocRedumpDetails_CopyHashesFailed";


    private readonly IRedumpDetailsTextCopyService _textCopyService;
    private readonly IRedumpDetailsFeedbackTimer _feedbackTimer;
    private string _copyFeedbackText = string.Empty;
    private bool _isCopyFeedbackVisible;
    private bool _isCopyFeedbackError;
    private double _copyFeedbackOpacity;

    public RedumpDetailsDialogViewModel(
        TaskQueueItemViewModel item,
        bool canApplyName,
        IRedumpDetailsTextCopyService textCopyService,
        IRedumpDetailsFeedbackTimer feedbackTimer)
    {
        ArgumentNullException.ThrowIfNull(item);
        _textCopyService = textCopyService ?? throw new ArgumentNullException(nameof(textCopyService));
        _feedbackTimer = feedbackTimer ?? throw new ArgumentNullException(nameof(feedbackTimer));

        DeepHashAnalysisResult? result = item.RedumpResult;

        string status = CleanTechnicalText(item.RedumpStatusDisplay);
        Status = status.Length == 0 ? Text(UnknownKey) : status;
        IsVerificationInProgress = item.IntegrityState == IntegrityValidationState.Validating;
        ShowVerificationResult = item.IntegrityState is not (IntegrityValidationState.None or IntegrityValidationState.Validating);
        VerificationTone = ResolveVerificationTone(item.IntegrityState);

        SuggestedNameRaw = CleanTechnicalText(item.SuggestedStandardName);
        HasSuggestedName = SuggestedNameRaw.Length > 0;
        SuggestedName = HasSuggestedName ? SuggestedNameRaw : Text(NoSuggestedNameKey);
        CanApplyName = canApplyName;

        string gameName = FirstMatchValue(result, result?.MatchedGameName, static match => match.GameName);
        DisplayTitle = gameName.Length == 0 ? item.FileName : gameName;

        ConsoleTypeName = InferConsoleTypeName(CleanSystemName(FirstMatchValue(result, result?.MatchedSystemName, static match => match.SystemName) is { Length: > 0 } matched
            ? matched
            : item.PlatformBadgeDisplay));

        SizeDisplay = BuildSize(result, item.FileSizeDisplay);
        HashesSummary = BuildHashes(result);
        StatusNote = ShowVerificationResult ? BuildStatusNote(item) : string.Empty;
        ShowStatusBadge = ShowVerificationResult
            && !string.Equals(Status, StatusNote, StringComparison.OrdinalIgnoreCase);
        HashesEmptyText = Text(IsVerificationInProgress ? HashesPendingKey : NoUsefulHashesKey);

        CopyNameCommand = new RelayCommand(CopyName);
        CopyHashesCommand = new RelayCommand(CopyHashes);
        CloseCommand = new RelayCommand(RequestClose);
        ApplyNameCommand = new RelayCommand(RequestApplyName, () => CanApplyName);
    }

    public string Status { get; }
    public string StatusNote { get; }
    public bool IsVerificationInProgress { get; }
    public bool ShowVerificationResult { get; }
    public string VerificationTone { get; }
    public bool ShowStatusBadge { get; }
    public string DisplayTitle { get; }
    public string ConsoleTypeName { get; }
    public string SizeDisplay { get; }
    public string SuggestedNameRaw { get; }
    public string SuggestedName { get; }

    /// <summary>False when <see cref="SuggestedName"/> is a sentence saying that no name was found.</summary>
    public bool HasSuggestedName { get; }
    public string HashesSummary { get; }
    public string HashesEmptyText { get; }
    public bool CanApplyName { get; }

    public IRelayCommand CopyNameCommand { get; }
    public IRelayCommand CopyHashesCommand { get; }
    public IRelayCommand CloseCommand { get; }
    public IRelayCommand ApplyNameCommand { get; }

    public string CopyFeedbackText
    {
        get => _copyFeedbackText;
        private set => SetProperty(ref _copyFeedbackText, value);
    }

    public bool IsCopyFeedbackVisible
    {
        get => _isCopyFeedbackVisible;
        private set => SetProperty(ref _isCopyFeedbackVisible, value);
    }

    public bool IsCopyFeedbackError
    {
        get => _isCopyFeedbackError;
        private set => SetProperty(ref _isCopyFeedbackError, value);
    }

    public double CopyFeedbackOpacity
    {
        get => _copyFeedbackOpacity;
        private set => SetProperty(ref _copyFeedbackOpacity, value);
    }

    public bool HasCopyableHashes => HashesSummary.Length > 0;

    public event Action<bool>? CloseRequested;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void DisposeFeedbackTimer()
    {
        _feedbackTimer.Dispose();
    }

    private void RequestClose()
    {
        CloseRequested?.Invoke(false);
    }

    private void RequestApplyName()
    {
        if (!CanApplyName)
        {
            return;
        }

        CloseRequested?.Invoke(true);
    }

    private void CopyName()
    {
        if (!HasSuggestedName)
        {
            ShowCopyFeedback(Text(CopyNameUnavailableKey), isError: true);
            return;
        }

        TryCopyText(SuggestedNameRaw, CopyNameSuccessKey, CopyNameFailedKey);
    }

    private void CopyHashes()
    {
        if (!HasCopyableHashes)
        {
            ShowCopyFeedback(Text(CopyHashesUnavailableKey), isError: true);
            return;
        }

        TryCopyText(HashesSummary, CopyHashesSuccessKey, CopyHashesFailedKey);
    }

    private void TryCopyText(string value, string successKey, string failureKey)
    {
        bool copied = _textCopyService.TrySetText(value);
        ShowCopyFeedback(Text(copied ? successKey : failureKey), isError: !copied);
    }

    private void ShowCopyFeedback(string message, bool isError)
    {
        _feedbackTimer.Stop();

        CopyFeedbackText = message;
        IsCopyFeedbackError = isError;
        IsCopyFeedbackVisible = true;
        CopyFeedbackOpacity = 1d;

        _feedbackTimer.Restart(HideCopyFeedback);
    }

    private void HideCopyFeedback()
    {
        IsCopyFeedbackVisible = false;
        CopyFeedbackOpacity = 0d;
        CopyFeedbackText = string.Empty;
        IsCopyFeedbackError = false;
    }

    private bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return false;
        }

        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private static string ResolveVerificationTone(IntegrityValidationState state)
    {
        return state switch
        {
            IntegrityValidationState.Verified => "Success",
            IntegrityValidationState.NoDat or IntegrityValidationState.NoDirectRedump or IntegrityValidationState.NoRedumpMatch => "Warning",
            IntegrityValidationState.Failed or IntegrityValidationState.Error or IntegrityValidationState.Unsupported => "Error",
            IntegrityValidationState.Validating => "Progress",
            _ => "Neutral"
        };
    }

    /// <summary>The system without the name of its maker, which the names in Redump begin with.</summary>
    private static string InferConsoleTypeName(string systemName)
    {
        if (systemName is "" or "-")
        {
            return Text(UnknownKey);
        }

        (string Token, string DisplayName)[] manufacturers =
        [
            ("Microsoft", "Microsoft"),
            ("Nintendo", "Nintendo"),
            ("PlayStation", "Sony"),
            ("Sony", "Sony"),
            ("Sega", "Sega"),
            ("NEC", "NEC"),
            ("TurboGrafx", "NEC"),
            ("PC Engine", "NEC"),
            ("SNK", "SNK"),
            ("Neo Geo", "SNK"),
            ("Atari", "Atari"),
            ("Bandai", "Bandai"),
            ("WonderSwan", "Bandai"),
            ("Panasonic", "Panasonic"),
            ("Philips", "Philips"),
            ("Commodore", "Commodore"),
            ("Amiga", "Commodore"),
            ("Fujitsu", "Fujitsu"),
            ("FM Towns", "Fujitsu"),
            ("Sharp", "Sharp"),
            ("X68000", "Sharp"),
            ("Apple", "Apple"),
            ("IBM", "IBM"),
            ("Sinclair", "Sinclair"),
            ("Amstrad", "Amstrad"),
            ("Coleco", "Coleco"),
            ("Mattel", "Mattel"),
            ("Nokia", "Nokia"),
            ("Tandy", "Tandy"),
            ("VTech", "VTech"),
            ("Casio", "Casio"),
            ("Tiger", "Tiger")
        ];

        foreach ((string token, string displayName) in manufacturers)
        {
            if (systemName.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                string name = systemName.StartsWith(displayName, StringComparison.OrdinalIgnoreCase)
                    ? systemName[displayName.Length..].Trim(' ', '-', '\u2014', '/', '\\', ':')
                    : systemName;
                return name.Length == 0 ? systemName : name;
            }
        }

        return systemName;
    }
}
