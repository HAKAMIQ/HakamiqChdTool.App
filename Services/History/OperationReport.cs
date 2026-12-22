using HakamiqChdTool.App.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HakamiqChdTool.App.Services;

internal sealed record OperationReportTotals(int Total, int Succeeded, int Skipped, int Failed, int Stopped, long SourceBytes, long OutputBytes)
{
    /// <summary>Sizes count finished work only, like the summary after a run.</summary>
    public static OperationReportTotals Of(IReadOnlyCollection<OperationResult> results)
    {
        OperationResult[] measured = [.. results.Where(static result => result.Status == OperationStatus.Succeeded && result.Kind != OperationKind.Verify)];
        int Count(OperationStatus status) => results.Count(result => result.Status == status);
        return new(
            results.Count,
            Count(OperationStatus.Succeeded),
            Count(OperationStatus.Skipped),
            Count(OperationStatus.Failed),
            Count(OperationStatus.Stopped),
            measured.Sum(static result => result.SourceBytes),
            measured.Sum(static result => result.OutputBytes));
    }
}

internal sealed record OperationReportRow(
    DateTimeOffset StartedAt,
    OperationKind Operation,
    OperationStatus Status,
    string Reason,
    string Source,
    string Output,
    long SourceBytes,
    long OutputBytes,
    double Seconds,
    OperationIntegrity Integrity,
    string Sha1);

internal sealed record OperationReportDocument(string Application, string Version, DateTimeOffset CreatedAt, bool FoldersHidden, OperationReportTotals Totals, IReadOnlyList<OperationReportRow> Operations);

/// <summary>
/// Writes operations as CSV for a spreadsheet or JSON for a program. Without folders, a report has file names only, and a
/// reason is written only when it is one of the app's own texts, since a message from Windows or chdman can name a path.
/// </summary>
internal static class OperationReport
{
    private static readonly string[] ColumnKeys =
    [
        "LocHistory_ColumnTime", "LocHistory_ColumnOperation", "LocHistory_ColumnStatus", "LocHistory_ColumnReason", "LocHistory_ColumnSource",
        "LocHistory_ColumnOutput", "LocHistory_ColumnSourceBytes", "LocHistory_ColumnOutputBytes", "LocHistory_ColumnDuration", "LocHistory_ColumnIntegrity", "LocHistory_ColumnSha1"
    ];

    public static string KindKey(OperationKind kind) => kind switch
    {
        OperationKind.Verify => "LocHistory_Kind_Verify",
        OperationKind.Extract => "LocHistory_Kind_Extract",
        OperationKind.Recompress => "LocHistory_Kind_Recompress",
        OperationKind.Xbox => "LocHistory_Kind_Xbox",
        _ => "LocHistory_Kind_Convert"
    };

    public static string StatusKey(OperationStatus status) => status switch
    {
        OperationStatus.Succeeded => "LocHistory_Status_Succeeded",
        OperationStatus.Skipped => "LocHistory_Status_Skipped",
        OperationStatus.Stopped => "LocHistory_Status_Stopped",
        _ => "LocHistory_Status_Failed"
    };

    public static string IntegrityKey(OperationIntegrity integrity) => integrity switch
    {
        OperationIntegrity.CheckFailed => "LocHistory_Integrity_CheckFailed",
        OperationIntegrity.Different => "LocHistory_Integrity_Different",
        OperationIntegrity.Verified => "LocHistory_Integrity_Verified",
        OperationIntegrity.MatchesSource => "LocHistory_Integrity_MatchesSource",
        _ => "LocHistory_Integrity_NotChecked"
    };

    /// <summary>
    /// Excel splits columns at the list separator of the Windows region, and reads UTF-8 only behind a byte order mark.
    /// The last rows are the totals.
    /// </summary>
    public static void WriteCsv(Stream stream, IReadOnlyCollection<OperationResult> results, bool hideFolders, Func<string, string> text, string separator)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(text);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true) { NewLine = "\r\n" };
        void Row(params string[] cells) => writer.WriteLine(string.Join(separator, cells.Select(cell => Escape(cell, separator))));

        Row([.. ColumnKeys.Select(text)]);
        foreach (OperationReportRow row in results.Select(result => ToRow(result, hideFolders, text)))
        {
            Row(
                row.StartedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                text(KindKey(row.Operation)),
                text(StatusKey(row.Status)),
                row.Reason,
                row.Source,
                row.Output,
                Number(row.SourceBytes),
                Number(row.OutputBytes),
                TimeSpan.FromSeconds(Math.Round(row.Seconds)).ToString("c", CultureInfo.InvariantCulture),
                text(IntegrityKey(row.Integrity)),
                row.Sha1);
        }

        OperationReportTotals totals = OperationReportTotals.Of(results);
        Row();
        Row(text("LocHistory_Total"), Number(totals.Total), string.Empty, string.Empty, string.Empty, string.Empty, Number(totals.SourceBytes), Number(totals.OutputBytes));
        foreach ((OperationStatus status, int count) in new[]
        {
            (OperationStatus.Succeeded, totals.Succeeded), (OperationStatus.Skipped, totals.Skipped), (OperationStatus.Failed, totals.Failed), (OperationStatus.Stopped, totals.Stopped)
        })
        {
            Row(text(StatusKey(status)), Number(count));
        }
    }

    public static void WriteJson(Stream stream, IReadOnlyCollection<OperationResult> results, bool hideFolders, Func<string, string> text, string version)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(text);
        var document = new OperationReportDocument(
            "HakamiqChdTool",
            version,
            DateTimeOffset.Now,
            hideFolders,
            OperationReportTotals.Of(results),
            [.. results.Select(result => ToRow(result, hideFolders, text))]);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        JsonSerializer.Serialize(writer, document, OperationHistoryJson.Default.OperationReportDocument);
    }

    /// <summary>The reason in the current language, with the technical line behind it.</summary>
    public static string ReasonText(OperationResult result, bool hideFolders, Func<string, string> text)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(text);
        bool isKey = result.Reason.StartsWith("Loc", StringComparison.Ordinal) && !result.Reason.Contains(' ', StringComparison.Ordinal);
        string reason = isKey ? text(result.Reason) : hideFolders ? string.Empty : result.Reason;
        return hideFolders || result.Detail.Length == 0 ? reason : reason + " " + result.Detail;
    }

    private static OperationReportRow ToRow(OperationResult result, bool hideFolders, Func<string, string> text)
    {
        string Shown(string path) => hideFolders ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) : path;
        return new(
            result.StartedAt,
            result.Kind,
            result.Status,
            ReasonText(result, hideFolders, text),
            Shown(result.SourcePath),
            Shown(result.OutputPath),
            result.SourceBytes,
            result.OutputBytes,
            Math.Round(result.Elapsed.TotalSeconds, 3),
            result.Integrity,
            result.Sha1);
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    // A cell that starts like a formula would run in the spreadsheet; file names come from other people.
    private static string Escape(string cell, string separator)
    {
        string value = cell.Length > 0 && cell[0] is '=' or '+' or '-' or '@' or '\t' ? "'" + cell : cell;
        return value.Contains(separator, StringComparison.Ordinal) || value.AsSpan().IndexOfAny("\"\r\n") >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
