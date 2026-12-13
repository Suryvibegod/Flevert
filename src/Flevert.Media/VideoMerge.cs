using System.Globalization;
using System.Text;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>
/// <c>Merge videos</c> (docs/specs/media.md, "Merge into one"): the selected videos one after the other, in the order they
/// were recorded, as <c>&lt;name of the first&gt; (merged).mp4</c> beside the first one selected. All or nothing
/// (ADR-0007): a video that cannot be used fails the merge, naming it, and nothing is written.
/// </summary>
/// <remarks>
/// Each video is an input of its own, read with the same whitelists as everywhere, and joined by the <c>concat</c>
/// <i>filter</i>: the concat demuxer reads a list, and a bad input could be another list naming any file.
/// </remarks>
public sealed class VideoMerge : IBatchOperation, IMenuPlacement
{
    internal const int MaxFiles = 50;

    internal const string NeedsTwoMessage = "Select at least two videos to merge.";

    internal static readonly string TooManyMessage = string.Create(CultureInfo.InvariantCulture,
        $"Flevert merges at most {MaxFiles} videos at a time: select fewer.");

    internal const string TooLongTogetherMessage = "Together these videos are longer than 12 hours, more than Flevert merges: select fewer.";

    internal const string TooMuchMemoryMessage =
        "Merging these videos needs more memory than Flevert allows its video tool (4 GB): merge fewer at a time.";

    internal const string NamesTooLongMessage =
        "The names of these videos and their folder are too long together: merge fewer at a time, or move them to a folder with a shorter path.";

    internal const string FirstSoundNote = "Only the first sound track of each video was kept.";

    private const int FrameRate = 30;
    private const int AudioKbps = 192;

    // Windows takes 32 767 characters; the rest is for the options, the output's path and quotes.
    private const int MaxCommandLine = 30_500;

    private readonly Ffmpeg _ffmpeg;

    internal VideoMerge(Ffmpeg ffmpeg) => _ffmpeg = ffmpeg;

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => [new VideoMerge(ffmpeg)];

    internal sealed record Clip(string Path, MediaInfo Info)
    {
        public VideoTrack Video => Info.Video!;
    }

    public string Id => "video.merge";

    public string MenuPath => "Merge videos";

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions { get; } = MediaJob.VideoExtensions;

