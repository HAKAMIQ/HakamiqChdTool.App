using HakamiqChdTool.App.Localization;
using HakamiqChdTool.App.Models;
using HakamiqChdTool.App.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace HakamiqChdTool.App.ViewModels.Dialogs;

/// <summary>What the dialog shows, taken from the result itself.</summary>
public sealed partial class RedumpDetailsDialogViewModel
{
    private static readonly TimeSpan RedumpDetailsRegexTimeout = TimeSpan.FromMilliseconds(250);

    private static string FirstMatchValue(DeepHashAnalysisResult? result, string? value, Func<DeepHashMatch, string> fromMatch) =>
        !string.IsNullOrWhiteSpace(value) ? value
        : result is { Matches.Count: > 0 } ? fromMatch(result.Matches[0])
        : string.Empty;

    private static string BuildSize(DeepHashAnalysisResult? result, string fileSizeDisplay)
    {
        long bytes = result?.HashedFiles.Sum(static file => Math.Max(0, file.SizeBytes)) ?? 0;
        if (bytes == 0)
        {
            bytes = result?.Matches.Sum(static match => Math.Max(0, match.SizeBytes)) ?? 0;
        }

        if (bytes > 0)
        {
            return FormatTechnicalByteSize(bytes);
        }

        string size = CleanTechnicalText(fileSizeDisplay);
        return size is "" or "-" ? Text(UnavailableKey) : size;
    }

    /// <summary>One block for each file: its name when there are several, then every hash that is known.</summary>
    private static string BuildHashes(DeepHashAnalysisResult? result)
    {
        if (result is null)
        {
            return string.Empty;
        }

        List<(string Path, string Crc, string Md5, string Sha1)> files =
            [.. result.HashedFiles.Select(static file => (file.Path, file.Crc32, file.Md5, file.Sha1))];

        // A match by the CHD data fingerprint has no scanned files; its hashes are in the match.
        if (files.Count == 0)
        {
            files.AddRange(result.Matches.Select(static match => (match.FilePath, match.Crc32, match.Md5, match.Sha1)));
        }

        var blocks = new List<string>();
        foreach ((string path, string crc, string md5, string sha1) in files.Distinct())
        {
            var lines = new StringBuilder();
            AppendHash(lines, "CRC : ", crc);
            AppendHash(lines, "MD5 : ", md5);
            AppendHash(lines, "SHA1: ", sha1);
            if (lines.Length > 0)
            {
                blocks.Add((files.Count > 1 ? CleanTechnicalText(Path.GetFileName(path)) + Environment.NewLine : string.Empty) + lines);
            }
        }

        return string.Join(Environment.NewLine + Environment.NewLine, blocks);
    }

    private static void AppendHash(StringBuilder lines, string label, string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return;
        }

        if (lines.Length > 0)
        {
            lines.AppendLine();
        }

        lines.Append(label).Append(hash.Trim());
    }

    private static string BuildStatusNote(TaskQueueItemViewModel item)
    {
        DeepHashAnalysisResult? result = item.RedumpResult;
        string detail = result is null ? item.IntegrityDetail : DeepHashAnalysisPresenter.Message(result);

        string? key = item.IntegrityState == IntegrityValidationState.Verified
            ? StatusNoteMatchedKey
            : result?.StatusMessageKey switch
            {
                StatusNoDatabaseKey => StatusNoteNoDatabaseKey,
                StatusConflictingMatchKey => StatusNoteConflictedKey,
                StatusModifiedKey => StatusNoteModifiedOrCorruptKey,
                Ps3DecryptedNotOriginalKey => Ps3DecryptedNotOriginalKey,
                StatusIncompleteKey when string.IsNullOrWhiteSpace(detail) => StatusNotePartialKey,
                _ => null
            };

        return key is not null ? Text(key)
            : string.IsNullOrWhiteSpace(detail) || detail == "-" ? Text(StatusNoteGenericKey)
            : detail;
    }

    private static string FormatTechnicalByteSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;

        while (value >= 1024d && unitIndex < units.Length - 1)
        {
            value /= 1024d;
            unitIndex++;
        }

        return unitIndex == 0
            ? string.Format(CultureInfo.InvariantCulture, "{0:N0} bytes", bytes)
            : string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1} ({2:N0} bytes)", value, units[unitIndex], bytes);
    }

    private static string CleanSystemName(string value)
    {
        string cleaned = CleanTechnicalText(value);
        try
        {
            cleaned = Regex.Replace(
                cleaned,
                @"\s+-\s+Datfile\b.*$",
                string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                RedumpDetailsRegexTimeout).Trim();

            return Regex.Replace(
                cleaned,
                @"\s+\((?:\d{4}[-/]\d{2}[-/]\d{2}|\d{2}[-/]\d{2}[-/]\d{4}|\d+)[^)]*\)\s*$",
                string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                RedumpDetailsRegexTimeout).Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            return cleaned;
        }
    }

    /// <summary>One line without marks for the text direction and with Western digits.</summary>
    private static string CleanTechnicalText(string? value)
    {
        var builder = new StringBuilder();
        foreach (char ch in value ?? string.Empty)
        {
            switch (ch)
            {
                case '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'):
                    break;
                case '\r' or '\n':
                    builder.Append(' ');
                    break;
                case >= '\u0660' and <= '\u0669':
                    builder.Append((char)('0' + (ch - '\u0660')));
                    break;
                case >= '\u06F0' and <= '\u06F9':
                    builder.Append((char)('0' + (ch - '\u06F0')));
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        return builder.ToString().Trim();
    }

    private static string Text(string key) => ArabicUi.Get(key);
}
