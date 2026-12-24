using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HakamiqChdTool.App.Tests;

internal static partial class Program
{
    private const int UserSectorSize = 2048;

    private static int Main(string[] args)
    {
        // When this executable is copied next to a CsoKit stub descriptor it acts as a
        // fake CsoKit instead of the test runner. The descriptor only exists inside a
        // throw-away test workspace, so the real test output directory is unaffected.
        string csoKitStubDescriptor = Path.Combine(AppContext.BaseDirectory, CsoKitStubDescriptorName);
        if (File.Exists(csoKitStubDescriptor))
        {
            return RunCsoKitStubFixture(csoKitStubDescriptor, args);
        }

        if (File.Exists(Path.Combine(AppContext.BaseDirectory, ChdmanStubDescriptorName)))
        {
            return RunChdmanStub(args);
        }

        // Every test, however it is started, uses a profile of its own; never the settings and logs of the user.
        if (!TestProfile.IsActive)
        {
            return TestProfile.RunInNewProfile(args);
        }

        if (args is ["--profile-probe"])
        {
            return RunProfileProbe();
        }

        if (Array.Exists(args, argument => string.Equals(argument, "--mutex-probe", StringComparison.Ordinal)))
        {
            string mutexName = Array.Exists(args, argument => string.Equals(argument, "--mutex-probe-invalid-name", StringComparison.Ordinal))
                ? "Local\\"
                : HakamiqChdTool.App.SingleInstanceGate.MutexName;
            bool acquired = HakamiqChdTool.App.SingleInstanceGate.TryAcquire(mutexName, out var probeMutex, out Exception? mutexError);
            if (probeMutex is not null)
            {
                probeMutex.ReleaseMutex();
                probeMutex.Dispose();
            }
            Console.WriteLine(mutexError is not null ? "ERROR" : acquired ? "ACQUIRED" : "EXISTING");
            return mutexError is null && !acquired ? 0 : 1;
        }

        if (args is ["--history-writer", string historyDirectory])
        {
            return RunHistoryWriter(historyDirectory);
        }

        string appAssemblyPath = ReadRequiredArgument(args, "--app-assembly");
        if (!File.Exists(appAssemblyPath))
        {
            Console.Error.WriteLine("App assembly was not found: " + appAssemblyPath);
            return 1;
        }

        string appDirectory = Path.GetDirectoryName(Path.GetFullPath(appAssemblyPath))
            ?? throw new InvalidOperationException("Unable to resolve app assembly directory.");

        AssemblyLoadContext.Default.Resolving += (_, assemblyName) =>
        {
            string candidate = Path.Combine(appDirectory, assemblyName.Name + ".dll");
            return File.Exists(candidate)
                ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate)
                : null;
        };

