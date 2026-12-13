using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Flevert.Core;

namespace Flevert.Media;

/// <summary>
/// <c>Cut silence at start and end</c>: writes <c>&lt;name&gt; (trimmed).&lt;ext&gt;</c> beside the recording, without the
/// quiet before its first sound and after its last one; pauses in between stay. Of the same type as the file when Flevert
/// writes it (<see cref="AudioFormat"/>: MP3, M4A, WAV, FLAC, OGG, Opus); AAC, WMA and AIFF become <c>.m4a</c>.
/// Two passes: <c>silencedetect</c> finds the silence, then <c>-ss</c>/<c>-t</c> cut it. Never <c>areverse</c>, which
/// holds the whole recording in memory.
/// </summary>
public sealed partial class AudioTrimSilence : IOperation
{
    internal const string NothingToCutMessage = "This recording has no silence at its start or end to cut.";

    internal const string OnlySilenceMessage = "This recording is silent from start to end, so nothing was cut.";

    internal const string NotMeasuredMessage =
        "Flevert could not tell for sure where the sound of this recording starts and ends, so nothing was cut: it may be damaged, or have too many pauses. Use Trim to cut it yourself.";

    /// <summary>The shortest quiet that counts, and how much is left on each side so no word starts or ends abruptly.</summary>
    private const double MinSilence = 0.5;
    private const double Margin = 0.1;

    /// <summary>
    /// Silence added after the recording while it is measured, longer than <see cref="MinSilence"/>: the log then always
    /// ends with a silence that reaches the end, which also says how long the sound really is (ffprobe only estimates it
    /// for a raw AAC or an MP3 without a VBR header).
    /// </summary>
    private const double Padding = 1;

    // How close to 0 the first silence must start: a click before it is sound, and stays.
    private const double Touching = 0.001;

    private readonly Ffmpeg _ffmpeg;

