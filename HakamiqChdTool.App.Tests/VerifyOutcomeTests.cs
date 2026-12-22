using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.Views;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private static void TestVerificationResultNeedsAFinishedCheck()
    {
        foreach (string code in new[] { TaskFinalResultCodes.None, TaskFinalResultCodes.Cancelled, TaskFinalResultCodes.SourceUnreadable, TaskFinalResultCodes.Unsupported })
        {
            var item = new TaskQueueItemViewModel { RequestedAction = TaskActionCodes.VerifyChd, FinalResult = code };
            AssertEqual(string.Empty, item.VerificationResultBadgeText, "A check that ended as '" + code + "' must not be called valid.");
            AssertFalse(item.HasVerificationResult, "A check that ended as '" + code + "' has no result to show.");
        }

        var healthy = new TaskQueueItemViewModel { RequestedAction = TaskActionCodes.VerifyChd, FinalResult = TaskFinalResultCodes.Healthy };
        AssertEqual(ArabicUi.Get("LocQueue_VerificationBadgeInternallyValid"), healthy.VerificationResultBadgeText, "A finished check is valid.");
        AssertTrue(healthy.HasVerificationResult, "A finished check has a result.");

        var failed = new TaskQueueItemViewModel { RequestedAction = TaskActionCodes.VerifyChd, FinalResult = TaskFinalResultCodes.FailedVerify };
        AssertEqual(ArabicUi.Get("LocQueue_VerificationBadgeInvalid"), failed.VerificationResultBadgeText, "A failed check is invalid.");
        AssertTrue(failed.HasVerificationResult, "A failed check has a result.");

        // The queue sets the state of a finished row before its result code, and the code may stay empty.
        foreach ((string state, string badge) in new[]
        {
            (TaskQueueStateCodes.Completed, ArabicUi.Get("LocQueue_VerificationBadgeInternallyValid")),
            (TaskQueueStateCodes.Failed, ArabicUi.Get("LocQueue_VerificationBadgeInvalid")),
            (TaskQueueStateCodes.Cancelled, string.Empty),
            (TaskQueueStateCodes.ReadingFile, string.Empty)
        })
        {
            var raised = new List<string?>();
            var row = new TaskQueueItemViewModel { RequestedAction = TaskActionCodes.VerifyChd };
            row.PropertyChanged += (_, change) => raised.Add(change.PropertyName);
            row.CurrentState = state;
            AssertEqual(badge, row.VerificationResultBadgeText, "The result of a check in the state '" + state + "' without a code.");
            AssertEqual(badge.Length > 0, row.HasVerificationResult, "The result button in the state '" + state + "' without a code.");
            AssertTrue(raised.Contains(nameof(row.HasVerificationResult)), "The row must hear about the result button.");
        }
    }

    // Runs in the UI child: the outcome depends on the real words.
    private static void CheckVerificationResultOutcome()
    {
        static QueueVerifyOutcome Outcome(IntegrityValidationState state, string finalResult)
        {
            string badge = QueueVerificationResultPresenter.BuildVerificationResultBadgeText(state, finalResult, isVerificationReport: true, logPath: null);
            return QueueVerificationResultPresenter.BuildVerifyView("Game.chd", "Game", badge, state, null, string.Empty, null).Outcome;
        }

        AssertEqual(QueueVerifyOutcome.Valid, Outcome(IntegrityValidationState.None, TaskFinalResultCodes.Healthy), "A finished check without Redump.");
        AssertEqual(QueueVerifyOutcome.Valid, Outcome(IntegrityValidationState.Verified, TaskFinalResultCodes.Healthy), "A Redump match.");
        AssertEqual(QueueVerifyOutcome.Unconfirmed, Outcome(IntegrityValidationState.NoRedumpMatch, TaskFinalResultCodes.Healthy), "No Redump match.");
        AssertEqual(QueueVerifyOutcome.Unconfirmed, Outcome(IntegrityValidationState.NoDat, TaskFinalResultCodes.Healthy), "No database.");
        AssertEqual(QueueVerifyOutcome.Failed, Outcome(IntegrityValidationState.Failed, TaskFinalResultCodes.Healthy), "A Redump mismatch.");
        AssertEqual(QueueVerifyOutcome.Failed, Outcome(IntegrityValidationState.None, TaskFinalResultCodes.FailedVerify), "A failed check.");
        AssertEqual(QueueVerifyOutcome.Failed, Outcome(IntegrityValidationState.NoDat, TaskFinalResultCodes.FailedVerify), "A failed check without a database.");

        // The dialog shows each outcome with its own icon and colour.
        foreach ((IntegrityValidationState state, string result, string icon, string iconBrush, string textBrush) in new[]
        {
            (IntegrityValidationState.None, TaskFinalResultCodes.Healthy, "Icon.Success", "Brush.Success", "Brush.Success"),
            (IntegrityValidationState.NoRedumpMatch, TaskFinalResultCodes.Healthy, "Icon.Info", "Brush.Accent.Text", "Brush.Text.Primary"),
            (IntegrityValidationState.None, TaskFinalResultCodes.FailedVerify, "Icon.Error", "Brush.Error", "Brush.Error")
        })
        {
            string badge = QueueVerificationResultPresenter.BuildVerificationResultBadgeText(state, result, isVerificationReport: true, logPath: null);
            var dialog = new VerificationResultDialog(QueueVerificationResultPresenter.BuildVerifyView("Game.chd", "Game", badge, state, null, string.Empty, null));
            AssertTrue(ReferenceEquals(dialog.FindResource(icon), dialog.ResultStatusIcon.Data), result + "/" + state + ": the icon.");
            AssertTrue(ReferenceEquals(dialog.FindResource(iconBrush), dialog.ResultStatusIcon.Fill), result + "/" + state + ": the icon colour.");
            AssertTrue(ReferenceEquals(dialog.FindResource(textBrush), dialog.ResultStatusValue.Foreground), result + "/" + state + ": the text colour.");
            dialog.Close();
        }
    }
}
