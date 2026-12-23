using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using HakamiqChdTool.App.ViewModels;
using HakamiqChdTool.App.ViewModels.Dialogs;
using HakamiqChdTool.App.ViewModels.Virtualization;
using HakamiqChdTool.App.Views;
using System.Collections;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private static readonly string[] ResultLanguages = ["ar-SA", "en-US"];

    private static string PlainText(string value) => Regex.Replace(value, "[\u200E\u200F\u202A-\u202E\u2060\u2066-\u2069]", string.Empty);

    /// <summary>Every status a Redump check can end with: all of its texts in the resources, so a new one cannot be missed.</summary>
    private static List<DeepHashAnalysisResult> EveryRedumpResult(Application app)
    {
        DeepHashFileDigest[] hashed =
        [
            new(@"C:\Games\Sample Game (Europe) (Track 1).bin", 734_003_200, Hash('a', 32), Hash('b', 40), "0a1b2c3d"),
            new(@"C:\Games\Sample Game (Europe) (Track 2).bin", 47_040_000, Hash('c', 32), Hash('d', 40), "4e5f6071")
        ];
        DeepHashMatch[] matches = [.. hashed.Select((file, i) => new DeepHashMatch(
            file.Path, file.SizeBytes, file.Md5, file.Sha1, file.Crc32, "Sony - PlayStation 2 - Datfile (4321) (2026-01-02 03-04-05)",
            "Sample Game (Europe)", $"Sample Game (Europe) (Track {i + 1}).bin", "MD5+SHA1", file.Crc32, "Europe", "1.01"))];

        string[] keys = [.. app.Resources.MergedDictionaries.SelectMany(static d => AllKeys(d)).Where(static key =>
            key.StartsWith("Loc" + "DeepHash_Status", StringComparison.Ordinal)
            || key.StartsWith("Loc" + "RedumpV2_Status", StringComparison.Ordinal)
            || key is "LocRedumpV2_Ps3DecryptedNotOriginal" or "LocRedumpV2_Ps3JbIrdOnly").Distinct()];
        AssertTrue(keys.Length >= 15, "Test setup: the status texts were found: " + keys.Length);

        var results = new List<DeepHashAnalysisResult>();
        foreach (string key in keys)
        {
            (IntegrityValidationState state, string detail, object?[] args) = key switch
            {
                _ when key.Contains("_StatusVerified", StringComparison.Ordinal) => (IntegrityValidationState.Verified, "LocDeepHash_TipVerifiedHeader", []),
                "LocDeepHash_StatusModified" => (IntegrityValidationState.NoRedumpMatch, "LocDeepHash_TipNoRedumpMatch", []),
                "LocDeepHash_StatusIncomplete" => (IntegrityValidationState.Failed, "LocDeepHash_TipPartialMatch", new object?[] { 1, 2 }),
                "LocDeepHash_StatusConflictingMatch" => (IntegrityValidationState.Failed, "LocDeepHash_TipConflictingMatches", []),
                "LocDeepHash_StatusNoDatabase" => (IntegrityValidationState.NoDat, "LocDeepHash_TipNoDatabase", []),
                "LocDeepHash_StatusMissingPlatformDatabase" => (IntegrityValidationState.NoDat, "LocDeepHash_TipMissingPlatformDatabase", new object?[] { "PlayStation 2" }),
                "LocDeepHash_StatusRequiresRawImage" or "LocDeepHash_StatusUnsupportedDirect" => (IntegrityValidationState.NoDirectRedump, "LocDeepHash_TipNoTrackFiles", []),
                "LocDeepHash_StatusError" => (IntegrityValidationState.Error, "LocDeepHash_TipHashFailed", []),
                "LocDeepHash_StatusInputReadFailure" => (IntegrityValidationState.Error, "LocDeepHash_TipResolveFailed", []),
                _ => (IntegrityValidationState.Unsupported, "LocRedumpV2_NormalizeDolphinUnavailable", [])
            };
            bool matched = state == IntegrityValidationState.Verified;
            bool scanned = matched || state is IntegrityValidationState.NoRedumpMatch or IntegrityValidationState.Failed;
            results.Add(new DeepHashAnalysisResult(
                state, key, detail, args, scanned ? hashed : [], matched ? matches : [],
                key == "LocDeepHash_StatusIncomplete" ? ["Sample Game (Europe) (Track 2).bin"] : [],
                matched ? "Sample Game (Europe).cue" : "", matched ? matches[0].SystemName : "", matched ? "Sample Game (Europe)" : "",
                matched ? 2 : 0, scanned ? 2 : 0));
        }

        // Matched by the CHD data fingerprint: nothing was scanned, and the database entry still knows the hashes.
        results.Add(new DeepHashAnalysisResult(
            IntegrityValidationState.Verified, "LocRedumpV2_StatusVerifiedFastPath", "LocRedumpV2_DetailFastPath", [], [],
            [matches[0] with { FilePath = @"C:\Games\Sample Game.chd" }], [], "Sample Game (Europe).chd", matches[0].SystemName, "Sample Game (Europe)", 1, 1));
        return results;

        static string Hash(char first, int length) => first + new string('1', length - 1);
        static IEnumerable<string> AllKeys(ResourceDictionary dictionary) =>
            dictionary.Keys.Cast<object>().OfType<string>().Concat(dictionary.MergedDictionaries.SelectMany(static d => AllKeys(d)));
    }

    // Runs in a UI child with the real words of both languages.
    private static void CheckRedumpResults(Application app)
    {
        var failures = new List<string>();
        void Check(bool condition, string message)
        {
            if (!condition)
            {
                failures.Add(message);
            }
        }

        ApplyLayoutTestLanguage(app, "en-US");
        List<DeepHashAnalysisResult> results = EveryRedumpResult(app);
        var tones = new Dictionary<string, string>();
        foreach (string language in ResultLanguages)
        {
            string other = language == "ar-SA" ? "en-US" : "ar-SA";
            foreach (DeepHashAnalysisResult result in results)
            {
                string name = $"{language} {result.StatusMessageKey}{(result.HashedFiles.Count == 0 && result.Matches.Count > 0 ? " (fingerprint)" : "")}: ";

                // The scan ends while the other language is in use; the words follow the language, not the moment.
                ApplyLayoutTestLanguage(app, other);
                QueueRowData row = NamedQueueRow("Sample Game.cue");
                var item = new TaskQueueItemViewModel(row) { DetectedPlatform = "PlayStation 2" };
                ShowRedumpResult(item, result);
                item.SuggestedStandardName = result.SuggestedStandardName;
                StoreRedumpResult(row, result);
                row.SuggestedStandardName = result.SuggestedStandardName;
                row.DetectedPlatform = "PlayStation 2";

                ApplyLayoutTestLanguage(app, language);
                string status = ArabicUi.Get(result.StatusMessageKey);

                // Also after the row left the screen and came back, which builds it again from the stored row.
                foreach ((string when, TaskQueueItemViewModel shown) in new[] { ("", item), ("back on screen, ", new TaskQueueItemViewModel(row)) })
                {
                    string at = name + when;
                    Check(PlainText(shown.RedumpStatusDisplay) == PlainText(status), at + $"the row says '{PlainText(shown.RedumpStatusDisplay)}' instead of '{PlainText(status)}'");
                    var view = new RedumpDetailsDialogViewModel(shown, true, new NoCopy(), new NoTimer());
                    Check(PlainText(view.Status) == PlainText(status), at + $"the status is '{view.Status}' instead of '{PlainText(status)}'");
                    Check(view.ShowVerificationResult && !view.IsVerificationInProgress, at + "the result is shown");
                    Check(view.StatusNote.Length > 0 && !view.StatusNote.Contains("Loc", StringComparison.Ordinal), at + "the reason has words: " + view.StatusNote);
                    Check(view.StatusNote != ArabicUi.Get("LocRedumpDetails_StatusNoteGeneric"), at + "the known reason is given");
                    Check(tones.TryAdd(result.StatusMessageKey, view.VerificationTone) || tones[result.StatusMessageKey] == view.VerificationTone, at + "the tone is the same in every language");

                    if (result.State == IntegrityValidationState.Verified)
                    {
                        Check(view.StatusNote == ArabicUi.Get("LocRedumpDetails_StatusNoteMatched"), at + "a match is explained as a match: " + view.StatusNote);
                        Check(view.VerificationTone == "Success", at + "a match looks like one");
                        Check(view.DisplayTitle == "Sample Game (Europe)", at + "the game is '" + view.DisplayTitle + "'");
                        Check(view.HasSuggestedName && PlainText(view.SuggestedName) == result.SuggestedStandardName, at + "the name is '" + view.SuggestedName + "'");
                    }

                    if (result.HashedFiles.Count + result.Matches.Count > 0)
                    {
                        long bytes = result.HashedFiles.Count > 0 ? result.HashedFiles.Sum(static f => f.SizeBytes) : result.Matches.Sum(static m => m.SizeBytes);
                        Check(view.SizeDisplay.Contains(bytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), at + "the size is '" + view.SizeDisplay + "'");
                        // Without a match the console is the one the app found itself, by its short name as in the row.
                        Check(view.ConsoleTypeName == (result.Matches.Count > 0 ? "PlayStation 2" : "PS2"), at + "the console is '" + view.ConsoleTypeName + "'");

                        string hashes = view.HashesSummary;
                        IEnumerable<(string Crc, string Md5, string Sha1)> expected = result.HashedFiles.Count > 0
                            ? result.HashedFiles.Select(static f => (f.Crc32, f.Md5, f.Sha1))
                            : result.Matches.Select(static m => (m.Crc32, m.Md5, m.Sha1));
                        int count = expected.Count();
                        foreach ((string crc, string md5, string sha1) in expected)
                        {
                            foreach (string value in new[] { crc, md5, sha1 })
                            {
                                int seen = Regex.Count(hashes, Regex.Escape(value));
                                Check(seen == 1, at + $"the hash {value} is shown {seen} times");
                            }
                        }

                        Check(Regex.Count(hashes, "MD5") == count, at + $"{Regex.Count(hashes, "MD5")} MD5 lines for {count} files");
                        foreach (string empty in new[] { "Unavailable", "Unknown", ArabicUi.Get("LocRedumpDetails_Value_Unavailable"), ArabicUi.Get("LocRedumpDetails_Value_Unknown") })
                        {
                            Check(!(hashes + view.SizeDisplay + view.ConsoleTypeName).Contains(empty, StringComparison.Ordinal), at + "'" + empty + "' although the value is known");
                        }

                        Check(view.HasCopyableHashes, at + "the hashes can be copied");
                    }
                    else
                    {
                        Check(!view.HasCopyableHashes, at + "there are no hashes to copy");
                    }
                }
            }

            // States that are not a result of the comparison.
            foreach ((IntegrityValidationState state, string code) in new[]
            {
                (IntegrityValidationState.Validating, "LocIntegrity_Scanning"), (IntegrityValidationState.Error, "LocIntegrity_ErrorGeneric")
            })
            {
                var item = new TaskQueueItemViewModel(NamedQueueRow("Sample Game.cue"));
                item.SetIntegrityView(state, code, "LocDeepHash_TipHashFailed");
                Check(PlainText(item.RedumpStatusDisplay) == PlainText(ArabicUi.Get(code)), $"{language} {code}: the row says '{PlainText(item.RedumpStatusDisplay)}'");
                string progress = language == "ar-SA" ? "حساب البصمة 42%" : "Hashing 42%";
                item.SetIntegrityView(state, progress, string.Empty);
                Check(PlainText(item.RedumpStatusDisplay) == progress, $"{language}: progress words are shown as '{PlainText(item.RedumpStatusDisplay)}'");
            }
        }

        // The dialog lays out every result without cut text.
        foreach (string language in ResultLanguages)
        {
            ApplyLayoutTestLanguage(app, language);
            foreach (DeepHashAnalysisResult result in results)
            {
                var item = new TaskQueueItemViewModel(NamedQueueRow("Sample Game.cue")) { DetectedPlatform = "PlayStation 2" };
                ShowRedumpResult(item, result);
                item.SuggestedStandardName = result.SuggestedStandardName;
                var dialog = new RedumpDetailsDialog(new RedumpDetailsDialogViewModel(item, true, new NoCopy(), new NoTimer()))
                {
                    ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = 0
                };
                dialog.Show();
                dialog.UpdateLayout();
                foreach (TextBlock text in LayoutDescendants<TextBlock>(dialog).Where(static t => t.IsVisible && t.TextTrimming == TextTrimming.None && t.TextWrapping == TextWrapping.NoWrap))
                {
                    Check(text.DesiredSize.Width <= text.ActualWidth + text.Margin.Left + text.Margin.Right + 1, $"{language} {result.StatusMessageKey}: cut text '{text.Text}'");
                }

                dialog.Close();
            }
        }

        AssertTrue(failures.Count == 0, failures.Count + " wrong Redump texts:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(40)));
    }

    /// <summary>The characters of the text in the order the eye meets them from the left, line by line, as WPF drew them.</summary>
    private static string DrawnText(TextBlock block)
    {
        var glyphs = new List<(double Line, double X, char Char)>();
        for (TextPointer? at = block.ContentStart; at is not null; at = at.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (at.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text)
            {
                continue;
            }

            string run = at.GetTextInRun(LogicalDirection.Forward);
            for (int i = 0; i < run.Length; i++)
            {
                if (PlainText(run[i].ToString()).Length == 0)
                {
                    continue;
                }

                // The middle of the character: its leading edge and the leading edge of the next position.
                Rect from = at.GetPositionAtOffset(i, LogicalDirection.Forward)!.GetCharacterRect(LogicalDirection.Forward);
                Rect to = at.GetPositionAtOffset(i + 1, LogicalDirection.Backward)!.GetCharacterRect(LogicalDirection.Backward);
                double x = (from.X + to.X) / 2;
                glyphs.Add((Math.Round(from.Y), block.FlowDirection == FlowDirection.RightToLeft ? -x : x, run[i]));
            }
        }

        return string.Concat(glyphs.OrderBy(static g => g.Line).ThenBy(static g => g.X).Select(static g => g.Char));
    }

    // "7-Zip" was drawn as "Zip-7" in Arabic, and "SHA-1" as "1-SHA". This looks at what WPF drew, not at the text it was given.
    private static void CheckTechnicalNamesInArabic(Application app)
    {
        ApplyLayoutTestLanguage(app, "ar-SA");
        var failures = new List<string>();
        TextBlock Draw(string text)
        {
            var block = new TextBlock
            {
                Text = text, FontFamily = new FontFamily("Segoe UI"), FontSize = 14, FlowDirection = FlowDirection.RightToLeft,
                Language = System.Windows.Markup.XmlLanguage.GetLanguage("ar-SA")
            };
            NumberSubstitution.SetSubstitution(block, NumberSubstitutionMethod.European);
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            block.Arrange(new Rect(block.DesiredSize));
            block.UpdateLayout();
            return block;
        }

        AssertTrue(DrawnText(Draw("أداة 7-Zip هنا")).Contains("Zip-7", StringComparison.Ordinal), "Test setup: without marks WPF draws the name backwards.");

        // The list of tools in Settings, from the same call the window uses.
        var options = new OptionsViewModel();
        options.SetBundledTools(HakamiqChdTool.App.Services.ExternalTools.BundledToolsCheck.Check(AppContext.BaseDirectory));
        foreach (BundledToolRow tool in options.BundledTools)
        {
            string drawn = DrawnText(Draw(tool.Title));
            if (drawn != PlainText(tool.Title))
            {
                failures.Add($"tool '{PlainText(tool.Title)}' is drawn '{drawn}'");
            }
        }

        AssertTrue(options.BundledTools.Any(static t => PlainText(t.Title).StartsWith("7-Zip ", StringComparison.Ordinal)), "7-Zip is in the list.");

        // Every sentence of the app with a name made of letters and digits.
        int names = 0;
        foreach (DictionaryEntry entry in app.Resources.MergedDictionaries.SelectMany(static d => Entries(d)))
        {
            if (entry is not { Key: string key, Value: string text }
                || text.Contains('|') || !Regex.IsMatch(text, "[\u0621-\u064A]"))
            {
                continue;
            }

            string? drawn = null;
            foreach (Match name in Regex.Matches(PlainText(text), @"[A-Za-z0-9]+(?:[ .\-][A-Za-z0-9]+)+"))
            {
                if (!name.Value.Any(char.IsAsciiDigit) || !name.Value.Any(char.IsAsciiLetter))
                {
                    continue;
                }

                names++;
                drawn ??= DrawnText(Draw(text.ReplaceLineEndings(" ")));
                if (!drawn.Contains(name.Value, StringComparison.Ordinal))
                {
                    failures.Add($"{key}: '{name.Value}' is drawn in another order: {drawn}");
                }
            }
        }

        AssertTrue(names > 15, "Test setup: names were found in the texts: " + names);
        foreach (string name in new[] { "Game (Europe) (Disc 2).chd", "SHA-256", "v3.0.0-rc3", "MODE1/2352", @"C:\Games\Disc 1\a-2.iso" })
        {
            string drawn = DrawnText(Draw("تعذر فتح " + BidiText.Technical(name) + " الآن"));
            if (!drawn.Contains(name, StringComparison.Ordinal))
            {
                failures.Add($"'{name}' inside a sentence is drawn: {drawn}");
            }
        }

        AssertTrue(failures.Count == 0, failures.Count + " names in the wrong order:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(40)));

        static IEnumerable<DictionaryEntry> Entries(ResourceDictionary dictionary) =>
            dictionary.Keys.OfType<string>().Where(static k => k.StartsWith("Loc", StringComparison.Ordinal)).Select(k => new DictionaryEntry(k, dictionary[k])).Concat(dictionary.MergedDictionaries.SelectMany(static d => Entries(d)));
    }

    // A row that ended badly says why, or that it failed. It never says that the operation is running.
    private static void CheckFailureTexts(Application app)
    {
        var failures = new List<string>();
        foreach (string language in ResultLanguages)
        {
            ApplyLayoutTestLanguage(app, language);
            string running = PlainText(ArabicUi.Get("LocStatus_GenericActivity"));
            string own = language == "ar-SA" ? "تعذر فتح الملف لأنه مستخدم." : "The file is in use by another program.";
            foreach (string code in new[] { TaskFinalResultCodes.Failed, TaskFinalResultCodes.FailedConvert, TaskFinalResultCodes.FailedVerify, TaskFinalResultCodes.FailedExtract, TaskFinalResultCodes.SourceUnreadable, TaskFinalResultCodes.PasswordRequired })
            {
                foreach (string detail in new[] { own, "Zugriff verweigert (0x80070005)", "مشكلة غير معروفة", "Loc" + "Status_NoSuchKey", "" })
                {
                    var item = new TaskQueueItemViewModel(NamedQueueRow("Game.chd")) { FinalResult = code, StatusDetail = detail };
                    string shown = PlainText(item.QueueRowDisplayDetailArabic);
                    if (shown == running || shown.Length < 2 || (detail == own && shown != own))
                    {
                        failures.Add($"{language} {code} '{detail}' is shown as '{shown}'");
                    }
                }
            }
        }

        AssertTrue(failures.Count == 0, failures.Count + " wrong reasons:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(20)));
    }

    // The verdict comes from codes: every state gives the same verdict in both languages, and only a finished check condemns a file.
    private static void CheckVerdictInBothLanguages(Application app)
    {
        var failures = new List<string>();
        var first = new Dictionary<string, QueueVerifyOutcome>();
        foreach (string language in ResultLanguages)
        {
            ApplyLayoutTestLanguage(app, language);
            string invalid = ArabicUi.Get("LocQueue_VerificationBadgeInvalid");
            string mismatch = ArabicUi.Get("LocQueue_VerificationBadgeMismatch");
            foreach (IntegrityValidationState state in Enum.GetValues<IntegrityValidationState>())
            {
                foreach ((string final, string detail) in new[]
                {
                    (TaskFinalResultCodes.Healthy, "LocStatus_VerifyCompletedSuccess"), (TaskFinalResultCodes.FailedVerify, "LocChdVerify_Invalid"),
                    (TaskFinalResultCodes.FailedVerify, "LocChdVerify_ToolStartFailed"), (TaskFinalResultCodes.FailedVerify, StalledDetailKey)
                })
                {
                    string name = $"{language} {state}/{final}/{detail}: ";
                    QueueVerifyView view = VerifyViewFor(state, final, detail);
                    if (!first.TryAdd($"{state}/{final}/{detail}", view.Outcome) && first[$"{state}/{final}/{detail}"] != view.Outcome)
                    {
                        failures.Add(name + "another verdict than in the other language");
                    }

                    bool condemned = detail == "LocChdVerify_Invalid" || (final == TaskFinalResultCodes.Healthy && state == IntegrityValidationState.Failed);
                    if (condemned != (view.Outcome == QueueVerifyOutcome.Failed))
                    {
                        failures.Add(name + "verdict " + view.Outcome);
                    }

                    if (!condemned && (view.Status == invalid || (view.Status == mismatch && state != IntegrityValidationState.NoRedumpMatch)))
                    {
                        failures.Add(name + "says '" + view.Status + "'");
                    }
                }
            }
        }

        AssertTrue(failures.Count == 0, failures.Count + " wrong verdicts:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Take(30)));
    }

    private static void RunResultTexts(string part)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                var app = new global::HakamiqChdTool.App.App { IsIntegrationTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                ApplyLayoutTestTheme(app, "Light");
                switch (part)
                {
                    case "redump-results": CheckRedumpResults(app); break;
                    case "arabic-names": CheckTechnicalNamesInArabic(app); break;
                    case "failure-texts": CheckFailureTexts(app); break;
                    case "verdicts": CheckVerdictInBothLanguages(app); break;
                    default: throw new InvalidOperationException("Unknown part: " + part);
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException(failure.ToString(), failure);
        }
    }
}