    internal AudioTrimSilence(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => [new AudioTrimSilence(ffmpeg)];

    public string Id => "audio.trim-silence";

    public string MenuPath => "Cut silence at start and end";

    public IReadOnlyCollection<string> Extensions => MediaJob.AudioExtensions;

    // Light work for one core, as AudioConvert.
    public int MaxParallel => Environment.ProcessorCount;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var audio = info.MainAudio ?? throw new MediaException(MediaException.NoSoundMessage);
        var format = AudioFormat.All.FirstOrDefault(f => f.Extension.Equals(Path.GetExtension(inputPath), StringComparison.OrdinalIgnoreCase)) ?? AudioFormat.M4a;
        var codec = Codec(format, audio);
        var copied = codec.Contains("copy");
        // A WMA's first sound is stamped 0.09 s: counted from there in both passes. A copy has no filters, and libopus
        // needs its own; the files they start from begin at 0.
        string[] fromZero = copied || codec.Contains("-af") ? [] : ["asetpts=PTS-STARTPTS"];
        string[] measure = [.. fromZero, Number($"apad=pad_dur={Padding}"), Number($"silencedetect=n=-50dB:d={MinSilence}")];
        var log = await _ffmpeg.MeasureAsync(inputPath, ["-map", $"0:{audio.Index}", "-map_metadata", "-1", "-af", string.Join(',', measure)],
            info.Duration, MediaJob.Percent(progress, 0, 0.5), ct).ConfigureAwait(false);
        var sound = FindSound(log);

        var start = Math.Max(0, sound.Start - Margin);
        // AAC is copied packet by packet, and the first one kept only sounds right after the one before it: two more
        // packets of quiet (of 2048 samples at most, HE-AAC).
        if (copied)
            start = Math.Max(0, start - (2 * 2048.0 / (audio.SampleRate > 0 ? audio.SampleRate : 8_000)));
        // No -t when the end stays, so nothing there can be lost.
        double? end = sound.Length - sound.End >= MinSilence ? sound.End + Margin : null;
        if (start == 0 && end is null)
            throw new OperationSkippedException(NothingToCutMessage);

        var kept = TimeSpan.FromSeconds((end ?? sound.Length) - start);
        var needed = Math.Max(MediaJob.Bytes(kept, format.BitsPerSecond(audio)), format == AudioFormat.Wav ? MediaJob.Bytes(kept, audio.BitRate ?? 0) : 0);
        var desired = MediaJob.Beside(inputPath, " (trimmed)" + format.Extension);
        MediaJob.RequireSpace(desired, needed);
        string[] options =
        [
            "-map", $"0:{audio.Index}", .. MediaJob.MetadataOptions(info, [audio]), .. fromZero.Length > 0 ? ["-af", .. fromZero] : (string[])[], .. codec,
            .. start > 0 ? ["-ss", Number($"{start:0.######}")] : (string[])[],
            .. end is { } to ? ["-t", Number($"{to - start:0.######}")] : (string[])[],
        ];
        // The whole recording is decoded, whatever is kept of it: its length, for the timeout.
        var length = TimeSpan.FromSeconds(Math.Max(sound.Length, info.Duration.TotalSeconds));
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
            inputPath, options, temp, format.Muxer, length, MediaJob.MaxOutputBytes(inputPath, needed, desired), MediaJob.Percent(progress, 0.5, 1), token),
            ct).ConfigureAwait(false);
    }

    // As AudioConvert writes the type, except a WAV of more than 16 bits: only its silence goes, not its depth.
    private static string[] Codec(AudioFormat format, AudioTrack audio) =>
        format == AudioFormat.Wav && audio.Codec is "pcm_s24le" or "pcm_s32le" or "pcm_f32le" or "pcm_f64le"
            ? ["-c:a", audio.Codec, "-rf64", "auto"]
            : format.Codec(audio);

    /// <summary>Where the sound is, in seconds: its first and last moment above the threshold, and the recording's length.</summary>
    internal readonly record struct Sound(double Start, double End, double Length);

    /// <summary>
    /// Reads where the sound starts and ends from <c>silencedetect</c>'s lines. Strictly: only whole lines of its own form
    /// count (ffmpeg indents every line of a title, so a file cannot write one), each silence must follow the one before,
    /// and the last must hold the <see cref="Padding"/>. Anything else, such as a log <see cref="ExternalTool"/> kept only
    /// the beginning of (over 6 000 pauses), means the end is not known, and cutting there could lose sound.
    /// </summary>
    /// <exception cref="MediaException">The log does not say for sure.</exception>
    /// <exception cref="OperationSkippedException">There is nothing but silence.</exception>
    internal static Sound FindSound(string log)
    {
        if (Encoding.UTF8.GetByteCount(log) >= ExternalTool.MaxCapturedBytes)
            throw new MediaException(NotMeasuredMessage);
        (double Start, double End)? first = null;
        var last = (Start: 0.0, End: 0.0);
        double? open = null;
        foreach (var line in log.Split('\n'))
        {
            if (StartLine().Match(line) is { Success: true } started)
            {
                if (open is not null || Seconds(started) is not { } start || start < last.End)
                    throw new MediaException(NotMeasuredMessage);
                open = start;
            }
            else if (EndLine().Match(line) is { Success: true } ended)
            {
                if (open is not { } start || Seconds(ended) is not { } end || end < start)
                    throw new MediaException(NotMeasuredMessage);
                last = (start, end);
                first ??= last;
                open = null;
            }
        }

        if (first is not { } opening || open is not null || last.End - last.Start < Padding - 0.01)
            throw new MediaException(NotMeasuredMessage);
        var silentFromStart = opening.Start <= Touching;
        if (silentFromStart && opening == last)
            throw new OperationSkippedException(OnlySilenceMessage);
        return new Sound(silentFromStart ? opening.End : 0, last.Start, last.End - Padding);
    }

    // A start can be a hair below zero (the encoder's delay); never a number past what a double holds.
    private static double? Seconds(Match line) =>
        double.TryParse(line.Groups[1].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && double.IsFinite(seconds)
            ? Math.Max(0, seconds)
            : null;

    private static string Number(FormattableString text) => FormattableString.Invariant(text);

    [GeneratedRegex(@"^\[Parsed_silencedetect_[0-9]+ @ (?:0x)?[0-9a-f]+\] silence_start: (-?[0-9.]+(?:e[-+]?[0-9]+)?)\r?\z", RegexOptions.CultureInvariant)]
    private static partial Regex StartLine();

    [GeneratedRegex(@"^\[Parsed_silencedetect_[0-9]+ @ (?:0x)?[0-9a-f]+\] silence_end: (-?[0-9.]+(?:e[-+]?[0-9]+)?) \| silence_duration: [0-9.]+(?:e[-+]?[0-9]+)?\r?\z", RegexOptions.CultureInvariant)]
    private static partial Regex EndLine();
}
