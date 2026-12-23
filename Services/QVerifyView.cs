using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace HakamiqChdTool.App.Services;

/// <summary>How the result dialog marks the result. The words are in <see cref="QueueVerifyView.Status"/>.</summary>
public enum QueueVerifyOutcome
{
    /// <summary>The CHD passed its check.</summary>
    Valid,

    /// <summary>The CHD passed its own check, but no Redump entry confirms it.</summary>
    Unconfirmed,

    Failed
}

/// <summary>What the check of a row found. Everything the dialog says and how it looks follows from this, never from its words.</summary>
public enum QueueVerifyBadge
{
    /// <summary>There is no finished check to show.</summary>
    None,
    InternallyValid,
    RedumpMatched,
    RedumpMismatch,
    NoRedumpMatch,
    NoDirectRedump,
    NoDatabase,
    RedumpUnsupported,

    /// <summary>The Redump comparison ended with an error, which says nothing about the file.</summary>
    NotCompared,

    /// <summary>chdman did not start or did not finish, so the file is neither good nor damaged.</summary>
    NotFinished,

    /// <summary>chdman finished and reported that the CHD is not good.</summary>
    Invalid
}

public sealed record QueueVerifyView(
    string Title,
    string Message,
    string FileLabel,
    string FileName,
    string StatusLabel,
    string Status,
    string DetailsTitle,
    string Details,
    string CaveatTitle,
    string Caveat,
    string FailureActionTitle,
    string FailureAction,
    ChdProbeReportView? ChdLogicalReport,
    QueueVerifyOutcome Outcome = QueueVerifyOutcome.Valid)
{
    public bool HasCaveat => !string.IsNullOrWhiteSpace(Caveat);

    public bool HasFailureAction => !string.IsNullOrWhiteSpace(FailureAction);

    public bool HasChdLogicalReport => ChdLogicalReport?.HasMetrics == true;
}

public static class QueueVerificationResultPresenter
{
    public static string BuildOperationLogDisplay(bool hasLogPath, string logPathDisplay)
    {
        return hasLogPath
            ? ArabicUi.Format("LocQueue_OperationLogDisplay", logPathDisplay)
            : string.Empty;
    }

    public static bool IsVerificationReport(
        string requestedAction,
        string finalResult,
        IntegrityValidationState integrityState)
    {
        return string.Equals(requestedAction, TaskActionCodes.VerifyChd, StringComparison.Ordinal)
            || string.Equals(finalResult, TaskFinalResultCodes.FailedVerify, StringComparison.Ordinal)
            || integrityState != IntegrityValidationState.None;
    }

    public static string BuildOperationReportTitle(bool isVerificationReport)
    {
        return ArabicUi.Get(isVerificationReport
            ? "LocQueue_VerificationReportTitle"
            : "LocQueue_OperationReportTitle");
    }

    public static string BuildOperationReportMessage(
        bool isVerificationReport,
        string? integrityStatusMessage,
        string queueRowDisplayDetailArabic,
        string operationLogDisplay)
    {
        string primary = ResolvePrimaryDetail(
            isVerificationReport,
            integrityStatusMessage,
            queueRowDisplayDetailArabic);

        if (!isVerificationReport && !string.IsNullOrWhiteSpace(operationLogDisplay))
        {
            return string.IsNullOrWhiteSpace(primary)
                ? operationLogDisplay
                : primary + Environment.NewLine + operationLogDisplay;
        }

        return primary;
    }

    public static bool HasVerificationResult(
        bool isVerificationReport,
        string? logPath)
    {
        return isVerificationReport || IsVerificationLogPath(logPath);
    }

