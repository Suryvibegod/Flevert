using System.Globalization;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>A service of <c>Send by</c>, and how large a video may be to go through it (1 MB = 1 000 000 bytes).</summary>
/// <param name="Name">For the operation's id: <c>video.share-email</c>.</param>
/// <param name="Label">As the menu and the messages show it.</param>
/// <param name="InFileName">As the output's name has it: <c>clip (for email).mp4</c>.</param>
/// <remarks>The limits were checked on 2026-12-14.</remarks>
internal sealed record ShareTarget(string Name, string Label, string InFileName, int Megabytes)
{
    /// <summary>
    /// 18 MB, not the 25 MB a personal Gmail account may attach (https://support.google.com/mail/answer/6584): mail
    /// carries a file base64-encoded (RFC 2045, section 6.8), a third larger, so 18 MB travel as about 24.
    /// </summary>
    public static ShareTarget Email { get; } = new("email", "Email", "email", 18);

    /// <summary>
    /// 16 MB is what WhatsApp's Business Platform takes for a video
    /// (https://developers.facebook.com/documentation/business-messaging/whatsapp/business-phone-numbers/media). The app
    /// itself takes more, 64 MB (https://faq.whatsapp.com/823886715479103/), so this fits both.
    /// </summary>
    public static ShareTarget WhatsApp { get; } = new("whatsapp", "WhatsApp", "WhatsApp", 16);

    /// <summary>
    /// 25 MB was Messenger's limit for years; no page of Meta's was found that states today's. It was reported raised to
    /// 100 MB in April 2025 (https://www.socialmediatoday.com/news/messenger-increases-file-sharing-limit-to-100mb/745216/),
    /// so 25 MB stays on the safe side.
    /// </summary>
    public static ShareTarget Messenger { get; } = new("messenger", "Messenger", "Messenger", 25);

    /// <summary>In menu order.</summary>
    public static IReadOnlyList<ShareTarget> All { get; } = [Email, WhatsApp, Messenger];

    /// <summary>What <see cref="VideoCompressUnder"/> needs to fit a video for this service.</summary>
    public SizeTarget ToSizeTarget()
    {
        var size = string.Create(CultureInfo.InvariantCulture, $"{Megabytes} MB");
        return new(
            $"video.share-{Name}",
            $"Send by/{Label} ({size})",
            $"for {InFileName}",
            Megabytes * SizeTarget.Megabyte,
            $"This video is already under {size}: you can send it by {InFileName} as it is.",
            $"Too long to fit under {size} for {InFileName}: the picture would be too poor to watch. Trim it first, or send a link to it.",
            $"Flevert could not make this video smaller than {size} for {InFileName}. Trim it first, or send a link to it.");
    }
}

/// <summary>
/// <c>Send by &gt; Email</c> (and WhatsApp, Messenger): writes <c>&lt;name&gt; (for email).mp4</c> beside the video, smaller
/// than the service takes, so nobody has to know its limit. The work is <see cref="VideoCompressUnder"/>'s; a video that
/// already fits is skipped, saying it can be sent as it is.
/// </summary>
public sealed class VideoShare : IOperation, IMenuPlacement
{
    private readonly VideoCompressUnder _compress;

    /// <param name="limitBytes">Smaller than the service's own limit in tests.</param>
    /// <param name="passFolderRoot">Where x264's statistics go in tests, instead of the app's data folder.</param>
    internal VideoShare(ShareTarget target, Ffmpeg ffmpeg, long? limitBytes = null, string? passFolderRoot = null)
    {
        var size = target.ToSizeTarget();
        if (limitBytes is { } limit)
            size = size with { LimitBytes = limit };
        _compress = passFolderRoot is null
            ? new VideoCompressUnder(size, ffmpeg)
            : new VideoCompressUnder(size, ffmpeg) { PassFolderRoot = passFolderRoot };
    }

    internal static IEnumerable<IMenuOperation> Create(Ffmpeg ffmpeg) => ShareTarget.All.Select(target => new VideoShare(target, ffmpeg));

    public string Id => _compress.Id;

    public string MenuPath => _compress.MenuPath;

    public MenuCascade Cascade => MenuCascade.VideoTools;

    public IReadOnlyCollection<string> Extensions => _compress.Extensions;

    public int MaxParallel => _compress.MaxParallel;

    internal long LimitBytes => _compress.LimitBytes;

    public Task<string> RunAsync(string inputPath, CancellationToken ct) => _compress.RunAsync(inputPath, ct);

    public Task<string> RunAsync(string inputPath, IProgress<FileProgress>? progress, CancellationToken ct) =>
        _compress.RunAsync(inputPath, progress, ct);
}
