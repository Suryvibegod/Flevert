using System.Globalization;
using System.Text;
using System.Text.Json;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>
/// <c>Make volume even</c> (docs/specs/media.md): the sound at −16 LUFS, as podcasts are, with peaks under −1.5 dBTP, by
/// ffmpeg's <c>loudnorm</c> in two passes: one to measure the whole file, one to change it by what was measured.
/// </summary>
internal static class MediaNormalize
{
    internal const string MenuPath = "Make volume even";
    internal const string Suffix = " (even volume)";

    internal const string NoSoundMessage = "This video has no sound, so there is no volume to make even.";

    internal const string SilentMessage = "This file is silent, so there is no volume to make even.";

    internal const string TooShortMessage = "The sound in this file is too short or too quiet to measure, so its volume was left as it is.";

    internal const string AlreadyEvenMessage = "The volume of this file is already even.";

    internal const string NotMeasuredMessage =
        "Flevert could not measure the volume of this file: it may be damaged. Convert it to another type first, then try again.";

    internal static IEnumerable<IMenuOperation> ForVideo(Ffmpeg ffmpeg) => [new VideoNormalize(ffmpeg)];

    internal static IEnumerable<IMenuOperation> ForAudio(Ffmpeg ffmpeg) => [new AudioNormalize(ffmpeg)];

    /// <summary>The first pass, from 0 to 50 %: how loud <paramref name="audio"/> is.</summary>
    /// <exception cref="OperationSkippedException">Silent, too short to measure, or already even.</exception>
    internal static async Task<Loudness> MeasureAsync(
        Ffmpeg ffmpeg, string inputPath, MediaInfo info, AudioTrack audio, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        // Without the metadata ffmpeg would also log for the output: the log is bounded, and what matters is at its end.
        string[] options =
            ["-map", $"0:{audio.Index}", "-map_metadata", "-1", "-map_chapters", "-1", "-af", Loudness.Target + ":print_format=json"];
        var loudness = Loudness.Parse(
            await ffmpeg.MeasureAsync(inputPath, options, info.Duration, MediaJob.Percent(progress, 0, 0.5), ct).ConfigureAwait(false));
        return loudness.IsEven ? throw new OperationSkippedException(AlreadyEvenMessage) : loudness;
    }

    /// <summary>
    /// The second pass's <c>-af</c> and codec options. A codec's own filter (<see cref="AudioFormat.OpusChannels"/>) joins
    /// the one chain: ffmpeg takes only the last <c>-af</c>, which would drop the other.
    /// </summary>
    internal static string[] Encoding(Loudness loudness, IReadOnlyList<string> codec)
    {
        var chain = loudness.Filter;
        var options = new List<string>();
        for (var i = 0; i < codec.Count; i++)
        {
            if (codec[i] == "-af")
                chain += "," + codec[++i];
            else
                options.Add(codec[i]);
        }

        return ["-af", chain, .. options];
    }
}

/// <summary>What <c>loudnorm</c> measured (EBU R128), each within the range it takes back in the second pass.</summary>
/// <param name="Integrated">The loudness of the whole sound, in LUFS.</param>
/// <param name="TruePeak">In dBTP.</param>
/// <param name="Range">How much the loudness changes, in LU.</param>
/// <param name="Threshold">Below this, in LUFS, sound counted as a pause.</param>
/// <param name="Offset">What the first pass would miss the target by, in LU.</param>
internal sealed record Loudness(double Integrated, double TruePeak, double Range, double Threshold, double Offset)
{
    private const double TargetIntegrated = -16;
    private const double TargetPeak = -1.5;
    private const double TargetRange = 11;

    /// <summary>The filter and its target, in both passes: speech at −16 LUFS (slhck/ffmpeg-normalize's podcast level, MIT).</summary>
    internal const string Target = "loudnorm=I=-16:TP=-1.5:LRA=11";

    // Sound clipped all through measures above 0 LUFS (a full-scale square wave: 6), the most loudnorm can be told of.
    private const double TurnDown = 20;

    /// <summary>
    /// Within half a LU of the target, with its peaks and its range under the limits: encoding it again would only lose
    /// quality, so it is skipped. Half a LU is less than anyone hears.
    /// </summary>
    public bool IsEven => Math.Abs(Integrated - TargetIntegrated) <= 0.5 && TruePeak <= TargetPeak && Range <= TargetRange;

