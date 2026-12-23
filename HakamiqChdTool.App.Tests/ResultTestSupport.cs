using HakamiqChdTool.App.Models.Chd;
using HakamiqChdTool.App.Services;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private static bool IsStalled(ChdVerificationResult result) => result.Status == ChdVerificationStatus.Stalled;

    private const string StalledDetailKey = ChdVerificationService.StalledMessageKey;

    private static void SetStallBudget(TimeSpan? cpu, TimeSpan? sample = null) =>
        VerifyStallPolicy.ForTests = cpu is { } budget ? new VerifyStallPolicy(budget, sample ?? TimeSpan.FromMilliseconds(100)) : null;
}
