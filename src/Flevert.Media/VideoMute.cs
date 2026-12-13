using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>
/// <c>Remove sound</c>: writes <c>&lt;name&gt; (no sound).&lt;ext&gt;</c> beside the video, in the same container, with
/// its picture copied as it is (no re-encoding: as fast as copying the file, nothing lost) and every sound track left
/// out. It stays turned the way it is shown and keeps the tags Flevert keeps, not where it was filmed
/// (docs/specs/media.md). A video without sound is skipped.
/// </summary>
internal sealed class VideoMute : IOperation, IMenuPlacement
{
    internal const string NoSoundToRemoveMessage = "This video already has no sound.";

    // The muxer for each source type and its options: the same container as the input, as VideoStripMetadata writes it
    // (its own table is private).
    private static readonly Dictionary<string, (string Muxer, string[] Options)> Muxers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = ("mp4", []),
        [".m4v"] = ("mp4", []),
        [".mov"] = ("mov", []),
        [".3gp"] = ("3gp", []),
        [".mkv"] = ("matroska", []),
        [".webm"] = ("webm", []),
        [".avi"] = ("avi", []),
        [".wmv"] = ("asf", []),
        // AVCHD and Blu-ray write MPEG-TS in 192-byte packets.
        [".mts"] = ("mpegts", ["-mpegts_m2ts_mode", "1"]),
        [".m2ts"] = ("mpegts", ["-mpegts_m2ts_mode", "1"]),
    };

    // A camcorder keeps its GPS inside the H.264 stream, which a copy would carry along (VideoStripMetadata.DropsSei).
    private static readonly string[] DropSei = ["-bsf:v", "filter_units=remove_types=6"];

    private readonly Ffmpeg _ffmpeg;

    private VideoMute(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => [new VideoMute(ffmpeg)];

    public string Id => "video.mute";

    public string MenuPath => "Remove sound";

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions => MediaJob.VideoExtensions;

    // Copying is mostly reading and writing.
    public int MaxParallel => 2;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var video = info.Video ?? throw new MediaException(MediaException.NoVideoMessage);
        if (info.Audio.Count == 0)
            throw new OperationSkippedException(NoSoundToRemoveMessage);
        var extension = Path.GetExtension(inputPath);
        if (!Muxers.TryGetValue(extension, out var muxer))
            throw new MediaException(MediaException.UnreadableMessage);
        var inputBytes = new FileInfo(inputPath).Length;
        var desired = MediaJob.Beside(inputPath, " (no sound)" + extension);
        MediaJob.RequireSpace(desired, inputBytes);
        string[] options =
        [
            .. VideoEncoding.Maps(info, []), "-an", "-c:v", "copy",
            .. VideoStripMetadata.DropsSei(inputPath, extension, video) ? DropSei : [],
            .. MediaJob.MetadataOptions(info, []), .. muxer.Options,
        ];
        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
            inputPath, options, temp, muxer.Muxer, info.Duration, MediaJob.MaxOutputBytes(inputPath, inputBytes, desired),
            MediaJob.Percent(progress), token), ct).ConfigureAwait(false);
    }
}
