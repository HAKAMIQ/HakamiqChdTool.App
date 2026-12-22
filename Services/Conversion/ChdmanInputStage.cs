using HakamiqChdTool.App.Core.Disc;
using HakamiqChdTool.App.Core.Workflow.Extraction;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace HakamiqChdTool.App.Services.Conversion;

/// <summary>
/// chdman createcd opens the CUE, GDI, TOC, NRG or ISO named by -i with the system code page, so it reports "No such file" when the
/// path has Arabic, Japanese or accented letters. The track files listed inside a descriptor are opened correctly. For such
/// a path this writes a short descriptor, named in plain ASCII, that lists the same files by full path; chdman then runs in
/// that folder and reads it by name. An NRG holds its own track list, so it is passed by its Windows short name when the
/// drive has one. A TOC that chdman would misread is rewritten the same way, see <see cref="TocSheet"/>. Sources
/// are never copied, renamed or changed, and other ASCII paths are passed as they are.
/// </summary>
internal sealed class ChdmanInputStage : IDisposable
{
    private const long MaxDescriptorBytes = 1024 * 1024;

    // chdman reads a descriptor line into 512 bytes; this leaves room for the rest of the line.
    private const int MaxTrackPathBytes = 440;

    private ChdmanInputStage(string directory, IReadOnlyList<string> arguments)
    {
        WorkingDirectory = directory;
        Arguments = arguments;
    }

    public string WorkingDirectory { get; }

    public IReadOnlyList<string> Arguments { get; }

    /// <summary>Returns null when the command needs no stage or the input cannot be described safely; chdman then reports as usual.</summary>
    public static ChdmanInputStage? TryCreate(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        int inputIndex = arguments.ToList().IndexOf("-i") + 1;
        if (arguments.Count == 0
            || !string.Equals(arguments[0], "createcd", StringComparison.OrdinalIgnoreCase)
            || inputIndex <= 0
            || inputIndex >= arguments.Count)
        {
            return null;
        }

        bool ascii = Ascii.IsValid(arguments[inputIndex]);
        if (ascii && !arguments[inputIndex].EndsWith(".toc", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? directory = null;
        try
        {
            string inputPath = Path.GetFullPath(arguments[inputIndex]);
            string extension = Path.GetExtension(inputPath).ToLowerInvariant();
            string? shortPath = extension == ".nrg" ? TryGetAsciiShortPath(inputPath) : null;
            bool misread = false;
            string? descriptor = extension switch
            {
                ".cue" => DescribeCue(inputPath),
                ".gdi" => DescribeGdi(inputPath),
                ".toc" => TocSheet.Rewrite(inputPath, reference => ResolveTrack(inputPath, reference) is string track ? DescribeTrackPath(track) : null, out misread),
                ".iso" => DescribeIso(inputPath),
                _ => null
            };

            if ((descriptor is null && shortPath is null) || (ascii && !misread))
            {
                return null;
            }

            directory = AppPaths.CombineProcessTemp("i" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);
            string name = shortPath ?? (extension is ".gdi" or ".toc" ? "input" + extension : "input.cue");
            if (descriptor is not null)
            {
                File.WriteAllText(Path.Combine(directory, name), descriptor, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            string[] staged = [.. arguments];
            staged[inputIndex] = name;
            Log.Information("chdman cannot read this input as it is; using {Name} instead. NonAsciiPath={NonAsciiPath}, Input={Input}", name, !ascii, inputPath);
            return new ChdmanInputStage(directory, staged);
        }
        catch (Exception ex) when (ex is IOException
                                  or UnauthorizedAccessException
                                  or ArgumentException
                                  or InvalidOperationException
                                  or NotSupportedException
                                  or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            Log.Warning(ex, "Could not prepare a temporary descriptor for chdman.");
            TryDelete(directory);
            return null;
        }
    }

    public void Dispose() => TryDelete(WorkingDirectory);

    private static string? DescribeCue(string cuePath)
    {
        if (new FileInfo(cuePath).Length > MaxDescriptorBytes)
        {
            return null;
        }

        var text = new StringBuilder();
        bool any = false;
        foreach (string line in File.ReadAllLines(cuePath, new UTF8Encoding(false, throwOnInvalidBytes: true)))
        {
            if (!CueSheetFileStatementReader.TryRead(line, requireFileType: true, out string reference, out bool isFile))
            {
                if (isFile)
                {
                    return null;
                }

                text.Append(line).Append("\r\n");
                continue;
            }

            string? track = ResolveTrack(cuePath, reference);
            if (track is null)
            {
                return null;
            }

            string type = line.TrimEnd()[(line.TrimEnd().LastIndexOfAny([' ', '\t', '"']) + 1)..];
            text.Append("FILE \"").Append(DescribeTrackPath(track)).Append("\" ").Append(type).Append("\r\n");
            any = true;
        }

        return any ? text.ToString() : null;
    }

    private static string? DescribeGdi(string gdiPath)
    {
        if (!GdiSheet.TryRead(gdiPath, out string[] lines, out List<GdiTrackLine> tracks))
        {
            return null;
        }

        foreach (GdiTrackLine track in tracks)
        {
            string? path = ResolveTrack(gdiPath, track.FileName);
            if (path is null)
            {
                return null;
            }

            lines[track.LineIndex] = track.Format(DescribeTrackPath(path));
        }

        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>The path as chdman can open it. One that is too long for a descriptor line is written by its Windows short name;
    /// without one it stays as it is, and chdman reports that it cannot open it.</summary>
    private static string DescribeTrackPath(string path)
    {
        string full = ConversionPathValidator.ToChdmanPath(path);
        return Encoding.UTF8.GetByteCount(full) <= MaxTrackPathBytes ? full : TryGetAsciiShortPath(full) ?? full;
    }

    private static string? TryGetAsciiShortPath(string path)
    {
        char[] buffer = new char[32768];
        uint length = GetShortPathName(path, buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length && Ascii.IsValid(buffer.AsSpan(0, (int)length))
            ? new string(buffer, 0, (int)length)
            : null;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetShortPathName(string longPath, [Out] char[] shortPath, uint bufferLength);

    // The same track type chdman gives a bare ISO of this size.
    private static string? DescribeIso(string isoPath)
    {
        long length = new FileInfo(isoPath).Length;
        string? type = length <= 0 ? null
            : length % 2048 == 0 ? "MODE1/2048"
            : length % 2336 == 0 && length % 2352 != 0 ? "MODE2/2336"
            : length % 2352 == 0 && length % 2336 != 0 ? "MODE2/2352"
            : null;

        return type is null ? null : $"FILE \"{DescribeTrackPath(isoPath)}\" BINARY\r\n  TRACK 01 {type}\r\n    INDEX 01 00:00:00\r\n";
    }

    // Only files in the descriptor's own folder or below it, the same rule the app applies before conversion.
    internal static string? ResolveTrack(string descriptorPath, string reference)
    {
        if (Path.IsPathRooted(reference))
        {
            return null;
        }

        string root = Path.GetDirectoryName(descriptorPath)!;
        string path = Path.GetFullPath(Path.Combine(root, reference));
        return path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && File.Exists(path)
            ? path
            : null;
    }

    private static void TryDelete(string? directory)
    {
        try
        {
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Could not delete the temporary chdman descriptor. Path={Path}", directory);
        }
    }
}
