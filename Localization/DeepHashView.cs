using HakamiqChdTool.App.Services;
using System;
using System.Linq;

namespace HakamiqChdTool.App.Localization;

/// <summary>Words for a Redump result. Decisions use the result itself, never these words.</summary>
public static class DeepHashAnalysisPresenter
{
    private const string TipUnmatchedFilesHeaderKey = "LocDeepHash_TipUnmatchedFilesHeader";

    public static string Status(DeepHashAnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return ArabicUi.Get(result.StatusMessageKey);
    }

    /// <summary>The reason of the result, with the names of the files that did not match.</summary>
    public static string Message(DeepHashAnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (string.IsNullOrWhiteSpace(result.DetailTooltipKey))
        {
            return string.Empty;
        }

        string message = result.DetailArgs.Count == 0
            ? ArabicUi.Get(result.DetailTooltipKey)
            : ArabicUi.Format(result.DetailTooltipKey, [.. result.DetailArgs]);

        return result.UnmatchedFileNames.Count == 0
            ? message
            : message
                + Environment.NewLine + Environment.NewLine
                + ArabicUi.Get(TipUnmatchedFilesHeaderKey)
                + Environment.NewLine
                + string.Join(
                    Environment.NewLine,
                    result.UnmatchedFileNames.Select(static name => "• " + BidiText.FileName(name)));
    }
}
