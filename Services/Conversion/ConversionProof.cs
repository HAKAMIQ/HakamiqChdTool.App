using HakamiqChdTool.App.Core.Disc;
using HakamiqChdTool.App.Core.Workflow.Extraction;
using HakamiqChdTool.App.Models.Chd;
using Serilog;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HakamiqChdTool.App.Services.Conversion;

/// <summary>
/// Compares a new CHD with the files it was made from. <c>chdman verify</c> only proves that a CHD agrees with itself; a track
/// that chdman misread is stored empty and still verifies. DVD, hard-disk and raw CHDs store the SHA-1 of the image, so the
/// source is hashed. CD and GD-ROM CHDs store padded, byte-swapped sectors, so the tracks are extracted to a temporary folder
/// and compared byte by byte, together with the track list. Descriptors are read here, not by chdman, and anything this code
/// does not know makes the source not comparable.
/// </summary>
internal static class ConversionProof
{
    private const long FreeSpaceReserveBytes = 256L * 1024 * 1024;
    private const long MaxDescriptorBytes = 1024 * 1024;
    private const int BufferBytes = 1024 * 1024;
    private const int FramesPerSecond = 75;

    private sealed record DataRange(string Path, long Offset, long Length);

    /// <param name="Tracks">One comparable line per track; null when the source has no track list of its own.</param>
    private sealed record DiscLayout(IReadOnlyList<string>? Tracks, IReadOnlyList<DataRange> Data);

    /// <summary>Compares a CHD that was just created when <paramref name="onStart"/> is set, and stores the answer in the result.</summary>
    public static async Task<ChdConversionResult> CompareIfAskedAsync(
        ChdConversionResult created,
        Action? onStart,
        string chdmanPath,
        string inputPath,
        string chdPath,
        ChdmanProcessPriorityMode priorityMode,
        CancellationToken cancellationToken)
    {
        if (created.IsSuccess && onStart is not null)
        {
            onStart();
            created.SourceProof = await CompareAsync(chdmanPath, inputPath, chdPath, priorityMode, cancellationToken).ConfigureAwait(false);
        }

        return created;
    }

    /// <summary>Tells why the source of a verified CHD was kept.</summary>
    public static string SourceKeptKey(SourceProofState state) => state switch
    {
        SourceProofState.Different => "LocConversion_SourceKept_Different",
        SourceProofState.NotComparable => "LocConversion_SourceKept_NotComparable",
        SourceProofState.ExtraDetails => "LocConversion_SourceKept_ExtraDetails",
        SourceProofState.NoSpace => "LocConversion_SourceKept_NoSpace",
        SourceProofState.ArchiveHasOtherFiles => "LocConversion_SourceKept_ArchiveHasOtherFiles",
        _ => "LocConversion_SourceKept_Failed"
    };