        Assembly appAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(appAssemblyPath));
        var app = new AppReflection(appAssembly);

        string? uiTest = ReadOptionalArgument(args, "--ui-test");
        if (!string.IsNullOrWhiteSpace(uiTest))
        {
            if (uiTest == "redump-cso-consent")
            {
                RunRedumpCsoConsentUi(ReadRequiredArgument(args, "--work-dir"));
                return 0;
            }

            return RunIsolatedUiTest(uiTest, ReadRequiredArgument(args, "--work-dir"));
        }

        string? perfMode = ReadOptionalArgument(args, "--perf-mode");
        if (!string.IsNullOrWhiteSpace(perfMode))
        {
            return RunPerfMeasurements(perfMode, app);
        }

        string? securityMode = ReadOptionalArgument(args, "--security-mode");
        if (!string.IsNullOrWhiteSpace(securityMode))
        {
            return RunSecurityCampaign(securityMode, args, app, appDirectory);
        }

        string workDirectory = Path.Combine(Path.GetTempPath(), "HakamiqChdTool.Ps2AdvisoryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);

        try
        {
            TestCase[] tests =
            [
                new("Tests never use the profile of the user", () => TestRunnerNeverUsesTheProfileOfTheUser(workDirectory)),
                new("Redump CSO consent and compliance preserve conversion state", () => RunIsolatedUiChild("redump-cso-consent", workDirectory)),
                new("Redump CSO V2 verifies real decompressed content and cleans up", () => TestRedumpCsoV2(app, workDirectory).GetAwaiter().GetResult()),
                new("SYSTEM.CNF is read from ISO 2048", () => TestIsoSystemCnfScan(app, workDirectory)),
                new("SYSTEM.CNF is read from CUE referenced raw BIN", () => TestCueReferencedRawBinScan(app, workDirectory)),
                new("PS2 detector prefers SYSTEM.CNF over path hints", () => TestDetectorUsesSystemCnf(app, workDirectory)),
                new("PS2 advisory reports structure and emulator-profile notes", () => TestAdvisoryReasons(app, workDirectory)),
                new("Standalone BIN warns that CUE is recommended", () => TestStandaloneBinAdvisory(app, workDirectory)),
                new("BOOT-only SYSTEM.CNF is not treated as PS2", () => TestBootOnlyIsRejected(app, workDirectory)),
                new("CUE references cannot escape their directory", () => TestCueReferenceTraversalIsRejected(app, workDirectory)),
                new("Shared CUE parser accepts quoted BIN names with spaces", () => TestSharedCueParserAcceptsQuotedBinWithSpaces(app, workDirectory)),
                new("Shared CUE parser rejects malformed FILE statements", () => TestSharedCueParserRejectsMalformedFileStatement(app, workDirectory)),
                new("CUE absolute BIN references are rejected by default", () => TestCueAbsoluteBinReferenceRejectedByDefault(app, workDirectory)),
                new("CUE absolute BIN references require explicit allowance", () => TestCueAbsoluteBinReferenceRequiresExplicitAllowance(app, workDirectory)),
                new("Extracted CUE/BIN finalization rewrites single BIN name", () => TestExtractedCueBinFinalizationRewritesSingleBinName(app, workDirectory)),
                new("Extracted CUE/BIN finalization rejects traversal references", () => TestExtractedCueBinFinalizationRejectsTraversal(app, workDirectory)),
                new("CUE/BIN finalization blocks overwrite when disabled", () => TestCueBinOverwriteDisabledPreservesExistingBundle(app, workDirectory)),
                new("CUE/BIN finalization replaces an existing bundle transactionally", () => TestCueBinOverwriteReplacesExistingBundle(app, workDirectory)),
                new("CUE/BIN finalization rolls back a partial overwrite", () => TestCueBinOverwriteRollsBackPartialPromotion(app, workDirectory)),
                new("Failed CUE/BIN cleanup deletes the validated bundle", () => TestFailedCueBinCleanupDeletesBundle(app, workDirectory)),
                new("Failed CUE/BIN cleanup rejects unsafe references", () => TestFailedCueBinCleanupRejectsUnsafeReference(app, workDirectory)),
                new("Adjacent CUE contradicting proven MODE1/2352 is refused", () => TestAdjacentCueContradictingMode1IsRefused(app, workDirectory)),
                new("Adjacent CUE matching proven MODE1/2352 is used", () => TestAdjacentCueMatchingMode1IsUsed(app, workDirectory)),
                new("Adjacent mixed-mode CUE preserves matching MODE1/2352 evidence", () => TestAdjacentMixedModeCueIsUsed(app, workDirectory)),
                new("Multiple non-same-base CUEs referencing one BIN are refused", () => TestMultipleFallbackAdjacentCuesAreRefused(app, workDirectory)),
                new("Single non-same-base CUE referencing BIN is used", () => TestSingleFallbackAdjacentCueIsUsed(app, workDirectory)),
                new("Same-base CUE keeps precedence over fallback CUE", () => TestSameBaseAdjacentCueKeepsPrecedence(app, workDirectory)),
                new("Non-matching CUE does not create adjacent ambiguity", () => TestNonMatchingCueDoesNotCreateAdjacentAmbiguity(app, workDirectory)),
                new("Legacy-encoded fallback CUE cannot be ignored for rescue inference", () => TestLegacyEncodedFallbackCueDoesNotFallThroughToInference(app, workDirectory)),
                new("Legacy-encoded same-base CUE cannot be ignored for rescue inference", () => TestLegacyEncodedSameBaseCueDoesNotFallThroughToInference(app, workDirectory)),
                new("UTF-8 non-ASCII adjacent CUE remains usable", () => TestUtf8NonAsciiAdjacentCueIsUsed(app, workDirectory)),
                new("Standalone BIN without adjacent CUE still allows rescue inference", () => TestNoAdjacentCueStillAllowsInference(app, workDirectory)),
                new("Multi-track BIN rescue without CUE timing evidence is refused", () => TestMultiTrackBinRescueWithoutCueTimingEvidenceIsRefused(app, workDirectory)),
                new("CHD info parser captures combined and data SHA1", () => TestChdInfoSha1Parsing(app)),
                new("Extracted single-file proof compares the output data SHA1", () => TestExtractedSingleFileProof(app, workDirectory)),
                new("Verified extraction source cleanup requires output proof", () => TestExtractionSourceCleanupRequiresOutputProof(app)),
                new("Verified conversion source cleanup requires a source proof", () => TestConversionSourceCleanupRequiresSourceProof(app)),
                new("Verified conversion source cleanup includes CSO", () => TestVerifiedConversionSourceCleanupIncludesCso(app, workDirectory)),
                new("Final extract output uses CHD stem and requested extension", () => TestFinalExtractOutputPathUsesChdStem(app, workDirectory)),
                new("Final extract output can organize by platform", () => TestFinalExtractOutputPathCanOrganizeByPlatform(app, workDirectory)),
                new("Verified CHD path is unchanged without organization", () => TestVerifiedChdPathIsUnchangedWithoutOrganization(app, workDirectory)),
                new("Pending output path is isolated under workspace root", () => TestPendingOutputPathIsolatedUnderWorkspaceRoot(app, workDirectory)),
                new("Workflow planner maps extraction kinds", () => TestWorkflowPlannerExtractionKinds(app)),
                new("Workflow planner maps CHD media types", () => TestWorkflowPlannerMediaTypes(app)),
                new("Workflow planner creates CD command for CUE descriptor", () => TestWorkflowPlannerCueCreatesCd(app, workDirectory)),
                new("Workflow planner creates DVD command for CSO input", () => TestWorkflowPlannerCsoCreatesDvd(app, workDirectory)),
                new("Media input classifier covers P0 descriptors", () => TestMediaInputClassifierP0(app, workDirectory)),
                new("Media input pipeline makes P0 decisions", () => TestMediaInputPipelineP0Decisions(app, workDirectory)),
                new("All-console ROM envelopes stay outside the conversion queue", () => TestAllConsoleRomInputsStayInventorySafe(app, workDirectory)),
                new("Media input cancellation and read-only probes are preserved", () => TestMediaInputCancellationAndReadOnly(app, workDirectory)),
                new("CUE/GDI/BIN/RAW and reparse-point intake boundaries are preserved", () => TestMediaInputDependenciesAndReparsePoints(app, workDirectory)),
                new("File symlinks are rejected by intake resolution", () => TestMediaInputSymlinkRejection(app, workDirectory)),
                new("Directory symlinks are rejected by intake resolution", () => TestMediaInputDirectorySymlinkRejection(app, workDirectory)),
                new("Junction ancestors are rejected before media header reads", () => TestMediaInputJunctionHeaderGuard(app, workDirectory)),
                new("Library index covers kinds, nesting, duplicates and counts without modifying files", () => TestLibraryIndexKindsNestingAndCounts(workDirectory)),
                new("Library index handles empty and rejected roots", () => TestLibraryIndexEmptyAndRejectedRoots(workDirectory)),
                new("DAT parser reads Logiqx XML and bounds its input", () => TestDatParserSupportedAndBounded(workDirectory)),
                new("DAT parser rejects malformed records and unsupported formats", () => TestDatParserRejectsMalformedAndUnsupported(workDirectory)),
                new("DAT parser never resolves external entities", () => TestDatParserDoesNotResolveEntities(workDirectory)),
                new("DAT matcher reports name and size evidence only without opt-in", () => TestDatMatcherNameAndSizeEvidenceOnly(workDirectory)),
                new("DAT matcher verifies content only on request and never for containers", () => TestDatMatcherVerifiesOnlyWhenRequested(workDirectory)),
                new("DAT matcher supports cancellation and reports errors", () => TestDatMatcherCancellationAndErrors(workDirectory)),
                new("Organization planner groups consoles and separates unknown media", () => TestPlannerGroupsConsolesAndKeepsUnknownSeparate(workDirectory)),
                new("Organization planner keeps disc sets together", () => TestPlannerKeepsDiscSetsTogether(workDirectory)),
                new("Organization planner flags duplicates, collisions and invalid names", () => TestPlannerFlagsDuplicatesCollisionsAndInvalidNames(workDirectory)),
                new("Organization planner rejects unsafe output roots", () => TestPlannerRejectsUnsafeOutputRoots(workDirectory)),
                new("Organization planner detects destination conflicts with sources", () => TestPlannerDetectsDestinationConflictsWithSources(workDirectory)),
                new("Organization planner bounds sheet reads and tolerates case-duplicate entries", () => TestPlannerSurvivesOversizedSheetsAndCaseDuplicateEntries(workDirectory)),
                new("Settings saves recover stale staging and serialize concurrent writers", () => TestSettingsSaveRecoversStaleStagingAndSerializesConcurrentSaves(workDirectory)),
                new("Organization planner fails closed on case-ambiguous sheet references", () => TestPlannerFailsClosedOnCaseAmbiguousSheetReference(workDirectory)),
                new("Settings save replaces the file atomically", () => TestSettingsSaveReplacesFileAtomically(workDirectory)),
                new("Explicit save supersedes a pending debounced save", () => TestExplicitSaveSupersedesPendingDebouncedSave(workDirectory)),
                new("Theme text colors meet WCAG AA contrast in Light and Dark", TestThemeTextContrastMeetsAa),
                new("Theme borders and hover/pressed states meet WCAG contrast", TestThemeStateAndBorderContrast),
                new("Danger buttons take their colours from the active theme", TestDangerButtonUsesThemeBrushes),
                new("Queue spinner runs only while shown and with animations on", TestQueueSpinnerRunsOnlyWhileShown),
                new("Button styles have one source and every keyed style is in use", TestButtonStylesAreSingleSourceAndInUse),
                new("Library analysis scales and reports monotonic progress", () => TestLibraryAnalysisScalesAndReportsMonotonicProgress(workDirectory)),
                new("Input resolver scales with deep trees", () => TestInputResolverScalesWithDeepTrees(workDirectory)),
                new("Cleanup service honors the process temp boundary", () => TestCleanupServiceHonorsProcessTempBoundary(workDirectory)),
                new("Orphan scan skips while a sibling workflow is active", () => TestOrphanScanSkipsWhileSiblingWorkflowActive(workDirectory)),
                new("Queue never exceeds the configured concurrency", () => TestQueueNeverExceedsConfiguredConcurrency(workDirectory)),
                new("Overlapping intake requests are serialized", () => TestOverlappingIntakeRequestsAreSerialized(workDirectory)),
                new("Quick window host runs, waits for Start, runs late files and cancels", () => TestQuickRunHostRunsWaitsAndCancels(workDirectory)),
                new("Quick window host marks a stopped file cancelled before the run returns", () => TestQuickRunHostMarksStoppedRowBeforeRunReturns(workDirectory)),
                new("Quick window host does not restart a stopped file in either handler order", () => TestQuickRunHostDoesNotRestartStoppedFileInEitherHandlerOrder(workDirectory)),
                new("Pending cleaner reparse scan fails closed on unreadable subtree", () => TestPendingCleanerReparseScanFailsClosedOnUnreadableSubtree(workDirectory)),
                new("CUE reference through a junction is rejected", () => TestCueReferenceThroughJunctionIsRejected(workDirectory)),
                new("Oversized cue sheet is refused", () => TestOversizedCueSheetIsRefused(workDirectory)),
                new("Archive entry arguments reject wildcards and traversal", () => TestArchiveEntryArgumentsRejectWildcardsAndTraversal(workDirectory)),
                new("Path gate folds extended and 8.3 aliases", () => TestPathGateFoldsExtendedAndShortAliases(workDirectory)),
                new("Queue row store batches appends atomically", () => TestQueueRowStoreAppendRangeIsOneAtomicChange(workDirectory)),
                new("Failed cue finalization never deletes a pre-existing final cue", () => TestFailedCueFinalizationNeverDeletesPreExistingFinalCue(workDirectory)),
                new("Promoted-target rollback refuses junctioned targets", () => TestPromotedCleanupRefusesJunctionedTargets(workDirectory)),
                new("Auxiliary output delete is limited to the restore scratch cue", () => TestAuxiliaryOutputDeleteIsLimitedToRestoreScratchCue(workDirectory)),
                new("Orphan clean authorizes each item against the registry", () => TestOrphanCleanAuthorizesEachItemAgainstTheRegistry(workDirectory)),
                new("Orphan clean does not follow a replaced directory", () => TestOrphanCleanDoesNotFollowReplacedDirectory(workDirectory)),
                new("Orphan clean skips items changed after the scan", () => TestOrphanCleanSkipsItemsChangedAfterScan(workDirectory)),
                new("Orphan clean requires the app ownership marker", () => TestOrphanCleanRequiresAppOwnershipMarker(workDirectory)),
                new("Pending job directory is created with the marker", () => TestPendingJobDirectoryIsCreatedWithMarker(workDirectory)),
                new("Job marker is bound to its directory", () => TestJobMarkerIsBoundToItsDirectory(workDirectory)),
                new("CUE/BIN finalize never replaces a concurrent file", () => TestCueBundleFinalizeNeverReplacesConcurrentFile(workDirectory)),
                new("SBI copy keeps a pre-existing sbi unless replacing", () => TestSbiCopyPreservesExistingSbiUnlessReplacing(workDirectory)),
                new("Promotion failure never deletes a concurrent file", () => TestPromotionFailureNeverDeletesConcurrentFile(workDirectory)),
                new("Extraction refuses a non-empty destination", () => TestExtractionRefusesNonEmptyDestinationAndKeepsUserFiles(workDirectory)),
                new("Descriptor read does not expand wildcard entries", () => TestDescriptorReadDoesNotExpandWildcardEntry(workDirectory)),
                new("Redump sync holds an active lease until cancelled", () => TestRedumpSyncHoldsAnActiveLeaseUntilCancelled(workDirectory)),
                new("Bundled 7-Zip matches its pinned digests and release", TestBundledSevenZipMatchesPinnedDigests),
                new("Bundled Xbox tools match their pinned digests and identify themselves", TestBundledXboxToolsMatchPinnedDigests),
                new("Xbox tool locator fails closed for missing and tampered executables", () => TestXboxToolLocatorRejectsMissingAndTampered(workDirectory)),
                new("Xbox games convert to XISO and are checked before they are kept", () => TestXboxGameConvertsToXiso(workDirectory)),
                new("Xbox 360 games convert to ZAR and a stopped run leaves nothing", () => TestXbox360GameConvertsToZar(workDirectory)),
                new("Games on Demand output is checked", () => TestXboxGodOutputCheck(workDirectory)),
                new("The app's ZAR reader checks every file against the source", () => TestZarVerifierChecksEveryFile(workDirectory)),
                new("The Xbox 360 format setting defaults to Games on Demand and is kept", TestXbox360FormatSetting),
                new("Xbox window adds games, runs supported ones, retries failures and saves the format", () => TestXboxViewModel(workDirectory)),
                new("Xbox window text, accessible names and sidebar button", TestXboxStringsAndWindow),
                new("Real extraction does not expand wildcard references", () => TestRealExtractionDoesNotExpandWildcardReferences(workDirectory)),
                new("Real extraction honours cancellation", () => TestRealExtractionHonoursCancellation(workDirectory)),
                new("Queue batch respects the operation-mode filter", () => TestQueueBatchRespectsOperationModeFilter(workDirectory)),
                new("Queue batch keeps a sorted collection view consistent", () => TestQueueBatchKeepsSortedCollectionViewConsistent(workDirectory)),
                new("Queue batch across repeated view sessions", () => TestQueueBatchAcrossRepeatedViewSessions(workDirectory)),
                new("Queue batch keeps partial progress when cancelled", () => TestQueueBatchKeepsPartialProgressWhenLoopIsCancelled(workDirectory)),
                new("Single-file finalize honours allow-overwrite", () => TestSingleFileFinalizeHonoursAllowOverwrite(workDirectory)),
                new("Promote-if-absent never replaces an existing final file", () => TestPromoteIfAbsentNeverReplacesAndMovesWhenFree(workDirectory)),
                new("Cue normalization refuses an oversized cue and keeps the file", () => TestCueNormalizationRefusesOversizedCueAndKeepsFile(workDirectory)),
                new("Source cleanup never deletes the output through a short-name alias", () => TestSourceCleanupNeverDeletesOutputThroughShortNameAlias(workDirectory)),
                new("Source cleanup keeps the .sbi unless an identical copy sits next to the CHD", () => TestSourceCleanupKeepsSbiUnlessCopiedNextToOutput(workDirectory)),
                new("Failed extract finalize never deletes a CUE/BIN set it did not create", () => TestFailedExtractFinalizeNeverDeletesForeignCueBin(workDirectory)),
                new("Collision: overwrite never replaces another source's CHD from this session", () => TestOverwriteNeverReplacesAnotherSourcesOutputFromThisSession(workDirectory)),
                new("Collision: extract overwrite never replaces another source's CUE/BIN from this session", () => TestExtractOverwriteNeverReplacesAnotherSourcesOutputFromThisSession(workDirectory)),
                new("Output reservation releases after publish failure and cancellation", () => TestOutputReservationReleasesAfterFailureAndCancellation(workDirectory)),
                new("Small cleanup: publication mutex creation failure blocks publication", () => TestPublicationMutexCreationFailure(workDirectory)),
                new("Small cleanup: unset Velopack locator skips manager creation without exceptions", TestUnsetVelopackLocatorSkipsUpdateManager),
                new("Single-instance gate blocks a second process", () => TestSingleInstanceGateBlocksSecondProcess(workDirectory)),
                new("Single-instance gate reports creation errors separately", () => TestSingleInstanceGateReportsCreationError(workDirectory)),
                new("Active workflow lease releases once", () => TestActiveWorkflowLeaseReleasesOnce(workDirectory)),
                new("Active workflow registry holds under contention", () => TestActiveWorkflowRegistryUnderContention(workDirectory)),
                new("Orphan clean skips when a sibling starts after the scan", () => TestOrphanCleanSkipsWhenSiblingStartsAfterScan(workDirectory)),
                new("DAT parser reads ClrMamePro text DATs", () => TestDatParserReadsClrMameProText(workDirectory)),
                new("DAT parser tolerates real-world XML attributes and keeps duplicate records", () => TestDatParserOptionalAttributesAndStatus(workDirectory)),
                new("CRC32 streaming matches known vectors and leaves SHA1/MD5 intact", () => TestCrc32StreamingAndExistingHashes(workDirectory)),
                new("DAT matcher applies CRC32 identification rules", () => TestDatMatcherCrc32Rules(workDirectory)),
                new("Organization planner handles CUE/GDI disc sets as units", () => TestPlannerDiscSetHandling(workDirectory)),
                new("Organization planner report explains each decision", () => TestPlannerReportExplainsDecisions(workDirectory)),
                new("Organizer executes, journals, undoes and verifies a synthetic move", () => TestOrganizerExecuteJournalUndo(workDirectory)),
                new("Organizer rejects a source changed after preview", () => TestOrganizerRejectsSourceChangesAfterPreview(workDirectory)),
                new("Organizer recovery reconciles a move completed before journal completion", () => TestOrganizerRecoversIntentAfterMove(workDirectory)),
                new("Organizer journal owns a directory it creates under a different default owner", () => TestOrganizerJournalOwnsNewDirectoryUnderDefaultOwner(workDirectory)),
                new("Organizer journal rejects a pre-existing foreign-owned directory", () => TestOrganizerJournalRejectsForeignOwnedDirectory(workDirectory)),
                new("Organizer undo refuses modified destination content", () => TestOrganizerUndoRefusesModifiedDestination(workDirectory)),
                new("Organizer undo preflights conflicts across the complete disc group", () => TestOrganizerUndoGroupPreflightsConflictsAsync(workDirectory).GetAwaiter().GetResult()),
                new("Organizer moves and undoes a verified CUE/BIN set", () => TestOrganizerMovesAndUndoesCueBinSet(workDirectory)),
                new("Organizer moves and undoes a verified GDI track set", () => TestOrganizerMovesAndUndoesGdiSetAsync(workDirectory).GetAwaiter().GetResult()),
                new("Organizer restores an earlier CUE/BIN member after a mid-group conflict", () => TestOrganizerRollsBackCueBinSetOnMidGroupConflict(workDirectory)),
                new("Organizer cancellation restores an earlier CUE/BIN group member", () => TestOrganizerCancellationRestoresCueBinGroup(workDirectory)),
                new("chdman logs follow portable mode", TestChdmanLogsFollowPortableMode),
                new("the next start finds a job left by a crash", () => TestStartupScanFindsCrashedJob(workDirectory)),
                new("M3U scan stays fast for large batches", () => TestM3uScanStaysFastForLargeBatches(workDirectory)),
                new("storage device lookup is reused", () => TestStorageDeviceLookupIsReused(workDirectory)),
                new("archive entries keep non-ASCII names", () => TestArchiveEntriesKeepNonAsciiNames(workDirectory)),
                new("createcd accepts Arabic and accented paths", () => TestCreateCdAcceptsNonAsciiPaths(workDirectory)),
                new("TOC tracks keep their full length", () => TestTocTracksKeepTheirLength(workDirectory)),
                new("external tools end with the app", TestExternalToolsEndWithTheApp),
                new("settings that cannot be loaded are kept before defaults are saved", () => TestUnreadableSettingsAreKept(workDirectory)),
                new("a failed restore keeps and reports the previous output", () => TestFailedRestoreReportsPreviousOutput(workDirectory)),
                new("igir arguments permit only the pinned read-only report workflow", () => TestIgirArgumentsAreReportOnly(workDirectory)),
                new("igir executable validation is separate from CsoKit validation", () => TestIgirCandidateValidation(app, workDirectory)),
                new("igir locator fails closed for missing and tampered executables", () => TestIgirLocatorRejectsMissingAndTampered(app, workDirectory)),
                new("igir tool probe distinguishes missing and invalid executables", () => TestIgirProbeDistinguishesMissingAndInvalid(workDirectory)),
                new("igir report parser handles RFC CSV and rejects unknown status", () => TestIgirReportParserHandlesRfcCsv(workDirectory)),
                new("Library analysis runs the full read-only pipeline end to end", () => TestLibraryAnalysisEndToEnd(workDirectory)),
                new("Library analysis hashes only on explicit opt-in", () => TestLibraryAnalysisDefaultsToNoHashing(workDirectory)),
                new("Library analysis keeps CRC32-only and colliding records unverified", () => TestLibraryAnalysisCrc32OnlyAndCollisions(workDirectory)),
                new("Library analysis flags invalid and conflicting destinations", () => TestLibraryAnalysisDestinationProblems(workDirectory)),
                new("Library analysis cancellation keeps partial results and builds no plan", () => TestLibraryAnalysisCancellation(workDirectory)),
                new("Library analysis never marks incomplete input executable", () => TestLibraryAnalysisIncompleteInputs(workDirectory)),
                new("Library UI builds the service request and rejects invalid input", () => TestLibraryUiBuildsRequestAndRejectsInvalidInput(workDirectory)),
                new("Library UI runs the analysis and interprets match statuses", () => TestLibraryUiRunsAnalysisAndInterpretsStatuses(workDirectory)),
                new("Library UI executes, shows its journal and undoes a synthetic move", () => TestLibraryUiOrganizerExecuteJournalUndo(workDirectory)),
                new("Library UI shows real progress and partial results", () => TestLibraryUiShowsProgressAndPartialResults(workDirectory)),
                new("Library UI cancels cleanly and allows one session at a time", () => TestLibraryUiCancellationAndSingleSession(workDirectory)),
                new("Library window scrolls and follows the monitor work area", TestLibraryWindowFitsWorkArea),
                new("Library UI localization resources are complete in both languages",() => TestLibraryUiLocalizationResources(workDirectory)),
                new("Library UI re-renders every string on a language switch", () => TestLibraryUiRerendersEveryStringOnLanguageSwitch(workDirectory)),
                new("Library UI never shows stale results", () => TestLibraryUiNeverShowsStaleResults(workDirectory)),
                new("Library UI ignores late callbacks from earlier runs", () => TestLibraryUiIgnoresLateCallbacksFromEarlierRuns(workDirectory)),
                new("Organization planner rejects an output equal to or inside the library", () => TestPlannerRejectsOutputEqualToOrInsideLibrary(workDirectory)),
                new("Organization planner rejects outputs reachable through reparse points", () => TestPlannerRejectsOutputReachableThroughReparsePoints(workDirectory)),
                new("Library index excludes reserved workspace folders",() => TestLibraryIndexExcludesReservedWorkspaces(workDirectory)),
                new("Library index does not follow junctions",() => TestLibraryIndexJunctionIsNotFollowed(workDirectory)),
                new("Library index does not follow file symlinks", () => TestLibraryIndexFileSymlinkIsNotFollowed(workDirectory)),
                new("Library index does not follow directory symlinks", () => TestLibraryIndexDirectorySymlinkIsNotFollowed(workDirectory)),
                new("Library index reports access-denied directories", () => TestLibraryIndexReportsAccessDenied(workDirectory)),
                new("Library index supports cancellation", () => TestLibraryIndexCancellation(workDirectory)),
                new("Library index reports files that vanish during enumeration", () => TestLibraryIndexFileDisappearsDuringEnumeration(workDirectory)),
                new("Library index probes large files by header only", () => TestLibraryIndexLargeFileUsesBoundedProbe(workDirectory)),
                new("Fast direct intake honors P0 media evidence",() => TestFastDirectIntakeHonorsP0Evidence(app, workDirectory)),
                new("Queue operation capabilities honor P0 media evidence", () => TestQueueOperationCapabilitiesHonorP0Evidence(app, workDirectory)),
                new("Visible queue snapshot scopes Redump to the current section", TestVisibleQueueSnapshotScopesRedump),
                new("Queue operation intent isolates mode navigation from workflow paths", TestQueueOperationIntentOwnership),
                new("Quick profile rejects mismatched operation ownership", TestQuickProfileRejectsMismatchedOperation),
                new("Archive and Redump security policies reject unsafe inputs", () => TestSecurityResourcePolicies(app)),
                new("Archive resource monitor fails closed", () => TestArchiveResourceMonitorFailsClosed(app)),
                new("7-Zip output flood terminates the process", () => TestSevenZipOutputFloodTerminatesProcess(app, workDirectory)),
                new("Redump redirects are validated before every request", () => TestRedumpRedirectValidation(app)),
                new("Redump clean rebuild rolls back on parse failure", () => TestRedumpRollback(app, workDirectory)),
                new("Redump ISO and CHD paths complete with explicit stages", () => TestRedumpIsoAndChdPaths(app, workDirectory)),
                new("Disc verification policy matrix covers every media family", TestDiscPolicyMatrix),
                new("Redump proof requires every track and all hashes", TestDiscPolicyProofAssessment),
                new("Disc systems resolve only from exact Redump identifiers", TestDiscPolicySystemResolution),
                new("CHD disc structure comes from metadata tags only", TestChdMetadataStructure),
                new("Redump engine enforces the disc verification policy", () => TestRedumpPolicyEnforcement(app, workDirectory)),
                new("Redump resolves identical hashes across disc records", () => TestRedumpIdenticalHashesAcrossDiscs(app, workDirectory)),
                new("Queue completion never releases a newer item's path reservation", TestQueueCompletionDoesNotReleaseNewerPathOwner),
                new("Library result applies its filter once", () => TestLibraryResultAppliesFilterOnce(workDirectory)),
                new("Input resolver rejects directory junctions", () => TestInputResolverRejectsJunctions(workDirectory)),
                new("Redump engine bounds descriptor size", () => TestRedumpEngineBoundsDescriptorSize(app, workDirectory)),
                new("Redump commands honor the enabled state", TestRedumpCommandsHonorEnabledState),
                new("Shutdown timeout observes and reports late work", () => TestShutdownTimeout(app)),
                new("Bundled CsoKit 0.6.6 completes the application preprocessing round trip", () => TestBundledCsoKitRoundTrip(app, workDirectory)),
                new("Bundled CsoKit rejects a CSO with trailing data and leaves no temporary ISO", () => TestBundledCsoKitRejectsTrailingData(app, workDirectory)),
                new("Bundled chdman tampering is rejected", () => TestBundledChdmanTamperingIsRejected(app)),
                new("CSO preparation rejects a decompressed ISO shorter than the declared size", () => TestCsoPreparationRejectsShortDecompressedIso(app, workDirectory)),
                new("CSO preparation accepts a decompressed ISO matching the declared size", () => TestCsoPreparationAcceptsExactDecompressedIso(app, workDirectory)),
                new("Hard-disk evidence rejects CD/DVD images and tracks", () => TestHardDiskEvidenceRejectsDiscImages(workDirectory)),
                new("Hard-disk intake accepts only images without disc evidence", () => TestHardDiskIntakeOnlyAcceptsImagesWithoutDiscEvidence(workDirectory)),
                new("Hard-disk planning requires the explicit profile", () => TestHardDiskPlannerRequiresExplicitProfile(workDirectory)),
                new("Hard-disk command policy keeps chdman defaults", TestHardDiskCommandPolicyKeepsChdmanDefaults),
                new("Hard-disk image round-trips through bundled chdman createhd and extracthd", () => TestHardDiskRoundTripWithBundledChdman(app, workDirectory)),
                new("ZSO intake requires the ZISO signature", () => TestZsoIntakeRequiresZisoMagic(workDirectory)),
                new("ZSO planning expands to ISO then uses createdvd", () => TestZsoPlannerExpandsThenCreatesDvd(workDirectory)),
                new("ZSO needs CsoKit 0.6.4+ and a ZSO detect result", TestZsoToolVersionAndDetectParsing),
                new("ZSO round-trips through bundled CsoKit and chdman; damaged ZSO is refused", () => TestZsoRoundTripWithBundledTools(app, workDirectory)),
                new("maxcso 16 KB-block CSO round-trips through bundled CsoKit and chdman", () => TestMaxcsoLargeBlockCsoConverts(app, workDirectory)),
                new("A GD-ROM CUE is read into GDI track positions", TestGdRomCueBecomesGdiLines),
                new("A GD-ROM CUE converts with every track in place", () => TestGdRomCueConvertsWithTracksInPlace(app, workDirectory)),
                new("CloneCD control file maps to an exact CUE", () => TestCcdParserBuildsExactCue(workDirectory)),
                new("CloneCD parser fails closed on unsupported layouts", () => TestCcdParserFailsClosed(workDirectory)),
                new("CloneCD intake and planning use createcd", () => TestCcdIntakeAndPlanning(workDirectory)),
                new("CloneCD staging copies read-only images and never overwrites", () => TestCcdStagingNeverTouchesTheSource(workDirectory)),
                new("CloneCD image round-trips through bundled chdman", () => TestCcdRoundTripWithBundledChdman(app, workDirectory)),
                new("Alcohol MDS maps to an exact CUE", () => TestMdsParserBuildsExactCue(workDirectory)),
                new("Alcohol MDS parser fails closed on unsupported layouts", () => TestMdsParserFailsClosed(workDirectory)),
                new("Alcohol MDF staging drops subchannel data and never overwrites", () => TestMdsSubchannelStagingKeepsOnlyMainData(workDirectory)),
                new("Alcohol MDS intake and planning pick createcd or createdvd", () => TestMdsIntakeAndPlanning(workDirectory)),
                new("Alcohol MDS images round-trip through bundled chdman", () => TestMdsRoundTripsWithBundledChdman(app, workDirectory)),
                new("ECM decoder matches the reference encoder", () => TestEcmDecoderMatchesReferenceEncoder(workDirectory)),
                new("ECM decoder refuses damaged and truncated files", () => TestEcmDecoderRejectsDamage(workDirectory)),
                new("ECM intake queues each set once and planning picks createcd", () => TestEcmIntakeAndPlanning(workDirectory)),
                new("ECM images round-trip through bundled chdman", () => TestEcmRoundTripsWithBundledChdman(app, workDirectory)),
                new("ZSO inside an archive is extracted, planned and converted", () => TestZsoInsideArchiveConverts(app, workDirectory)),
                new("CloneCD, Alcohol and ECM sets inside archives are extracted and converted", () => TestCcdMdsEcmInsideArchivesConvert(app, workDirectory)),
                new("Verified source cleanup covers ZSO, CloneCD, Alcohol and ECM sets and keeps data the CHD lacks", () => TestSourceCleanupCoversNewFormats(workDirectory)),
                new("TOCTOU: a parent junction swapped in after validation is refused", () => TestToctouParentJunctionIsRefused(workDirectory)),
                new("TOCTOU: a file symlink swapped in after validation is refused", () => TestToctouFileSymlinkIsRefused(workDirectory)),
                new("TOCTOU: a symlink created at a missing path after validation is refused", () => TestToctouMissingThenSymlinkIsRefused(workDirectory)),
                new("TOCTOU: a plain file replaced in place is classified as itself", () => TestToctouRegularReplacementIsClassifiedAsIs(workDirectory)),
                new("TOCTOU: the classifier test seam is isolated and honours cancellation", () => TestToctouHookIsolationAndCancellation(workDirectory)),
                new("Source lease blocks writes, renames and deletes and allows readers", () => TestSourceLeaseBlocksSwapsAndAllowsReaders(workDirectory)),
                new("Source lease covers a descriptor's own track files only", () => TestSourceDependencySetListsTrackFiles(workDirectory)),
                new("Conversion refuses a source another program is writing", () => TestConversionRefusesSourceInUseForWriting(app, workDirectory)),
                new("Add-files dialogs and drop-zone text cover every supported input", TestFileFiltersCoverEverySupportedInput),
                new("GDI descriptors are parsed strictly", TestGdiSheetParsesStrictly),
                new("GD-ROM extraction picks GDI unless CUE/BIN is chosen", TestGdRomExtractionPicksGdi),
                new("GDI sets are finalized with renamed tracks and never overwrite", () => TestGdiFinalizeRenamesTracksAndNeverOverwrites(workDirectory)),
                new("GD-ROM CHD extracts to GDI through bundled chdman and passes the round-trip proof", () => TestGdRomChdExtractsToGdiAndProves(app, workDirectory)),
                new("GD-ROM CUE/BIN setting loads, saves and marks unsaved changes in Options", TestGdRomCueBinSettingRoundTripsThroughOptions),
                new("Launch arguments parse mode and paths and refuse bad input", TestLaunchArgsParse),
                new("Launch requests reach the running instance and bad messages are ignored", TestInstanceChannelRoundTrip),
                new("Launch messages decode strictly and large requests split", TestInstanceChannelDecodingIsStrict),
                new("Launch --start and --exit-when-done rules and exit codes", TestLaunchStartAndExitFlags),
                new("Launch --quick rules, never forwarded, used by the Explorer menu", TestLaunchQuickFlag),
                new("Explorer launches open the quick window only when the setting is on", TestQuickWindowFollowsTheSetting),
                new("Quick window waits for Start only when the source may be deleted", TestQuickWindowWaitsWhenTheSourceMayBeDeleted),
                new("Explorer menu registers and removes only its own keys", TestExplorerMenuRegistersAndRemovesOnlyItsOwnKeys),
                new("Explorer menu setting loads, saves and has text in both languages", TestExplorerMenuSettingInOptions),
                new("Quick window text, bindings and startup route", TestQuickWindowTextAndBindings),
                new("Quick window option loads, saves and sits under the Explorer menu option", TestQuickWindowSettingInOptions),
                new("A PSP CSO uses the PSP ISO hunk size; other CSOs keep the default", TestPspCsoUsesThePspIsoHunkSize),
                new("Xbox and Xbox 360 ISOs are refused with their own reason", () => TestXboxDiscIsoIsRefused(workDirectory)),
                new("An added Xbox ISO shows why it is not converted", () => TestXboxDiscRowExplainsWhy(workDirectory)),
                new("Quick window waits for Start, runs, and shows the result", () => TestQuickWindowViewModelFlow(workDirectory)),
                new("Run summary shows outcome, counts, saved space and time in both languages", TestRunSummaryCardContent),
                new("Options text has no tashkeel and no repeated or duplicate words", TestOptionsTextIsPlainAndNotRepeated),
                new("Hover tooltips are labels, not paragraphs", TestHoverTooltipsAreLabelsNotParagraphs),
                new("Options offer only choices that work", TestOptionsOfferOnlyWorkingChoices),
                new("Helper tools follow the priority setting", TestHelperToolsFollowThePrioritySetting),
                new("Watch folder reports a deleted folder once", TestWatchFolderReportsALostFolderOnce),
                new("Options follow-ups are wired into the app", TestOptionsFollowUpWiring),
                new("The hidden Redump download button is removed", TestHiddenRedumpDownloadUiIsRemoved),
                new("Options keep the saved Redump URL", TestOptionsKeepTheSavedRedumpUrl),
                new("Arabic text stays plain", TestArabicTextStaysPlain),
                new("Language switches without a restart", TestLanguageSwitchesWithoutRestart),
                new("Every setting is classified with a test or a reason", TestEverySettingIsClassified),
                new("Include subfolders controls the folder scan", TestIncludeSubfoldersControlsFolderScan),
                new("The chdman path follows the setting", TestChdmanPathFollowsTheSetting),
                new("M3U settings reach the generator", TestM3uSettingsReachTheGenerator),
                new("Force DVD makes an ISO use createdvd", TestIsoOverrideForceDvdUsesCreateDvd),
                new("The Auto limiter and reserved cores shape the thread count", TestAutoLimiterAndReservedCoresShapeTheThreadCount),
                new("Organize by region builds the region folder", TestOrganizeByRegionBuildsTheRegionFolder),
                new("Skip existing output leaves the existing CHD and the source alone", TestSkipExistingOutputLeavesTheExistingChd),
                new("M3U lists discs in order and keeps an existing playlist", TestM3uListsDiscsInOrderAndKeepsExistingFiles),
                new("Auto threads are shared when several files convert at once", TestAutoThreadsAreSharedAcrossConcurrentConversions),
                new("A disc platform profile lets other disc types use Auto", TestPlatformProfileFallsBackToAutoForOtherInputs),
                new("A chosen igir that is not the pinned build keeps the bundled igir", TestChosenIgirDoesNotDisableBundledIgir),
                new("Restore defaults resets only the options in the window", TestRestoreDefaultsKeepsSettingsOutsideTheWindow),
                new("Only one Options window opens at a time", TestOnlyOneOptionsWindowOpens),
                new("Opening Options with a Redump database is not a change", TestOpeningOptionsWithDatabaseIsNotAChange),
                new("Hidden Redump fields do not block saving", TestHiddenRedumpFieldsDoNotBlockSaving),
                new("The Options window uses Latin digits", TestOptionsWindowUsesLatinDigits),
                new("Chosen tool paths wait for Apply", TestChosenToolPathsWaitForApply),
                new("The Redump folder scan shows its result", TestRedumpScanShowsItsResult),
                new("Bundled tools are listed and checked against their pins", TestBundledToolsAreListedAndChecked),
                new("A local build copies igir.exe next to the app", TestLocalBuildCopiesIgir),
                new("Files unpacked from archives are deleted by default", TestTemporaryExtractionIsDeletedByDefault),
                new("Incomplete output from a failed job is always removed", TestFailedOutputCleanupIsAlwaysOn),
                new("Target emulator overrides are shown on the options they change", TestTargetEmulatorOverridesAreShown),
                new("Options tabs use the shared rows", TestOptionsTabsUseSharedRows),
                new("Option lists read and write the saved settings unchanged", TestOptionListsMapToSavedSettings),
                new("Options search filters every tab", TestOptionsSearchFiltersEveryTab),
                new("The watch folder needs an existing folder", TestWatchFolderNeedsAnExistingFolder),
                new("Options window shows the CPU name, igir version and Windows hints readably", TestOptionsWindowLayoutFixes),
                new("Tray balloon after a run shows the run summary with the space saved", TestTrayBalloonUsesRunSummary),
                new("Recompress picks codecs by media type and never targets an existing file", TestRecompressPlanning),
                new("Recompress with real chdman keeps the data, saves space and leaves no temporary files", TestRecompressWithRealChdman),
                new("Verify watch: what counts as stuck", TestVerifyStallRule),
                new("Verify watch: a stuck chdman is stopped, slow ones are not", () => TestStuckVerifyIsStoppedAndSlowOnesAreNot(workDirectory)),
                new("Verify watch: a file that hangs chdman does not stop the batch", () => TestStuckVerifyDoesNotStopTheBatch(workDirectory)),
                new("Verify watch: an unfinished check never removes a source", () => TestUnfinishedVerifyNeverRemovesTheSource(workDirectory)),
                new("Conversion proof: a source is deleted only when all its data is in the CHD", TestSourceIsDeletedOnlyWhenItsDataIsInTheChd),
                new("Conversion proof: a verified CHD with a missing track keeps the source", TestVerifiedChdWithMissingTrackKeepsTheSource),
                new("History: every operation and outcome gives the same kind of result", TestEveryOperationGivesOneKindOfResult),
                new("History: a queue run is recorded as it goes", TestQueueRunIsRecorded),
                new("History: retention, limit, cut lines, off and clear", TestOperationHistoryKeepsLimitsAndPrivacy),
                new("History: a killed run loses only the running operation", TestKilledRunLosesOnlyTheRunningOperation),
                new("History: CSV and JSON reports", TestOperationReports),
                new("History: window filters, exports, clears and saves its options", TestHistoryViewModel),
                new("History: window texts, names and entry points", TestHistoryStringsAndWindow),
                new("Esc closes every window that is not working", TestEscapeClosesIdleWindows),
                new("Long paths: a disc in a folder over 260 characters converts, verifies and extracts", TestLongPathsWorkFromEndToEnd),
                new("Conversion proof: TOC and NRG sources are compared", TestTocAndNrgAreComparedWithTheirChd),
                new("Recompress window list, start rules, results, summary and retry", TestRecompressViewModel),
                new("Recompress texts exist in both languages and controls have names", TestRecompressStringsAndWindow),
                new("Target emulator adjusts hunk size and codecs and Automatic changes nothing", TestTargetEmulatorPolicy),
                new("Target emulator option loads, saves and has text in both languages", TestTargetEmulatorOption),
                new("After-run sleep or shutdown only for finished runs, with a safe command", TestAfterRunPolicy),
                new("Watch folder reports each finished file once", TestWatchStabilityTracker),
                new("Watch folder with real files ignores open, CHD and subfolder files", TestWatchFolderWithRealFiles),
                new("Watch folder holds a sheet until its tracks are finished", TestWatchSheetWaitsForItsTracks),
                new("Watch folder with real files reports a CUE only after its BIN", TestWatchFolderWaitsForCueTracks),
                new("Watch folder holds a BIN while a sheet cannot be read and never drops it unseen", TestWatchTrackDecisionWaitsForUnreadableSheet),
                new("Watch folder reports nothing from a poll after it is stopped", TestWatchPollAfterDisposeReportsNothing),
                new("Watch folder poll racing Dispose reports nothing late and does not deadlock", TestWatchPollRacingDispose),
                new("Watch folder work queued by a replaced watch neither adds files nor stops the new watch", TestWatchDispatchDropsWorkFromReplacedWatch),
                new("Watch folder setting loads, saves and has text and controls", TestWatchFolderSettingInOptions),
                // Runs last: it owns a WPF Application on its own thread, and that process-wide state must not precede other window tests.
                new("Library window lays out without clipping in both languages and themes", () => TestLibraryWindowRealLayout(workDirectory)),
                new("List items have names a screen reader can speak", TestListItemsHaveReadableNames),
                new("Dialogs lay out without clipping across languages, themes and display sizes", () => TestWindowsMatrixLayout(workDirectory)),
                new("A stopped or unreadable check is never called valid", TestVerificationResultNeedsAFinishedCheck),
                new("The library's controls: named regions, readable and selectable values in every window", () => RunIsolatedUiChild("hk-controls", workDirectory)),
                new("An information mark opens on click, reads, stays on screen and closes on Esc", () => TestInformationMarkOpensReadsAndCloses(workDirectory)),
                new("Redump results: every status in both languages, with all known values once", () => RunIsolatedUiChild("redump-results", workDirectory)),
                new("Names like 7-Zip and SHA-1 are drawn in the right order in Arabic", () => RunIsolatedUiChild("arabic-names", workDirectory)),
                new("A failed row gives its reason in both languages", () => RunIsolatedUiChild("failure-texts", workDirectory)),
                new("The verdict of a check is the same in both languages", () => RunIsolatedUiChild("verdicts", workDirectory)),
                new("Error text uses the readable error colour", TestErrorTextUsesReadableColour),
                new("The main window and results show names, states and the list in every size", () => RunIsolatedUiChild("mainwindow-details", workDirectory)),
                new("Main window lays out and virtualizes 5,000 queue rows", () => TestMainWindowLayoutAndVirtualization(workDirectory)),
                new("Tray menu rows follow the theme colours", TestTrayMenuRowsFollowTheTheme)
            ];

            // Optional: run only the tests whose name contains this text (single-test red/green checks).
            string? only = ReadOptionalArgument(args, "--only");
            if (!string.IsNullOrWhiteSpace(only))
            {
                tests = Array.FindAll(tests, test => test.Name.Contains(only, StringComparison.OrdinalIgnoreCase));
            }

            int passed = 0;
            foreach (TestCase test in tests)
            {
                try
                {
                    test.Run();
                    passed++;
                    Console.WriteLine("[PASS] " + test.Name);
                }
                catch (TestSkippedException ex)
                {
                    Console.WriteLine("[SKIP] " + test.Name + ": " + ex.Message);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[FAIL] " + test.Name);
                    Console.Error.WriteLine(ex);
                    return 1;
                }
            }

            int skipped = tests.Length - passed;
            string resultLabel = skipped == 0 ? "[PASS]" : "[PARTIAL]";
            Console.WriteLine(resultLabel + " PS2 advisory validation tests completed: " + passed + " passed, " + skipped + " skipped, " + tests.Length + " total.");
            return 0;
        }
        finally
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void TestIsoSystemCnfScan(AppReflection app, string workDirectory)
    {
        string isoPath = Path.Combine(workDirectory, "ps2-iso.iso");
        WriteIsoImage(isoPath, physicalSectorSize: 2048, dataOffset: 0, "BOOT2 = cdrom0:\\SLUS_203.12;1\r\nVER = 1.00\r\nVMODE = NTSC\r\n");

        ReflectedStructure structure = app.ScanStructure(isoPath);

        AssertTrue(structure.Success, "Expected SYSTEM.CNF scan to succeed.");
        AssertTrue(structure.GetBool("HasSystemCnf"), "Expected HasSystemCnf.");
        AssertTrue(structure.GetBool("IsPlayStation2"), "Expected IsPlayStation2.");
        AssertEqual("BOOT2", structure.GetString("BootDirective"), "Unexpected boot directive.");
        AssertEqual("SLUS_203.12", structure.GetString("BootExecutable"), "Unexpected boot executable.");
        AssertEqual("SLUS-20312", structure.GetString("Serial"), "Unexpected serial.");
        AssertEqual("USA", structure.GetString("Region"), "Unexpected region.");
        AssertEqual("ISO 2048", structure.GetString("SourceLayout"), "Unexpected source layout.");
    }

    private static void TestCueReferencedRawBinScan(AppReflection app, string workDirectory)
    {
        string binPath = Path.Combine(workDirectory, "ps2-track.bin");
        string cuePath = Path.Combine(workDirectory, "ps2-disc.cue");

        WriteIsoImage(binPath, physicalSectorSize: 2352, dataOffset: 16, "BOOT2 = cdrom0:\\SLES_500.00;1\r\nVER = 1.00\r\nVMODE = PAL\r\n");
        File.WriteAllText(cuePath, "FILE \"ps2-track.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        ReflectedStructure structure = app.ScanStructure(cuePath);

        AssertTrue(structure.Success, "Expected CUE/BIN SYSTEM.CNF scan to succeed.");
        AssertEqual("SLES-50000", structure.GetString("Serial"), "Unexpected serial.");
        AssertEqual("Europe", structure.GetString("Region"), "Unexpected region.");
        AssertEqual("CD MODE1/2352", structure.GetString("SourceLayout"), "Unexpected source layout.");
    }

    private static void TestDetectorUsesSystemCnf(AppReflection app, string workDirectory)
    {
        string isoPath = Path.Combine(workDirectory, "ordinary-name.iso");
        WriteIsoImage(isoPath, physicalSectorSize: 2048, dataOffset: 0, "BOOT2 = cdrom0:\\SCES_503.61;1\r\nVER = 1.00\r\nVMODE = PAL\r\n");

        object identity = app.DetectIdentity(isoPath, detectedPlatform: null);

        AssertTrue(GetBool(identity, "IsPlayStation2"), "Expected PS2 identity.");
        AssertEqual(98, GetInt(identity, "Confidence"), "Expected structure-level confidence.");
        AssertEqual("SCES-50361", GetString(identity, "Serial"), "Unexpected serial.");
        AssertEqual("Europe", GetString(identity, "Region"), "Unexpected region.");
        AssertEqual("CompactIsoPossiblyCd", GetEnumName(identity, "MediaKind"), "Unexpected media kind for compact ISO.");
        AssertTrue(GetString(identity, "DetectionSource").Contains("SYSTEM", StringComparison.OrdinalIgnoreCase)
            || GetString(identity, "DetectionSource").Contains("BOOT2", StringComparison.OrdinalIgnoreCase),
            "Expected detection source to mention disc structure.");
    }

    private static void TestAdvisoryReasons(AppReflection app, string workDirectory)
    {
        string isoPath = Path.Combine(workDirectory, "ps2-advisory.iso");
        WriteIsoImage(isoPath, physicalSectorSize: 2048, dataOffset: 0, "BOOT2 = cdrom0:\\SLPM_650.01;1\r\nVER = 1.00\r\nVMODE = NTSC\r\n");

        object advisory = app.BuildAdvisory(isoPath, detectedPlatform: null)
            ?? throw new InvalidOperationException("Expected PS2 advisory.");

        AssertEqual("PlayStation 2", GetNullableString(advisory, "Platform"), "Unexpected platform.");
        AssertEqual("Japan", GetNullableString(advisory, "Region"), "Unexpected region.");
        AssertEqual("SLPM-65001", GetNullableString(advisory, "DiscGroupKey"), "Unexpected disc group key.");

        IReadOnlySet<string> codes = app.GetAdvisoryReasonCodes(advisory);
        AssertContains(codes, "PS2_DISC_IDENTITY_SUMMARY");
        AssertContains(codes, "PS2_DISC_STRUCTURE_SYSTEM_CNF_BOOT");
        AssertContains(codes, "PS2_CLASSICS_COMPACT_ISO_MAY_BE_PS2CD");
        AssertContains(codes, "PS2_CLASSICS_CONFIG_MAY_BE_REQUIRED");
        AssertContains(codes, "PS2_PS3_EMULATOR_PROFILE_DIFFERS");
    }

    private static void TestStandaloneBinAdvisory(AppReflection app, string workDirectory)
    {
        string binPath = Path.Combine(workDirectory, "standalone.bin");
        WriteIsoImage(binPath, physicalSectorSize: 2352, dataOffset: 16, "BOOT2 = cdrom0:\\SLUS_200.01;1\r\nVER = 1.00\r\nVMODE = NTSC\r\n");

        object advisory = app.BuildAdvisory(binPath, detectedPlatform: null)
            ?? throw new InvalidOperationException("Expected PS2 advisory.");

        IReadOnlySet<string> codes = app.GetAdvisoryReasonCodes(advisory);
        AssertContains(codes, "PS2_CLASSICS_CUE_FILE_RECOMMENDED");
        AssertContains(codes, "PS2_DISC_STRUCTURE_SYSTEM_CNF_BOOT");
    }

    private static void TestBootOnlyIsRejected(AppReflection app, string workDirectory)
    {
        string isoPath = Path.Combine(workDirectory, "boot-only.iso");
        WriteIsoImage(isoPath, physicalSectorSize: 2048, dataOffset: 0, "BOOT = cdrom:\\SCUS_944.26;1\r\nVER = 1.00\r\n");

        ReflectedStructure structure = app.ScanStructure(isoPath);
        AssertFalse(structure.Success, "BOOT-only SYSTEM.CNF should not be treated as PS2.");
    }

    private static void TestCueReferenceTraversalIsRejected(AppReflection app, string workDirectory)
    {
        string outsideDirectory = Path.Combine(workDirectory, "outside");
        string cueDirectory = Path.Combine(workDirectory, "cue");
        Directory.CreateDirectory(outsideDirectory);
        Directory.CreateDirectory(cueDirectory);

        string outsideBin = Path.Combine(outsideDirectory, "outside.bin");
        string cuePath = Path.Combine(cueDirectory, "escape.cue");

        WriteIsoImage(outsideBin, physicalSectorSize: 2352, dataOffset: 16, "BOOT2 = cdrom0:\\SLUS_999.99;1\r\nVER = 1.00\r\n");
        File.WriteAllText(cuePath, "FILE \"..\\outside\\outside.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        ReflectedStructure structure = app.ScanStructure(cuePath);
        AssertFalse(structure.Success, "CUE path traversal should not be scanned.");
    }

    private static void TestSharedCueParserAcceptsQuotedBinWithSpaces(AppReflection app, string workDirectory)
    {
        string cueDirectory = Path.Combine(workDirectory, "quoted-bin-name");
        Directory.CreateDirectory(cueDirectory);

        string binPath = Path.Combine(cueDirectory, "track one.bin");
        string cuePath = Path.Combine(cueDirectory, "disc.cue");

        File.WriteAllBytes(binPath, [1, 2, 3, 4]);
        File.WriteAllText(cuePath, "FILE \"track one.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertTrue(
            app.TryNormalizeCuePrimaryBinReference(cuePath, out string failureMessageKey),
            "Expected quoted CUE/BIN reference with spaces to validate. Failure: " + failureMessageKey);
    }

    private static void TestSharedCueParserRejectsMalformedFileStatement(AppReflection app, string workDirectory)
    {
        string cueDirectory = Path.Combine(workDirectory, "malformed-file-statement");
        Directory.CreateDirectory(cueDirectory);

        string binPath = Path.Combine(cueDirectory, "track.bin");
        string cuePath = Path.Combine(cueDirectory, "bad.cue");

        File.WriteAllBytes(binPath, [1, 2, 3, 4]);
        File.WriteAllText(cuePath, "FILE \"track.bin BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertFalse(
            app.TryNormalizeCuePrimaryBinReference(cuePath, out _),
            "Malformed CUE FILE statement should be rejected.");
    }

    private static void TestCueAbsoluteBinReferenceRejectedByDefault(AppReflection app, string workDirectory)
    {
        string cueDirectory = Path.Combine(workDirectory, "absolute-bin-default");
        Directory.CreateDirectory(cueDirectory);

        string binPath = Path.Combine(cueDirectory, "track.bin");
        string cuePath = Path.Combine(cueDirectory, "absolute.cue");

        File.WriteAllBytes(binPath, [1, 2, 3, 4]);
        File.WriteAllText(cuePath, $"FILE \"{Path.GetFullPath(binPath)}\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertFalse(
            app.TryNormalizeCuePrimaryBinReference(cuePath, out string failureMessageKey),
            "Absolute CUE/BIN reference should be rejected by default.");
        AssertEqual("LocChdmanContract_InvalidCueBinDependency", failureMessageKey, "Unexpected absolute CUE/BIN failure key.");
    }

    private static void TestCueAbsoluteBinReferenceRequiresExplicitAllowance(AppReflection app, string workDirectory)
    {
        string cueDirectory = Path.Combine(workDirectory, "absolute-bin-allowed");
        Directory.CreateDirectory(cueDirectory);

        string binPath = Path.Combine(cueDirectory, "track.bin");
        string cuePath = Path.Combine(cueDirectory, "absolute.cue");

        File.WriteAllBytes(binPath, [1, 2, 3, 4]);
        File.WriteAllText(cuePath, $"FILE \"{Path.GetFullPath(binPath)}\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertTrue(
            app.TryNormalizeCuePrimaryBinReference(cuePath, allowConstrainedAbsoluteBinReference: true, out string failureMessageKey),
            "Constrained absolute CUE/BIN reference should pass only when explicitly allowed. Failure: " + failureMessageKey);
    }

    private static void TestExtractedCueBinFinalizationRewritesSingleBinName(AppReflection app, string workDirectory)
    {
        string pendingDirectory = Path.Combine(workDirectory, "finalize-single", "pending");
        string finalDirectory = Path.Combine(workDirectory, "finalize-single", "final");
        Directory.CreateDirectory(pendingDirectory);
        Directory.CreateDirectory(finalDirectory);

        string pendingCuePath = Path.Combine(pendingDirectory, "output.cue");
        string pendingBinPath = Path.Combine(pendingDirectory, "track.bin");
        string finalCuePath = Path.Combine(finalDirectory, "Game Name.cue");
        string finalBinPath = Path.Combine(finalDirectory, "Game Name.bin");

        File.WriteAllBytes(pendingBinPath, [1, 2, 3, 4]);
        File.WriteAllText(pendingCuePath, "FILE \"track.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertTrue(
            app.TryFinalizeExtractedCueBinOutput(pendingCuePath, finalCuePath, out string failureMessageKey),
            "Expected extracted CUE/BIN finalization to succeed. Failure: " + failureMessageKey);
        AssertTrue(File.Exists(finalCuePath), "Expected final CUE to exist.");
        AssertTrue(File.Exists(finalBinPath), "Expected final BIN to be renamed to the final CUE stem.");
        AssertFalse(File.Exists(pendingCuePath), "Pending CUE should be promoted out of workspace.");
        AssertFalse(File.Exists(pendingBinPath), "Pending BIN should be promoted out of workspace.");
        AssertTrue(File.ReadAllText(finalCuePath, Encoding.UTF8).Contains("FILE \"Game Name.bin\" BINARY", StringComparison.Ordinal), "Expected final CUE to reference the renamed BIN.");
    }

    private static void TestExtractedCueBinFinalizationRejectsTraversal(AppReflection app, string workDirectory)
    {
        string rootDirectory = Path.Combine(workDirectory, "finalize-traversal");
        string pendingDirectory = Path.Combine(rootDirectory, "pending");
        string finalDirectory = Path.Combine(rootDirectory, "final");
        Directory.CreateDirectory(pendingDirectory);
        Directory.CreateDirectory(finalDirectory);

        string outsideBinPath = Path.Combine(rootDirectory, "outside.bin");
        string pendingCuePath = Path.Combine(pendingDirectory, "output.cue");
        string finalCuePath = Path.Combine(finalDirectory, "Game.cue");

        File.WriteAllBytes(outsideBinPath, [1, 2, 3, 4]);
        File.WriteAllText(pendingCuePath, "FILE \"..\\outside.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertFalse(
            app.TryFinalizeExtractedCueBinOutput(pendingCuePath, finalCuePath, out string failureMessageKey),
            "Traversal CUE reference must be rejected during extracted CUE/BIN finalization.");
        AssertEqual("LocWorkflow_ExtractedCueBinInvalid", failureMessageKey, "Unexpected extracted CUE/BIN traversal failure key.");
        AssertTrue(File.Exists(pendingCuePath), "Rejected pending CUE should remain in place for diagnostics.");
        AssertTrue(File.Exists(outsideBinPath), "Rejected outside BIN should not be moved or deleted.");
        AssertFalse(File.Exists(finalCuePath), "Rejected final CUE should not be created.");
    }

    private static void TestCueBinOverwriteDisabledPreservesExistingBundle(AppReflection app, string workDirectory)
    {
        string rootDirectory = Path.Combine(workDirectory, "cue-overwrite-disabled");
        string pendingDirectory = Path.Combine(rootDirectory, "pending");
        string finalDirectory = Path.Combine(rootDirectory, "final");
        Directory.CreateDirectory(pendingDirectory);
        Directory.CreateDirectory(finalDirectory);

        string pendingCuePath = Path.Combine(pendingDirectory, "output.cue");
        string pendingBinPath = Path.Combine(pendingDirectory, "track.bin");
        string finalCuePath = Path.Combine(finalDirectory, "Game.cue");
        string finalBinPath = Path.Combine(finalDirectory, "Game.bin");

        byte[] oldBytes = [9, 9, 9, 9];
        byte[] newBytes = [1, 2, 3, 4];

        File.WriteAllBytes(finalBinPath, oldBytes);
        File.WriteAllText(finalCuePath, "FILE \"Game.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);
        File.WriteAllBytes(pendingBinPath, newBytes);
        File.WriteAllText(pendingCuePath, "FILE \"track.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertFalse(
            app.TryFinalizeCueBinBundle(pendingCuePath, finalCuePath, allowOverwrite: false, out _),
            "CUE/BIN finalization must not replace an existing bundle when overwrite is disabled.");
        AssertTrue(oldBytes.SequenceEqual(File.ReadAllBytes(finalBinPath)), "Existing BIN changed while overwrite was disabled.");
        AssertTrue(File.ReadAllText(finalCuePath, Encoding.UTF8).Contains("FILE \"Game.bin\" BINARY", StringComparison.Ordinal), "Existing CUE changed while overwrite was disabled.");
        AssertTrue(File.Exists(pendingCuePath), "Rejected pending CUE should remain available.");
        AssertTrue(File.Exists(pendingBinPath), "Rejected pending BIN should remain available.");
    }

    private static void TestCueBinOverwriteReplacesExistingBundle(AppReflection app, string workDirectory)
    {
        string rootDirectory = Path.Combine(workDirectory, "cue-overwrite-success");
        string pendingDirectory = Path.Combine(rootDirectory, "pending");
        string finalDirectory = Path.Combine(rootDirectory, "final");
        Directory.CreateDirectory(pendingDirectory);
        Directory.CreateDirectory(finalDirectory);

        string pendingCuePath = Path.Combine(pendingDirectory, "output.cue");
        string pendingBinPath = Path.Combine(pendingDirectory, "track.bin");
        string finalCuePath = Path.Combine(finalDirectory, "Game.cue");
        string finalBinPath = Path.Combine(finalDirectory, "Game.bin");
        string legacyBinPath = Path.Combine(finalDirectory, "Legacy.bin");

        byte[] newBytes = [1, 2, 3, 4, 5, 6];
        File.WriteAllBytes(legacyBinPath, [8, 8, 8, 8]);
        File.WriteAllText(finalCuePath, "FILE \"Legacy.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);
        File.WriteAllBytes(pendingBinPath, newBytes);
        File.WriteAllText(pendingCuePath, "FILE \"track.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        AssertTrue(
            app.TryFinalizeCueBinBundle(pendingCuePath, finalCuePath, allowOverwrite: true, out string failureMessageKey),
            "CUE/BIN overwrite should replace a valid existing bundle. Failure: " + failureMessageKey);
        AssertTrue(File.Exists(finalCuePath), "Expected replacement CUE to exist.");
        AssertTrue(File.Exists(finalBinPath), "Expected replacement BIN to exist.");
        AssertTrue(newBytes.SequenceEqual(File.ReadAllBytes(finalBinPath)), "Replacement BIN contents did not match the pending output.");
        AssertTrue(File.ReadAllText(finalCuePath, Encoding.UTF8).Contains("FILE \"Game.bin\" BINARY", StringComparison.Ordinal), "Replacement CUE did not reference the rebased BIN name.");
        AssertFalse(File.Exists(legacyBinPath), "Old CUE dependency should be removed after a successful transactional overwrite.");
        AssertFalse(File.Exists(pendingCuePath), "Pending CUE should be removed after successful finalization.");
        AssertFalse(File.Exists(pendingBinPath), "Pending BIN should be promoted after successful finalization.");
        AssertFalse(Directory.EnumerateFiles(finalDirectory, ".hcb-*", SearchOption.AllDirectories).Any(), "Successful overwrite should not leave rollback files.");
    }

    private static void TestCueBinOverwriteRollsBackPartialPromotion(AppReflection app, string workDirectory)
    {
        string rootDirectory = Path.Combine(workDirectory, "cue-overwrite-rollback");
        string pendingDirectory = Path.Combine(rootDirectory, "pending");
        string finalDirectory = Path.Combine(rootDirectory, "final");
        Directory.CreateDirectory(pendingDirectory);
        Directory.CreateDirectory(finalDirectory);

        string pendingCuePath = Path.Combine(pendingDirectory, "output.cue");
        string pendingTrack1Path = Path.Combine(pendingDirectory, "track1.bin");
        string pendingTrack2Path = Path.Combine(pendingDirectory, "track2.bin");
        string finalCuePath = Path.Combine(finalDirectory, "Game.cue");
        string finalTrack1Path = Path.Combine(finalDirectory, "Game (Track 01).bin");

        byte[] oldTrack1Bytes = [7, 7, 7, 7];
        byte[] newTrack1Bytes = [1, 1, 1, 1];
        File.WriteAllBytes(finalTrack1Path, oldTrack1Bytes);
        File.WriteAllBytes(pendingTrack1Path, newTrack1Bytes);
        File.WriteAllBytes(pendingTrack2Path, [2, 2, 2, 2]);
        File.WriteAllText(
            pendingCuePath,
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\nFILE \"track2.bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:02:00\r\n",
            Encoding.ASCII);

        using (FileStream lockedTrack = new(
                   pendingTrack2Path,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.None))
        {
            AssertFalse(
                app.TryFinalizeCueBinBundle(pendingCuePath, finalCuePath, allowOverwrite: true, out _),
                "A sharing violation during the second track promotion should fail the bundle transaction.");
        }

        AssertTrue(oldTrack1Bytes.SequenceEqual(File.ReadAllBytes(finalTrack1Path)), "Rollback did not restore the original final BIN.");
        AssertFalse(File.Exists(finalCuePath), "Failed overwrite should not leave a new final CUE.");
        AssertTrue(File.Exists(pendingCuePath), "Failed overwrite should preserve the pending CUE.");
        AssertTrue(File.Exists(pendingTrack1Path), "Rollback should return an already-promoted BIN to the pending workspace.");
        AssertTrue(newTrack1Bytes.SequenceEqual(File.ReadAllBytes(pendingTrack1Path)), "Rollback changed the pending BIN contents.");
        AssertTrue(File.Exists(pendingTrack2Path), "The unpromoted locked BIN should remain pending.");
        AssertFalse(Directory.EnumerateFiles(finalDirectory, ".hcb-*", SearchOption.AllDirectories).Any(), "Rollback should not leave backup files after restoration.");
    }

    private static void TestFailedCueBinCleanupDeletesBundle(AppReflection app, string workDirectory)
    {
        string rootDirectory = Path.Combine(workDirectory, "failed-cue-cleanup");
        Directory.CreateDirectory(rootDirectory);

        string cuePath = Path.Combine(rootDirectory, "Game.cue");
        string track1Path = Path.Combine(rootDirectory, "Game (Track 01).bin");
        string track2Path = Path.Combine(rootDirectory, "Game (Track 02).bin");

        byte[] track1Bytes = [1, 2, 3, 4];
        byte[] track2Bytes = [5, 6, 7, 8, 9];
        File.WriteAllBytes(track1Path, track1Bytes);
        File.WriteAllBytes(track2Path, track2Bytes);
        File.WriteAllText(
            cuePath,
            "FILE \"Game (Track 01).bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\nFILE \"Game (Track 02).bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:02:00\r\n",
            Encoding.ASCII);

        long expectedBytes = new FileInfo(cuePath).Length + track1Bytes.LongLength + track2Bytes.LongLength;
        (long DeletedBytes, int DeletedFiles) stats = app.DeleteFailedCueBinBundle(cuePath);

        AssertEqual(3, stats.DeletedFiles, "Failed CUE/BIN cleanup should delete the CUE and both referenced BIN files.");
        AssertEqual(expectedBytes, stats.DeletedBytes, "Failed CUE/BIN cleanup reported an unexpected deleted byte count.");
        AssertFalse(File.Exists(cuePath), "Failed CUE/BIN cleanup left the CUE behind.");
        AssertFalse(File.Exists(track1Path), "Failed CUE/BIN cleanup left track 1 behind.");
        AssertFalse(File.Exists(track2Path), "Failed CUE/BIN cleanup left track 2 behind.");
    }

    private static void TestFailedCueBinCleanupRejectsUnsafeReference(AppReflection app, string workDirectory)
    {
        string rootDirectory = Path.Combine(workDirectory, "failed-cue-cleanup-unsafe");
        string bundleDirectory = Path.Combine(rootDirectory, "bundle");
        Directory.CreateDirectory(bundleDirectory);

        string outsideBinPath = Path.Combine(rootDirectory, "outside.bin");
        string cuePath = Path.Combine(bundleDirectory, "Game.cue");

        File.WriteAllBytes(outsideBinPath, [9, 8, 7, 6]);
        File.WriteAllText(
            cuePath,
            "FILE \"..\\outside.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        (long DeletedBytes, int DeletedFiles) stats = app.DeleteFailedCueBinBundle(cuePath);

        AssertEqual(0, stats.DeletedFiles, "Unsafe CUE cleanup must fail closed without deleting files.");
        AssertEqual(0L, stats.DeletedBytes, "Unsafe CUE cleanup must report zero deleted bytes.");
        AssertTrue(File.Exists(cuePath), "Unsafe CUE should remain for diagnostics.");
        AssertTrue(File.Exists(outsideBinPath), "Cleanup must never delete a traversal-referenced BIN.");
    }

    private static void TestChdInfoSha1Parsing(AppReflection app)
    {
        const string combinedSha1 = "0123456789abcdef0123456789abcdef01234567";
        const string dataSha1 = "89abcdef0123456789abcdef0123456789abcdef";

        string info = string.Join(
            Environment.NewLine,
            "Input file: sample.chd",
            "SHA1:         " + combinedSha1.ToUpperInvariant(),
            "Data SHA1:    " + dataSha1.ToUpperInvariant(),
            "Metadata: Tag='CHT2'");

        AssertEqual(
            combinedSha1,
            app.ParseChdInfoSha1Digest(info, "SHA1"),
            "Combined CHD SHA1 was not parsed correctly.");

        AssertEqual(
            dataSha1,
            app.ParseChdInfoSha1Digest(info, "Data SHA1"),
            "CHD data SHA1 was not parsed correctly.");

        AssertEqual(
            string.Empty,
            app.ParseChdInfoSha1Digest("Data SHA1: not-a-digest", "Data SHA1"),
            "Malformed CHD data SHA1 must fail closed.");
    }

    private static void TestAdjacentCueContradictingMode1IsRefused(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-mode1-contradiction");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string cuePath = Path.Combine(root, "disc.cue");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            cuePath,
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "Refuse",
            GetEnumName(plan, "Decision"),
            "A CUE that declares the selected raw MODE1/2352 BIN as AUDIO must fail closed.");
    }

    private static void TestAdjacentCueMatchingMode1IsUsed(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-mode1-match");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string cuePath = Path.Combine(root, "disc.cue");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            cuePath,
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "UseAdjacentCue",
            GetEnumName(plan, "Decision"),
            "A CUE whose MODE1/2352 declaration matches positive sector evidence must remain usable.");
        AssertEqual(
            Path.GetFullPath(cuePath),
            Path.GetFullPath(GetString(plan, "AdjacentCuePath")),
            "The compatible adjacent CUE path changed unexpectedly.");
    }

    private static void TestAdjacentMixedModeCueIsUsed(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-mode1-mixed");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string cuePath = Path.Combine(root, "disc.cue");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            cuePath,
            "FILE \"disc.bin\" BINARY\r\n"
                + "  TRACK 01 MODE1/2352\r\n"
                + "    INDEX 01 00:00:00\r\n"
                + "  TRACK 02 AUDIO\r\n"
                + "    INDEX 01 10:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "UseAdjacentCue",
            GetEnumName(plan, "Decision"),
            "A mixed-mode CUE must not be rejected when it contains a MODE1/2352 declaration matching the selected BIN.");
    }

    private static void TestMultipleFallbackAdjacentCuesAreRefused(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-ambiguity");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            Path.Combine(root, "layout-a.cue"),
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);
        File.WriteAllText(
            Path.Combine(root, "layout-b.cue"),
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    PREGAP 00:02:00\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "Refuse",
            GetEnumName(plan, "Decision"),
            "Multiple non-same-base CUE descriptors for one BIN must fail closed instead of depending on filesystem enumeration order.");
    }

    private static void TestSingleFallbackAdjacentCueIsUsed(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-single-fallback");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string cuePath = Path.Combine(root, "layout-a.cue");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            cuePath,
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "UseAdjacentCue",
            GetEnumName(plan, "Decision"),
            "A single compatible non-same-base CUE must remain usable.");
        AssertEqual(
            Path.GetFullPath(cuePath),
            Path.GetFullPath(GetString(plan, "AdjacentCuePath")),
            "The single compatible fallback CUE path changed unexpectedly.");
    }

    private static void TestSameBaseAdjacentCueKeepsPrecedence(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-same-base-precedence");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string sameBaseCuePath = Path.Combine(root, "disc.cue");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            sameBaseCuePath,
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);
        File.WriteAllText(
            Path.Combine(root, "layout-a.cue"),
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    PREGAP 00:02:00\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "UseAdjacentCue",
            GetEnumName(plan, "Decision"),
            "An existing compatible same-base CUE must retain precedence over fallback descriptors.");
        AssertEqual(
            Path.GetFullPath(sameBaseCuePath),
            Path.GetFullPath(GetString(plan, "AdjacentCuePath")),
            "The same-base CUE precedence rule changed unexpectedly.");
    }

    private static void TestNonMatchingCueDoesNotCreateAdjacentAmbiguity(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-ignore-nonmatching");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string otherBinPath = Path.Combine(root, "other.bin");
        string matchingCuePath = Path.Combine(root, "layout-b.cue");

        WriteRawMode1Bin(binPath);
        WriteRawMode1Bin(otherBinPath);
        File.WriteAllText(
            Path.Combine(root, "layout-a.cue"),
            "FILE \"other.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);
        File.WriteAllText(
            matchingCuePath,
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            Encoding.ASCII);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "UseAdjacentCue",
            GetEnumName(plan, "Decision"),
            "A CUE that does not reference the selected BIN must not count toward adjacent-CUE ambiguity.");
        AssertEqual(
            Path.GetFullPath(matchingCuePath),
            Path.GetFullPath(GetString(plan, "AdjacentCuePath")),
            "The matching fallback CUE path changed unexpectedly.");
    }

    private static void TestLegacyEncodedFallbackCueDoesNotFallThroughToInference(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-legacy-fallback");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "Pokémon.bin");
        string cuePath = Path.Combine(root, "layout.cue");

        WriteRawMode1Bin(binPath);
        WriteWindows1252PokemonCue(cuePath);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "Refuse",
            GetEnumName(plan, "Decision"),
            "An adjacent CUE whose byte stream is not valid UTF-8 must not be silently ignored so rescue inference can replace its layout semantics.");
    }

    private static void TestLegacyEncodedSameBaseCueDoesNotFallThroughToInference(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-legacy-same-base");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "Pokémon.bin");
        string cuePath = Path.Combine(root, "Pokémon.cue");

        WriteRawMode1Bin(binPath);
        WriteWindows1252PokemonCue(cuePath);

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "Refuse",
            GetEnumName(plan, "Decision"),
            "An undecodable same-base CUE must fail closed instead of being treated as absent.");
    }

    private static void TestUtf8NonAsciiAdjacentCueIsUsed(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-utf8-nonascii");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "Pokémon.bin");
        string cuePath = Path.Combine(root, "layout.cue");

        WriteRawMode1Bin(binPath);
        File.WriteAllText(
            cuePath,
            "FILE \"Pokémon.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        object plan = app.AssembleBinCueForBin(
            binPath,
            Path.Combine(root, "generated.cue"));

        AssertEqual(
            "UseAdjacentCue",
            GetEnumName(plan, "Decision"),
            "A valid UTF-8 CUE with a non-ASCII BIN filename must remain usable.");
        AssertEqual(
            Path.GetFullPath(cuePath),
            Path.GetFullPath(GetString(plan, "AdjacentCuePath")),
            "The UTF-8 adjacent CUE path changed unexpectedly.");
    }

    private static void TestNoAdjacentCueStillAllowsInference(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "adjacent-cue-no-descriptor");
        Directory.CreateDirectory(root);

        string binPath = Path.Combine(root, "disc.bin");
        string generatedCuePath = Path.Combine(root, "generated.cue");

        WriteRawMode1Bin(binPath);

        object plan = app.AssembleBinCueForBin(
            binPath,
            generatedCuePath);

        AssertEqual(
            "GenerateTempCue",
            GetEnumName(plan, "Decision"),
            "A standalone raw MODE1/2352 BIN with no adjacent descriptor must retain the existing rescue-inference path.");
    }

    private static void TestMultiTrackBinRescueWithoutCueTimingEvidenceIsRefused(
        AppReflection app,
        string workDirectory)
    {
        string root = Path.Combine(
            workDirectory,
            "multi-bin-cue-timing-evidence");
        Directory.CreateDirectory(root);

        string track1Path = Path.Combine(
            root,
            "disc (Track 1).bin");
        string track2Path = Path.Combine(
            root,
            "disc (Track 2).bin");
        string generatedCuePath = Path.Combine(
            root,
            "generated.cue");

        WriteRawMode1Bin(track1Path);
        WriteRawAudioCandidateBin(track2Path);

        object plan = app.AssembleBinCueForBin(
            track1Path,
            generatedCuePath);

        object? tracksValue = plan
            .GetType()
            .GetProperty("OrderedTracks")
            ?.GetValue(plan);

        if (tracksValue is not System.Collections.IEnumerable tracks)
        {
            throw new InvalidOperationException(
                "BIN/CUE rescue plan did not expose its ordered track collection.");
        }

        int trackCount = 0;

        foreach (object? _ in tracks)
        {
            trackCount++;
        }

        AssertEqual(
            2,
            trackCount,
            "The fixture must exercise the multi-track rescue path.");

        AssertEqual(
            "Refuse",
            GetEnumName(plan, "Decision"),
            "Multiple BIN tracks without an authoritative CUE do not contain enough evidence to reconstruct INDEX 00/01, PREGAP, POSTGAP, or equivalent track-boundary semantics.");
    }

    private static void WriteRawAudioCandidateBin(string path)
    {
        const int RawSectorSize = 2352;
        const int SectorCount = 32;

        // 2352-byte sectors with no CD-ROM sync pattern satisfy the
        // existing Raw2352AudioCandidate heuristic deterministically.
        File.WriteAllBytes(
            path,
            new byte[RawSectorSize * SectorCount]);
    }

    private static void WriteWindows1252PokemonCue(string path)
    {
        byte[] prefix = Encoding.ASCII.GetBytes("FILE \"Pok");
        byte[] suffix = Encoding.ASCII.GetBytes("mon.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n");
        byte[] bytes = new byte[prefix.Length + 1 + suffix.Length];

        Buffer.BlockCopy(prefix, 0, bytes, 0, prefix.Length);
        bytes[prefix.Length] = 0xE9;
        Buffer.BlockCopy(suffix, 0, bytes, prefix.Length + 1, suffix.Length);

        File.WriteAllBytes(path, bytes);
    }

    private static void WriteRawMode1Bin(string path)
    {
        const int RawSectorSize = 2352;
        const int SectorCount = 32;
        const int ModeByteOffset = 15;

        byte[] image = new byte[RawSectorSize * SectorCount];
        byte[] syncPattern =
        [
            0x00,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0x00
        ];

        for (int sectorIndex = 0; sectorIndex < SectorCount; sectorIndex++)
        {
            int offset = sectorIndex * RawSectorSize;
            Buffer.BlockCopy(syncPattern, 0, image, offset, syncPattern.Length);
            image[offset + ModeByteOffset] = 0x01;
        }

        File.WriteAllBytes(path, image);
    }

    private const string CsoKitStubDescriptorName = "csokit-stub.txt";

    /// <summary>
    /// Minimal CsoKit stand-in. Line 1 of the descriptor is the uncompressed size reported by
    /// "info"; line 2 is the number of bytes "decompress" actually writes. Reporting one size and
    /// producing another is the condition the preparation guard has to reject.
    /// </summary>
    private static int RunCsoKitStubFixture(string descriptorPath, string[] args)
    {
        string[] descriptor = File.ReadAllLines(descriptorPath);
        long declaredSize = long.Parse(descriptor[0], System.Globalization.CultureInfo.InvariantCulture);
        long producedSize = long.Parse(descriptor[1], System.Globalization.CultureInfo.InvariantCulture);

        string command = args.Length > 0 ? args[0] : string.Empty;

        if (string.Equals(command, "--version", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("CsoKit 0.6.1+abcdef01");
            return 0;
        }

        if (string.Equals(command, "info", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                "{\"success\":true,\"header\":{\"version\":1,\"uncompressedSize\":"
                + declaredSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "}}");
            return 0;
        }

        if (string.Equals(command, "verify", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("{\"success\":true}");
            return 0;
        }

        if (string.Equals(command, "decompress", StringComparison.OrdinalIgnoreCase))
        {
            string outputPath = ReadRequiredArgument(args, "-o");
            using (var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.SetLength(producedSize);
            }

            Console.WriteLine(
                "{\"success\":true,\"bytesWritten\":"
                + producedSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "}");
            return 0;
        }

        Console.Error.WriteLine("csokit stub received an unsupported command: " + command);
        return 1;
    }

    /// <summary>
    /// Copies the test host beside a CsoKit stub descriptor and returns the stub executable path.
    /// The copy keeps every runtime file so the host starts exactly as it does in its own folder.
    /// </summary>
    private static string CreateCsoKitStub(string stubDirectory, long declaredSize, long producedSize)
    {
        Directory.CreateDirectory(stubDirectory);

        foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            File.Copy(source, Path.Combine(stubDirectory, Path.GetFileName(source)), overwrite: true);
        }

        string stubExecutable = Path.Combine(stubDirectory, "csokit.exe");
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "HakamiqChdTool.App.Tests.exe"),
            stubExecutable,
            overwrite: true);

        // The locator requires a non-empty native library beside a non-bundled csokit.exe.
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "Tools", "hakamiq-cso", "win-x64", "CsoKit.Native.dll"),
            Path.Combine(stubDirectory, "CsoKit.Native.dll"),
            overwrite: true);

        File.WriteAllLines(
            Path.Combine(stubDirectory, CsoKitStubDescriptorName),
            [
                declaredSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                producedSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ]);

        return stubExecutable;
    }

    private static void TestCsoPreparationRejectsShortDecompressedIso(AppReflection app, string workDirectory)
    {
        const long DeclaredSize = 262_144;
        const long ProducedSize = DeclaredSize - 2048;

        string root = Path.Combine(workDirectory, "cso-short-output");
        Directory.CreateDirectory(root);

        string stubExecutable = CreateCsoKitStub(Path.Combine(root, "tool"), DeclaredSize, ProducedSize);

        string inputCsoPath = Path.Combine(root, "sample.cso");
        File.WriteAllBytes(inputCsoPath, new byte[4096]);

        using IDisposable workspace = app.CreateCsoTempWorkspace(out string preparedIsoPath);
        object preparation = app.PreprocessCsoWithTool(stubExecutable, inputCsoPath, preparedIsoPath);

        AssertFalse(
            GetBool(preparation, "IsSuccess"),
            "CSO preparation accepted an ISO of "
                + ProducedSize
                + " bytes while the CSO header declared "
                + DeclaredSize
                + " bytes. A short ISO must never reach chdman.");

        AssertFalse(
            File.Exists(preparedIsoPath),
            "CSO preparation must delete the temporary ISO when the produced size does not match the declared size.");

        AssertTrue(
            File.Exists(inputCsoPath),
            "CSO preparation must never delete the source CSO.");
    }

    private static void TestCsoPreparationAcceptsExactDecompressedIso(AppReflection app, string workDirectory)
    {
        const long DeclaredSize = 262_144;

        string root = Path.Combine(workDirectory, "cso-exact-output");
        Directory.CreateDirectory(root);

        string stubExecutable = CreateCsoKitStub(Path.Combine(root, "tool"), DeclaredSize, DeclaredSize);

        string inputCsoPath = Path.Combine(root, "sample.cso");
        File.WriteAllBytes(inputCsoPath, new byte[4096]);

        using IDisposable workspace = app.CreateCsoTempWorkspace(out string preparedIsoPath);
        object preparation = app.PreprocessCsoWithTool(stubExecutable, inputCsoPath, preparedIsoPath);

        AssertTrue(
            GetBool(preparation, "IsSuccess"),
            "CSO preparation must still succeed when the produced ISO matches the declared size. MessageKey="
                + GetString(preparation, "MessageKey")
                + "; StandardError="
                + GetString(preparation, "StandardError"));

        AssertTrue(
            File.Exists(preparedIsoPath),
            "A successful CSO preparation must leave the temporary ISO in place.");

        AssertEqual(
            DeclaredSize,
            new FileInfo(preparedIsoPath).Length,
            "The prepared ISO must be exactly the declared uncompressed size.");
    }

    private static void TestExtractedSingleFileProof(AppReflection app, string workDirectory)
    {
        string outputPath = Path.Combine(workDirectory, "extraction-proof.iso");
        byte[] bytes = Encoding.ASCII.GetBytes("HAKAMIQ extraction output proof");
        File.WriteAllBytes(outputPath, bytes);

        string matchingSha1 = Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();
        const string mismatchedSha1 = "0000000000000000000000000000000000000000";

        AssertTrue(
            app.VerifySingleFileExtractionProof(outputPath, matchingSha1, bytes.LongLength),
            "Matching extracted output SHA1 should produce source-deletion proof.");

        AssertFalse(
            app.VerifySingleFileExtractionProof(outputPath, mismatchedSha1, bytes.LongLength),
            "Mismatched extracted output SHA1 must fail closed.");
    }

    private static void TestExtractionSourceCleanupRequiresOutputProof(AppReflection app)
    {
        AssertFalse(
            app.ResolveSourceCleanupVerifiedFlag(
                sourcePath: "source.chd",
                outputPath: "output.iso",
                terminalOutcomeName: "Extracted",
                requestVerify: true,
                verifyAfterConversion: true,
                sourceDeletionProofVerified: false),
            "Source CHD deletion must not trust source verification alone after extraction.");

        AssertTrue(
            app.ResolveSourceCleanupVerifiedFlag(
                sourcePath: "source.chd",
                outputPath: "output.iso",
                terminalOutcomeName: "Extracted",
                requestVerify: true,
                verifyAfterConversion: true,
                sourceDeletionProofVerified: true),
            "Source CHD deletion should be allowed after extraction only when output proof is recorded.");
    }

    private static void TestConversionSourceCleanupRequiresSourceProof(AppReflection app)
    {
        AssertFalse(
            app.ResolveSourceCleanupVerifiedFlag(
                sourcePath: "source.iso",
                outputPath: "output.chd",
                terminalOutcomeName: "Healthy",
                requestVerify: true,
                verifyAfterConversion: true,
                sourceDeletionProofVerified: false),
            "A verified CHD alone must not allow deleting the converted source.");

        AssertTrue(
            app.ResolveSourceCleanupVerifiedFlag(
                sourcePath: "source.iso",
                outputPath: "output.chd",
                terminalOutcomeName: "Healthy",
                requestVerify: true,
                verifyAfterConversion: true,
                sourceDeletionProofVerified: true),
            "A verified CHD that was compared with its source allows deleting it.");

        AssertFalse(
            app.ResolveSourceCleanupVerifiedFlag(
                sourcePath: "source.iso",
                outputPath: "output.chd",
                terminalOutcomeName: "Healthy",
                requestVerify: true,
                verifyAfterConversion: false,
                sourceDeletionProofVerified: true),
            "Conversion cleanup must still require VerifyAfterConversion.");
    }

    private static void TestVerifiedConversionSourceCleanupIncludesCso(AppReflection app, string workDirectory)
    {
        string sourcePath = Path.Combine(workDirectory, "verified-conversion-source.cso");
        string outputPath = Path.Combine(workDirectory, "verified-conversion-output.chd");

        string[] candidates = app.BuildVerifiedConversionSourceCleanupCandidates(sourcePath, outputPath);

        AssertEqual(1, candidates.Length, "Verified CSO conversion should produce one source cleanup candidate.");
        AssertEqual(sourcePath, candidates[0], "Verified CSO conversion should delete the original CSO source.");
    }

    private static void TestFinalExtractOutputPathUsesChdStem(AppReflection app, string workDirectory)
    {
        string originalPath = Path.Combine(workDirectory, "input", "Original Name.chd");
        string chdPath = Path.Combine(workDirectory, "working", "Extract Source.chd");
        string outputRoot = Path.Combine(workDirectory, "custom-output");
        Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(chdPath)!);
        Directory.CreateDirectory(outputRoot);
        File.WriteAllBytes(originalPath, []);
        File.WriteAllBytes(chdPath, []);

        object settings = app.CreateSettings(useCustomOutputRoot: true, customOutputRoot: outputRoot);

        string finalPath = app.BuildFinalExtractOutputPath(
            detectedPlatform: string.Empty,
            originalPath,
            chdPath,
            outputExtension: ".cue",
            settings);

        AssertEqual(Path.GetFullPath(Path.Combine(outputRoot, "Extract Source.cue")), finalPath, "Unexpected final extract output path.");
        AssertTrue(Directory.Exists(outputRoot), "Expected output root to exist.");
    }

    private static void TestFinalExtractOutputPathCanOrganizeByPlatform(AppReflection app, string workDirectory)
    {
        string originalPath = Path.Combine(workDirectory, "platform-input", "disc.chd");
        string chdPath = Path.Combine(workDirectory, "platform-working", "disc.chd");
        string outputRoot = Path.Combine(workDirectory, "organized-output");
        Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(chdPath)!);
        Directory.CreateDirectory(outputRoot);
        File.WriteAllBytes(originalPath, []);
        File.WriteAllBytes(chdPath, []);

        object settings = app.CreateSettings(
            useCustomOutputRoot: true,
            customOutputRoot: outputRoot,
            organizeByPlatform: true);

        string finalPath = app.BuildFinalExtractOutputPath(
            detectedPlatform: "Sony PlayStation 2",
            originalPath,
            chdPath,
            outputExtension: "cue",
            settings);

        AssertEqual(Path.GetFullPath(Path.Combine(outputRoot, "Sony PlayStation 2", "disc.cue")), finalPath, "Unexpected organized extract output path.");
        AssertTrue(Directory.Exists(Path.Combine(outputRoot, "Sony PlayStation 2")), "Expected platform output directory to exist.");
    }

    private static void TestVerifiedChdPathIsUnchangedWithoutOrganization(AppReflection app, string workDirectory)
    {
        string originalPath = Path.Combine(workDirectory, "verified-original", "source.iso");
        string chdPath = Path.Combine(workDirectory, "verified-output", "source.chd");
        Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(chdPath)!);
        File.WriteAllBytes(originalPath, []);
        File.WriteAllBytes(chdPath, []);

        object settings = app.CreateSettings();

        string verifiedPath = app.BuildFinalVerifiedChdPath(
            detectedPlatform: string.Empty,
            originalPath,
            chdPath,
            settings);

        AssertEqual(Path.GetFullPath(chdPath), verifiedPath, "Verified CHD path should remain unchanged when output organization is disabled.");
    }

    private static void TestPendingOutputPathIsolatedUnderWorkspaceRoot(AppReflection app, string workDirectory)
    {
        string outputRoot = Path.Combine(workDirectory, "pending-output-root");
        string workingInputPath = Path.Combine(workDirectory, "pending-input", "Very Long Source Name With Spaces.iso");
        Directory.CreateDirectory(Path.GetDirectoryName(workingInputPath)!);
        Directory.CreateDirectory(outputRoot);
        File.WriteAllBytes(workingInputPath, []);

        object settings = app.CreateSettings();

        string pendingPath = app.BuildPendingOutputPath(
            finalOutputPath: Path.Combine(outputRoot, "final.cue"),
            workingInputPath,
            outputExtension: ".cue",
            resolvedOutputRoot: outputRoot,
            settings);

        string workspaceRoot = Path.Combine(outputRoot, "Hakamiq Work", "Operations");
        string pendingDirectory = Path.GetDirectoryName(pendingPath)
            ?? throw new InvalidOperationException("Pending output path has no directory.");

        AssertEqual("output.cue", Path.GetFileName(pendingPath), "Unexpected pending output file name.");
        AssertTrue(Directory.Exists(pendingDirectory), "Expected pending job directory to exist.");
        AssertTrue(IsSamePathOrChild(pendingDirectory, workspaceRoot), "Pending output must be under the workspace root.");
        AssertTrue(Path.GetFileName(pendingDirectory).StartsWith("Operation_", StringComparison.Ordinal), "Expected operation job directory prefix.");
    }


    private static void TestWorkflowPlannerExtractionKinds(AppReflection app)
    {
        AssertPlan(app.PlanExtractionByKind("ExtractCd"), supported: true, command: "extractcd", profileKind: "ExtractCd", mediaKind: "CdChd", extractionKind: "ExtractCd", outputExtension: ".cue");
        AssertPlan(app.PlanExtractionByKind("ExtractDvd"), supported: true, command: "extractdvd", profileKind: "ExtractDvd", mediaKind: "DvdChd", extractionKind: "ExtractDvd", outputExtension: ".iso");
        AssertPlan(app.PlanExtractionByKind("ExtractHd"), supported: true, command: "extracthd", profileKind: "ExtractHd", mediaKind: "HdChd", extractionKind: "ExtractHd", outputExtension: ".img");
        AssertPlan(app.PlanExtractionByKind("ExtractRaw"), supported: true, command: "extractraw", profileKind: "ExtractRaw", mediaKind: "RawChd", extractionKind: "ExtractRaw", outputExtension: ".raw");

        object unsupported = app.PlanExtractionByKind("None");
        AssertFalse(GetBool(unsupported, "IsSupported"), "Unknown extraction kind should be unsupported.");
        AssertEqual("Unsupported", GetEnumName(unsupported, "ProfileKind"), "Unexpected unsupported extraction profile kind.");
        AssertEqual("LocWorkflow_UnknownChdExtraction", GetString(unsupported, "FailureMessage"), "Unexpected unsupported extraction failure message.");
    }

    private static void TestWorkflowPlannerMediaTypes(AppReflection app)
    {
        AssertPlan(app.PlanExtractionFromChdMediaType("GD-ROM"), supported: true, command: "extractcd", profileKind: "ExtractCd", mediaKind: "CdChd", extractionKind: "ExtractCd", outputExtension: ".cue");
        AssertPlan(app.PlanExtractionFromChdMediaType("CD-ROM"), supported: true, command: "extractcd", profileKind: "ExtractCd", mediaKind: "CdChd", extractionKind: "ExtractCd", outputExtension: ".cue");
        AssertPlan(app.PlanExtractionFromChdMediaType("DVD-ROM"), supported: true, command: "extractdvd", profileKind: "ExtractDvd", mediaKind: "DvdChd", extractionKind: "ExtractDvd", outputExtension: ".iso");
        AssertPlan(app.PlanExtractionFromChdMediaType("HD-ROM"), supported: true, command: "extracthd", profileKind: "ExtractHd", mediaKind: "HdChd", extractionKind: "ExtractHd", outputExtension: ".img");

        object unsupported = app.PlanExtractionFromChdMediaType("Unknown");
        AssertFalse(GetBool(unsupported, "IsSupported"), "Unknown CHD media type should be unsupported.");
        AssertEqual("LocWorkflow_UnknownChdExtraction", GetString(unsupported, "FailureMessage"), "Unexpected unknown media type failure message.");
    }

    private static void TestWorkflowPlannerCueCreatesCd(AppReflection app, string workDirectory)
    {
        string cueDirectory = Path.Combine(workDirectory, "planner-cue");
        Directory.CreateDirectory(cueDirectory);

        string binPath = Path.Combine(cueDirectory, "track.bin");
        string cuePath = Path.Combine(cueDirectory, "disc.cue");

        File.WriteAllBytes(binPath, [1, 2, 3, 4]);
        File.WriteAllText(cuePath, "FILE \"track.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n", Encoding.ASCII);

        object plan = app.PlanCreateFromSource(cuePath);

        AssertPlan(plan, supported: true, command: "createcd", profileKind: "CreateCd", mediaKind: "Cue", extractionKind: "None", outputExtension: string.Empty);
        AssertTrue(GetBool(plan, "RequiresDescriptorDependencies"), "CUE plan should require descriptor dependencies.");
    }

    private static void TestWorkflowPlannerCsoCreatesDvd(AppReflection app, string workDirectory)
    {
        string csoPath = Path.Combine(workDirectory, "planner-cso.cso");
        File.WriteAllBytes(csoPath, [1, 2, 3, 4]);

        object plan = app.PlanCreateFromSource(csoPath);

        AssertPlan(plan, supported: true, command: "createdvd", profileKind: "CreateDvd", mediaKind: "Cso", extractionKind: "None", outputExtension: string.Empty);
        AssertFalse(GetBool(plan, "RequiresDescriptorDependencies"), "CSO plan should not require descriptor dependencies.");
    }

    private static void TestBundledChdmanTamperingIsRejected(AppReflection app)
    {
        object runtimeToolService = app.CreateRuntimeToolService();
        string chdmanPath = app.GetRuntimeChdmanPath(runtimeToolService);
        string expectedOutputPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Tools", "chdman.exe"));

        AssertTrue(
            string.Equals(Path.GetFullPath(chdmanPath), expectedOutputPath, StringComparison.OrdinalIgnoreCase),
            "Expected RuntimeToolService to resolve Tools\\chdman.exe from the build output.");
        AssertTrue(File.Exists(chdmanPath), "Expected the bundled chdman build-output copy to exist.");

        byte[] originalBytes = File.ReadAllBytes(chdmanPath);
        byte[] expectedSha256 = Convert.FromHexString(
            "8A74468E3B0879698835B57C3B58E88E5A51E4DE73BEE6EF755C28530B5B040F");

        AssertTrue(originalBytes.Length > 0, "Expected the bundled chdman build-output copy to be non-empty.");
        AssertTrue(
            CryptographicOperations.FixedTimeEquals(expectedSha256, SHA256.HashData(originalBytes)),
            "Expected the bundled chdman build-output copy to match the pinned SHA-256 digest before tampering.");

        try
        {
            using (FileStream stream = new(
                       chdmanPath,
                       FileMode.Open,
                       FileAccess.ReadWrite,
                       FileShare.None))
            {
                int originalByte = stream.ReadByte();
                AssertTrue(originalByte >= 0, "Expected the bundled chdman build-output copy to be non-empty.");
                stream.Position = 0;
                stream.WriteByte((byte)(originalByte ^ 0xFF));
                stream.Flush(flushToDisk: true);
            }

            bool rejected = false;
            try
            {
                _ = app.GetRuntimeChdmanPath(runtimeToolService);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException)
            {
                rejected = true;
            }

            AssertTrue(rejected, "Expected a modified bundled chdman build-output copy to be rejected.");
        }
        finally
        {
            File.WriteAllBytes(chdmanPath, originalBytes);

            byte[] restoredSha256 = SHA256.HashData(File.ReadAllBytes(chdmanPath));
            AssertTrue(
                CryptographicOperations.FixedTimeEquals(expectedSha256, restoredSha256),
                "Expected the bundled chdman build-output copy to be restored byte-for-byte after the tampering test.");
        }
    }

    private static void TestMediaInputClassifierP0(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-p0");
        Directory.CreateDirectory(root);

        object empty = app.ClassifyMediaInput(string.Empty);
        AssertMediaKind(empty, "Unknown");
        AssertFalse(GetBool(empty, "Exists"), "Empty path should not exist.");

        object invalid = app.ClassifyMediaInput("\0invalid");
        AssertMediaKind(invalid, "Unknown");
        AssertFalse(GetBool(invalid, "Exists"), "Invalid input should classify as Unknown without throwing.");

        string missingPath = Path.Combine(root, "missing.iso");
        object missing = app.ClassifyMediaInput(missingPath);
        AssertMediaKind(missing, "Unknown");
        AssertFalse(GetBool(missing, "Exists"), "Missing path should not exist.");

        string directoryPath = Path.Combine(root, "folder");
        Directory.CreateDirectory(directoryPath);
        object directory = app.ClassifyMediaInput(directoryPath);
        AssertMediaKind(directory, "Folder");
        AssertTrue(GetBool(directory, "IsDirectory"), "Existing directory should be marked as directory.");
        AssertEqual<long?>(null, GetNullableLong(directory, "SizeBytes"), "Directory should not have a file size.");

        string isoPath = WriteMediaFile(root, "disc.iso", [0, 1, 2, 3]);
        AssertMediaKind(app.ClassifyMediaInput(isoPath), "ISO");

        string upperIsoPath = WriteMediaFile(root, "case-upper.ISO", [0, 1, 2, 3]);
        AssertMediaKind(app.ClassifyMediaInput(upperIsoPath), "ISO");

        string mixedIsoPath = WriteMediaFile(root, "case-mixed.Iso", [0, 1, 2, 3]);
        AssertMediaKind(app.ClassifyMediaInput(mixedIsoPath), "ISO");

        string pkgPath = WriteMediaFile(root, "package.pkg", [0x7F, 0x50, 0x4B, 0x47, 0]);
        AssertMediaKind(app.ClassifyMediaInput(pkgPath), "PKG");

        foreach (uint version in new uint[] { 3, 4, 5 })
        {
            string chdPath = WriteMediaFile(root, $"disc-v{version}.chd", BuildChdHeader(version));
            object chdDescriptor = app.ClassifyMediaInput(chdPath);
            AssertMediaKind(chdDescriptor, "CHD");
            AssertEqual("HeaderEnvelopeValid", GetEnumName(chdDescriptor, "ProbeStatus"), $"Expected valid CHD v{version} header evidence.");
        }

        string wrongMagicChdPath = WriteMediaFile(root, "wrong-magic.chd", new byte[124]);
        object wrongMagicChd = app.ClassifyMediaInput(wrongMagicChdPath);
        AssertMediaKind(wrongMagicChd, "CHD");
        AssertEqual("HeaderMismatch", GetEnumName(wrongMagicChd, "ProbeStatus"), "Wrong CHD magic should be rejected as evidence.");

        string truncatedChdPath = WriteMediaFile(root, "truncated.chd", Encoding.ASCII.GetBytes("MComprHD"));
        object truncatedChd = app.ClassifyMediaInput(truncatedChdPath);
        AssertEqual("HeaderTruncated", GetEnumName(truncatedChd, "ProbeStatus"), "Magic-only CHD should be marked truncated.");

        string shortChdPath = WriteMediaFile(root, "short.chd", new byte[7]);
        object shortChd = app.ClassifyMediaInput(shortChdPath);
        AssertEqual("HeaderTruncated", GetEnumName(shortChd, "ProbeStatus"), "A CHD shorter than its magic should be marked truncated.");

        string unsupportedChdPath = WriteMediaFile(root, "unsupported.chd", BuildChdHeader(version: 6));
        object unsupportedChd = app.ClassifyMediaInput(unsupportedChdPath);
        AssertEqual("UnsupportedVersion", GetEnumName(unsupportedChd, "ProbeStatus"), "Unsupported CHD version should be rejected.");

        string invalidLengthChdPath = WriteMediaFile(root, "invalid-length.chd", BuildChdHeader(version: 5, declaredHeaderLength: 120));
        object invalidLengthChd = app.ClassifyMediaInput(invalidLengthChdPath);
        AssertEqual("InvalidHeaderLength", GetEnumName(invalidLengthChd, "ProbeStatus"), "Invalid CHD header length should be rejected.");

        string csoPath = WriteMediaFile(root, "disc.cso", Encoding.ASCII.GetBytes("CISO"));
        byte[] csoBeforeClassification = File.ReadAllBytes(csoPath);
        AssertMediaKind(app.ClassifyMediaInput(csoPath), "CSO");
        AssertTrue(
            csoBeforeClassification.SequenceEqual(File.ReadAllBytes(csoPath)),
            "Media classification must not modify the input file.");

        string cuePath = WriteMediaFile(root, "disc.cue", Encoding.ASCII.GetBytes("FILE \"track.bin\" BINARY\r\n"));
        AssertMediaKind(app.ClassifyMediaInput(cuePath), "CUE");

        string binPath = WriteMediaFile(root, "track.bin", [1, 2, 3, 4]);
        AssertMediaKind(app.ClassifyMediaInput(binPath), "BIN");

        string gdiPath = WriteMediaFile(root, "disc.gdi", Encoding.ASCII.GetBytes("1\r\n"));
        AssertMediaKind(app.ClassifyMediaInput(gdiPath), "GDI");

        string otherPath = WriteMediaFile(root, "notes.txt", Encoding.ASCII.GetBytes("not media"));
        object other = app.ClassifyMediaInput(otherPath);
        AssertMediaKind(other, "Other");
        AssertEqual("file-other", GetString(other, "DetectionReason"), "Unknown extension should use file-other reason.");

        string imgPath = WriteMediaFile(root, "disc.img", [1, 2, 3, 4]);
        AssertMediaKind(app.ClassifyMediaInput(imgPath), "Other");

        string xyzPath = WriteMediaFile(root, "disc.xyz", [1, 2, 3, 4]);
        AssertMediaKind(app.ClassifyMediaInput(xyzPath), "Other");

        string extensionlessPath = WriteMediaFile(root, "extensionless", [1, 2, 3, 4]);
        AssertMediaKind(app.ClassifyMediaInput(extensionlessPath), "Other");

        string lockedChdPath = WriteMediaFile(root, "locked.chd", BuildChdHeader(version: 5));
        using FileStream lockStream = new(
            lockedChdPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);

        object lockedChd = app.ClassifyMediaInput(lockedChdPath);
        AssertMediaKind(lockedChd, "CHD");
        AssertEqual("ProbeUnavailable", GetEnumName(lockedChd, "ProbeStatus"), "Locked CHD should expose unavailable evidence.");
    }

    private static void TestMediaInputPipelineP0Decisions(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-pipeline-p0");
        Directory.CreateDirectory(root);

        object empty = app.DecideMediaInput(string.Empty);
        AssertEqual("Block", GetEnumName(empty, "Action"), "Empty path should be blocked.");
        AssertTrue(GetBool(empty, "IsBlocked"), "Empty path decision should report IsBlocked.");
        AssertEqual("Unsupported", GetEnumName(empty, "QueueRole"), "Empty path should not have a queue role.");

        string folderPath = Path.Combine(root, "folder");
        Directory.CreateDirectory(folderPath);
        object folder = app.DecideMediaInput(folderPath);
        AssertEqual("AcceptFolder", GetEnumName(folder, "Action"), "Folder should be accepted for enumeration.");
        AssertTrue(GetBool(folder, "ShouldEnumerateFolder"), "Folder decision should enumerate.");

        string isoPath = WriteMediaFile(root, "disc.iso", [0, 1, 2, 3]);
        object iso = app.DecideMediaInput(isoPath);
        AssertEqual("AcceptConvertibleDiscImage", GetEnumName(iso, "Action"), "ISO should be accepted as a convertible disc image.");
        AssertEqual("ConvertibleDiscImage", GetEnumName(iso, "QueueRole"), "Unexpected ISO queue role.");
        AssertTrue(GetBool(iso, "IsAcceptedForQueue"), "ISO should be accepted for queue.");

        string chdPath = WriteMediaFile(root, "disc.chd", BuildChdHeader(version: 5));
        object chd = app.DecideMediaInput(chdPath);
        AssertEqual("AcceptChdImage", GetEnumName(chd, "Action"), "CHD should be accepted as a CHD image.");
        AssertEqual("ChdImage", GetEnumName(chd, "QueueRole"), "Unexpected CHD queue role.");

        string wrongMagicChdPath = WriteMediaFile(root, "wrong-magic.chd", new byte[124]);
        object wrongMagicChd = app.DecideMediaInput(wrongMagicChdPath);
        AssertEqual("Block", GetEnumName(wrongMagicChd, "Action"), "Wrong-magic CHD should be blocked before chdman.");
        AssertEqual("header-evidence-rejected", GetString(wrongMagicChd, "Reason"), "Unexpected CHD evidence block reason.");

        string truncatedChdPath = WriteMediaFile(root, "truncated.chd", Encoding.ASCII.GetBytes("MComprHD"));
        object truncatedChd = app.DecideMediaInput(truncatedChdPath);
        AssertEqual("Block", GetEnumName(truncatedChd, "Action"), "Truncated CHD should be blocked before chdman.");

        string wrongMagicCsoPath = WriteMediaFile(root, "wrong-magic.cso", [0, 1, 2, 3]);
        object wrongMagicCso = app.DecideMediaInput(wrongMagicCsoPath);
        AssertEqual("Block", GetEnumName(wrongMagicCso, "Action"), "Wrong-magic CSO should be blocked before conversion.");

        string binPath = WriteMediaFile(root, "track.bin", [1, 2, 3, 4]);
        object bin = app.DecideMediaInput(binPath);
        AssertEqual("RequiresStandaloneBinPolicy", GetEnumName(bin, "Action"), "Standalone BIN should route to policy.");
        AssertEqual("BinCueRescueCandidate", GetEnumName(bin, "QueueRole"), "Unexpected BIN queue role.");
        AssertTrue(GetBool(bin, "RequiresStandaloneBinPolicy"), "BIN decision should expose the policy requirement.");

        string zipPath = WriteMediaFile(root, "archive.zip", [0x50, 0x4B, 0x03, 0x04]);
        object zip = app.DecideMediaInput(zipPath);
        AssertEqual("AcceptArchiveContainer", GetEnumName(zip, "Action"), "ZIP should be accepted as an archive container.");
        AssertEqual("ArchiveContainer", GetEnumName(zip, "QueueRole"), "Unexpected ZIP queue role.");

        string pkgPath = WriteMediaFile(root, "package.pkg", [0x7F, 0x50, 0x4B, 0x47, 0]);
        object pkg = app.DecideMediaInput(pkgPath);
        AssertEqual("DetectedOnly", GetEnumName(pkg, "Action"), "PKG should remain detected-only at P0.");
        AssertTrue(GetBool(pkg, "IsDetectedOnly"), "PKG decision should expose detected-only state.");
        AssertFalse(GetBool(pkg, "IsAcceptedForQueue"), "PKG should not be accepted for queue by the P0 pipeline.");

        string otherPath = WriteMediaFile(root, "notes.txt", Encoding.ASCII.GetBytes("not media"));
        object other = app.DecideMediaInput(otherPath);
        AssertEqual("Block", GetEnumName(other, "Action"), "Other file should be blocked.");
        AssertEqual("unsupported-media-input", GetString(other, "Reason"), "Unexpected block reason.");
    }

    private static void TestAllConsoleRomInputsStayInventorySafe(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-all-console-roms");
        Directory.CreateDirectory(root);

        string[] extensions =
        [
            ".nes", ".unf", ".sfc", ".smc", ".gb", ".gbc", ".gba", ".nds",
            ".n64", ".z64", ".v64", ".md", ".gen", ".sms", ".gg", ".pce",
            ".3ds", ".cia", ".xci", ".wbfs", ".rvz", ".wad", ".adf", ".a26",
            ".a78", ".lnx", ".neo"
        ];

        foreach (string extension in extensions)
        {
            string path = WriteMediaFile(root, "sample" + extension, [0x4D, 0x45, 0x44, 0x49]);
            object descriptor = app.ClassifyMediaInput(path);
            object decision = app.DecideMediaInput(path);

            AssertMediaKind(descriptor, "Other");
            AssertEqual("Block", GetEnumName(decision, "Action"), extension + " must not enter the conversion queue.");
            AssertFalse(GetBool(decision, "IsAcceptedForQueue"), extension + " must remain inventory-safe only.");
        }

        string[] malformedHeaders =
        [
            WriteMediaFile(root, "truncated.cso", [0x43, 0x49, 0x53]),
            WriteMediaFile(root, "mismatch.cso", [0, 1, 2, 3]),
            WriteMediaFile(root, "truncated.pkg", [0x7F, 0x50, 0x4B]),
            WriteMediaFile(root, "mismatch.pkg", [0, 1, 2, 3]),
            WriteMediaFile(root, "unsupported.chd", BuildChdHeader(version: 6)),
            WriteMediaFile(root, "invalid-length.chd", BuildChdHeader(version: 5, declaredHeaderLength: 120))
        ];
        string[] expectedStatuses =
        [
            "HeaderTruncated", "HeaderMismatch", "HeaderTruncated", "HeaderMismatch",
            "UnsupportedVersion", "InvalidHeaderLength"
        ];

        for (int i = 0; i < malformedHeaders.Length; i++)
        {
            object descriptor = app.ClassifyMediaInput(malformedHeaders[i]);
            AssertEqual(expectedStatuses[i], GetEnumName(descriptor, "ProbeStatus"), "Unexpected malformed-header evidence for " + Path.GetFileName(malformedHeaders[i]) + ".");
            AssertEqual("Block", GetEnumName(app.DecideMediaInput(malformedHeaders[i]), "Action"), "Malformed evidence must fail closed before queue routing.");
        }

        string[] internalPsxFiles = ["SYSTEM.CNF", "logo.TIM", "movie.STR", "voice.VAG", "card.MCR", "card.MCD", "save.GME", "patch.PPF"];
        foreach (string fileName in internalPsxFiles)
        {
            string path = WriteMediaFile(root, fileName, [1, 2, 3, 4]);
            AssertMediaKind(app.ClassifyMediaInput(path), "Other");
        }
    }

    private static void TestMediaInputCancellationAndReadOnly(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-cancel-readonly");
        Directory.CreateDirectory(root);

        string[] paths =
        [
            WriteMediaFile(root, "disc.chd", BuildChdHeader(version: 5)),
            WriteMediaFile(root, "disc.cso", Encoding.ASCII.GetBytes("CISO")),
            WriteMediaFile(root, "package.pkg", [0x7F, 0x50, 0x4B, 0x47, 1])
        ];
        byte[][] before = paths.Select(File.ReadAllBytes).ToArray();

        foreach (string path in paths)
        {
            object descriptor = app.ClassifyMediaInput(path);
            AssertTrue(GetBool(descriptor, "Exists"), "Read-only classification unexpectedly lost the input.");
        }

        for (int i = 0; i < paths.Length; i++)
        {
            AssertTrue(before[i].SequenceEqual(File.ReadAllBytes(paths[i])), "Classification modified " + Path.GetFileName(paths[i]) + ".");
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        AssertThrows<OperationCanceledException>(
            () => app.ClassifyMediaInput(paths[0], cancellation.Token),
            "Pre-cancelled media classification must observe cancellation.");
        AssertThrows<OperationCanceledException>(
            () => app.DecideMediaInput(paths[0], cancellation.Token),
            "Pre-cancelled intake decisions must observe cancellation.");
    }

    private static void TestMediaInputDependenciesAndReparsePoints(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-dependencies-links");
        string inputDirectory = Path.Combine(root, "inputs");
        Directory.CreateDirectory(inputDirectory);

        string binPath = WriteMediaFile(inputDirectory, "track.bin", [1, 2, 3, 4]);
        string cuePath = WriteMediaFile(inputDirectory, "disc.cue", Encoding.ASCII.GetBytes("FILE \"track.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n"));
        string gdiPath = WriteMediaFile(inputDirectory, "disc.gdi", Encoding.ASCII.GetBytes("1\r\n0 0 4 2352 \"track.bin\" 0\r\n"));
        string rawPath = WriteMediaFile(inputDirectory, "track.raw", [5, 6, 7, 8]);

        AssertEqual("AcceptConvertibleDiscImage", GetEnumName(app.DecideMediaInput(cuePath), "Action"), "CUE remains an explicit disc-set entry point.");
        AssertEqual("AcceptConvertibleDiscImage", GetEnumName(app.DecideMediaInput(gdiPath), "Action"), "GDI remains an explicit disc-set entry point.");
        object standaloneBin = app.DecideMediaInput(binPath);
        AssertEqual("RequiresStandaloneBinPolicy", GetEnumName(standaloneBin, "Action"), "Standalone BIN must retain its rescue-policy decision.");
        AssertTrue(GetBool(standaloneBin, "RequiresStandaloneBinPolicy"), "Standalone BIN must continue to require policy evaluation.");
        object raw = app.DecideMediaInput(rawPath);
        AssertEqual("Block", GetEnumName(raw, "Action"), "RAW dependent tracks must not be independently queued.");
        AssertEqual("DependentTrackFile", GetEnumName(raw, "QueueRole"), "RAW must retain the dependent-track role.");

        string[] enumerated = app.ResolveInput(inputDirectory, SearchOption.TopDirectoryOnly);
        AssertTrue(enumerated.Contains(cuePath, StringComparer.OrdinalIgnoreCase), "Folder intake omitted the CUE set descriptor.");
        AssertTrue(enumerated.Contains(gdiPath, StringComparer.OrdinalIgnoreCase), "Folder intake omitted the GDI set descriptor.");
        AssertTrue(enumerated.Contains(binPath, StringComparer.OrdinalIgnoreCase), "Folder intake omitted the referenced BIN track.");
        AssertTrue(enumerated.Contains(rawPath, StringComparer.OrdinalIgnoreCase), "Folder intake omitted the RAW dependent track for classification.");
    }

    private static void TestMediaInputSymlinkRejection(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-symlink-rejection");
        string inputDirectory = Path.Combine(root, "inputs");
        string externalRoot = Path.Combine(root, "external");
        Directory.CreateDirectory(inputDirectory);
        Directory.CreateDirectory(externalRoot);

        string externalIso = WriteMediaFile(externalRoot, "outside.iso", [1, 2, 3, 4]);
        string linkPath = Path.Combine(inputDirectory, "linked.iso");
        TryCreateSymlinkOrSkip(() => File.CreateSymbolicLink(linkPath, externalIso), "file");

        AssertEqual(0, app.ResolveInput(linkPath, SearchOption.TopDirectoryOnly).Length, "Direct file symlink must be excluded by the intake resolver.");
        string[] enumerated = app.ResolveInput(inputDirectory, SearchOption.TopDirectoryOnly);
        AssertFalse(enumerated.Contains(linkPath, StringComparer.OrdinalIgnoreCase), "Folder intake must omit the linked file.");
        AssertEqual("path-unsafe", GetString(app.ClassifyMediaInput(linkPath), "DetectionReason"), "Direct file symlink must be rejected before probing.");
    }

    private static void TestMediaInputDirectorySymlinkRejection(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-dir-symlink-rejection");
        string inputDirectory = Path.Combine(root, "inputs");
        string externalRoot = Path.Combine(root, "external");
        Directory.CreateDirectory(inputDirectory);
        Directory.CreateDirectory(externalRoot);

        WriteMediaFile(externalRoot, "outside.iso", [1, 2, 3, 4]);
        string linkedDirectory = Path.Combine(inputDirectory, "linked-directory");
        TryCreateSymlinkOrSkip(() => Directory.CreateSymbolicLink(linkedDirectory, externalRoot), "directory");

        AssertEqual(0, app.ResolveInput(linkedDirectory, SearchOption.AllDirectories).Length, "Symlinked directory must not be traversed by the intake resolver.");
        AssertEqual(0, app.ResolveInput(Path.Combine(linkedDirectory, "outside.iso"), SearchOption.TopDirectoryOnly).Length,
            "A normalized path traversing a reparse-point ancestor must fail closed.");
        string[] enumerated = app.ResolveInput(inputDirectory, SearchOption.TopDirectoryOnly);
        AssertFalse(enumerated.Contains(linkedDirectory, StringComparer.OrdinalIgnoreCase), "Folder intake must omit the linked directory.");
        AssertEqual("path-unsafe", GetString(app.ClassifyMediaInput(Path.Combine(linkedDirectory, "outside.iso")), "DetectionReason"), "Directory symlink ancestor must be rejected before probing.");
    }

    private static void TestMediaInputJunctionHeaderGuard(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "media-input-junction-guard");
        string source = Path.Combine(root, "source");
        string linked = Path.Combine(root, "linked");
        Directory.CreateDirectory(source);

        string[] files =
        [
            WriteMediaFile(source, "disc.chd", BuildChdHeader(version: 5)),
            WriteMediaFile(source, "disc.cso", Encoding.ASCII.GetBytes("CISO")),
            WriteMediaFile(source, "disc.pkg", [0x7F, 0x50, 0x4B, 0x47])
        ];

        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            Arguments = $"/c mklink /J \"{linked}\" \"{source}\""
        };
        using (Process process = Process.Start(start) ?? throw new InvalidOperationException("Junction fixture could not start."))
        {
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            AssertEqual(0, process.ExitCode, "Junction fixture failed: " + output + error);
        }

        AssertTrue((File.GetAttributes(linked) & FileAttributes.ReparsePoint) != 0, "Fixture must be a junction.");
        foreach (string file in files)
        {
            string path = Path.Combine(linked, Path.GetFileName(file));
            // An exclusive handle makes an attempted header open fail on Windows.
            // The path-unsafe result proves rejection occurs before probing.
            using FileStream held = new(file, FileMode.Open, FileAccess.Read, FileShare.None);
            object descriptor = app.ClassifyMediaInput(path);
            AssertEqual("path-unsafe", GetString(descriptor, "DetectionReason"), "Junction ancestor must be rejected before probing " + path);
            AssertEqual("NotRequired", GetEnumName(descriptor, "ProbeStatus"), "Unsafe input must have no probe result.");
            AssertEqual("Block", GetEnumName(app.DecideMediaInput(path), "Action"), "Pipeline must block the junction path.");
            AssertEqual("Unsupported", GetEnumName(app.ClassifyQueueInput(path), "Role"), "Synchronous queue classification must block the junction path.");
            AssertEqual(0, app.ResolveInput(path, SearchOption.TopDirectoryOnly).Length, "Resolver must omit the junction path.");
        }

        AssertEqual(0, app.ResolveInput(linked, SearchOption.AllDirectories).Length, "Recursive resolver must reject a junction root.");
        AssertEqual(0, app.ResolveInput(root, SearchOption.AllDirectories).Count(path => path.StartsWith(linked + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
            "Recursive traversal must not enter the junction.");
    }

    private static void TestFastDirectIntakeHonorsP0Evidence(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "fast-direct-p0-evidence");
        Directory.CreateDirectory(root);

        string validCsoPath = WriteMediaFile(root, "valid.cso", Encoding.ASCII.GetBytes("CISO"));
        string invalidCsoPath = WriteMediaFile(root, "invalid.cso", [0, 1, 2, 3]);
        string validChdPath = WriteMediaFile(root, "valid.chd", BuildChdHeader(version: 5));
        string invalidChdPath = WriteMediaFile(root, "invalid.chd", new byte[124]);

        AssertTrue(
            app.CanUseFastDirectFileCandidates(validCsoPath, "QuickConvert"),
            "Valid CSO should remain eligible for the direct-file fast path.");
        AssertFalse(
            app.CanUseFastDirectFileCandidates(invalidCsoPath, "QuickConvert"),
            "Wrong-magic CSO must fall out of the fast path before conversion.");
        AssertTrue(
            app.CanUseFastDirectFileCandidates(validChdPath, "QuickExtract"),
            "Valid CHD should remain eligible for the direct-file fast path.");
        AssertFalse(
            app.CanUseFastDirectFileCandidates(invalidChdPath, "QuickExtract"),
            "Invalid CHD header evidence must fall out of the fast path before extraction.");
    }

    private static void TestQueueOperationCapabilitiesHonorP0Evidence(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "queue-capabilities-p0-evidence");
        Directory.CreateDirectory(root);

        string validCsoPath = WriteMediaFile(root, "valid.cso", Encoding.ASCII.GetBytes("CISO"));
        string invalidCsoPath = WriteMediaFile(root, "invalid.cso", [0, 1, 2, 3]);
        string validChdPath = WriteMediaFile(root, "valid.chd", BuildChdHeader(version: 5));
        string invalidChdPath = WriteMediaFile(root, "invalid.chd", new byte[124]);

        AssertEqual(
            1,
            app.GetSupportedQueueOperations(validCsoPath).Count,
            "Valid CSO should expose its conversion operation.");
        AssertEqual(
            0,
            app.GetSupportedQueueOperations(invalidCsoPath).Count,
            "Wrong-magic CSO must expose no queue operation.");
        AssertEqual(
            2,
            app.GetSupportedQueueOperations(validChdPath).Count,
            "Valid CHD should expose verify and extraction operations.");
        AssertEqual(
            0,
            app.GetSupportedQueueOperations(invalidChdPath).Count,
            "Invalid CHD header evidence must expose no queue operation.");
    }

    private static void TestSecurityResourcePolicies(AppReflection app)
    {
        const string listing = """
            Path = disc.cue
            Size = 123
            Packed Size = 50
            Folder = -

            Path = tracks
            Size = 0
            Packed Size = 0
            Folder = +

            Path = tracks/track01.bin
            Size = 987654
            Packed Size = 12345
            Folder = -
            """;

        IReadOnlyList<object> entries = app.ParseSevenZipListEntries(listing);
        AssertEqual(3, entries.Count, "Unexpected parsed 7-Zip entry count.");
        AssertEqual("disc.cue", GetString(entries[0], "Path"), "Unexpected first 7-Zip entry path.");
        AssertEqual(123L, (long)(ReadProperty(entries[0], "Size") ?? -1L), "Unexpected first 7-Zip entry size.");
        AssertTrue(GetBool(entries[1], "IsDirectory"), "7-Zip folder evidence should be preserved.");

        bool limitRejected = false;
        try
        {
            app.EnsureArchiveEntryLimit(entryCount: 8_193, maximum: 8_192);
        }
        catch (TargetInvocationException ex) when (ex.InnerException?.GetType().Name == "ArchiveResourceLimitException")
        {
            limitRejected = true;
        }

        AssertTrue(limitRejected, "Archive entry count above policy should be rejected.");
        AssertTrue(app.IsSupportedRedumpSourceUrl("https://codeload.github.com/Ross-Y/Redump-DATS/zip/refs/heads/main"), "Official GitHub Redump source should be allowed.");
        AssertFalse(app.IsSupportedRedumpSourceUrl("https://example.com/redump.zip"), "Arbitrary HTTPS hosts should be rejected.");
        AssertFalse(app.IsSupportedRedumpSourceUrl("https://user@github.com/redump.zip"), "URLs containing user info should be rejected.");
        AssertFalse(app.IsSupportedRedumpSourceUrl("https://github.com:444/redump.zip"), "Non-default HTTPS ports should be rejected.");
    }

    private static void TestArchiveResourceMonitorFailsClosed(AppReflection app)
    {
        AssertFalse(
            app.TryMeasureExtractionRoot("\0", out int entryCount, out long expandedBytes),
            "An extraction-root measurement error must fail closed.");
        AssertEqual(0, entryCount, "Failed extraction-root sampling should not report entries.");
        AssertEqual(0L, expandedBytes, "Failed extraction-root sampling should not report bytes.");
    }

    private static void TestSevenZipOutputFloodTerminatesProcess(AppReflection app, string workDirectory)
    {
        string archivePath = Path.Combine(workDirectory, "sevenzip-output-flood.zip");
        string longName = new('x', 520);

        using (FileStream stream = new(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
        {
            for (int index = 0; index < 8_500; index++)
            {
                _ = archive.CreateEntry($"{index:D5}-{longName}.bin", CompressionLevel.NoCompression);
            }
        }

        object result = app.RunSevenZipListProcess(archivePath);
        AssertTrue(GetBool(result, "OutputLimitExceeded"), "7-Zip output flood should trip the capture budget.");
        AssertEqual(-2, GetInt(result, "ExitCode"), "7-Zip output flood should return the resource-limit exit code.");
        AssertFalse(GetBool(result, "WasCancelled"), "Resource-limit termination should not be reported as user cancellation.");
    }

    private static void TestRedumpRedirectValidation(AppReflection app)
    {
        var allowedHandler = new ScriptedHttpMessageHandler((uri, requestIndex) => requestIndex switch
        {
            0 => Redirect(HttpStatusCode.Found, "https://raw.githubusercontent.com/Ross-Y/Redump-DATS/main/sample.dat"),
            1 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") },
            _ => throw new InvalidOperationException("Unexpected request: " + uri)
        });

        using (IDisposable manager = app.CreateRedumpSyncManager(allowedHandler))
        using (HttpResponseMessage response = app.SendRedumpRequest(
            manager,
            new Uri("https://codeload.github.com/Ross-Y/Redump-DATS/zip/refs/heads/main")))
        {
            AssertEqual(HttpStatusCode.OK, response.StatusCode, "Allowed redirect chain should reach the final response.");
        }

        AssertEqual(2, allowedHandler.Requests.Count, "Allowed redirect chain should perform exactly two requests.");

        var blockedHandler = new ScriptedHttpMessageHandler((_, requestIndex) => requestIndex switch
        {
            0 => Redirect(HttpStatusCode.Found, "https://example.com/steal.zip"),
            _ => throw new InvalidOperationException("The rejected redirect target must never receive a request.")
        });

        using (IDisposable manager = app.CreateRedumpSyncManager(blockedHandler))
        {
            AssertThrows<InvalidDataException>(
                () => app.SendRedumpRequest(
                    manager,
                    new Uri("https://codeload.github.com/Ross-Y/Redump-DATS/zip/refs/heads/main")),
                "Redirect to an unapproved host should be rejected before the second request.");
        }

        AssertEqual(1, blockedHandler.Requests.Count, "Blocked redirect host must not be contacted.");

        var circularHandler = new ScriptedHttpMessageHandler((_, requestIndex) => requestIndex switch
        {
            0 => Redirect(HttpStatusCode.Found, "https://github.com/Ross-Y/Redump-DATS/archive/main.zip"),
            1 => Redirect(HttpStatusCode.Found, "https://codeload.github.com/Ross-Y/Redump-DATS/zip/refs/heads/main"),
            _ => throw new InvalidOperationException("Circular redirect must be rejected before repetition.")
        });

        using (IDisposable manager = app.CreateRedumpSyncManager(circularHandler))
        {
            AssertThrows<InvalidDataException>(
                () => app.SendRedumpRequest(
                    manager,
                    new Uri("https://codeload.github.com/Ross-Y/Redump-DATS/zip/refs/heads/main")),
                "Circular redirect should be rejected.");
        }

        AssertEqual(2, circularHandler.Requests.Count, "Circular redirect must be rejected before the repeated request.");
    }

    private static void TestRedumpRollback(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "redump-rollback");
        Directory.CreateDirectory(root);

        string validDatPath = Path.Combine(root, "valid.dat");
        File.WriteAllText(
            validDatPath,
            "<datafile><header><name>Test System</name></header><game name=\"Game\"><description>Game</description><rom name=\"disc.bin\" size=\"1\" crc=\"12345678\" md5=\"0123456789abcdef0123456789abcdef\" sha1=\"0123456789abcdef0123456789abcdef01234567\" /></game></datafile>",
            Encoding.UTF8);

        string invalidDatPath = Path.Combine(root, "invalid.dat");
        File.WriteAllText(invalidDatPath, "<datafile><game>", Encoding.UTF8);

        object database = app.CreateRedumpDatabase(Path.Combine(root, "redump-test.db"));
        object initialResult = app.CleanRebuildRedumpDatabase(database, [validDatPath]);
        AssertTrue(GetBool(initialResult, "Success"), "Initial Redump rebuild should succeed.");
        AssertEqual(1L, app.GetRedumpRowCount(database), "Initial Redump rebuild should insert one row.");

        object failedResult = app.CleanRebuildRedumpDatabase(database, [validDatPath, invalidDatPath]);
        AssertFalse(GetBool(failedResult, "Success"), "Malformed DAT should fail the clean rebuild.");
        AssertEqual(1L, app.GetRedumpRowCount(database), "Failed rebuild must roll back and preserve the prior database.");

        string emptyDatPath = Path.Combine(root, "empty.dat");
        File.WriteAllText(emptyDatPath, "<datafile><header><name>Test System</name></header></datafile>", Encoding.UTF8);
        object emptyResult = app.CleanRebuildRedumpDatabase(database, [emptyDatPath]);
        AssertFalse(GetBool(emptyResult, "Success"), "A DAT without importable rows must not count as a successful rebuild.");
        AssertEqual(1L, app.GetRedumpRowCount(database), "A zero-row rebuild must keep the prior database instead of emptying it.");
    }

    private static void TestShutdownTimeout(AppReflection app)
    {
        string result = app.RunShutdownStep(
            () => Task.Delay(TimeSpan.FromMilliseconds(100)),
            TimeSpan.FromMilliseconds(5));

        AssertEqual("TimedOut", result, "Shutdown helper should report a real timeout without claiming completion.");
    }

    private static void TestBundledCsoKitRoundTrip(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "csokit-integration");
        Directory.CreateDirectory(root);

        string inputIsoPath = Path.Combine(root, "input.iso");
        string compressedCsoPath = Path.Combine(root, "smoke.cso");
        byte[] sample = new byte[65_536];
        for (int index = 0; index < sample.Length; index++)
        {
            sample[index] = (byte)((index * 17) % 251);
        }

        File.WriteAllBytes(inputIsoPath, sample);

        object compression = app.RunBundledCsoKit(
            [
                "compress", inputIsoPath,
                "-o", compressedCsoPath,
                "--profile", "game-safe",
                "--threads", "1",
                "--block", "2048",
                "--zopfli",
                "--deep-verify",
                "--json"
            ]);

        AssertEqual(0, GetInt(compression, "ExitCode"), "Bundled CsoKit compression failed: " + GetString(compression, "StandardError"));
        AssertFalse(GetBool(compression, "WasCancelled"), "Bundled CsoKit compression was unexpectedly cancelled.");
        AssertTrue(File.Exists(compressedCsoPath), "Bundled CsoKit did not create the integration CSO.");

        using IDisposable workspace = app.CreateCsoTempWorkspace(out string preparedIsoPath);
        object preparation = app.PreprocessCso(compressedCsoPath, preparedIsoPath);

        AssertTrue(GetBool(preparation, "IsSuccess"), "Application CsoKit preprocessing failed: " + GetString(preparation, "StandardError"));
        AssertTrue(GetString(preparation, "ToolVersion").StartsWith("CsoKit 0.6.6+", StringComparison.Ordinal),
            "Application accepted an unexpected CsoKit version: " + GetString(preparation, "ToolVersion"));
        AssertEqual("CsoKit", GetString(preparation, "ToolName"), "Unexpected preprocessing tool name.");
        AssertTrue(File.Exists(preparedIsoPath), "Application preprocessing did not create the temporary ISO.");

        byte[] inputHash = SHA256.HashData(File.ReadAllBytes(inputIsoPath));
        byte[] preparedHash = SHA256.HashData(File.ReadAllBytes(preparedIsoPath));
        AssertTrue(CryptographicOperations.FixedTimeEquals(inputHash, preparedHash),
            "CsoKit application preprocessing changed the ISO payload.");
    }

    private static void TestBundledCsoKitRejectsTrailingData(AppReflection app, string workDirectory)
    {
        string root = Path.Combine(workDirectory, "csokit-trailing-data");
        Directory.CreateDirectory(root);

        string inputIsoPath = Path.Combine(root, "input.iso");
        string compressedCsoPath = Path.Combine(root, "trail.cso");
        byte[] sample = new byte[65_536];
        for (int index = 0; index < sample.Length; index++)
        {
            sample[index] = (byte)((index * 31) % 251);
        }

        File.WriteAllBytes(inputIsoPath, sample);

        object compression = app.RunBundledCsoKit(
            [
                "compress", inputIsoPath,
                "-o", compressedCsoPath,
                "--profile", "game-safe",
                "--threads", "1",
                "--block", "2048",
                "--json"
            ]);

        AssertEqual(0, GetInt(compression, "ExitCode"), "Bundled CsoKit compression failed: " + GetString(compression, "StandardError"));

        // CsoKit 0.6.3+ requires the final index offset to match the file size, so bytes appended
        // after the last block must fail preparation instead of reaching chdman.
        using (FileStream stream = new(compressedCsoPath, FileMode.Append, FileAccess.Write))
        {
            stream.Write(new byte[4096]);
        }

        byte[] csoHashBefore = SHA256.HashData(File.ReadAllBytes(compressedCsoPath));

        using IDisposable workspace = app.CreateCsoTempWorkspace(out string preparedIsoPath);
        object preparation = app.PreprocessCso(compressedCsoPath, preparedIsoPath);

        AssertFalse(GetBool(preparation, "IsSuccess"), "Application CsoKit preprocessing accepted a CSO with trailing data.");
        AssertFalse(File.Exists(preparedIsoPath), "Rejected CSO preparation must not leave the temporary ISO behind.");
        AssertTrue(
            CryptographicOperations.FixedTimeEquals(csoHashBefore, SHA256.HashData(File.ReadAllBytes(compressedCsoPath))),
            "Rejected CSO preparation must not modify the source CSO.");
    }

    private static HttpResponseMessage Redirect(HttpStatusCode statusCode, string location)
    {
        var response = new HttpResponseMessage(statusCode);
        response.Headers.Location = new Uri(location, UriKind.Absolute);
        return response;
    }

    private static void AssertPlan(
        object plan,
        bool supported,
        string command,
        string profileKind,
        string mediaKind,
        string extractionKind,
        string outputExtension)
    {
        AssertEqual(supported, GetBool(plan, "IsSupported"), "Unexpected planner support state.");
        AssertEqual(command, GetString(plan, "Command"), "Unexpected planner command.");
        AssertEqual(profileKind, GetEnumName(plan, "ProfileKind"), "Unexpected planner profile kind.");
        AssertEqual(mediaKind, GetEnumName(plan, "MediaKind"), "Unexpected planner media kind.");
        AssertEqual(extractionKind, GetEnumName(plan, "ExtractionKind"), "Unexpected planner extraction kind.");
        AssertEqual(outputExtension, GetString(plan, "OutputExtension"), "Unexpected planner output extension.");
    }

    private static string ReadRequiredArgument(string[] args, string name)
    {
        for (int index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        throw new ArgumentException("Missing required argument: " + name);
    }

    private static string? ReadOptionalArgument(string[] args, string name)
    {
        for (int index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private static void WriteIsoImage(string path, int physicalSectorSize, int dataOffset, string systemCnf)
    {
        if (physicalSectorSize < UserSectorSize || dataOffset < 0 || dataOffset + UserSectorSize > physicalSectorSize)
        {
            throw new ArgumentOutOfRangeException(nameof(physicalSectorSize));
        }

        const int sectorCount = 32;
        byte[] image = new byte[physicalSectorSize * sectorCount];
        byte[] pvd = new byte[UserSectorSize];
        byte[] rootDirectory = new byte[UserSectorSize];
        byte[] systemCnfBytes = Encoding.ASCII.GetBytes(systemCnf);

        pvd[0] = 1;
        Encoding.ASCII.GetBytes("CD001", pvd.AsSpan(1, 5));
        pvd[6] = 1;
        WriteDirectoryRecord(pvd, 156, extentLba: 20, dataLength: UserSectorSize, isDirectory: true, fileName: "\0");

        int rootOffset = 0;
        rootOffset += WriteDirectoryRecord(rootDirectory, rootOffset, extentLba: 20, dataLength: UserSectorSize, isDirectory: true, fileName: "\0");
        rootOffset += WriteDirectoryRecord(rootDirectory, rootOffset, extentLba: 20, dataLength: UserSectorSize, isDirectory: true, fileName: "\u0001");
        _ = WriteDirectoryRecord(rootDirectory, rootOffset, extentLba: 21, dataLength: systemCnfBytes.Length, isDirectory: false, fileName: "SYSTEM.CNF;1");

        WriteUserSector(image, physicalSectorSize, dataOffset, lba: 16, pvd);
        WriteUserSector(image, physicalSectorSize, dataOffset, lba: 20, rootDirectory);
        WriteUserSector(image, physicalSectorSize, dataOffset, lba: 21, systemCnfBytes);

        File.WriteAllBytes(path, image);
    }

    private static int WriteDirectoryRecord(byte[] sector, int offset, int extentLba, int dataLength, bool isDirectory, string fileName)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(fileName);
        int recordLength = 33 + nameBytes.Length;
        if ((recordLength & 1) != 0)
        {
            recordLength++;
        }

        if (offset < 0 || offset + recordLength > sector.Length)
        {
            throw new InvalidOperationException("Directory record does not fit in sector.");
        }

        sector[offset] = (byte)recordLength;
        sector[offset + 1] = 0;
        WriteInt32LittleEndian(sector, offset + 2, extentLba);
        WriteInt32BigEndian(sector, offset + 6, extentLba);
        WriteInt32LittleEndian(sector, offset + 10, dataLength);
        WriteInt32BigEndian(sector, offset + 14, dataLength);
        sector[offset + 25] = isDirectory ? (byte)0x02 : (byte)0x00;
        sector[offset + 28] = 1;
        sector[offset + 29] = 0;
        sector[offset + 30] = 0;
        sector[offset + 31] = 1;
        sector[offset + 32] = (byte)nameBytes.Length;
        Buffer.BlockCopy(nameBytes, 0, sector, offset + 33, nameBytes.Length);

        return recordLength;
    }

    private static void WriteUserSector(byte[] image, int physicalSectorSize, int dataOffset, int lba, byte[] userData)
    {
        int offset = (lba * physicalSectorSize) + dataOffset;
        Buffer.BlockCopy(userData, 0, image, offset, Math.Min(userData.Length, UserSectorSize));
    }

    private static void WriteInt32LittleEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteInt32BigEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static string WriteMediaFile(string directoryPath, string fileName, byte[] bytes)
    {
        string path = Path.Combine(directoryPath, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] BuildChdHeader(uint version, uint? declaredHeaderLength = null)
    {
        uint expectedLength = version switch
        {
            3 => 120,
            4 => 108,
            5 => 124,
            _ => 124
        };

        byte[] header = new byte[124];
        Encoding.ASCII.GetBytes("MComprHD").CopyTo(header, 0);
        WriteInt32BigEndian(header, 8, checked((int)(declaredHeaderLength ?? expectedLength)));
        WriteInt32BigEndian(header, 12, checked((int)version));
        return header;
    }

    private static bool GetBool(object instance, string propertyName) =>
        (bool)(ReadProperty(instance, propertyName) ?? false);

    private static int GetInt(object instance, string propertyName) =>
        (int)(ReadProperty(instance, propertyName) ?? 0);

    private static string GetString(object instance, string propertyName) =>
        (string)(ReadProperty(instance, propertyName) ?? string.Empty);

    private static string? GetNullableString(object instance, string propertyName) =>
        (string?)ReadProperty(instance, propertyName);

    private static long? GetNullableLong(object instance, string propertyName)
    {
        object? value = ReadProperty(instance, propertyName);
        return value switch
        {
            null => null,
            long number => number,
            _ => throw new InvalidOperationException("Expected nullable long property: " + propertyName)
        };
    }

    private static string GetEnumName(object instance, string propertyName) =>
        ReadProperty(instance, propertyName)?.ToString() ?? string.Empty;

    private static object? ReadProperty(object instance, string propertyName)
    {
        PropertyInfo property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(instance.GetType().FullName, propertyName);

        return property.GetValue(instance);
    }

    private static bool IsSamePathOrChild(string candidatePath, string rootPath)
    {
        string candidate = Path.GetFullPath(candidatePath);
        string root = Path.GetFullPath(rootPath);
        string rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    private static void TestQueueOperationIntentOwnership()
    {
        HakamiqChdTool.App.Services.QueueOperationMode convertIntent =
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveOperationIntent(
                HakamiqChdTool.App.Localization.TaskActionCodes.ConvertToChd,
                HakamiqChdTool.App.Models.QueueExecutionProfile.Standard);

        HakamiqChdTool.App.Services.QueueOperationMode verifyIntent =
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveOperationIntent(
                HakamiqChdTool.App.Localization.TaskActionCodes.VerifyChd,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickVerify);

        HakamiqChdTool.App.Services.QueueOperationMode extractIntent =
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveOperationIntent(
                HakamiqChdTool.App.Localization.TaskActionCodes.ExtractFromChd,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickExtract);

        AssertEqual(
            HakamiqChdTool.App.Services.QueueOperationMode.Convert,
            convertIntent,
            "Standard conversion action should own the Convert queue mode.");

        AssertEqual(
            HakamiqChdTool.App.Services.QueueOperationMode.Verify,
            verifyIntent,
            "QuickVerify should own the Verify queue mode.");

        AssertEqual(
            HakamiqChdTool.App.Services.QueueOperationMode.Extract,
            extractIntent,
            "QuickExtract should own the Extract queue mode.");

        var row =
            new HakamiqChdTool.App.ViewModels.Virtualization.QueueRowData
            {
                ItemId = Guid.NewGuid(),
                OriginalPath = "input.iso",
                SourcePath = "input.iso",
                RequestedAction =
                    HakamiqChdTool.App.Localization.TaskActionCodes.ConvertToChd,
                ExecutionProfile =
                    HakamiqChdTool.App.Models.QueueExecutionProfile.QuickConvert,
                OperationIntent = convertIntent,
                OutputPath = "output.chd",
                IsVisibleInCurrentOperationMode = true
            };

        string originalAction = row.RequestedAction;
        string originalSource = row.SourcePath;

        bool runnableAsVerify =
            HakamiqChdTool.App.Ui.Queue.QueueModeResolver.IsWaitingRowRunnableForMode(
                row,
                HakamiqChdTool.App.Services.QueueOperationMode.Verify);

        AssertFalse(
            runnableAsVerify,
            "A Convert-owned row must never become runnable as Verify.");

        AssertEqual(
            originalAction,
            row.RequestedAction,
            "Mode probing must not mutate RequestedAction.");

        AssertEqual(
            originalSource,
            row.SourcePath,
            "Mode probing must not mutate SourcePath.");

        row.SourcePath = "working.iso";
        row.OutputPath = "final.chd";

        AssertEqual(
            HakamiqChdTool.App.Services.QueueOperationMode.Convert,
            row.OperationIntent,
            "Working/output path changes must not change queue operation ownership.");
    }

    private static void TestQuickProfileRejectsMismatchedOperation()
    {
        var convertible =
            new HakamiqChdTool.App.Core.Input.QueueInputClassification(
                HakamiqChdTool.App.Core.Input.QueueInputRole.ConvertibleDiscImage,
                ".iso");

        var chd =
            new HakamiqChdTool.App.Core.Input.QueueInputClassification(
                HakamiqChdTool.App.Core.Input.QueueInputRole.ChdImage,
                ".chd");

        AssertEqual(
            HakamiqChdTool.App.Localization.TaskActionCodes.ConvertToChd,
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveInitialRequestedAction(
                convertible,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickConvert),
            "QuickConvert should accept a convertible disc image.");

        AssertEqual(
            HakamiqChdTool.App.Localization.TaskActionCodes.Unsupported,
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveInitialRequestedAction(
                convertible,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickVerify),
            "QuickVerify must not reinterpret a convertible disc image as another operation.");

        AssertEqual(
            HakamiqChdTool.App.Localization.TaskActionCodes.Unsupported,
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveInitialRequestedAction(
                convertible,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickExtract),
            "QuickExtract must not reinterpret a convertible disc image as another operation.");

        AssertEqual(
            HakamiqChdTool.App.Localization.TaskActionCodes.VerifyChd,
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveInitialRequestedAction(
                chd,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickVerify),
            "QuickVerify should select CHD verification.");

        AssertEqual(
            HakamiqChdTool.App.Localization.TaskActionCodes.RestoreDiscImageFromChd,
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveInitialRequestedAction(
                chd,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickExtract),
            "QuickExtract should select CHD extraction.");

        AssertEqual(
            HakamiqChdTool.App.Localization.TaskActionCodes.Unsupported,
            HakamiqChdTool.App.Services.QueueOperationModeProjection.ResolveInitialRequestedAction(
                chd,
                HakamiqChdTool.App.Models.QueueExecutionProfile.QuickConvert),
            "QuickConvert must not reinterpret a CHD as another operation.");
    }

    private static void TestVisibleQueueSnapshotScopesRedump()
    {
        var store =
            new HakamiqChdTool.App.ViewModels.Virtualization.QueueRowStore();

        Guid visibleId = Guid.NewGuid();
        Guid hiddenId = Guid.NewGuid();

        store.Append(
            new HakamiqChdTool.App.ViewModels.Virtualization.QueueRowData
            {
                ItemId = visibleId,
                OriginalPath = "visible.iso",
                IsVisibleInCurrentOperationMode = true
            });

        store.Append(
            new HakamiqChdTool.App.ViewModels.Virtualization.QueueRowData
            {
                ItemId = hiddenId,
                OriginalPath = "hidden.iso",
                IsVisibleInCurrentOperationMode = false
            });

        using var viewport =
            new HakamiqChdTool.App.ViewModels.Virtualization.QueueViewportService(
                store,
                static _ => throw new InvalidOperationException(
                    "Visible-row snapshot must not materialize queue view models."),
                static (_, _) => { });

        using var view =
            new HakamiqChdTool.App.ViewModels.Virtualization.VirtualizedQueueCollection(
                store,
                viewport,
                static row => row.IsVisibleInCurrentOperationMode);

        Guid[] firstSnapshot =
            view.GetVisibleRowIdsSnapshot();

        AssertEqual(
            1,
            firstSnapshot.Length,
            "Only the visible section row should be captured.");

        AssertEqual(
            visibleId,
            firstSnapshot[0],
            "The visible row id was not captured.");

        AssertEqual(
            0,
            viewport.MaterializedCount,
            "Snapshotting the visible section must not materialize rows.");

        AssertTrue(
            store.Mutate(
                visibleId,
                static row =>
                    row.IsVisibleInCurrentOperationMode = false),
            "Failed to hide the first row.");

        AssertTrue(
            store.Mutate(
                hiddenId,
                static row =>
                    row.IsVisibleInCurrentOperationMode = true),
            "Failed to show the second row.");

        view.RefreshView();

        Guid[] secondSnapshot =
            view.GetVisibleRowIdsSnapshot();

        AssertEqual(
            1,
            secondSnapshot.Length,
            "The refreshed section should contain one visible row.");

        AssertEqual(
            hiddenId,
            secondSnapshot[0],
            "Visible Redump scope did not follow the current section.");

        AssertEqual(
            0,
            viewport.MaterializedCount,
            "Refreshing Redump scope must not materialize rows.");
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertFalse(bool condition, string message) =>
        AssertTrue(!condition, message);

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(message + $" Expected: {expected}. Actual: {actual}.");
        }
    }

    private static void AssertMediaKind(object descriptor, string expectedKind) =>
        AssertEqual(expectedKind, GetEnumName(descriptor, "Kind"), "Unexpected media input kind.");

    private static void AssertContains(IReadOnlySet<string> values, string expected)
    {
        if (!values.Contains(expected))
        {
            throw new InvalidOperationException("Expected advisory reason was not found: " + expected + ". Found: " + string.Join(", ", values));
        }
    }

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(message + " Expected exception: " + typeof(TException).Name + ".");
    }

    private sealed record TestCase(string Name, Action Run);

    private sealed class TestSkippedException(string message) : Exception(message);

    private sealed class ScriptedHttpMessageHandler(
        Func<Uri, int, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Uri uri = request.RequestUri
                ?? throw new InvalidOperationException("HTTP request URI was missing.");
            int requestIndex = Requests.Count;
            Requests.Add(uri);
            return Task.FromResult(responder(uri, requestIndex));
        }
    }

    private sealed class AppReflection
    {
        private readonly Assembly appAssembly;
        private readonly string appDirectory;
        private readonly Type settingsType;
        private readonly MethodInfo scannerTryScan;
        private readonly MethodInfo detectorDetect;
        private readonly MethodInfo advisoryBuild;
        private readonly MethodInfo cueNormalize;
        private readonly MethodInfo cueNormalizeConstrained;
        private readonly MethodInfo finalizeExtractedCueBinOutput;
        private readonly MethodInfo parseChdInfoSha1Digest;
        private readonly MethodInfo assembleBinCueForBin;
        private readonly Type chdInfoResultType;
        private readonly Type extractionOutputBundleType;
        private readonly Type extractionOutputKindType;
        private readonly ConstructorInfo extractionOutputBundleConstructor;
        private readonly MethodInfo verifySingleFileExtractionProofAsync;
        private readonly MethodInfo resolveSourceCleanupVerifiedFlag;
        private readonly MethodInfo workflowExecutionSuccess;
        private readonly MethodInfo withSourceDeletionProofVerified;
        private readonly Type queueItemTerminalOutcomeType;
        private readonly MethodInfo buildFinalExtractOutputPath;
        private readonly MethodInfo buildFinalVerifiedChdPath;
        private readonly MethodInfo buildPendingOutputPath;
        private readonly Type extractionKindType;
        private readonly Type isoCreateOverrideType;
        private readonly Type mediaContainerKindType;
        private readonly MethodInfo planExtractionByKind;
        private readonly MethodInfo planExtractionFromChdMediaType;
        private readonly MethodInfo planCreateFromSource;
        private readonly object mediaInputClassifier;
        private readonly MethodInfo mediaInputClassifyAsync;
        private readonly object mediaInputPipeline;
        private readonly MethodInfo mediaInputPipelineDecideAsync;
        private readonly MethodInfo queueInputClassify;
        private readonly object inputResolver;
        private readonly MethodInfo inputResolverResolve;
        private readonly Type queueExecutionProfileType;
        private readonly object mainWindowViewModelForFastPathTests;
        private readonly MethodInfo tryBuildFastDirectFileCandidatesAsync;
        private readonly MethodInfo getSupportedOperationCodes;
        private readonly Type runtimeToolServiceType;
        private readonly MethodInfo runtimeToolGetChdmanPath;
        private readonly MethodInfo parseSevenZipListEntries;
        private readonly MethodInfo runSevenZipProcess;
        private readonly MethodInfo tryMeasureExtractionRoot;
        private readonly MethodInfo ensureArchiveEntryLimit;
        private readonly MethodInfo isSupportedRedumpSourceUrl;
        private readonly ConstructorInfo redumpSyncManagerConstructor;
        private readonly MethodInfo sendWithValidatedRedirectsAsync;
        private readonly ConstructorInfo redumpDatabaseConstructor;
        private readonly ConstructorInfo redumpDatEntryConstructor;
        private readonly Type redumpDatEntryType;
        private readonly MethodInfo cleanRebuildRedumpDatabaseAsync;
        private readonly MethodInfo getRedumpRowCount;
        private readonly MethodInfo runBackgroundShutdownStepAsync;
        private readonly ConstructorInfo externalToolProcessRunnerConstructor;
        private readonly MethodInfo runExternalToolProcessAsync;
        private readonly ConstructorInfo csoToolProbePathConstructor;
        private readonly ConstructorInfo csoPreprocessorConstructor;
        private readonly MethodInfo preprocessCsoAsync;
        private readonly ConstructorInfo extractionOutputContractConstructor;
        private readonly ConstructorInfo extractionOutputBundleValidatorConstructor;
        private readonly MethodInfo finalizeExtractionOutputBundle;
        private readonly MethodInfo deleteFailedCueBinBundle;
        private readonly object workflowSourceCleanupPipelineForTests;
        private readonly MethodInfo buildVerifiedConversionCandidates;
        private readonly MethodInfo createCsoTempWorkspace;

        public AppReflection(Assembly appAssembly)
        {
            this.appAssembly = appAssembly;
            appDirectory = Path.GetDirectoryName(appAssembly.Location)
                ?? throw new InvalidOperationException("Unable to resolve the application assembly directory.");

            Type scannerType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.PlayStation.Ps2.Ps2DiscStructureScanner");
            Type detectorType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.PlayStation.Ps2.Ps2DiscIdentityDetector");
            Type advisoryType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.PlayStation.Ps2.Ps2CompatibilityAdvisoryService");
            Type safePathType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.WorkflowSafePathValidator");
            Type outputPathType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.WorkflowOutputPathPlanner");
            Type workflowOrchestratorType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.ChdWorkflowOrchestrator");
            Type workflowCleanupStageType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.WorkflowCleanupStage");
            Type workflowSourceCleanupPipelineType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.WorkflowSourceCleanupPipeline");
            Type workflowExecutionResultType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.WorkflowExecutionResult");
            Type chdInfoServiceType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ChdInfoService");
            Type multiBinDiscAssemblerType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.BinCueRescue.MultiBinDiscAssembler");
            chdInfoResultType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Models.Chd.ChdInfoResult");
            extractionOutputBundleType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.Extraction.ExtractionOutputBundle");
            extractionOutputKindType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.Extraction.ExtractionOutputKind");
            Type extractionOutputContractType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.Extraction.ExtractionOutputContract");
            Type extractionOutputBundleValidatorType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.Extraction.ExtractionOutputBundleValidator");
            Type extractionOutputProofVerifierType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Workflow.Extraction.ExtractionOutputProofVerifier");
            queueItemTerminalOutcomeType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Queue.QueueItemTerminalOutcome");
            Type profilePlannerType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ChdWorkflowProfilePlanner");
            Type mediaInputClassifierType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Input.MediaInputClassifier");
            Type mediaInputPipelineType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Input.MediaInputPipeline");
            Type queueInputClassifierType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Input.QueueInputClassifier");
            Type inputResolverType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Core.Input.InputResolver");
            inputResolver = Activator.CreateInstance(inputResolverType)
                ?? throw new InvalidOperationException("Unable to create input resolver.");
            inputResolverResolve = GetRequiredInstanceMethod(inputResolverType, "Resolve", [typeof(string), typeof(SearchOption)]);
            Type mainWindowViewModelType = GetRequiredType(appAssembly, "HakamiqChdTool.App.ViewModels.MainWindowViewModel");
            Type queueOperationCapabilityServiceType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.QueueOperationCapabilityService");
            queueExecutionProfileType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Models.QueueExecutionProfile");
            mainWindowViewModelForFastPathTests = RuntimeHelpers.GetUninitializedObject(mainWindowViewModelType);
            workflowSourceCleanupPipelineForTests = RuntimeHelpers.GetUninitializedObject(workflowSourceCleanupPipelineType);
            Type sevenZipInspectorType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.SevenZipArchiveInspector");
            Type sevenZipProcessRunnerType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.SevenZipProcessRunner");
            Type sevenZipExtractionType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.SevenZipArchiveExtractionService");
            Type archiveResourcePolicyType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ArchiveResourcePolicy");
            Type redumpSyncManagerType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.RedumpGitHubSyncManager");
            Type redumpDatabaseType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.RedumpSqliteManager");
            redumpDatEntryType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.RedumpLocalLibraryDatEntry");
            Type redumpImportProgressType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.RedumpImportProgress");
            Type mainWindowType = GetRequiredType(appAssembly, "HakamiqChdTool.App.MainWindow");
            Type externalToolProcessRunnerType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ExternalToolProcessRunner");
            Type csoToolProbeType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.CsoToolProbe");
            Type csoPreprocessorType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.CsoPreprocessor");
            Type csoTempWorkspaceType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.CsoTempWorkspace");
            runtimeToolServiceType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.RuntimeToolService");
            settingsType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Models.AppSettings");
            extractionKindType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Models.Chd.ChdmanExtractionKind");
            isoCreateOverrideType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Models.Chd.IsoCreateCommandOverride");
            mediaContainerKindType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ChdMediaContainerKind");
            mediaInputClassifier = Activator.CreateInstance(mediaInputClassifierType)
                ?? throw new InvalidOperationException("Unable to create media input classifier.");
            mediaInputPipeline = Activator.CreateInstance(mediaInputPipelineType, mediaInputClassifier)
                ?? throw new InvalidOperationException("Unable to create media input pipeline.");

            scannerTryScan = GetRequiredMethod(scannerType, "TryScan");
            detectorDetect = GetRequiredMethod(detectorType, "Detect");
            advisoryBuild = GetRequiredMethod(advisoryType, "BuildQueueAdvisory");
            cueNormalize = GetRequiredMethod(safePathType, "TryNormalizeCuePrimaryBinReference", [typeof(string), typeof(string).MakeByRefType()]);
            cueNormalizeConstrained = GetRequiredMethod(safePathType, "TryNormalizeCuePrimaryBinReference", [typeof(string), typeof(bool), typeof(string).MakeByRefType()]);
            finalizeExtractedCueBinOutput = GetRequiredMethod(safePathType, "TryFinalizeExtractedCueBinOutput", [typeof(string), typeof(string), typeof(string).MakeByRefType()]);
            parseChdInfoSha1Digest = GetRequiredMethod(chdInfoServiceType, "TryParseSha1Digest", [typeof(string), typeof(string)]);
            assembleBinCueForBin = GetRequiredMethod(
                multiBinDiscAssemblerType,
                "AssembleForBin",
                [typeof(string), typeof(string)]);
            extractionOutputBundleConstructor = GetRequiredConstructor(
                extractionOutputBundleType,
                [extractionOutputKindType, typeof(string), typeof(IReadOnlyList<string>), typeof(long)]);
            extractionOutputContractConstructor = GetRequiredConstructor(
                extractionOutputContractType,
                [extractionOutputKindType, typeof(string), typeof(string)]);
            extractionOutputBundleValidatorConstructor = GetRequiredConstructor(
                extractionOutputBundleValidatorType,
                Type.EmptyTypes);
            finalizeExtractionOutputBundle = GetRequiredInstanceMethod(
                extractionOutputBundleValidatorType,
                "TryFinalize",
                [
                    extractionOutputContractType,
                    typeof(bool),
                    extractionOutputBundleType.MakeByRefType(),
                    typeof(string).MakeByRefType()
                ]);
            deleteFailedCueBinBundle = GetRequiredMethod(
                workflowCleanupStageType,
                "TryDeleteFailedCueBinBundle",
                [typeof(string)]);
            buildVerifiedConversionCandidates = GetRequiredInstanceMethod(
                workflowSourceCleanupPipelineType,
                "BuildVerifiedConversionCandidates",
                [typeof(string), typeof(string)]);
            verifySingleFileExtractionProofAsync = GetRequiredMethod(
                extractionOutputProofVerifierType,
                "VerifySingleFileAsync",
                [chdInfoResultType, typeof(string), extractionOutputBundleType, typeof(CancellationToken)]);
            resolveSourceCleanupVerifiedFlag = GetRequiredMethod(
                workflowOrchestratorType,
                "ResolveSourceCleanupVerifiedFlag",
                [typeof(string), workflowExecutionResultType, typeof(bool), settingsType]);
            workflowExecutionSuccess = GetRequiredMethod(
                workflowExecutionResultType,
                "Success",
                [queueItemTerminalOutcomeType, typeof(string), typeof(string), typeof(string)]);
            withSourceDeletionProofVerified = GetRequiredInstanceMethod(
                workflowExecutionResultType,
                "WithSourceDeletionProofVerified",
                Type.EmptyTypes);
            buildFinalExtractOutputPath = GetRequiredMethod(outputPathType, "BuildFinalExtractOutputPath", [typeof(string), typeof(string), typeof(string), typeof(string), settingsType]);
            buildFinalVerifiedChdPath = GetRequiredMethod(outputPathType, "BuildFinalVerifiedChdPath", [typeof(string), typeof(string), typeof(string), settingsType]);
            buildPendingOutputPath = GetRequiredMethod(outputPathType, "BuildPendingOutputPath", [typeof(string), typeof(string), typeof(string), typeof(string), settingsType]);
            planExtractionByKind = GetRequiredMethod(profilePlannerType, "PlanExtractionByKind", [extractionKindType]);
            planExtractionFromChdMediaType = GetRequiredMethod(profilePlannerType, "PlanExtractionFromChdMediaType", [typeof(string), typeof(string), GetOptionalPlatformDetectionType(appAssembly)]);
            planCreateFromSource = GetRequiredMethod(profilePlannerType, "PlanCreateFromSource", [typeof(string), isoCreateOverrideType, mediaContainerKindType, typeof(string)]);
            mediaInputClassifyAsync = GetRequiredInstanceMethod(mediaInputClassifierType, "ClassifyAsync", [typeof(string), typeof(CancellationToken)]);
            mediaInputPipelineDecideAsync = GetRequiredInstanceMethod(mediaInputPipelineType, "DecideAsync", [typeof(string), typeof(CancellationToken)]);
            queueInputClassify = GetRequiredMethod(queueInputClassifierType, "Classify", [typeof(string)]);
            tryBuildFastDirectFileCandidatesAsync = GetRequiredInstanceMethod(mainWindowViewModelType, "TryBuildFastDirectFileCandidatesAsync");
            getSupportedOperationCodes = GetRequiredMethod(queueOperationCapabilityServiceType, "GetSupportedOperationCodes", [typeof(string)]);
            runtimeToolGetChdmanPath = GetRequiredInstanceMethod(runtimeToolServiceType, "GetChdmanPath", Type.EmptyTypes);
            parseSevenZipListEntries = GetRequiredMethod(sevenZipInspectorType, "ParseSevenZipListEntries", [typeof(string)]);
            runSevenZipProcess = GetRequiredMethod(
                sevenZipProcessRunnerType,
                "RunAsync",
                [typeof(string), typeof(IReadOnlyList<string>), typeof(bool), typeof(IProgress<int>), typeof(CancellationToken)]);
            tryMeasureExtractionRoot = GetRequiredMethod(
                sevenZipExtractionType,
                "TryMeasureExtractionRoot",
                [typeof(string), typeof(int).MakeByRefType(), typeof(long).MakeByRefType()]);
            ensureArchiveEntryLimit = GetRequiredMethod(archiveResourcePolicyType, "ThrowIfEntryCountExceeded", [typeof(int), typeof(int)]);
            isSupportedRedumpSourceUrl = GetRequiredMethod(redumpSyncManagerType, "IsSupportedSourceUrl", [typeof(string)]);
            redumpSyncManagerConstructor = GetRequiredConstructor(redumpSyncManagerType, [typeof(HttpMessageHandler)]);
            sendWithValidatedRedirectsAsync = GetRequiredInstanceMethod(
                redumpSyncManagerType,
                "SendWithValidatedRedirectsAsync",
                [typeof(Uri), typeof(CancellationToken)]);
            redumpDatabaseConstructor = GetRequiredConstructor(redumpDatabaseType, [typeof(string)]);
            redumpDatEntryConstructor = GetRequiredConstructor(
                redumpDatEntryType,
                [
                    typeof(string), typeof(string), typeof(string), typeof(string), typeof(string),
                    typeof(string), typeof(string), typeof(string), typeof(DateTime?), typeof(int?),
                    typeof(bool), typeof(string), typeof(string), typeof(long), typeof(DateTime)
                ]);
            cleanRebuildRedumpDatabaseAsync = GetRequiredInstanceMethod(
                redumpDatabaseType,
                "CleanRebuildFromDatFilesAsync",
                [
                    typeof(IReadOnlyList<>).MakeGenericType(redumpDatEntryType),
                    typeof(IProgress<>).MakeGenericType(redumpImportProgressType),
                    typeof(CancellationToken)
                ]);
            getRedumpRowCount = GetRequiredInstanceMethod(redumpDatabaseType, "GetTotalRowCount", Type.EmptyTypes);
            runBackgroundShutdownStepAsync = GetRequiredMethod(
                mainWindowType,
                "RunBackgroundShutdownStepAsync",
                [typeof(string), typeof(Func<Task>), typeof(TimeSpan?)]);
            externalToolProcessRunnerConstructor = GetRequiredConstructor(externalToolProcessRunnerType, Type.EmptyTypes);
            runExternalToolProcessAsync = GetRequiredInstanceMethod(
                externalToolProcessRunnerType,
                "RunAsync",
                [typeof(string), typeof(IReadOnlyList<string>), typeof(CancellationToken), typeof(int)]);
            csoToolProbePathConstructor = GetRequiredConstructor(csoToolProbeType, [typeof(string)]);
            csoPreprocessorConstructor = GetRequiredConstructor(
                csoPreprocessorType,
                [csoToolProbeType, externalToolProcessRunnerType]);
            preprocessCsoAsync = GetRequiredInstanceMethod(
                csoPreprocessorType,
                "PreprocessAsync",
                [typeof(string), typeof(string), typeof(CancellationToken), typeof(Func<string, Task>)]);
            createCsoTempWorkspace = GetRequiredMethod(csoTempWorkspaceType, "Create", Type.EmptyTypes);
        }

        public bool ValidateExternalToolCandidate(string path, string expectedFileName, out string normalized)
        {
            Type validator = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ExternalToolPathValidator");
            MethodInfo validate = validator.GetMethod("TryValidateCandidate", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(validator.FullName, "TryValidateCandidate");
            object?[] arguments = [path, expectedFileName, null];
            bool valid = (bool)(validate.Invoke(null, arguments) ?? false);
            normalized = (string?)arguments[2] ?? string.Empty;
            return valid;
        }

        public bool HasVerifiedIgir(string applicationDirectory)
        {
            Type locatorType = GetRequiredType(appAssembly, "HakamiqChdTool.App.Services.ExternalTools.Igir.IgirToolLocator");
            object locator = Activator.CreateInstance(locatorType)
                ?? throw new InvalidOperationException("Unable to create igir locator.");
            MethodInfo find = GetRequiredInstanceMethod(locatorType, "FindVerifiedAsync", [typeof(string), typeof(CancellationToken)]);
            object taskObject = find.Invoke(locator, [applicationDirectory, CancellationToken.None])
                ?? throw new InvalidOperationException("igir locator returned a null task.");
            Task task = taskObject as Task
                ?? throw new InvalidOperationException("igir locator did not return a Task.");
            task.GetAwaiter().GetResult();
            return task.GetType().GetProperty("Result", BindingFlags.Instance | BindingFlags.Public)?.GetValue(task) is string;
        }

        public ReflectedStructure ScanStructure(string path)
        {
            object?[] arguments = [path, null];
            bool success = (bool)(scannerTryScan.Invoke(null, arguments) ?? false);
            return new ReflectedStructure(success, arguments[1]);
        }

        public object DetectIdentity(string path, string? detectedPlatform)
        {
            object? result = detectorDetect.Invoke(null, [path, detectedPlatform]);
            return result ?? throw new InvalidOperationException("PS2 identity detector returned null.");
        }

        public object? BuildAdvisory(string path, string? detectedPlatform) =>
            advisoryBuild.Invoke(null, [path, detectedPlatform]);

        public object AssembleBinCueForBin(string binPath, string? leaderCueWriteTarget) =>
            assembleBinCueForBin.Invoke(null, [binPath, leaderCueWriteTarget])
            ?? throw new InvalidOperationException("BIN/CUE assembler returned null.");

        public bool TryNormalizeCuePrimaryBinReference(string cuePath, out string failureMessageKey)
        {
            object?[] arguments = [cuePath, null];
            bool success = (bool)(cueNormalize.Invoke(null, arguments) ?? false);
            failureMessageKey = arguments[1] as string ?? string.Empty;
            return success;
        }

        public bool TryNormalizeCuePrimaryBinReference(
            string cuePath,
            bool allowConstrainedAbsoluteBinReference,
            out string failureMessageKey)
        {
            object?[] arguments = [cuePath, allowConstrainedAbsoluteBinReference, null];
            bool success = (bool)(cueNormalizeConstrained.Invoke(null, arguments) ?? false);
            failureMessageKey = arguments[2] as string ?? string.Empty;
            return success;
        }

        public bool TryFinalizeExtractedCueBinOutput(
            string pendingCuePath,
            string finalCuePath,
            out string failureMessageKey)
        {
            object?[] arguments = [pendingCuePath, finalCuePath, null];
            bool success = (bool)(finalizeExtractedCueBinOutput.Invoke(null, arguments) ?? false);
            failureMessageKey = arguments[2] as string ?? string.Empty;
            return success;
        }

        public bool TryFinalizeCueBinBundle(
            string pendingCuePath,
            string finalCuePath,
            bool allowOverwrite,
            out string failureMessageKey)
        {
            object kind = Enum.Parse(extractionOutputKindType, "CueBinBundle", ignoreCase: false);
            object contract = extractionOutputContractConstructor.Invoke(
                [kind, pendingCuePath, finalCuePath]);
            object validator = extractionOutputBundleValidatorConstructor.Invoke(null);

            object?[] arguments = [contract, allowOverwrite, null, null];
            bool success = (bool)(finalizeExtractionOutputBundle.Invoke(validator, arguments) ?? false);
            failureMessageKey = arguments[3] as string ?? string.Empty;
            return success;
        }

        public (long DeletedBytes, int DeletedFiles) DeleteFailedCueBinBundle(string cuePath)
        {
            object stats = deleteFailedCueBinBundle.Invoke(null, [cuePath])
                ?? throw new InvalidOperationException("Failed CUE/BIN cleanup returned null stats.");

            long deletedBytes = (long)(stats.GetType().GetProperty("DeletedBytes")?.GetValue(stats)
                ?? throw new MissingMemberException(stats.GetType().FullName, "DeletedBytes"));
            int deletedFiles = (int)(stats.GetType().GetProperty("DeletedFiles")?.GetValue(stats)
                ?? throw new MissingMemberException(stats.GetType().FullName, "DeletedFiles"));

            return (deletedBytes, deletedFiles);
        }

        public string[] BuildVerifiedConversionSourceCleanupCandidates(string sourcePath, string outputPath)
        {
            object? value = buildVerifiedConversionCandidates.Invoke(
                workflowSourceCleanupPipelineForTests,
                [sourcePath, outputPath]);

            if (value is not IEnumerable candidates)
            {
                throw new InvalidOperationException("Verified conversion source cleanup candidates were unavailable.");
            }

            return candidates
                .Cast<object>()
                .Select(static candidate => GetString(candidate, "Path"))
                .ToArray();
        }

        public string ParseChdInfoSha1Digest(string infoText, string label) =>
            (string)(parseChdInfoSha1Digest.Invoke(null, [infoText, label]) ?? string.Empty);

        public bool VerifySingleFileExtractionProof(
            string outputPath,
            string dataSha1,
            long logicalBytes)
        {
            object sourceInfo = Activator.CreateInstance(chdInfoResultType)
                ?? throw new InvalidOperationException("Unable to create ChdInfoResult.");

            SetProperty(sourceInfo, "DataSha1", dataSha1);
            SetProperty(sourceInfo, "LogicalBytes", (long?)logicalBytes);

            object outputKind = Enum.Parse(
                extractionOutputKindType,
                "SingleFile",
                ignoreCase: false);

            object bundle = extractionOutputBundleConstructor.Invoke(
                [outputKind, outputPath, new[] { outputPath }, logicalBytes]);

            object? taskObject = verifySingleFileExtractionProofAsync.Invoke(
                null,
                [sourceInfo, dataSha1, bundle, CancellationToken.None]);

            if (taskObject is not Task task)
            {
                throw new InvalidOperationException("Extraction output proof did not return a Task.");
            }

            task.GetAwaiter().GetResult();

            object proofResult = task.GetType().GetProperty("Result", BindingFlags.Public | BindingFlags.Instance)
                ?.GetValue(task)
                ?? throw new InvalidOperationException("Extraction output proof returned no result.");

            return GetBool(proofResult, "IsVerified");
        }

        public bool ResolveSourceCleanupVerifiedFlag(
            string sourcePath,
            string outputPath,
            string terminalOutcomeName,
            bool requestVerify,
            bool verifyAfterConversion,
            bool sourceDeletionProofVerified)
        {
            object settings = CreateSettings();
            SetProperty(settings, "VerifyAfterConversion", verifyAfterConversion);

            object terminalOutcome = Enum.Parse(
                queueItemTerminalOutcomeType,
                terminalOutcomeName,
                ignoreCase: false);

            object result = workflowExecutionSuccess.Invoke(
                null,
                [terminalOutcome, string.Empty, outputPath, null])
                ?? throw new InvalidOperationException("WorkflowExecutionResult.Success returned null.");

            if (sourceDeletionProofVerified)
            {
                result = withSourceDeletionProofVerified.Invoke(result, null)
                    ?? throw new InvalidOperationException("Source deletion proof marker returned null.");
            }

            return (bool)(resolveSourceCleanupVerifiedFlag.Invoke(
                null,
                [sourcePath, result, requestVerify, settings]) ?? false);
        }

        public object CreateSettings(
            bool useCustomOutputRoot = false,
            string? customOutputRoot = null,
            bool organizeByPlatform = false,
            bool organizeByRegion = false)
        {
            object settings = Activator.CreateInstance(settingsType)
                ?? throw new InvalidOperationException("Unable to create AppSettings.");

            SetProperty(settings, "UseCustomOutputRoot", useCustomOutputRoot);
            SetProperty(settings, "CustomOutputRoot", customOutputRoot ?? string.Empty);
            SetProperty(settings, "OrganizeByPlatform", organizeByPlatform);
            SetProperty(settings, "OrganizeByRegion", organizeByRegion);
            return settings;
        }

        public string BuildFinalExtractOutputPath(
            string detectedPlatform,
            string originalPath,
            string chdPath,
            string outputExtension,
            object settings) =>
            (string)(buildFinalExtractOutputPath.Invoke(null, [detectedPlatform, originalPath, chdPath, outputExtension, settings])
                ?? string.Empty);

        public string BuildFinalVerifiedChdPath(
            string detectedPlatform,
            string originalPath,
            string chdPath,
            object settings) =>
            (string)(buildFinalVerifiedChdPath.Invoke(null, [detectedPlatform, originalPath, chdPath, settings])
                ?? string.Empty);

        public string BuildPendingOutputPath(
            string finalOutputPath,
            string workingInputPath,
            string outputExtension,
            string resolvedOutputRoot,
            object settings) =>
            (string)(buildPendingOutputPath.Invoke(null, [finalOutputPath, workingInputPath, outputExtension, resolvedOutputRoot, settings])
                ?? string.Empty);

        public object PlanExtractionByKind(string extractionKindName)
        {
            object extractionKind = Enum.Parse(extractionKindType, extractionKindName, ignoreCase: false);
            return planExtractionByKind.Invoke(null, [extractionKind])
                ?? throw new InvalidOperationException("Planner returned null for extraction kind: " + extractionKindName);
        }

        public object PlanExtractionFromChdMediaType(string mediaType) =>
            planExtractionFromChdMediaType.Invoke(null, [mediaType, null, null])
                ?? throw new InvalidOperationException("Planner returned null for media type: " + mediaType);

        public object PlanCreateFromSource(string inputPath)
        {
            object isoOverride = Enum.Parse(isoCreateOverrideType, "Auto", ignoreCase: false);
            object containerKind = Enum.Parse(mediaContainerKindType, "DirectFile", ignoreCase: false);
            return planCreateFromSource.Invoke(null, [inputPath, isoOverride, containerKind, null])
                ?? throw new InvalidOperationException("Planner returned null for input: " + inputPath);
        }

        public object ClassifyMediaInput(string path)
            => ClassifyMediaInput(path, CancellationToken.None);

        public object ClassifyMediaInput(string path, CancellationToken cancellationToken)
        {
            object valueTask = mediaInputClassifyAsync.Invoke(mediaInputClassifier, [path, cancellationToken])
                ?? throw new InvalidOperationException("Media input classifier returned null.");

            return AwaitValueTaskResult(valueTask, "Classifier");
        }

        public object DecideMediaInput(string path)
            => DecideMediaInput(path, CancellationToken.None);

        public object ClassifyQueueInput(string path) =>
            queueInputClassify.Invoke(null, [path])
            ?? throw new InvalidOperationException("Queue input classifier returned null.");

        public object DecideMediaInput(string path, CancellationToken cancellationToken)
        {
            object valueTask = mediaInputPipelineDecideAsync.Invoke(mediaInputPipeline, [path, cancellationToken])
                ?? throw new InvalidOperationException("Media input pipeline returned null.");

            return AwaitValueTaskResult(valueTask, "Pipeline");
        }

        public string[] ResolveInput(string path, SearchOption searchOption)
        {
            object? result = inputResolverResolve.Invoke(inputResolver, [path, searchOption]);
            if (result is not IEnumerable<string> paths)
            {
                throw new InvalidOperationException("Input resolver did not return a path sequence.");
            }

            return paths.ToArray();
        }

        public bool CanUseFastDirectFileCandidates(string path, string executionProfileName)
        {
            object executionProfile = Enum.Parse(queueExecutionProfileType, executionProfileName, ignoreCase: false);
            object? valueTask = tryBuildFastDirectFileCandidatesAsync.Invoke(
                mainWindowViewModelForFastPathTests,
                [new List<string> { path }, executionProfile, CancellationToken.None]);

            object result = AwaitValueTaskResult(
                valueTask ?? throw new InvalidOperationException("Fast intake returned null."),
                "Fast intake");

            FieldInfo successField = result.GetType().GetField("Item1", BindingFlags.Instance | BindingFlags.Public)
                ?? throw new MissingFieldException(result.GetType().FullName, "Item1");

            return successField.GetValue(result) is bool accepted && accepted;
        }

        public IReadOnlyList<string> GetSupportedQueueOperations(string path)
        {
            object value = getSupportedOperationCodes.Invoke(null, [path])
                ?? throw new InvalidOperationException("Queue operation capability service returned null.");

            if (value is not IEnumerable enumerable)
            {
                throw new InvalidOperationException("Queue operation capability service did not return an enumerable result.");
            }

            var operations = new List<string>();
            foreach (object? item in enumerable)
            {
                if (item is string operation)
                {
                    operations.Add(operation);
                }
            }

            return operations;
        }

        public object CreateRuntimeToolService() =>
            runtimeToolServiceType
                .GetProperty("Instance", BindingFlags.Static | BindingFlags.Public)
                ?.GetValue(null)
            ?? throw new InvalidOperationException("Unable to obtain RuntimeToolService.Instance.");

        public string GetRuntimeChdmanPath(object runtimeToolService) =>
            (string)(runtimeToolGetChdmanPath.Invoke(runtimeToolService, null)
                ?? throw new InvalidOperationException("RuntimeToolService returned an empty chdman path."));

        public IReadOnlyList<object> ParseSevenZipListEntries(string output)
        {
            object value = parseSevenZipListEntries.Invoke(null, [output])
                ?? throw new InvalidOperationException("7-Zip list parser returned null.");

            if (value is not IEnumerable enumerable)
            {
                throw new InvalidOperationException("7-Zip list parser did not return an enumerable result.");
            }

            return enumerable.Cast<object>().ToArray();
        }

        public object RunSevenZipListProcess(string archivePath)
        {
            string executablePath = Path.Combine(appDirectory, "Tools", "7zip", "7z.exe");
            object task = runSevenZipProcess.Invoke(
                null,
                [
                    executablePath,
                    new string[] { "l", "-slt", "-ba", "--", archivePath },
                    false,
                    null,
                    CancellationToken.None
                ]) ?? throw new InvalidOperationException("7-Zip process runner returned null.");

            return AwaitTaskResult(task, "7-Zip process runner");
        }

        public bool TryMeasureExtractionRoot(string path, out int entryCount, out long expandedBytes)
        {
            object?[] arguments = [path, 0, 0L];
            bool result = (bool)(tryMeasureExtractionRoot.Invoke(null, arguments) ?? false);
            entryCount = (int)(arguments[1] ?? 0);
            expandedBytes = (long)(arguments[2] ?? 0L);
            return result;
        }

        public void EnsureArchiveEntryLimit(int entryCount, int maximum) =>
            ensureArchiveEntryLimit.Invoke(null, [entryCount, maximum]);

        public bool IsSupportedRedumpSourceUrl(string url) =>
            (bool)(isSupportedRedumpSourceUrl.Invoke(null, [url]) ?? false);

        public IDisposable CreateRedumpSyncManager(HttpMessageHandler handler) =>
            (IDisposable)(redumpSyncManagerConstructor.Invoke([handler])
                ?? throw new InvalidOperationException("Unable to create Redump sync manager."));

        public HttpResponseMessage SendRedumpRequest(IDisposable manager, Uri uri)
        {
            object task = sendWithValidatedRedirectsAsync.Invoke(
                manager,
                [uri, CancellationToken.None])
                ?? throw new InvalidOperationException("Redump redirect request returned null.");

            return (HttpResponseMessage)AwaitTaskResult(task, "Redump redirect request");
        }

        public object CreateRedumpDatabase(string databasePath) =>
            redumpDatabaseConstructor.Invoke([databasePath])
            ?? throw new InvalidOperationException("Unable to create Redump database manager.");

        public object CleanRebuildRedumpDatabase(object database, IReadOnlyList<string> datPaths)
        {
            Array entries = Array.CreateInstance(redumpDatEntryType, datPaths.Count);
            for (int index = 0; index < datPaths.Count; index++)
            {
                string fullPath = Path.GetFullPath(datPaths[index]);
                var file = new FileInfo(fullPath);
                object entry = redumpDatEntryConstructor.Invoke(
                    [
                        fullPath,
                        file.Name,
                        file.DirectoryName ?? string.Empty,
                        file.Extension,
                        "test",
                        Path.GetFileNameWithoutExtension(file.Name),
                        Path.GetFileNameWithoutExtension(file.Name),
                        null,
                        null,
                        null,
                        true,
                        "ready",
                        null,
                        file.Length,
                        file.LastWriteTimeUtc
                    ]);
                entries.SetValue(entry, index);
            }

            object task = cleanRebuildRedumpDatabaseAsync.Invoke(
                database,
                [entries, null, CancellationToken.None])
                ?? throw new InvalidOperationException("Redump clean rebuild returned null.");

            return AwaitTaskResult(task, "Redump clean rebuild");
        }

        public long GetRedumpRowCount(object database) =>
            (long)(getRedumpRowCount.Invoke(database, null) ?? 0L);

        public string RunShutdownStep(Func<Task> action, TimeSpan timeout)
        {
            object task = runBackgroundShutdownStepAsync.Invoke(
                null,
                ["security-test", action, timeout])
                ?? throw new InvalidOperationException("Shutdown helper returned null.");

            return AwaitTaskResult(task, "Shutdown helper").ToString() ?? string.Empty;
        }

        public object RunBundledCsoKit(IReadOnlyList<string> arguments)
        {
            object runner = externalToolProcessRunnerConstructor.Invoke(null);
            object task = runExternalToolProcessAsync.Invoke(
                runner,
                [BundledCsoKitPath, arguments, CancellationToken.None, 64 * 1024])
                ?? throw new InvalidOperationException("CsoKit process runner returned null.");

            return AwaitTaskResult(task, "CsoKit process runner");
        }

        public IDisposable CreateCsoTempWorkspace(out string preparedIsoPath)
        {
            object workspace = createCsoTempWorkspace.Invoke(null, null)
                ?? throw new InvalidOperationException("Unable to create the CsoKit temporary workspace.");
            preparedIsoPath = GetString(workspace, "PreparedIsoPath");
            return (IDisposable)workspace;
        }

        public object PreprocessCso(string inputCsoPath, string preparedIsoPath) =>
            PreprocessCsoWithTool(BundledCsoKitPath, inputCsoPath, preparedIsoPath);

        public object PreprocessCsoWithTool(string toolPath, string inputCsoPath, string preparedIsoPath)
        {
            object runner = externalToolProcessRunnerConstructor.Invoke(null);
            object probe = csoToolProbePathConstructor.Invoke([toolPath]);
            object preprocessor = csoPreprocessorConstructor.Invoke([probe, runner]);
            object task = preprocessCsoAsync.Invoke(
                preprocessor,
                [inputCsoPath, preparedIsoPath, CancellationToken.None, null])
                ?? throw new InvalidOperationException("CsoKit preprocessor returned null.");

            return AwaitTaskResult(task, "CsoKit preprocessor");
        }

        private string BundledCsoKitPath =>
            Path.Combine(appDirectory, "Tools", "hakamiq-cso", "win-x64", "csokit.exe");

        public IReadOnlySet<string> GetAdvisoryReasonCodes(object advisory)
        {
            object? reasonsObject = ReadProperty(advisory, "Reasons");
            if (reasonsObject is not IEnumerable reasons)
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }

            var codes = new HashSet<string>(StringComparer.Ordinal);
            foreach (object reason in reasons)
            {
                string code = GetString(reason, "Code");
                if (!string.IsNullOrWhiteSpace(code))
                {
                    codes.Add(code);
                }
            }

            return codes;
        }

        private static void SetProperty(object instance, string propertyName, object? value)
        {
            PropertyInfo property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMemberException(instance.GetType().FullName, propertyName);

            property.SetValue(instance, value);
        }

        private static object AwaitValueTaskResult(object valueTask, string context)
        {
            MethodInfo asTask = valueTask.GetType().GetMethod("AsTask", BindingFlags.Instance | BindingFlags.Public)
                ?? throw new MissingMethodException(valueTask.GetType().FullName, "AsTask");

            Task task = (Task)(asTask.Invoke(valueTask, null)
                ?? throw new InvalidOperationException("Unable to convert " + context + " result to Task."));
            task.GetAwaiter().GetResult();

            return task.GetType().GetProperty("Result", BindingFlags.Instance | BindingFlags.Public)?.GetValue(task)
                ?? throw new InvalidOperationException(context + " task did not expose a result.");
        }

        private static object AwaitTaskResult(object taskObject, string context)
        {
            if (taskObject is not Task task)
            {
                throw new InvalidOperationException(context + " did not return a Task.");
            }

            task.GetAwaiter().GetResult();
            return task.GetType().GetProperty("Result", BindingFlags.Instance | BindingFlags.Public)?.GetValue(task)
                ?? throw new InvalidOperationException(context + " task did not expose a result.");
        }

        private static Type GetOptionalPlatformDetectionType(Assembly assembly) =>
            assembly.GetType("HakamiqChdTool.App.Models.PlatformDetectionResult", throwOnError: true, ignoreCase: false)
            ?? throw new TypeLoadException("HakamiqChdTool.App.Models.PlatformDetectionResult");

        private static Type GetRequiredType(Assembly assembly, string typeName) =>
            assembly.GetType(typeName, throwOnError: true, ignoreCase: false)
            ?? throw new TypeLoadException(typeName);

        private static MethodInfo GetRequiredMethod(Type type, string methodName) =>
            type.GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(type.FullName, methodName);

        private static MethodInfo GetRequiredMethod(Type type, string methodName, Type[] parameterTypes) =>
            type.GetMethod(
                methodName,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: parameterTypes,
                modifiers: null)
            ?? throw new MissingMethodException(type.FullName, methodName);

        private static MethodInfo GetRequiredInstanceMethod(Type type, string methodName) =>
            type.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(type.FullName, methodName);

        private static MethodInfo GetRequiredInstanceMethod(Type type, string methodName, Type[] parameterTypes) =>
            type.GetMethod(
                methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: parameterTypes,
                modifiers: null)
            ?? throw new MissingMethodException(type.FullName, methodName);

        private static ConstructorInfo GetRequiredConstructor(Type type, Type[] parameterTypes) =>
            type.GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: parameterTypes,
                modifiers: null)
            ?? throw new MissingMethodException(type.FullName, ".ctor");
    }

    private sealed class ReflectedStructure(bool success, object? instance)
    {
        public bool Success { get; } = success;

        public string GetString(string propertyName) =>
            instance is null ? string.Empty : Program.GetString(instance, propertyName);

        public bool GetBool(string propertyName) =>
            instance is not null && Program.GetBool(instance, propertyName);
    }
}