    /// <summary>
    /// The second pass's filters. <c>linear</c> turns the whole sound up or down by one amount when its peaks and range
    /// allow it; otherwise loudnorm evens it out over time. Then 48 kHz: loudnorm itself puts out 192 kHz.
    /// </summary>
    public string Filter
    {
        get
        {
            var down = Integrated > 0 ? TurnDown : 0;
            return string.Create(CultureInfo.InvariantCulture,
                $"{(down > 0 ? "volume=-20dB," : "")}{Target}:measured_I={Integrated - down:0.##}:measured_TP={TruePeak - down:0.##}:measured_LRA={Range:0.##}:measured_thresh={Threshold - down:0.##}:offset={Offset:0.##}:linear=true,aresample=48000");
        }
    }

    /// <summary>
    /// Reads the JSON block <c>loudnorm</c> ends ffmpeg's log with: the last one, since a title may hold another. Only
    /// plain numbers within loudnorm's ranges come out, so nothing a file puts in the log can reach the next command.
    /// </summary>
    /// <exception cref="OperationSkippedException">No sound loud or long enough to measure.</exception>
    /// <exception cref="MediaException">No such block, or not such numbers.</exception>
    public static Loudness Parse(string log)
    {
        // ExternalTool keeps the first megabyte of a log, and the block is at its end: what a cut log ends with is the
        // file's own text or the decoder's complaints.
        if (Encoding.UTF8.GetByteCount(log) >= ExternalTool.MaxCapturedBytes)
            throw NotMeasured();
        var end = log.LastIndexOf('}');
        var start = end < 0 ? -1 : log.LastIndexOf('{', end);
        if (start < 0)
            throw NotMeasured();
        try
        {
            using var json = JsonDocument.Parse(log.AsMemory(start, end - start + 1), new JsonDocumentOptions { MaxDepth = 2 });
            var block = json.RootElement;
            if (Text(block, "input_i") == "-inf")
            {
                throw new OperationSkippedException(
                    Text(block, "input_tp") == "-inf" ? MediaNormalize.SilentMessage : MediaNormalize.TooShortMessage);
            }

            return new Loudness(
                Number(block, "input_i", -99, TurnDown), Number(block, "input_tp", -99 + TurnDown, 99), Number(block, "input_lra", 0, 99),
                Number(block, "input_thresh", -99, TurnDown), Number(block, "target_offset", -99, 99));
        }
        catch (JsonException e)
        {
            throw NotMeasured(e);
        }
    }

    private static string? Text(JsonElement block, string name) =>
        block.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double Number(JsonElement block, string name, double min, double max) =>
        double.TryParse(Text(block, name), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
        && double.IsFinite(number) && number >= min && number <= max
            ? number
            : throw NotMeasured();

    private static MediaException NotMeasured(Exception? inner = null) =>
        inner is null ? new MediaException(MediaNormalize.NotMeasuredMessage) : new MediaException(MediaNormalize.NotMeasuredMessage, inner);
}

/// <summary>
/// <c>Make volume even</c> for a video: writes <c>&lt;name&gt; (even volume).&lt;ext&gt;</c> beside it, in the same
/// container, its picture copied as it is and its first sound track encoded again for what that container's players read.
/// </summary>
internal sealed class VideoNormalize : IOperation, IMenuPlacement
{
    private const int SoundBitsPerSecond = 192_000;

    private static readonly string[] Aac = VideoEncoding.Aac(192);

    // For each source type the same container, its options, and a sound codec its players read.
    private static readonly Dictionary<string, (string Muxer, string[] Options, string[] Sound)> Containers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = ("mp4", ["-movflags", "+faststart"], Aac),
        [".m4v"] = ("mp4", ["-movflags", "+faststart"], Aac),
        [".mov"] = ("mov", ["-movflags", "+faststart"], Aac),
        [".3gp"] = ("3gp", [], Aac),
        [".mkv"] = ("matroska", [], Aac),
        [".webm"] = ("webm", [], ["-c:a", "libopus", "-b:a", "128k", .. AudioFormat.OpusChannels]),
        // AAC in AVI plays in few players; MP3 in all.
        [".avi"] = ("avi", [], ["-c:a", "libmp3lame", "-b:a", "192k"]),
        // Windows Media Audio takes two channels, and ffmpeg does not remix for it.
        [".wmv"] = ("asf", [], ["-c:a", "wmav2", "-b:a", "192k", "-af", "aformat=channel_layouts=mono|stereo"]),
        // AVCHD and Blu-ray write MPEG-TS in 192-byte packets.
        [".mts"] = ("mpegts", ["-mpegts_m2ts_mode", "1"], Aac),
        [".m2ts"] = ("mpegts", ["-mpegts_m2ts_mode", "1"], Aac),
    };

