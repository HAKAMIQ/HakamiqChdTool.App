using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.ViewModels;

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
    }
}
