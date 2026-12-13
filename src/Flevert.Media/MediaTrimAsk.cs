using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

internal static class MediaTrimAsk
{
    internal static IEnumerable<IMenuOperation> ForVideo(Ffmpeg ffmpeg) => [Create(ffmpeg, isVideo: true)];

    internal static IEnumerable<IMenuOperation> ForAudio(Ffmpeg ffmpeg) => [Create(ffmpeg, isVideo: false)];

    private static MediaTrimChoose Create(Ffmpeg ffmpeg, bool isVideo) =>
        new(isVideo, (input, video, choose, progress, ct) => MediaTrim.RunAsync(ffmpeg, input, video, choose, progress, ct));
}

/// <summary><see cref="MediaTrim.RunAsync"/> with its ffmpeg, or a fake in tests.</summary>
internal delegate Task<string> TrimRun(
    string inputPath, bool isVideo, Func<MediaInfo, CancellationToken, Task<TrimRange>> choose, IProgress<FileProgress>? progress, CancellationToken ct);

/// <summary>
/// <c>Trim &gt; Choose start and end…</c> (docs/specs/media.md, "Trim"): asks for the two times, once for the batch when
/// the user agrees, then cuts with <see cref="MediaTrim"/>. Cancel skips the file. Without a window (FLEVERT_HEADLESS)
/// each file fails at once, saying why.
/// </summary>
public sealed class MediaTrimChoose : IOperation, IMenuPlacement
{
    private readonly bool _isVideo;
    private readonly TrimRun _trim;
    private readonly BatchTrims _times;

    /// <param name="prompt">Asked for the times; without one, every file fails with <see cref="TrimPrompts.NoWindowMessage"/>.</param>
    internal MediaTrimChoose(bool isVideo, TrimRun trim, ITrimPrompt? prompt = null)
    {
        _isVideo = isVideo;
        _trim = trim;
        _times = new BatchTrims(prompt ?? TrimPrompts.NoWindow);
    }

    public string Id => _isVideo ? "video.trim" : "audio.trim";

    public string MenuPath => "Trim/Choose start and end…";

    public MenuCascade Cascade => _isVideo ? MenuCascade.VideoTools : MenuCascade.Main;

    public IReadOnlyCollection<string> Extensions => _isVideo ? MediaJob.VideoExtensions : MediaJob.AudioExtensions;

    // As AudioConvert: sound alone is light work for one core. A video encode already uses them all.
    public int MaxParallel => _isVideo ? 1 : Environment.ProcessorCount;

    /// <summary>A copy that asks <paramref name="prompt"/>, once per batch where the user agrees.</summary>
    public MediaTrimChoose WithPrompt(ITrimPrompt prompt) => new(_isVideo, _trim, prompt);

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => RunAsync(inputPath, null, ct);

    public async Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct)
    {
        var answered = false;
        try
        {
            return await _trim(inputPath, _isVideo, ChooseAsync, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            if (answered)
                _times.Done();
        }

        async Task<TrimRange> ChooseAsync(MediaInfo info, CancellationToken token)
        {
            var range = await _times.GetAsync(inputPath, info.Duration, token).ConfigureAwait(false)
                ?? throw new OperationSkippedException(TrimPrompts.NoTimesMessage);
            answered = true;
            return Within(range, info.Duration);
        }
    }

    // The times may have been typed for another file of the batch, longer or shorter than this one.
    private static TrimRange Within(TrimRange range, TimeSpan duration)
    {
        if (range.Start >= duration)
            throw new MediaException(TrimPrompts.TooShortMessage(duration, range.Start));
        if (range.Start == TimeSpan.Zero && range.End >= duration)
            throw new OperationSkippedException(TrimPrompts.NothingToCutMessage);
        return range.End > duration ? range with { End = duration } : range;
    }
}