    private readonly Ffmpeg _ffmpeg;

    internal VideoNormalize(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    public string Id => "video.normalize";

    public string MenuPath => MediaNormalize.MenuPath;

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions => MediaJob.VideoExtensions;

    // The picture is only copied, the sound is light work: the disk is what several at once would wait for.
    public int MaxParallel => 2;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var video = info.Video ?? throw new MediaException(MediaException.NoVideoMessage);
        var extension = Path.GetExtension(inputPath);
        if (!Containers.TryGetValue(extension, out var container))
            throw new MediaException(MediaException.UnreadableMessage);
        if (info.MainAudio is not { } sound)
            throw new OperationSkippedException(MediaNormalize.NoSoundMessage);
        var estimate = new FileInfo(inputPath).Length + MediaJob.Bytes(info.Duration, SoundBitsPerSecond);
        var desired = MediaJob.Beside(inputPath, MediaNormalize.Suffix + extension);
        MediaJob.RequireSpace(desired, estimate);
        var loudness = await MediaNormalize.MeasureAsync(_ffmpeg, inputPath, info, sound, progress, ct).ConfigureAwait(false);
        var audio = VideoEncoding.FirstAudio(info);
        string[] options =
        [
            .. VideoEncoding.Maps(info, audio), .. MediaJob.MetadataOptions(info, audio), "-c:v", "copy",
            // Where a camcorder keeps the place it filmed (VideoStripMetadata.DropsSei): no output carries it.
            .. VideoStripMetadata.DropsSei(inputPath, extension, video) ? (string[])["-bsf:v", "filter_units=remove_types=6"] : [],
            .. MediaNormalize.Encoding(loudness, container.Sound), .. container.Options,
        ];
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
            inputPath, options, temp, container.Muxer, info.Duration, MediaJob.MaxOutputBytes(inputPath, estimate, desired),
            MediaJob.Percent(progress, 0.5, 1), token), ct).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>Make volume even</c> for a recording: writes <c>&lt;name&gt; (even volume).&lt;ext&gt;</c> beside it, of the same type
/// when Flevert writes it (<see cref="AudioFormat"/>), otherwise (AAC, WMA, AIFF) as M4A, which every phone and PC plays.
/// Always 48 kHz, with the file's own tags but none that say where it was recorded.
/// </summary>
internal sealed class AudioNormalize : IOperation
{
    private readonly Ffmpeg _ffmpeg;

    internal AudioNormalize(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    public string Id => "audio.normalize";

    public string MenuPath => MediaNormalize.MenuPath;

    public IReadOnlyCollection<string> Extensions => MediaJob.AudioExtensions;

    public int MaxParallel => Environment.ProcessorCount;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var sound = info.MainAudio ?? throw new MediaException(MediaException.NoSoundMessage);
        var format = AudioFormat.All.FirstOrDefault(f => f.Extension.Equals(Path.GetExtension(inputPath), StringComparison.OrdinalIgnoreCase))
            ?? AudioFormat.M4a;
        // As it will be: changed sound at 48 kHz, so M4A must not copy AAC that is already there.
        var changed = sound with { Codec = "", SampleRate = 48_000 };
        var (needed, bound) = AudioConvert.Sizes(format, changed, info.Duration, new FileInfo(inputPath).Length);
        // loudnorm works in floating point, of which FLAC keeps 24 bits: up to three times 16-bit FLAC.
        var depth = format == AudioFormat.Flac ? 3 : 1;
        var desired = MediaJob.Beside(inputPath, MediaNormalize.Suffix + format.Extension);
        MediaJob.RequireSpace(desired, needed * depth);
        var loudness = await MediaNormalize.MeasureAsync(_ffmpeg, inputPath, info, sound, progress, ct).ConfigureAwait(false);
        string[] options =
        [
            "-map", $"0:{sound.Index}", .. MediaJob.MetadataOptions(info, [sound]), .. MediaNormalize.Encoding(loudness, format.Codec(changed)),
        ];
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
            inputPath, options, temp, format.Muxer, info.Duration, MediaJob.MaxOutputBytes(inputPath, bound * depth, desired),
            MediaJob.Percent(progress, 0.5, 1), token), ct).ConfigureAwait(false);
    }
}