    /// <param name="statusDetail">The text resource key of the reason, which tells a failed check from one that did not finish.</param>
    public static QueueVerifyBadge ResolveBadge(
        IntegrityValidationState integrityState,
        string finalResult,
        bool isVerificationReport,
        string? logPath,
        string? statusDetail = null)
    {
        // A check that failed or did not finish stays so, whatever Redump could say about the file.
        if (string.Equals(finalResult, TaskFinalResultCodes.FailedVerify, StringComparison.Ordinal))
        {
            return statusDetail?.Trim() is ChdVerificationService.StalledMessageKey
                or ChdVerificationService.ToolStartFailedMessageKey
                or ChdVerificationService.ToolExecutionFailedMessageKey
                ? QueueVerifyBadge.NotFinished
                : QueueVerifyBadge.Invalid;
        }

        switch (integrityState)
        {
            case IntegrityValidationState.Verified: return QueueVerifyBadge.RedumpMatched;
            case IntegrityValidationState.Failed: return QueueVerifyBadge.RedumpMismatch;
            case IntegrityValidationState.Error: return QueueVerifyBadge.NotCompared;
            case IntegrityValidationState.NoRedumpMatch: return QueueVerifyBadge.NoRedumpMatch;
            case IntegrityValidationState.NoDirectRedump: return QueueVerifyBadge.NoDirectRedump;
            case IntegrityValidationState.NoDat: return QueueVerifyBadge.NoDatabase;
            case IntegrityValidationState.Unsupported: return QueueVerifyBadge.RedumpUnsupported;
        }

        // Only a check that finished well may be called valid: a stopped or unreadable one proved nothing.
        bool finishedWell = finalResult is TaskFinalResultCodes.Healthy
            or TaskFinalResultCodes.Moved
            or TaskFinalResultCodes.Extracted;
        return finishedWell && (isVerificationReport || IsVerificationLogPath(logPath))
            ? QueueVerifyBadge.InternallyValid
            : QueueVerifyBadge.None;
    }

    public static string BadgeText(QueueVerifyBadge badge) => badge switch
    {
        QueueVerifyBadge.InternallyValid => ArabicUi.Get("LocQueue_VerificationBadgeInternallyValid"),
        QueueVerifyBadge.RedumpMatched => ArabicUi.Get("LocQueue_VerificationBadgeRedumpMatched"),
        QueueVerifyBadge.RedumpMismatch => ArabicUi.Get("LocQueue_VerificationBadgeMismatch"),
        QueueVerifyBadge.NoRedumpMatch => ArabicUi.Get("LocDeepHash_StatusModified"),
        QueueVerifyBadge.NoDirectRedump => ArabicUi.Get("LocDeepHash_StatusUnsupportedDirect"),
        QueueVerifyBadge.NoDatabase => ArabicUi.Get("LocDeepHash_StatusNoDatabase"),
        QueueVerifyBadge.RedumpUnsupported => ArabicUi.Get("LocDeepHash_StatusUnsupported"),
        QueueVerifyBadge.NotCompared => ArabicUi.Get("LocQueue_VerificationBadgeNotCompared"),
        QueueVerifyBadge.NotFinished => ArabicUi.Get("LocQueue_VerificationBadgeNotFinished"),
        QueueVerifyBadge.Invalid => ArabicUi.Get("LocQueue_VerificationBadgeInvalid"),
        _ => string.Empty
    };

    public static QueueVerifyOutcome Outcome(QueueVerifyBadge badge) => badge switch
    {
        QueueVerifyBadge.InternallyValid or QueueVerifyBadge.RedumpMatched => QueueVerifyOutcome.Valid,
        QueueVerifyBadge.Invalid or QueueVerifyBadge.RedumpMismatch => QueueVerifyOutcome.Failed,
        _ => QueueVerifyOutcome.Unconfirmed
    };

