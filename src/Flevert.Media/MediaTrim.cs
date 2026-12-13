using Flevert.Core;

namespace Flevert.Media;

/// <summary>The part of a file <c>Trim</c> keeps: from <paramref name="Start"/> up to <paramref name="End"/>, inside the file.</summary>
public sealed record TrimRange(TimeSpan Start, TimeSpan End);

internal static class MediaTrim
{
    internal static IEnumerable<IMenuOperation> ForVideo(Ffmpeg ffmpeg) => [.. MediaTrimAsk.ForVideo(ffmpeg)];

    internal static IEnumerable<IMenuOperation> ForAudio(Ffmpeg ffmpeg) => [.. MediaTrimAsk.ForAudio(ffmpeg)];

    /// <summary>
    /// Writes the part <paramref name="choose"/> names as <c>&lt;name&gt; (trimmed)</c> beside the file and returns its
    /// path. <paramref name="choose"/> is called once, with what ffprobe read, before anything is written.
    /// </summary>
    internal static Task<string> RunAsync(
        Ffmpeg ffmpeg, string inputPath, bool isVideo, Func<MediaInfo, CancellationToken, Task<TrimRange>> choose,
        IProgress<FileProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
}
