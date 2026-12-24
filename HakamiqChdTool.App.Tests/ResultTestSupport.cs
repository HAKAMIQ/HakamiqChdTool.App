using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.ViewModels.Virtualization;

namespace HakamiqChdTool.App.Tests;

// How the app hands results to its rows and dialogs. The tests of the results themselves go through here only.
internal static partial class Program
{
    private static void ShowRedumpResult(TaskQueueItemViewModel item, DeepHashAnalysisResult result) =>
        item.SetIntegrityView(result.State, result.StatusMessageKey, result.DetailTooltipKey, result);

    private static void StoreRedumpResult(QueueRowData row, DeepHashAnalysisResult result)
    {
        row.IntegrityState = result.State;
        row.IntegrityMessage = result.StatusMessageKey;
        row.IntegrityDetail = result.DetailTooltipKey;
        row.RedumpResult = result;
    }

    private static QueueVerifyView VerifyViewFor(IntegrityValidationState state, string finalResult, string statusDetail = "") =>
        QueueVerificationResultPresenter.BuildVerifyView(
            "Game.chd",
            "Game",
            QueueVerificationResultPresenter.ResolveBadge(state, finalResult, isVerificationReport: true, logPath: null, statusDetail),
            Localization.ArabicUi.IntegrityStatusText(statusDetail),
            null);

    private static bool IsStalled(ChdVerificationResult result) => result.Status == ChdVerificationStatus.Stalled;

    private const string StalledDetailKey = ChdVerificationService.StalledMessageKey;

    private static void SetStallBudget(TimeSpan? cpu, TimeSpan? sample = null) =>
        VerifyStallPolicy.ForTests = cpu is { } budget ? new VerifyStallPolicy(budget, sample ?? TimeSpan.FromMilliseconds(100)) : null;
}