    public static QueueVerifyView BuildVerifyView(
        string? fileName,
        string fileTitleDisplay,
        QueueVerifyBadge badge,
        string rowDetail,
        ChdProbeReportView? chdLogicalReport)
    {
        string status = badge == QueueVerifyBadge.None ? rowDetail : BadgeText(badge);
        string fileDisplay = string.IsNullOrWhiteSpace(fileName) ? fileTitleDisplay : fileName.Trim();
        QueueVerifyOutcome outcome = Outcome(badge);
        string details = badge switch
        {
            QueueVerifyBadge.InternallyValid => ArabicUi.Get("LocQueue_VerificationResultInternalDetails"),
            QueueVerifyBadge.RedumpMatched => ArabicUi.Get("LocQueue_VerificationResultScopeRedumpMatched"),
            QueueVerifyBadge.NoRedumpMatch => ArabicUi.Get("LocQueue_VerificationResultScopeNoRedumpMatch"),
            QueueVerifyBadge.NoDatabase => ArabicUi.Get("LocQueue_VerificationResultScopeNoDat"),
            QueueVerifyBadge.NoDirectRedump => ArabicUi.Get("LocQueue_VerificationResultScopeNoDirectRedump"),
            QueueVerifyBadge.RedumpUnsupported => ArabicUi.Get("LocQueue_VerificationResultScopeUnsupported"),
            QueueVerifyBadge.NotCompared => ArabicUi.Get("LocQueue_VerificationResultScopeNotCompared"),
            QueueVerifyBadge.Invalid or QueueVerifyBadge.RedumpMismatch => ArabicUi.Get("LocQueue_VerificationResultFailureDetails"),
            _ => rowDetail
        };

        // "A good check does not promise that the game runs" fits only a check that ended.
        string caveat = outcome == QueueVerifyOutcome.Failed || badge is QueueVerifyBadge.NotFinished or QueueVerifyBadge.None
            ? string.Empty
            : ArabicUi.Get("LocQueue_VerificationResultPlayableCaveat");

        string action = badge == QueueVerifyBadge.NotFinished ? ArabicUi.Get("LocQueue_VerificationResultNotFinishedAction")
            : outcome == QueueVerifyOutcome.Failed ? ArabicUi.Get("LocQueue_VerificationResultFailureAction")
            : string.Empty;

        return new QueueVerifyView(
            ArabicUi.Get("LocQueue_VerificationResultDialogTitle"),
            BuildVerificationResultMessage(fileDisplay, status, details, caveat, action),
            ArabicUi.Get("LocQueue_VerificationResultFileLabel"),
            fileDisplay,
            ArabicUi.Get("LocQueue_VerificationResultStatusLabel"),
            status,
            ArabicUi.Get("LocQueue_VerificationResultDetailsTitle"),
            details,
            ArabicUi.Get("LocQueue_VerificationResultWarningTitle"),
            caveat,
            ArabicUi.Get("LocQueue_VerificationResultActionTitle"),
            action,
            chdLogicalReport,
            outcome);
    }

    private static string BuildVerificationResultMessage(
        string fileDisplay,
        string status,
        string details,
        string caveat,
        string failureAction)
    {
        var sections = new List<string>
        {
            ArabicUi.Format("LocQueue_VerificationResultFileLine", fileDisplay),
            ArabicUi.Format("LocQueue_VerificationResultStatusLine", status),
            details
        };

        if (!string.IsNullOrWhiteSpace(caveat))
        {
            sections.Add(caveat);
        }

        if (!string.IsNullOrWhiteSpace(failureAction))
        {
            sections.Add(failureAction);
        }

        return string.Join(Environment.NewLine + Environment.NewLine, sections);
    }

    private static string ResolvePrimaryDetail(
        bool isVerificationReport,
        string? integrityStatusMessage,
        string queueRowDisplayDetailArabic)
    {
        if (isVerificationReport
            && !string.IsNullOrWhiteSpace(integrityStatusMessage)
            && !string.Equals(integrityStatusMessage, "-", StringComparison.Ordinal))
        {
            return integrityStatusMessage;
        }

        return queueRowDisplayDetailArabic;
    }

    private static bool IsVerificationLogPath(string? logPath)
    {
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return false;
        }

        string fileName = Path.GetFileName(logPath.Trim());
        return fileName.StartsWith("verify_", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("info_", StringComparison.OrdinalIgnoreCase);
    }
}
