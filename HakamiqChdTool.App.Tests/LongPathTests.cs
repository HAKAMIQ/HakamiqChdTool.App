using HakamiqChdTool.App.Core.Queue;
using HakamiqChdTool.App.Core.Workflow;
using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using System.IO;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    // Source and output in folders far over 260 characters, with English and Arabic names. chdman 0.289 fails on such a path
    // unless it gets the extended-length form.
    private static void TestLongPathsWorkFromEndToEnd()
    {
        AssertEqual(@"C:\Games\a.cue", ConversionPathValidator.ToChdmanPath(@"C:\Games\a.cue"), "A normal path is passed as it is.");
        string longName = new('x', 250);
        AssertEqual(@"\\?\C:\Games\" + longName + ".cue", ConversionPathValidator.ToChdmanPath(@"C:\Games\" + longName + ".cue"), "A long path gets the prefix.");
        AssertEqual(@"\\?\UNC\server\share\" + longName, ConversionPathValidator.ToChdmanPath(@"\\server\share\" + longName), "A long network path too.");
        AssertEqual("cdlz," + longName + longName, ConversionPathValidator.ToChdmanPath("cdlz," + longName + longName), "An argument that is not a path stays as it is.");

        string chdman = RequireBundledChdman();
        string root = Path.Combine(Path.GetTempPath(), "hct-long-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string part in new[] { "Some Long Collection Folder Name ", "مجلد طويل لألعاب المجموعة " })
            {
                string source = root;
                for (int i = 0; i < 6; i++)
                {
                    source = Path.Combine(source, part + new string('n', 50) + i);
                }

                string cue = CreateCueBin(source, "Game", 0x5A);
                byte[] data = File.ReadAllBytes(Path.ChangeExtension(cue, ".bin"));
                AssertTrue(cue.Length > 400, "Test setup: the path is long; the Arabic one is over the 512 bytes chdman reads per descriptor line.");
                AppSettings settings = ProofSettings(source);
                WorkflowExecutionResult converted = RunWorkflow(chdman, settings, cue, TaskActionCodes.ConvertToChd);
                AssertEqual(QueueItemTerminalOutcome.Healthy, converted.TerminalSuccessOutcome, "The disc converts. Detail=" + converted.StatusDetail);
                AssertTrue(converted.SourceDeletionProofVerified && !File.Exists(cue), "Its data is compared like that of any other disc. Detail=" + converted.StatusDetail);

                settings.DeleteSourceAfterVerifiedExtraction = false;
                WorkflowExecutionResult extracted = RunWorkflow(chdman, settings, converted.OutputPath!, TaskActionCodes.RestoreDiscImageFromChd);
                AssertEqual(QueueItemTerminalOutcome.Extracted, extracted.TerminalSuccessOutcome, "The CHD extracts. Detail=" + extracted.StatusDetail);
                AssertTrue(File.ReadAllBytes(Path.ChangeExtension(extracted.OutputPath!, ".bin")).AsSpan().SequenceEqual(data), "The data is the same.");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
