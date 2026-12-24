using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace HakamiqChdTool.App.Services.Conversion;

/// <summary>
/// Rewrites a cdrdao TOC for chdman. A TOC may leave out the track length (the rest of the file is meant), and a DATAFILE
/// may give the length alone. chdman reads the first as zero frames and never finishes, and from the second track on it reads
/// the second as a start, so the track is stored empty while the conversion reports success. Such lines get a start and a length.
/// </summary>
internal static partial class TocSheet
{
    private const long MaxBytes = 1024 * 1024;
    private const int FramesPerSecond = 75;

    /// <summary>Returns null when a track file cannot be resolved. <paramref name="misread"/> is true when chdman would read the original wrongly.</summary>
    public static string? Rewrite(string tocPath, Func<string, string?> resolveTrack, out bool misread)
    {
        ArgumentNullException.ThrowIfNull(resolveTrack);

        misread = false;
        if (new FileInfo(tocPath).Length > MaxBytes)
        {
            return null;
        }

        var text = new StringBuilder();
        bool any = false;
        int trackNumber = 0;
        int frameBytes = 0;
        foreach (string line in File.ReadAllLines(tocPath, new UTF8Encoding(false, throwOnInvalidBytes: true)))
        {
            Match statement = FileStatementRegex().Match(line);
            if (!statement.Success)
            {
                string[] words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (words is ["TRACK", string mode, ..])
                {
                    trackNumber++;
                    frameBytes = GetFrameBytes(mode, words.Length > 2 ? words[2] : string.Empty);
                }

                text.Append(line).Append("\r\n");
                continue;
            }

            Group file = statement.Groups["file"];
            string? track = file.Success ? resolveTrack(file.Value) : null;
            if (track is null)
            {
                return null;
            }

            string keyword = statement.Groups["keyword"].Value;
            string tail = line[statement.Length..];
            string? fixedTail = FixTail(keyword, tail, track, trackNumber, frameBytes);
            misread |= fixedTail is not null;
            text.Append(keyword).Append(" \"").Append(track).Append('"').Append(fixedTail ?? tail).Append("\r\n");
            any = true;
        }

        return any ? text.ToString() : null;
    }

    // Null when chdman reads the line correctly, or when the length cannot be known.
    private static string? FixTail(string keyword, string tail, string trackPath, int trackNumber, int frameBytes)
    {
        Match parts = TailRegex().Match(tail);
        if (!parts.Success || frameBytes == 0)
        {
            return null;
        }

        long[] times = [.. parts.Groups["time"].Captures.Select(capture => ParseTime(capture.Value))];
        long offset = parts.Groups["offset"].Success ? long.Parse(parts.Groups["offset"].Value, CultureInfo.InvariantCulture) : 0;
        bool lengthAlone = times.Length == 1 && string.Equals(keyword, "DATAFILE", StringComparison.Ordinal);
        if (times.Length == 2 || (lengthAlone && (parts.Groups["offset"].Success || (trackNumber == 1 && times[0] > 0))))
        {
            return null;
        }

        long start = times.Length == 1 && !lengthAlone ? times[0] : 0;
        long frames = lengthAlone ? times[0] : 0;
        if (frames == 0)
        {
            // A WAV file starts with a header, so its size is not a frame count.
            if (string.Equals(Path.GetExtension(trackPath), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            frames = (new FileInfo(trackPath).Length - offset - (start * frameBytes)) / frameBytes;
        }

        return frames <= 0
            ? null
            : string.Concat(
                parts.Groups["swap"].Success ? " " + parts.Groups["swap"].Value : string.Empty,
                parts.Groups["offset"].Success ? " #" + offset.ToString(CultureInfo.InvariantCulture) : string.Empty,
                " " + FormatTime(start),
                " " + FormatTime(frames));
    }

    private static int GetFrameBytes(string mode, string subchannel)
    {
        int data = mode switch
        {
            "MODE1" or "MODE2_FORM1" => 2048,
            "MODE2_FORM2" => 2324,
            "MODE2" or "MODE2_FORM_MIX" => 2336,
            "MODE1_RAW" or "MODE2_RAW" or "AUDIO" => 2352,
            _ => 0
        };
        return data == 0 ? 0 : data + (subchannel is "RW" or "RW_RAW" ? 96 : 0);
    }

    private static long ParseTime(string value)
    {
        long[] parts = [.. value.Split(':').Select(part => long.Parse(part, CultureInfo.InvariantCulture))];
        return parts.Length == 1 ? parts[0] : (((parts[0] * 60) + parts[1]) * FramesPerSecond) + parts[2];
    }

    private static string FormatTime(long frames) => string.Create(
        CultureInfo.InvariantCulture,
        $"{frames / (60 * FramesPerSecond):00}:{frames / FramesPerSecond % 60:00}:{frames % FramesPerSecond:00}");

    [GeneratedRegex(
        "^\\s*(?<keyword>FILE|AUDIOFILE|DATAFILE)\\b(?:\\s+(?:\"(?<file>[^\"]+)\"|(?<file>[^\\s\"]+)))?",
        RegexOptions.CultureInvariant,
        1000)]
    private static partial Regex FileStatementRegex();

    // [SWAP] [#bytes] [time] [time] and an optional comment; a time is mm:ss:ff or the plain number 0.
    [GeneratedRegex(
        "^(?:\\s+(?<swap>SWAP|NO_SWAP))?(?:\\s+#(?<offset>[0-9]{1,15}))?(?:\\s+(?<time>[0-9]{1,4}:[0-9]{1,2}:[0-9]{1,2}|0)(?=\\s|$)){0,2}\\s*(?://.*)?$",
        RegexOptions.CultureInvariant,
        1000)]
    private static partial Regex TailRegex();
}
