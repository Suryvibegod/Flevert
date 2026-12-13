using System.Globalization;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>
/// <c>Save a frame as JPG</c>: writes the picture in the middle of the video as <c>&lt;name&gt; (frame).jpg</c> beside
/// it, upright, in SDR and in the colours the video shows, at its own size but never past 4K, like every picture Flevert
/// encodes. A clip too short to have a middle gives its first picture. Nothing the phone wrote about the video goes into
/// the JPEG (docs/specs/media.md).
/// </summary>
internal sealed class VideoFrame : IOperation, IMenuPlacement
{
    /// <summary>
    /// After the video filters: a JPEG is full range with BT.601's matrix, whatever the video had. Without the matrix an HD
    /// video's reds and greens shift. The pixels become square too, since picture viewers do not stretch them as players
    /// do: a camcorder's 1440 × 1080 is shown 1920 wide. A file can claim any pixel shape, so at most twice as wide.
    /// </summary>
    private static string ForJpeg(bool readAsHd) =>
        "scale=w='max(2,trunc(min(iw*sar,2*iw)/2)*2)':h=ih:flags=lanczos" + (readAsHd ? ":in_color_matrix=bt709" : "")
        + ":out_color_matrix=bt601:out_range=pc,setsar=1,format=yuvj420p";

    private readonly Ffmpeg _ffmpeg;

    private VideoFrame(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => [new VideoFrame(ffmpeg)];

    public string Id => "video.frame-jpg";

    public string MenuPath => "Save a frame as JPG";

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions => MediaJob.VideoExtensions;

    // Decoding up to the frame uses every core for a moment, as an encode does.
    public int MaxParallel => 1;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var info = await _ffmpeg.ProbeAsync(inputPath, ct).ConfigureAwait(false);
        var video = info.Video ?? throw new MediaException(MediaException.NoVideoMessage);
        var size = VideoEncoding.OutputSize(video);
        // A byte and a half per pixel is more than a JPEG of this quality takes.
        var estimate = size.Width * (long)size.Height * 3 / 2;
        var desired = MediaJob.Beside(inputPath, " (frame).jpg");
        MediaJob.RequireSpace(desired, estimate);
        var filters = VideoEncoding.Filters(video, size);
        var readAsHd = await IsUntaggedHdAsync(inputPath, video, ct).ConfigureAwait(false);
        string[] options =
        [
            .. VideoEncoding.Maps(info, []), "-map_metadata", "-1", filters[0], filters[1] + "," + ForJpeg(readAsHd),
            "-c:v", "mjpeg", "-q:v", "2", "-frames:v", "1", "-update", "1",
        ];
        var percent = MediaJob.Percent(progress);

        // image2 reads a % in the output's name as a frame number: -update 1 takes the name as it is, and the temporary
        // name holds nothing of the user's (OutputPath.WriteAtomicallyAsync).
        return await OutputPath.WriteAtomicallyAsync(desired, async (temp, token) =>
        {
            try
            {
                await SaveAsync(temp, info.Duration / 2, token).ConfigureAwait(false);
            }
            catch (MediaException e) when (e.Message == MediaException.ToolFailedMessage)
            {
                // No picture there: a clip of one frame, sound that goes on after the picture, or a damaged middle.
                File.Delete(temp);
                await SaveAsync(temp, null, token).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);

        // Seeking before the input: ffmpeg jumps to the keyframe before the moment and decodes only from there.
        Task SaveAsync(string temp, TimeSpan? at, CancellationToken token) => _ffmpeg.EncodeAsync(
            inputPath, options, temp, "image2", info.Duration, MediaJob.MaxOutputBytes(inputPath, estimate, desired), percent, token,
            VideoEncoding.Slowness(video),
            [
                .. at is { } moment ? (string[])["-ss", moment.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)] : [],
                .. VideoEncoding.DecoderThreadsFor(video),
            ]);
    }

    /// <summary>
    /// Whether the video is HD and does not say which colour matrix it uses, as many screen recorders and converters leave
    /// it: players then take BT.709 for HD, where ffmpeg takes BT.601 whatever the size. <see cref="MediaInfo"/> does not
    /// keep the matrix, so ffprobe is asked again; when it cannot say, ffmpeg's choice stands.
    /// </summary>
    private async Task<bool> IsUntaggedHdAsync(string inputPath, VideoTrack video, CancellationToken ct)
    {
        if (video.IsHdr || (Math.Max(video.Width, video.Height) < 1280 && Math.Min(video.Width, video.Height) <= 576))
            return false;
        string[] arguments =
        [
            "-hide_banner", "-v", "error", .. Ffmpeg.InputOptions(inputPath),
            "-select_streams", video.Index.ToString(CultureInfo.InvariantCulture), "-show_entries", "stream=pix_fmt,color_space", "-print_format", "csv=p=0",
        ];
        try
        {
            var run = await _ffmpeg.Run(_ffmpeg.FfprobePath, arguments, Ffmpeg.ProbeTimeout, null, ct).ConfigureAwait(false);
            // "yuv420p,unknown"; an RGB picture has no matrix to get wrong.
            return run.ExitCode == 0 && run.StandardOutput.Trim() is var said
                && said.StartsWith("yuv", StringComparison.Ordinal) && said.Contains(",unknown", StringComparison.Ordinal);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}
