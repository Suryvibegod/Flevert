using System.Globalization;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>The part of a file <c>Trim</c> keeps: from <paramref name="Start"/> up to <paramref name="End"/>, inside the file.</summary>
public sealed record TrimRange(TimeSpan Start, TimeSpan End);

/// <summary>
/// What every Trim entry does (docs/specs/media.md, "Trim"): cuts exactly where asked by encoding the part again, since a
/// cut without encoding can only start at a key frame, a second or more away.
/// </summary>
internal static class MediaTrim
{
    internal const string OutsideMessage =
        "The part to keep is not inside this file: choose a start before the end, and an end no later than the end of the file.";

    private static readonly int[] PresetSeconds = [30, 60];

    /// <summary>How far <see cref="Lead"/> goes back.</summary>
    private static readonly TimeSpan MaxLead = TimeSpan.FromSeconds(10);

    internal static IEnumerable<IMenuOperation> ForVideo(Ffmpeg ffmpeg) =>
        [.. PresetSeconds.Select(seconds => new VideoTrimFirst(seconds, ffmpeg)), .. MediaTrimAsk.ForVideo(ffmpeg)];

    internal static IEnumerable<IMenuOperation> ForAudio(Ffmpeg ffmpeg) =>
        [.. PresetSeconds.Select(seconds => new AudioTrimFirst(seconds, ffmpeg)), .. MediaTrimAsk.ForAudio(ffmpeg)];

    /// <summary>
    /// Writes the part <paramref name="choose"/> names as <c>&lt;name&gt; (trimmed)</c> beside the file and returns its
    /// path. <paramref name="choose"/> is called once, with what ffprobe read, before anything is written.
    /// </summary>
    internal static async Task<string> RunAsync(
        Ffmpeg ffmpeg, string inputPath, bool isVideo, Func<MediaInfo, CancellationToken, Task<TrimRange>> choose,
        IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        // Before asking: a file there is nothing to cut from must not open a window first.
        if (isVideo && info.Video is null)
            throw new MediaException(MediaException.NoVideoMessage);
        if (!isVideo && info.MainAudio is null)
            throw new MediaException(MediaException.NoSoundMessage);
        if (!isVideo)
            info = await WithRealLengthAsync(ffmpeg, inputPath, info, ct).ConfigureAwait(false);

        var range = await choose(info, ct).ConfigureAwait(false);
        // Checked here too, whoever chose it: these are the only numbers from outside that reach ffmpeg.
        if (range.Start < TimeSpan.Zero || range.Start >= range.End || range.End > info.Duration)
            throw new MediaException(OutsideMessage);
        // From here on the part is the file: its length sets the space asked for, the timeout and the progress.
        var part = info with { Duration = range.End - range.Start };
        return isVideo
            ? await VideoAsync(ffmpeg, inputPath, part, range.Start, progress, ct).ConfigureAwait(false)
            : await AudioAsync(ffmpeg, inputPath, part, range.Start, progress, ct).ConfigureAwait(false);
    }

