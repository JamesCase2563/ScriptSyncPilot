using System.Globalization;
using System.Text.RegularExpressions;

namespace ScriptSyncPilot.FunscriptEditor;

internal readonly record struct FilmstripDecodedFrameMetadata(
    double TimestampSeconds,
    long FrameIndex);

/// <summary>Parses verified decoder metadata emitted by FFmpeg showinfo.</summary>
internal static class FilmstripDecodedFrameMetadataParser
{
    private static readonly Regex ShowinfoFrameRecordPattern = new(
        @"^\[Parsed_showinfo_\d+ @ [^\]]+\][ \t]*n:[ \t]*(?<index>\d+)[ \t]+pts:[ \t]*[^ \t]+[ \t]+pts_time:(?<timestamp>-?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    public static FilmstripDecodedFrameMetadata? TryRead(string stderr)
    {
        var records = ReadAll(stderr);
        return records.Length == 0 ? null : records[0];
    }

    public static FilmstripDecodedFrameMetadata[] ReadAll(string stderr)
    {
        var records = new List<FilmstripDecodedFrameMetadata>();
        foreach (Match match in ShowinfoFrameRecordPattern.Matches(stderr))
        {
            if (!double.TryParse(match.Groups["timestamp"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var timestamp)
                || !double.IsFinite(timestamp) || timestamp < 0
                || !long.TryParse(match.Groups["index"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var frameIndex))
                continue;
            records.Add(new(timestamp, frameIndex));
        }
        return records.ToArray();
    }
}

internal static class FilmstripPresentation
{
    public const int Width = 130;
    public const int Height = 73;

    public static string GetFilter(string presentationMode) => presentationMode switch
    {
        "NoSbs" => "scale=130:73:flags=bilinear",
        "Left" => "crop=iw/2:ih:0:0,scale=130:73:flags=bilinear",
        "Right" => "crop=iw/2:ih:iw/2:0,scale=130:73:flags=bilinear",
        "Top" => "crop=iw:ih/2:0:0,scale=130:73:flags=bilinear",
        "Bottom" => "crop=iw:ih/2:0:ih/2,scale=130:73:flags=bilinear",
        _ => throw new ArgumentException("Unknown filmstrip presentation mode.", nameof(presentationMode)),
    };
}