    /// <summary>The caller must keep the source files open against writers. Cancelling returns <see cref="SourceProofState.Failed"/>.</summary>
    public static async Task<SourceProofState> CompareAsync(
        string chdmanPath,
        string inputPath,
        string chdPath,
        ChdmanProcessPriorityMode priorityMode,
        CancellationToken cancellationToken)
    {
        string directory = AppPaths.CombineProcessTemp("p" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            ChdInfoResult info = await new ChdInfoService()
                .ReadInfoAsync(chdmanPath, chdPath, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (!info.IsSuccess)
            {
                return SourceProofState.Failed;
            }

            SourceProofState state = info.MediaType is "CD-ROM" or "GD-ROM"
                ? await CompareTracksAsync(chdmanPath, inputPath, chdPath, info, directory, priorityMode, cancellationToken).ConfigureAwait(false)
                : await CompareImageAsync(inputPath, info, cancellationToken).ConfigureAwait(false);
            Log.Information("CHD compared with its source. State={State}, Input={Input}, Chd={Chd}", state, inputPath, chdPath);
            return state;
        }
        catch (OperationCanceledException)
        {
            return SourceProofState.Failed;
        }
        catch (Exception ex) when (ex is IOException
                                  or UnauthorizedAccessException
                                  or ArgumentException
                                  or FormatException
                                  or InvalidOperationException
                                  or NotSupportedException
                                  or OverflowException
                                  or System.Security.SecurityException
                                  or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            Log.Warning(ex, "The CHD could not be compared with its source. Input={Input}", inputPath);
            return SourceProofState.Failed;
        }
        finally
        {
            TryDelete(directory);
        }
    }

    /// <summary>True when both descriptors name the same image files.</summary>
    public static bool ReferToSameFiles(string leftCuePath, string rightCuePath)
    {
        try
        {
            return ReadCue(leftCuePath, out _) is { } left
                && ReadCue(rightCuePath, out _) is { } right
                && left.Data.Select(range => range.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(right.Data.Select(range => range.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    private static async Task<SourceProofState> CompareImageAsync(string inputPath, ChdInfoResult info, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(info.DataSha1) || info.LogicalBytes is not long logicalBytes)
        {
            return SourceProofState.Failed;
        }

        if (new FileInfo(inputPath).Length != logicalBytes)
        {
            return SourceProofState.Different;
        }

        FileHashResult hash = await FileHashService.ComputeAsync(inputPath, FileHashAlgorithm.SHA1, cancellationToken).ConfigureAwait(false);
        return string.Equals(hash.Hex, info.DataSha1.Trim(), StringComparison.OrdinalIgnoreCase)
            ? SourceProofState.Proven
            : SourceProofState.Different;
    }

    private static async Task<SourceProofState> CompareTracksAsync(
        string chdmanPath,
        string inputPath,
        string chdPath,
        ChdInfoResult info,
        string directory,
        ChdmanProcessPriorityMode priorityMode,
        CancellationToken cancellationToken)
    {
        string extension = Path.GetExtension(inputPath).ToLowerInvariant();
        SourceProofState refusal = SourceProofState.NotComparable;
        DiscLayout? source = extension switch
        {
            ".cue" => ReadCue(inputPath, out refusal),
            ".gdi" => ReadGdi(inputPath),
            ".toc" => ReadToc(inputPath, extracted: false, out refusal),
            ".iso" => new DiscLayout(null, [WholeFile(inputPath)]),
            ".nrg" => ReadNrg(inputPath),
            _ => null
        };
        if (source is null)
        {
            return refusal;
        }

        long needed = Math.Max(info.LogicalBytes ?? 0, source.Data.Sum(range => range.Length));
        if (new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace < needed + FreeSpaceReserveBytes)
        {
            return SourceProofState.NoSpace;
        }

        // GDI and TOC sources are extracted to their own format: only that keeps their track list and audio byte order.
        Directory.CreateDirectory(directory);
        string sheet = Path.Combine(directory, "p" + (extension is ".gdi" or ".toc" ? extension : ".cue"));
        ChdmanCliRunner.Result run = await ChdmanCliRunner.ExecuteAsync(
                chdmanPath,
                ["extractcd", "-i", chdPath, "-o", sheet, "-ob", Path.Combine(directory, "p%t.bin"), "-sb"],
                parseProgressPercent: false,
                progress: null,
                onProcessStarted: null,
                cancellationToken,
                priorityMode: priorityMode)
            .ConfigureAwait(false);
        if (run.WasCancelled || run.ExitCode != 0)
        {
            Log.Warning("The CHD could not be extracted for comparison. ExitCode={ExitCode}, Chd={Chd}", run.ExitCode, chdPath);
            return SourceProofState.Failed;
        }

        DiscLayout? extracted = extension switch
        {
            ".gdi" => ReadGdi(sheet),
            ".toc" => ReadToc(sheet, extracted: true, out _),
            _ => ReadCue(sheet, out _)
        };
        if (extracted is null)
        {
            return SourceProofState.Failed;
        }

        bool sameLayout = source.Tracks is null
            ? extension == ".nrg" || extracted.Tracks!.Count == 1
            : source.Tracks.SequenceEqual(extracted.Tracks!, StringComparer.Ordinal);
        if (sameLayout && await HaveSameDataAsync(source.Data, extracted.Data, cancellationToken).ConfigureAwait(false))
        {
            return SourceProofState.Proven;
        }

        // An NRG can hold sectors between its tracks that no CHD keeps, so a difference there proves nothing.
        return extension == ".nrg" ? SourceProofState.NotComparable : SourceProofState.Different;
    }

    // A track's data starts at INDEX 00 when the file has its pregap, else at INDEX 01, and ends where the next track in the
    // same file starts. The first track of a file must start at the beginning of the file.
    private static DiscLayout? ReadCue(string cuePath, out SourceProofState refusal)
    {
        refusal = SourceProofState.NotComparable;
        if (new FileInfo(cuePath).Length > MaxDescriptorBytes)
        {
            return null;
        }

        string directory = Path.GetDirectoryName(Path.GetFullPath(cuePath))!;
        var data = new List<DataRange>();
        var tracks = new List<CueTrack>();
        foreach (string line in File.ReadAllLines(cuePath, Encoding.UTF8))
        {
            string[] words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                continue;
            }

            CueTrack? track = tracks.Count == 0 ? null : tracks[^1];
            switch (words[0].ToUpperInvariant())
            {
                case "FILE":
                    string file = CueSheetFileStatementReader.TryRead(line, requireFileType: true, out string reference, out _)
                        ? Path.GetFullPath(Path.Combine(directory, reference))
                        : string.Empty;
                    if (!string.Equals(words[^1], "BINARY", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                    {
                        return null;
                    }

                    data.Add(WholeFile(file));
                    break;

                case "TRACK" when words.Length == 3 && data.Count > 0 && SectorBytes(words[2]) is > 0 and int sectorBytes:
                    tracks.Add(new CueTrack(int.Parse(words[1], CultureInfo.InvariantCulture), words[2].ToUpperInvariant(), sectorBytes, data.Count - 1));
                    break;

                case "INDEX" when words.Length == 3 && track is not null && int.Parse(words[1], CultureInfo.InvariantCulture) is 0 or 1:
                    if (words[1].TrimStart('0').Length == 0)
                    {
                        track.Index0 = ParseTime(words[2]);
                    }
                    else
                    {
                        track.Index1 = ParseTime(words[2]);
                    }

                    break;

                case "PREGAP" when words.Length == 2 && track is not null:
                    track.Pregap = ParseTime(words[1]);
                    break;

                case "REM" when !IsLayoutRemark(words):
                    break;

                case "CATALOG" or "ISRC" or "FLAGS" or "POSTGAP" or "INDEX" or "CDTEXTFILE" or "TITLE" or "PERFORMER" or "SONGWRITER":
                    refusal = SourceProofState.ExtraDetails;
                    return null;

                default:
                    return null;
            }
        }

        if (tracks.Count == 0 || tracks.Any(track => track.Index1 < 0) || tracks.Select(track => track.File).Distinct().Count() != data.Count)
        {
            return null;
        }

        var lines = new List<string>();
        long offset = 0;
        for (int i = 0; i < tracks.Count; i++)
        {
            CueTrack track = tracks[i];
            bool firstInFile = i == 0 || tracks[i - 1].File != track.File;
            bool lastInFile = i == tracks.Count - 1 || tracks[i + 1].File != track.File;
            offset = firstInFile ? 0 : offset;
            if (firstInFile && track.Start != 0)
            {
                return null;
            }

            long length = lastInFile ? data[track.File].Length - offset : (tracks[i + 1].Start - track.Start) * track.SectorBytes;
            offset += length;
            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{track.Number} {track.Mode} bytes={length} index1={track.Index1 - track.Start} pregap={track.Pregap}"));
        }

        return new DiscLayout(lines, data);
    }

    private static bool IsLayoutRemark(string[] words) =>
        words.Any(word => word.ToUpperInvariant() is "SESSION" or "LEAD-OUT" or "LEAD-IN" or "MSF" or "SINGLE-DENSITY" or "HIGH-DENSITY");

    private static int SectorBytes(string mode)
    {
        if (string.Equals(mode, "AUDIO", StringComparison.OrdinalIgnoreCase))
        {
            return 2352;
        }

        int slash = mode.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && int.TryParse(mode[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int size) ? size : 0;
    }

    private static DiscLayout? ReadGdi(string gdiPath)
    {
        if (!GdiSheet.TryRead(gdiPath, out _, out List<GdiTrackLine> tracks) || tracks.Any(track => track.Offset != 0))
        {
            return null;
        }

        string directory = Path.GetDirectoryName(Path.GetFullPath(gdiPath))!;
        string[] files = [.. tracks.Select(track => Path.Combine(directory, track.FileName))];
        return files.All(File.Exists)
            ? new DiscLayout(
                [.. tracks.Select(track => string.Create(CultureInfo.InvariantCulture, $"{track.TrackNumber} {track.StartLba} {track.TrackType} {track.SectorSize}"))],
                [.. files.Select(WholeFile)])
            : null;
    }

    // TocSheet resolves the files; every file counts whole, so a track that uses only a part of its file is never proven.
    private static DiscLayout? ReadToc(string tocPath, bool extracted, out SourceProofState refusal)
    {
        refusal = SourceProofState.NotComparable;
        var data = new List<DataRange>();
        string? text = TocSheet.Rewrite(
            tocPath,
            reference =>
            {
                string? path = ChdmanInputStage.ResolveTrack(tocPath, reference);
                if (path is not null && !data.Any(range => string.Equals(range.Path, path, StringComparison.OrdinalIgnoreCase)))
                {
                    data.Add(WholeFile(path));
                }

                return path;
            },
            out _);
        if (text is null)
        {
            return null;
        }

        var tracks = new List<string>();
        foreach (string line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string statement = line.Split("//", 2)[0].Trim();
            string keyword = statement.Split((char[]?)null, 2)[0];
            if (statement.StartsWith("TRACK ", StringComparison.Ordinal))
            {
                tracks.Add(string.Join(' ', statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            }
            else if (keyword == "START" && tracks.Count > 0)
            {
                tracks[^1] += " " + string.Join(' ', statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }
            else if (keyword is "FILE" or "AUDIOFILE" or "DATAFILE")
            {
                if (line.Contains(" SWAP ", StringComparison.Ordinal))
                {
                    return null;
                }
            }
            else if (!(statement is "" or "CD_DA" or "CD_ROM" or "CD_ROM_XA" or "CD_I" or "NO COPY" or "NO PRE_EMPHASIS" or "TWO_CHANNEL_AUDIO"
                || (extracted && keyword == "ZERO")))
            {
                refusal = SourceProofState.ExtraDetails;
                return null;
            }
        }

        return tracks.Count == 0 ? null : new DiscLayout(tracks, data);
    }

    // The image data comes first; the footer gives the offset of the chunks behind it.
    private static DiscLayout? ReadNrg(string nrgPath)
    {
        using var stream = new FileStream(nrgPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> footer = stackalloc byte[12];
        if (stream.Length < footer.Length)
        {
            return null;
        }

        stream.Seek(-footer.Length, SeekOrigin.End);
        stream.ReadExactly(footer);
        long end = footer[..4].SequenceEqual("NER5"u8) ? BinaryPrimitives.ReadInt64BigEndian(footer[4..])
            : footer.Slice(4, 4).SequenceEqual("NERO"u8) ? BinaryPrimitives.ReadUInt32BigEndian(footer[8..])
            : 0;
        return end > 0 && end < stream.Length ? new DiscLayout(null, [new DataRange(nrgPath, 0, end)]) : null;
    }

    private static DataRange WholeFile(string path) => new(path, 0, new FileInfo(path).Length);

    private static long ParseTime(string value)
    {
        int[] parts = [.. value.Split(':').Select(part => int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture))];
        return parts is [int minutes, int seconds and < 60, int frames and < FramesPerSecond]
            ? (((minutes * 60L) + seconds) * FramesPerSecond) + frames
            : throw new FormatException("Invalid CUE time.");
    }

    private static async Task<bool> HaveSameDataAsync(IReadOnlyList<DataRange> left, IReadOnlyList<DataRange> right, CancellationToken cancellationToken)
    {
        long total = left.Sum(range => range.Length);
        if (total == 0 || total != right.Sum(range => range.Length))
        {
            return false;
        }

        using var leftReader = new RangeReader(left);
        using var rightReader = new RangeReader(right);
        byte[] leftBuffer = new byte[BufferBytes];
        byte[] rightBuffer = new byte[BufferBytes];
        for (long remaining = total; remaining > 0;)
        {
            int count = (int)Math.Min(BufferBytes, remaining);
            await leftReader.ReadExactlyAsync(leftBuffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            await rightReader.ReadExactlyAsync(rightBuffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            if (!leftBuffer.AsSpan(0, count).SequenceEqual(rightBuffer.AsSpan(0, count)))
            {
                return false;
            }

            remaining -= count;
        }

        return true;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Could not delete the temporary comparison folder. Path={Path}", directory);
        }
    }

    private sealed class CueTrack(int number, string mode, int sectorBytes, int file)
    {
        public int Number { get; } = number;

        public string Mode { get; } = mode;

        public int SectorBytes { get; } = sectorBytes;

        public int File { get; } = file;

        public long Index0 { get; set; } = -1;

        public long Index1 { get; set; } = -1;

        public long Pregap { get; set; }

        public long Start => Index0 >= 0 ? Index0 : Index1;
    }

    /// <summary>Reads several file ranges as one stream of bytes.</summary>
    private sealed class RangeReader(IReadOnlyList<DataRange> ranges) : IDisposable
    {
        private FileStream? _file;
        private int _next;
        private long _left;

        public async Task ReadExactlyAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            while (!buffer.IsEmpty)
            {
                while (_left == 0)
                {
                    DataRange range = ranges[_next++];
                    _file?.Dispose();
                    _file = new FileStream(range.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    _file.Seek(range.Offset, SeekOrigin.Begin);
                    _left = range.Length;
                }

                int count = (int)Math.Min(buffer.Length, _left);
                await _file!.ReadExactlyAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
                buffer = buffer[count..];
                _left -= count;
            }
        }

        public void Dispose() => _file?.Dispose();
    }
}