    // As VideoConvert writes its MP4: upright, SDR, the first sound stream, no GPS.
    private static async Task<string> VideoAsync(
        Ffmpeg ffmpeg, string inputPath, MediaInfo part, TimeSpan start, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var video = part.Video!;
        var format = VideoFormat.Mp4;
        var audio = VideoEncoding.FirstAudio(part);
        var size = VideoEncoding.OutputSize(video);
        var estimate = VideoEncoding.EstimateBytes(part, size, 192, audio.Count);
        var desired = MediaJob.Beside(inputPath, " (trimmed)" + format.Extension);
        MediaJob.RequireSpace(desired, estimate);
        var lead = Lead(inputPath, start);
        string[] options =
        [
            .. lead > TimeSpan.Zero ? (string[])["-ss", Seconds(lead)] : [], .. VideoEncoding.Maps(part, audio), .. MediaJob.MetadataOptions(part, audio),
            .. VideoEncoding.Filters(video, size), .. VideoEncoding.FrameTimes, .. format.Codecs, .. VideoEncoding.EncoderThreadsFor(video),
        ];
        // No boundTime: -t before the input already stops it at the part's end.
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => ffmpeg.EncodeAsync(
            inputPath, options, temp, format.Muxer, part.Duration, MediaJob.MaxOutputBytes(inputPath, estimate, desired), MediaJob.Percent(progress), token,
            VideoEncoding.Slowness(video), [.. VideoEncoding.DecoderThreadsFor(video), .. Cut(start - lead, part.Duration + lead)]), ct).ConfigureAwait(false);
    }

    private static async Task<string> AudioAsync(
        Ffmpeg ffmpeg, string inputPath, MediaInfo part, TimeSpan start, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var audio = part.MainAudio!;
        var format = FormatFor(Path.GetExtension(inputPath));
        // The M4A format copies AAC as it is, whose frames of 21 ms would move the cut: named as no codec, it is encoded.
        var source = audio with { Codec = "" };
        var estimate = MediaJob.Bytes(part.Duration, format.BitsPerSecond(source));
        var desired = MediaJob.Beside(inputPath, " (trimmed)" + format.Extension);
        MediaJob.RequireSpace(desired, estimate);
        string[] options = ["-map", $"0:{audio.Index}", .. MediaJob.MetadataOptions(part, [audio]), .. format.Codec(source)];
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => ffmpeg.EncodeAsync(
            inputPath, options, temp, format.Muxer, part.Duration, MediaJob.MaxOutputBytes(inputPath, estimate, desired), MediaJob.Percent(progress), token,
            decoding: Cut(start, part.Duration)), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The type a trimmed recording is written in: its own, or for a type Flevert does not write the nearest that plays
    /// everywhere. AIFF holds plain samples, so it becomes WAV and loses nothing; raw AAC and WMA are already compressed
    /// and become M4A.
    /// </summary>
    internal static AudioFormat FormatFor(string extension) =>
        AudioFormat.All.FirstOrDefault(format => format.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))
        ?? (extension.StartsWith(".aif", StringComparison.OrdinalIgnoreCase) ? AudioFormat.Wav : AudioFormat.M4a);

    // Before the input: ffmpeg jumps to the key frame before the start, then decodes and drops up to the start itself.
    private static string[] Cut(TimeSpan start, TimeSpan length) => ["-ss", Seconds(start), "-t", Seconds(length)];

    /// <summary>
    /// How much earlier to start reading a camcorder's MTS, to be dropped again after decoding. MPEG-TS has no index, so
    /// ffmpeg jumps to the time itself rather than to a key frame, and the pictures up to the next key frame were lost: 10
    /// of 50 frames with one every 2.4 s (2026-12-14). Ten seconds holds a key frame in any camera's recording.
    /// </summary>
    private static TimeSpan Lead(string inputPath, TimeSpan start) =>
        Path.GetExtension(inputPath).ToLowerInvariant() is not (".mts" or ".m2ts") ? TimeSpan.Zero
        : start < MaxLead ? start : MaxLead;

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>
    /// ffprobe only guesses the length of a raw AAC and of an MP3 without a VBR header (5 minutes read as 30 s), and a
    /// wrong length would skip a preset or refuse a good end: those two are read through once, without decoding.
    /// </summary>
    private static async Task<MediaInfo> WithRealLengthAsync(Ffmpeg ffmpeg, string inputPath, MediaInfo info, CancellationToken ct)
    {
        if (info.MainAudio!.Codec is not ("aac" or "mp3") || Path.GetExtension(inputPath).ToLowerInvariant() is not (".aac" or ".mp3"))
            return info;
        var length = await ffmpeg.EncodeAsync(inputPath, ["-map", $"0:{info.MainAudio.Index}", "-c", "copy"], null, "null", info.Duration, 0, null, ct)
            .ConfigureAwait(false);
        if (length > MediaInfo.MaxDuration)
            throw new MediaException(MediaException.TooLongMessage);
        return length > TimeSpan.Zero ? info with { Duration = length } : info;
    }

    /// <summary>The first <paramref name="seconds"/> of a file, or a skip when it has no more than that.</summary>
    internal static Func<MediaInfo, CancellationToken, Task<TrimRange>> First(int seconds) => (info, _) =>
    {
        var keep = TimeSpan.FromSeconds(seconds);
        // A 30 s MP3 is 30.04 s long, as its frames are whole: cutting that off helps nobody.
        if (info.Duration <= keep + TimeSpan.FromSeconds(0.1))
        {
            throw new OperationSkippedException(string.Create(CultureInfo.InvariantCulture,
                $"This file is not longer than {seconds} seconds, so there is nothing to trim."));
        }

        return Task.FromResult(new TrimRange(TimeSpan.Zero, keep));
    };
}

/// <summary><c>Trim &gt; Keep the first 30 s</c> (and 60 s) for a video: writes <c>&lt;name&gt; (trimmed).mp4</c> beside it.</summary>
public sealed class VideoTrimFirst : IOperation, IMenuPlacement
{
    private readonly int _seconds;
    private readonly Ffmpeg _ffmpeg;

    internal VideoTrimFirst(int seconds, Ffmpeg ffmpeg)
    {
        _seconds = seconds;
        _ffmpeg = ffmpeg;
        Id = string.Create(CultureInfo.InvariantCulture, $"video.trim-{seconds}");
        MenuPath = string.Create(CultureInfo.InvariantCulture, $"Trim/Keep the first {seconds} s");
    }

    public string Id { get; }

    public string MenuPath { get; }

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions => MediaJob.VideoExtensions;

    // The encoder already uses every core.
    public int MaxParallel => 1;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct) =>
        MediaTrim.RunAsync(_ffmpeg, inputPath, isVideo: true, MediaTrim.First(_seconds), progress, ct);
}

/// <summary>
/// <c>Trim &gt; Keep the first 30 s</c> (and 60 s) for a recording: writes <c>&lt;name&gt; (trimmed)</c> beside it, in its
/// own type where Flevert writes it (<see cref="MediaTrim.FormatFor"/>).
/// </summary>
public sealed class AudioTrimFirst : IOperation
{
    private readonly int _seconds;
    private readonly Ffmpeg _ffmpeg;

    internal AudioTrimFirst(int seconds, Ffmpeg ffmpeg)
    {
        _seconds = seconds;
        _ffmpeg = ffmpeg;
        Id = string.Create(CultureInfo.InvariantCulture, $"audio.trim-{seconds}");
        MenuPath = string.Create(CultureInfo.InvariantCulture, $"Trim/Keep the first {seconds} s");
    }

    public string Id { get; }

    public string MenuPath { get; }

    public IReadOnlyCollection<string> Extensions => MediaJob.AudioExtensions;

    // Sound alone is light work for one core, as for AudioConvert.
    public int MaxParallel => Environment.ProcessorCount;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct) =>
        MediaTrim.RunAsync(_ffmpeg, inputPath, isVideo: false, MediaTrim.First(_seconds), progress, ct);
}
