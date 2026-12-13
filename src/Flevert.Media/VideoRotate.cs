using System.Globalization;
using System.Text.RegularExpressions;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>
/// <c>Rotate &gt; Right 90°</c> (and Left 90°, 180°): writes <c>&lt;name&gt; (rotated).&lt;ext&gt;</c> beside the video,
/// turned from how it is shown now. MP4, MOV, M4V and 3GP say in the file how far a player turns the picture, so only
/// that number changes: the picture and the sound are copied as they are, as fast as copying the file, nothing lost. The
/// other types are encoded again with the picture itself turned, as <c>&lt;name&gt; (rotated).mp4</c>. Either way only the
/// picture, the first sound stream and the tags Flevert keeps are written: where it was filmed (GPS), subtitles, data
/// streams (an iPhone's timed metadata) and other video or sound streams are dropped.
/// </summary>
internal sealed partial class VideoRotate : IOperation, IMenuPlacement
{
    // The muxer of each type that is copied: the same container as the input.
    private static readonly Dictionary<string, string> CopyMuxers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "mp4",
        [".m4v"] = "mp4",
        [".mov"] = "mov",
        [".3gp"] = "3gp",
    };

    private readonly Ffmpeg _ffmpeg;
    private readonly int _counterclockwise;
    private readonly string _filter;

    private VideoRotate(string id, string label, int counterclockwise, string filter, Ffmpeg ffmpeg)
    {
        _ffmpeg = ffmpeg;
        _counterclockwise = counterclockwise;
        _filter = filter;
        Id = id;
        MenuPath = $"Rotate/{label}";
    }

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) =>
    [
        new VideoRotate("video.rotate-right", "Right 90°", -90, "transpose=clock", ffmpeg),
        new VideoRotate("video.rotate-left", "Left 90°", 90, "transpose=cclock", ffmpeg),
        new VideoRotate("video.rotate-180", "180°", 180, "hflip,vflip", ffmpeg),
    ];

    public string Id { get; }

    public string MenuPath { get; }

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions => MediaJob.VideoExtensions;

    // The types that are encoded again already use every core.
    public int MaxParallel => 1;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var video = info.Video ?? throw new MediaException(MediaException.NoVideoMessage);
        var audio = VideoEncoding.FirstAudio(info);
        string[] streams = [.. VideoEncoding.Maps(info, audio), .. MediaJob.MetadataOptions(info, audio)];
        var extension = Path.GetExtension(inputPath);
        return CopyMuxers.TryGetValue(extension, out var muxer)
            ? await CopyAsync(inputPath, extension, muxer, info, video, streams, progress, ct).ConfigureAwait(false)
            : await EncodeAsync(inputPath, info, video, audio.Count, streams, progress, ct).ConfigureAwait(false);
    }

    private async Task<string> CopyAsync(
        string inputPath, string extension, string muxer, MediaInfo info, VideoTrack video, string[] streams, IProgress<FileProgress>? progress,
        CancellationToken ct)
    {
        var shown = Shown(video.Rotation, await IsMirroredAsync(inputPath, video, ct).ConfigureAwait(false), _counterclockwise);
        var inputBytes = new FileInfo(inputPath).Length;
        // Where a camcorder keeps the place it filmed (VideoStripMetadata.DropsSei): no output carries it.
        string[] place = VideoStripMetadata.DropsSei(inputPath, extension, video) ? ["-bsf:v", "filter_units=remove_types=6"] : [];
        var desired = MediaJob.Beside(inputPath, " (rotated)" + extension);
        MediaJob.RequireSpace(desired, inputBytes);
        // The same streams in the same container: never much more than the input.
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
            inputPath, [.. streams, "-c", "copy", .. place], temp, muxer, info.Duration,
            MediaJob.WithinFreeSpace((inputBytes * 105 / 100) + (10 * 1_000_000), desired), MediaJob.Percent(progress), token, decoding: shown), ct)
            .ConfigureAwait(false);
    }

    private async Task<string> EncodeAsync(
        string inputPath, MediaInfo info, VideoTrack video, int audioStreams, string[] streams, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var mp4 = VideoFormat.Mp4;
        var size = VideoEncoding.OutputSize(video);
        var estimate = VideoEncoding.EstimateBytes(info, size, 192, audioStreams);
        var desired = MediaJob.Beside(inputPath, " (rotated)" + mp4.Extension);
        MediaJob.RequireSpace(desired, estimate);
        // ffmpeg first turns the picture as the file says, so this turn too starts from how it is shown.
        var filters = VideoEncoding.Filters(video, size);
        filters[^1] += "," + _filter;
        string[] options = [.. streams, .. filters, .. VideoEncoding.FrameTimes, .. mp4.Codecs, .. VideoEncoding.EncoderThreadsFor(video)];
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
            inputPath, options, temp, mp4.Muxer, info.Duration, MediaJob.MaxOutputBytes(inputPath, estimate, desired), MediaJob.Percent(progress), token,
            VideoEncoding.Slowness(video, mp4.Slowness), VideoEncoding.DecoderThreadsFor(video), boundTime: true), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The input options that replace how the file says it is shown. ffprobe's angle (<see cref="VideoTrack.Rotation"/>)
    /// and <c>-display_rotation</c> both count counterclockwise. A mirrored picture is turned first and mirrored after
    /// (<c>-display_hflip</c>), so there a turn counts the other way round, and ffprobe reads 180° less the angle before
    /// the mirror.
    /// </summary>
    private static string[] Shown(int rotation, bool mirrored, int counterclockwise)
    {
        var angle = mirrored ? 180 - rotation - counterclockwise : rotation + counterclockwise;
        return ["-display_rotation", (((angle % 360) + 360) % 360).ToString(CultureInfo.InvariantCulture), .. mirrored ? (string[])["-display_hflip"] : []];
    }

    /// <summary>
    /// Whether the file says its picture is shown mirrored, as a front camera may: ffprobe's angle does not tell, and
    /// setting an angle alone would undo the mirror and turn the picture the wrong way. Read from the display matrix: its
    /// upper left 2 × 2 numbers have a negative determinant then.
    /// </summary>
    private async Task<bool> IsMirroredAsync(string inputPath, VideoTrack video, CancellationToken ct)
    {
        string[] arguments =
        [
            "-hide_banner", "-v", "error", .. Ffmpeg.InputOptions(inputPath), "-select_streams", video.Index.ToString(CultureInfo.InvariantCulture),
            "-show_entries", "stream_side_data=displaymatrix", "-print_format", "json",
        ];
        ExternalToolResult run;
        try
        {
            run = await _ffmpeg.Run(_ffmpeg.FfprobePath, arguments, Ffmpeg.ProbeTimeout, null, ct).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new MediaException(MediaException.ReadTooSlowMessage, e);
        }

        if (run.ExitCode != 0)
            throw new MediaException(MediaException.UnreadableMessage, new FfmpegException("ffprobe", run.ExitCode, Ffmpeg.Detail(run)));
        var matrix = Matrix().Match(run.StandardOutput);
        return matrix.Success && (Cell(matrix, 1) * Cell(matrix, 4)) - (Cell(matrix, 2) * Cell(matrix, 3)) < 0;
    }

    // At most 11 characters, a 32-bit number as ffprobe prints it; a double holds the products.
    private static double Cell(Match matrix, int group) => double.Parse(matrix.Groups[group].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    // "\n00000000:            0      -65536           0\n00000001:        65536           0           0\n…", its line
    // breaks escaped as JSON does.
    [GeneratedRegex(@"00000000: +(-?[0-9]{1,10}) +(-?[0-9]{1,10}) +-?[0-9]{1,10}\\n00000001: +(-?[0-9]{1,10}) +(-?[0-9]{1,10}) ")]
    private static partial Regex Matrix();
}