    public async Task<string> RunAsync(IReadOnlyList<string> inputPaths, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        // Names no file: the selection is what is wrong.
        if (inputPaths.Count < 2)
            throw new BatchInputException(NeedsTwoMessage);
        if (inputPaths.Count > MaxFiles)
            throw new BatchInputException(TooManyMessage);

        var clips = InOrder(await ProbeAsync(inputPaths, ct).ConfigureAwait(false));
        var total = TimeSpan.FromTicks(clips.Sum(clip => clip.Info.Duration.Ticks));
        if (total > MediaInfo.MaxDuration)
            throw new BatchInputException(TooLongTogetherMessage);

        var canvas = Canvas(clips);
        var graph = Graph(clips, canvas);
        RequireCommandLine(clips, graph);
        var hasSound = HasSound(clips);
        var estimate = MediaJob.Bytes(total, (long)(canvas.Width * (double)canvas.Height * FrameRate * 0.15) + (hasSound ? AudioKbps * 1000 : 0));
        var desired = Path.Combine(Path.GetDirectoryName(inputPaths[0])!, Path.GetFileNameWithoutExtension(clips[0].Path) + " (merged).mp4");
        MediaJob.RequireSpace(desired, estimate);
        var maxBytes = MediaJob.WithinFreeSpace(Math.Max(4 * clips.Sum(clip => new FileInfo(clip.Path).Length) + 100_000_000, 2 * estimate), desired);

        // Only when it was recorded, from the first: its title or comment would be wrong for the others.
        var recorded = clips[0].Info with { Tags = clips[0].Info.Tags.Where(tag => tag.Key == "creation_time").ToDictionary() };
        string[] options =
        [
            "-filter_complex", graph, "-map", "[v]", .. hasSound ? (string[])["-map", "[a]"] : [], .. MediaJob.MetadataOptions(recorded, []),
            .. VideoEncoding.FrameTimes, .. VideoEncoding.H264(20), .. hasSound ? VideoEncoding.Aac(AudioKbps) : [], "-movflags", "+faststart",
        ];
        // As long as the videos would take one by one, by the pixels a second of each.
        var slowness = clips.Sum(clip => clip.Info.Duration.TotalSeconds * VideoEncoding.Slowness(clip.Video)) / total.TotalSeconds;
        // Every decoder is open from the start and holds frames for each of its threads.
        // A picture that changes size midway (joined or streamed recordings) would make ffmpeg start the whole graph again,
        // losing the videos already joined; scale takes it as it comes. Not so for the deinterlacer.
        // Sound that changes rate or channels midway would do the same with no error: not set up again, ffmpeg stops
        // there instead, so nothing is written rather than a video with a part missing (as AudioMerge).
        string[] decoding =
        [
            "-threads", clips.Count > 4 ? "1" : "2", "-reinit_filter:a", "0", .. clips.Any(clip => clip.Video.IsInterlaced) ? (string[])[] : ["-reinit_filter:v", "0"],
        ];
        try
        {
            var output = await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => _ffmpeg.EncodeAsync(
                [.. clips.Select(clip => clip.Path)], options, temp, "mp4", total, maxBytes, MediaJob.Percent(progress), token,
                slowness, decoding, boundTime: true), ct).ConfigureAwait(false);
            if (clips.Any(clip => clip.Info.Audio.Count > 1))
                OutputNote.Add(FirstSoundNote);
            return output;
        }
        catch (MediaException e) when (e.Message == MediaException.NeedsTooMuchMemoryMessage)
        {
            throw new MediaException(TooMuchMemoryMessage, e);
        }
    }

    private async Task<List<Clip>> ProbeAsync(IReadOnlyList<string> inputPaths, CancellationToken ct)
    {
        var clips = new List<Clip>();
        foreach (var input in inputPaths)
        {
            try
            {
                var info = await _ffmpeg.ProbeAsync(input, ct).ConfigureAwait(false);
                if (info.Video is null)
                    throw new MediaException(MediaException.NoVideoMessage);
                clips.Add(new Clip(input, info));
            }
            catch (Exception e) when (e is MediaException or IOException or UnauthorizedAccessException)
            {
                throw BatchInputException.ForInput(input, e.Message, e);
            }
        }

        return clips;
    }

    /// <summary>
    /// By the time each was recorded, then as given (the natural order of the names). When even one has no such time, all
    /// stay as given: there is no telling where it belongs among the others, and an order by name is one the user can see
    /// and change.
    /// </summary>
    private static List<Clip> InOrder(List<Clip> clips)
    {
        var recorded = clips.ConvertAll(clip => Recorded(clip.Info));
        return recorded.Contains(null) ? clips : [.. clips.Zip(recorded).OrderBy(pair => pair.Second).Select(pair => pair.First)];
    }

    // A camera whose clock was never set writes 1904 or 1970: no time at all.
    private static DateTimeOffset? Recorded(MediaInfo info) =>
        info.Tags.TryGetValue("creation_time", out var text)
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) && time.Year >= 1990 ? time : null;

    /// <summary>
    /// The size of the merged picture: upright or wide, whichever lasts longer in all (the first video's way when equal),
    /// then the largest video of that way up, at most 1080p.
    /// </summary>
    internal static (int Width, int Height) Canvas(IReadOnlyList<Clip> clips)
    {
        static bool Upright(Clip clip) => clip.Video.DisplayHeight > clip.Video.DisplayWidth;
        var balance = clips.Sum(clip => Upright(clip) ? clip.Info.Duration.TotalSeconds : -clip.Info.Duration.TotalSeconds);
        var upright = balance == 0 ? Upright(clips[0]) : balance > 0;
        var largest = clips.Where(clip => Upright(clip) == upright).MaxBy(clip => (long)clip.Video.Width * clip.Video.Height)!;
        return VideoEncoding.OutputSize(largest.Video, 1080, 2560);
    }

    private static bool HasSound(IReadOnlyList<Clip> clips) => clips.Any(clip => clip.Info.MainAudio is not null);

    /// <summary>
    /// Every video made alike, which <c>concat</c> needs, then joined to <c>[v]</c> and, when any has sound, <c>[a]</c>.
    /// Only numbers Flevert computed and stream indexes go in.
    /// </summary>
    /// <remarks>
    /// <c>concat</c> starts each video where the longer of the picture and the sound before it ended, filling the sound
    /// with silence, so they stay in step over every join. The filters before it fill a stream that starts late rather than
    /// move it. No video is cut at the length ffprobe read: for joined camera recordings that is too short
    /// (<see cref="Ffmpeg.MaxTime"/>), and the time bound of the whole catches a file that holds far more.
    /// </remarks>
    internal static string Graph(IReadOnlyList<Clip> clips, (int Width, int Height) canvas)
    {
        var graph = new StringBuilder();
        var joined = new StringBuilder();
        var hasSound = HasSound(clips);
        var (halfWidth, halfHeight) = (canvas.Width / 2, canvas.Height / 2);
        for (var i = 0; i < clips.Count; i++)
        {
            var video = clips[i].Video;
            // dar is the shape as shown, with pixels that are not square (DV, AVCHD); halves, for even sides.
            graph.Append(CultureInfo.InvariantCulture, $"[{i}:{video.Index}]")
                .Append(video.IsInterlaced && video.Rotation == 0 ? VideoEncoding.Deinterlace + "," : "")
                .Append(CultureInfo.InvariantCulture, $"fps={FrameRate}:start_time=0,")
                .Append(CultureInfo.InvariantCulture, $"scale='2*max(1,round(min({halfWidth},{halfHeight}*dar)))':'2*max(1,round(min({halfHeight},{halfWidth}/dar)))':out_range=tv,")
                .Append(video.IsHdr ? VideoEncoding.ToneMap + "," : "")
                .Append(CultureInfo.InvariantCulture, $"format=yuv420p,pad={canvas.Width}:{canvas.Height}:-1:-1,setsar=1[v{i}];");
            joined.Append(CultureInfo.InvariantCulture, $"[v{i}]");
            if (!hasSound)
                continue;
            if (clips[i].Info.MainAudio is { } audio)
                graph.Append(CultureInfo.InvariantCulture, $"[{i}:{audio.Index}]aresample=48000:async=1:first_pts=0,");
            else
                graph.Append(CultureInfo.InvariantCulture, $"anullsrc=r=48000,atrim=duration={clips[i].Info.Duration.TotalSeconds:0.###},");
            graph.Append(CultureInfo.InvariantCulture, $"aformat=fltp:48000:stereo[a{i}];");
            joined.Append(CultureInfo.InvariantCulture, $"[a{i}]");
        }

        // An even 30 frames a second over the joins too, which fall between two frames.
        return graph.Append(joined)
            .Append(CultureInfo.InvariantCulture, $"concat=n={clips.Count}:v=1:a={(hasSound ? 1 : 0)}[j]{(hasSound ? "[a]" : "")};[j]fps={FrameRate}[v]").ToString();
    }

    /// <summary>Fails with words the user can act on when Windows could not start ffmpeg with this many long paths.</summary>
    /// <exception cref="BatchInputException">Too long together.</exception>
    internal static void RequireCommandLine(IReadOnlyList<Clip> clips, string graph)
    {
        // Per input: the names of its options, spaces and quotes.
        var inputs = clips.Sum(clip => clip.Path.Length + Ffmpeg.Demuxers.Length + 90);
        if (inputs + graph.Length > MaxCommandLine)
            throw new BatchInputException(NamesTooLongMessage);
    }
}
