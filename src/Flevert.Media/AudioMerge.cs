using System.Globalization;
using Flevert.Core;

namespace Flevert.Media;

/// <summary>
/// <c>Merge into one file</c> (docs/specs/media.md): the sound of every selected audio file, one after the other, into
/// <c>&lt;first name&gt; (merged).m4a</c> beside the first, AAC 192 kbit/s. All or nothing (ADR-0007): a file that cannot be
/// used fails the merge, naming it, and nothing is written.
/// </summary>
/// <remarks>
/// The order is when each was recorded (<c>creation_time</c>) if every file says, otherwise the order given, Explorer's
/// natural order of the names. Audio mostly keeps the names' order: recordings and chapters are numbered, and their
/// <c>creation_time</c> is often missing or the day they were exported. One file without it decides for all, since a mix
/// of the two would be an order nobody can foresee.
/// </remarks>
public sealed class AudioMerge : IBatchOperation
{
    internal const int MaxFiles = 50;

    internal const string NeedsTwoMessage = "Select at least two audio files to merge.";

    internal static readonly string TooManyFilesMessage = string.Create(CultureInfo.InvariantCulture,
        $"Flevert merges at most {MaxFiles} audio files at once: select fewer, then merge the results.");

    internal const string TooLongTogetherMessage = "Together these files are longer than 12 hours, more than Flevert merges: select fewer.";

    internal const string PathsTooLongMessage =
        "The names and folders of these files are too long together for Windows: select fewer, or move them to a folder with a shorter path.";

    internal const string MergeFailedMessage =
        "Flevert could not join these files: one may be damaged, or change its sound part way. Convert each to MP3, then merge those.";

    private const int Kbps = 192;

    /// <summary>The longest command line Windows starts a program with, in characters, the final null included (CreateProcess).</summary>
    private const int MaxCommandLine = 32_767;

    /// <summary>Room for the options <see cref="Ffmpeg"/> adds around the inputs and for the output's temporary name.</summary>
    private const int OtherArguments = 1_000;

    /// <summary>
    /// Before each input: a file whose rate or channels change part way (recordings put end to end) stops ffmpeg. By
    /// default it sets the whole filter up again there, the joining starts over, and sound was lost with no error.
    /// </summary>
    private static readonly string[] Decoding = ["-reinit_filter", "0"];

    private readonly Ffmpeg _ffmpeg;

