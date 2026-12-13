using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media;

/// <summary>
/// The video and audio operations offered in the menu, in menu order (docs/specs/media.md, "Menu"): for a video, Compress
/// (the first user story: too heavy to send), Convert to, Extract audio, Remove hidden info; for audio, Convert to. Nothing
/// here starts ffmpeg: an operation probes its file when it runs.
/// </summary>
public static class MediaOperations
{
    public static IReadOnlyList<IMenuOperation> All { get; } = Create(Ffmpeg.NextToApp);

    /// <summary>
    /// The icon and group of each entry at the top of the video and audio menus (docs/specs/media.md, "Menu"; the menu
    /// principles of docs/specs/pdf.md, v1.2.2): 1 changing the file (Compress, Convert to, Extract audio) · 2 privacy
    /// (Remove hidden info), after a separator. The labels pictures and PDFs share look as they do there
    /// (<see cref="MenuEntryLook.Combine"/> checks it); the choices inside a submenu have no icon.
    /// </summary>
    public static IReadOnlyDictionary<string, MenuEntryLook> Looks { get; } = new Dictionary<string, MenuEntryLook>(StringComparer.Ordinal)
    {
        ["Compress"] = new("arrow_minimize", 1),
        ["Convert to"] = new("arrow_swap", 1),
        ["Extract audio"] = new("music_note_2", 1),
        ["Remove hidden info"] = new("shield", 2),
        // Flevert: more video tools, and the rest of the audio menu (v1.5.0): no separators of their own.
        ["Trim"] = new("cut", 1),
        ["Rotate"] = new("arrow_rotate_clockwise", 1),
        ["Remove sound"] = new("speaker_mute", 1),
        ["Make volume even"] = new("device_eq", 1),
        ["Save a frame as JPG"] = new("image", 1),
        ["Merge videos"] = new("merge", 1),
        ["Send by"] = new("send", 1),
        ["Merge into one file"] = new("merge", 1),
        ["Cut silence at start and end"] = new("speaker_off", 1),
        ["Small file for voice"] = new("mic", 1),
    };

    internal static IReadOnlyList<IMenuOperation> Create(Ffmpeg ffmpeg) =>
    [
        .. CompressLevel.All.Select(level => new VideoCompress(level, ffmpeg)),
        new VideoCompressUnder(10, ffmpeg),
        new VideoCompressUnder(25, ffmpeg),
        new VideoCompressUnder(100, ffmpeg),
        .. VideoFormat.All.Select(format => new VideoConvert(format, ffmpeg)),
        new VideoToGif(ffmpeg),
        new AudioConvert(AudioFormat.Mp3, ffmpeg, fromVideo: true),
        new AudioConvert(AudioFormat.M4a, ffmpeg, fromVideo: true),
        new VideoStripMetadata(ffmpeg),
        // Flevert: more video tools, in menu order.
        .. MediaTrim.ForVideo(ffmpeg),
        .. VideoRotate.Create(ffmpeg),
        .. VideoMute.Create(ffmpeg),
        .. MediaNormalize.ForVideo(ffmpeg),
        .. VideoFrame.Create(ffmpeg),
        .. VideoMerge.Create(ffmpeg),
        .. VideoShare.Create(ffmpeg),
        // The audio menu.
        .. AudioFormat.All.Select(format => new AudioConvert(format, ffmpeg)),
        .. MediaNormalize.ForAudio(ffmpeg),
        .. AudioMerge.Create(ffmpeg),
        .. MediaTrim.ForAudio(ffmpeg),
        .. AudioTrimSilence.Create(ffmpeg),
        .. AudioVoiceSmall.Create(ffmpeg),
    ];
}