    internal AudioMerge(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    public string Id => "audio.merge";

    public string MenuPath => "Merge into one file";

    public IReadOnlyCollection<string> Extensions => MediaJob.AudioExtensions;

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => [new AudioMerge(ffmpeg)];

    public async Task<string> RunAsync(IReadOnlyList<string> inputPaths, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        // These name no file: the selection is what is wrong, not one file in it.
        if (inputPaths.Count < 2)
            throw new BatchInputException(NeedsTwoMessage);
        if (inputPaths.Count > MaxFiles)
            throw new BatchInputException(TooManyFilesMessage);

        var recordings = new List<Recording>(inputPaths.Count);
        foreach (var input in inputPaths)
            recordings.Add(await ReadAsync(input, ct).ConfigureAwait(false));
        var total = TimeSpan.FromTicks(recordings.Sum(recording => recording.Info.Duration.Ticks));
        if (total > MediaInfo.MaxDuration)
            throw new BatchInputException(TooLongTogetherMessage);

        var ordered = InOrder(recordings);
        string[] inputs = [.. ordered.Select(recording => recording.Path)];
        string[] options =
        [
            "-filter_complex", Filter(ordered), "-map", "[out]", .. SharedMetadata(ordered), .. VideoEncoding.Aac(Kbps), "-movflags", "+faststart",
        ];
        var first = inputPaths[0];
        var desired = MediaJob.Beside(first, " (merged).m4a");
        if (CommandLineLength([_ffmpeg.FfmpegPath, .. inputs.SelectMany(input => (string[])[.. Decoding, .. Ffmpeg.InputOptions(input)]), .. options, desired]) + OtherArguments > MaxCommandLine)
            throw new BatchInputException(PathsTooLongMessage);

        MediaJob.RequireSpace(desired, MediaJob.Bytes(total, Kbps * 1000));
        // As for one file (AudioConvert.Sizes): a length ffprobe only estimates may be longer, as long as the bytes last.
        var bound = recordings.Sum(recording =>
            MediaJob.Bytes(TimeSpan.FromSeconds(Math.Max(recording.Info.Duration.TotalSeconds, recording.Bytes * 8.0 / 32_000)), Kbps * 1000));
        try
        {
            return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
                inputs, options, temp, "ipod", total, MediaJob.MaxOutputBytes(first, bound, desired), MediaJob.Percent(progress), token, decoding: Decoding),
                ct).ConfigureAwait(false);
        }
        catch (MediaException e) when (e.Message == MediaException.ToolFailedMessage)
        {
            // ffmpeg does not say which input it stopped on, and "this file" would be none of them.
            throw new MediaException(MergeFailedMessage, e.InnerException ?? e);
        }
    }

    private async Task<Recording> ReadAsync(string input, CancellationToken ct)
    {
        MediaInfo info;
        long bytes;
        try
        {
            info = await _ffmpeg.ProbeAsync(input, ct).ConfigureAwait(false);
        }
        catch (MediaException e)
        {
            throw BatchInputException.ForInput(input, e.Message, e);
        }

        try
        {
            bytes = new FileInfo(input).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw BatchInputException.ForInput(input, e.Message, e);
        }

        return info.MainAudio is { } audio
            ? new Recording(input, info, audio, bytes, Made(info, audio))
            : throw BatchInputException.ForInput(input, MediaException.NoSoundMessage);
    }

    // Ogg and Opus files keep their tags on the stream. 1904 and 1970 are what a recorder without a clock writes.
    private static DateTimeOffset? Made(MediaInfo info, AudioTrack audio) =>
        (info.Tags.TryGetValue("creation_time", out var text) || audio.Tags.TryGetValue("creation_time", out text))
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var made) && made.UtcDateTime.Year > 1970
            ? made
            : null;

    // OrderBy is stable: files made at the same time keep the order given.
    private static List<Recording> InOrder(List<Recording> recordings) =>
        recordings.TrueForAll(recording => recording.Made is not null) ? [.. recordings.OrderBy(recording => recording.Made)] : recordings;

    /// <summary>
    /// The first sound stream of each input, made alike (the <c>concat</c> filter takes only one rate and layout), then
    /// joined. A filter over inputs Flevert opened itself, never the concat demuxer, whose list could name any file.
    /// </summary>
    private static string Filter(List<Recording> recordings)
    {
        var alike = recordings.Select((recording, i) => string.Create(CultureInfo.InvariantCulture,
            $"[{i}:{recording.Audio.Index}]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a{i}];"));
        var labels = recordings.Select((_, i) => string.Create(CultureInfo.InvariantCulture, $"[a{i}]"));
        return string.Create(CultureInfo.InvariantCulture, $"{string.Concat(alike)}{string.Concat(labels)}concat=n={recordings.Count}:v=0:a=1[out]");
    }

    // Only what is true of the whole: the artist, album and language every file has. The first file's title and track
    // number would name the merged file after one part of it.
    private static IEnumerable<string> SharedMetadata(List<Recording> recordings)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in (string[])["artist", "album"])
        {
            if (Shared(recordings, recording => recording.Info.Tags.GetValueOrDefault(name) ?? recording.Audio.Tags.GetValueOrDefault(name)) is { } value)
                tags[name] = value;
        }

        var audio = recordings[0].Audio with
        {
            Language = Shared(recordings, recording => recording.Audio.Language),
            Tags = new Dictionary<string, string>(),
        };
        return MediaJob.MetadataOptions(recordings[0].Info with { Tags = tags }, [audio]);
    }

    private static string? Shared(List<Recording> recordings, Func<Recording, string?> value) =>
        value(recordings[0]) is { } first && recordings.TrueForAll(recording => value(recording) == first) ? first : null;

    // At most what .NET makes of the arguments: each in quotes after a space, its own quotes and the backslashes before them escaped.
    private static int CommandLineLength(IEnumerable<string> arguments) =>
        arguments.Sum(argument => argument.Length + 3
            + (argument.Contains('"', StringComparison.Ordinal) || argument.EndsWith('\\') ? argument.Count(c => c is '"' or '\\') : 0));

    /// <param name="Bytes">The size of the file.</param>
    /// <param name="Made">When it was recorded, if it says.</param>
    private sealed record Recording(string Path, MediaInfo Info, AudioTrack Audio, long Bytes, DateTimeOffset? Made);
}
