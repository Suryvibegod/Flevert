using Flevert.Core;
using Flevert.Core.Menu;
using static Flevert.Media.Tests.VideoConvertTests;

namespace Flevert.Media.Tests;

/// <summary>Save a frame as JPG (docs/specs/media.md, <c>video.frame-jpg</c>).</summary>
public sealed class VideoFrameTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(Ffmpeg? ffmpeg = null) => VideoFrame.Create(ffmpeg ?? TestFfmpeg.Instance).OfType<IOperation>().Single();

    [Fact]
    public void It_is_offered_for_every_video_type_in_the_menu_of_video_tools()
    {
        Assert.Equal(("video.frame-jpg", "Save a frame as JPG"), (Op().Id, Op().MenuPath));
        Assert.Equal(MediaJob.VideoExtensions, Op().Extensions);
        Assert.Equal(MenuCascade.VideoTools, Assert.IsAssignableFrom<IMenuPlacement>(Op()).Cascade);
    }

    [Fact]
    public async Task The_picture_in_the_middle_is_saved_as_a_jpeg()
    {
        // Green from 1.8 to 2.4 s of 4, black around it.
        var input = _dir.Combine("clip.mp4");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i",
            "color=c=black:size=320x240:rate=25:duration=4,drawbox=t=fill:color=0x00C000:enable='gte(t,1.8)*lt(t,2.4)'",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-f", "mp4", input);
        var reports = new List<int>();

        var output = await Op().RunAsync(input, new SyncProgress(report => reports.Add(report.Position)), CancellationToken.None);

        Assert.Equal(_dir.Combine("clip (frame).jpg"), output);
        Assert.Equal([0xFF, 0xD8, 0xFF], (await File.ReadAllBytesAsync(output))[..3]);
        Assert.Equal((320, 240, "yuvj420p"), await Picture(output));
        Near((0, 0xC0, 0), await Pixel(output));
        Assert.Equal(100, reports[^1]);
        Assert.Equal(["clip (frame).jpg", "clip.mp4"], Names());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // as screen recorders leave it: players take BT.709 for HD, ffmpeg BT.601
    public async Task An_hd_video_keeps_its_colours(bool tagged)
    {
        // HD is BT.709, a JPEG BT.601: copied without changing the matrix, this red came out as (184, 34, 21).
        var input = _dir.Combine("red.mp4");
        await SolidAsync("0xC83214", input, tagged);

        Near((0xC8, 0x32, 0x14), await Pixel(await Op().RunAsync(input, CancellationToken.None)));
    }

    [Theory]
    [InlineData("arib-std-b67")]
    [InlineData("smpte2084")]
    public async Task An_hdr_video_is_tone_mapped_as_its_conversion_to_mp4_is(string transfer)
    {
        // How bright the tone map itself makes a video is checked in VideoConvertTests.
        var input = _dir.Combine("hdr.mov");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "color=c=0xA06040:size=320x240:rate=25:duration=0.4", "-vf",
            "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv,"
            + $"zscale=t={transfer}:p=bt2020:m=bt2020nc:npl=203,format=yuv420p10le",
            "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "log-level=error", "-f", "mov", input);
        Assert.True((await TestFfmpeg.Instance.ProbeAsync(input, CancellationToken.None)).Video!.IsHdr);

        var frame = await Pixel(await Op().RunAsync(input, CancellationToken.None));

        var mp4 = await MediaOperations.Create(TestFfmpeg.Instance).OfType<IOperation>().Single(op => op.Id == "video.to-mp4").RunAsync(input, CancellationToken.None);
        Near(await Pixel(mp4, "-vf", "scale=in_color_matrix=bt709:in_range=tv,format=rgb24"), frame);
    }

    [Fact]
    public async Task A_phone_video_s_picture_is_upright_and_does_not_say_where_it_was_filmed()
    {
        var input = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "IMG_0042.MOV");

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("IMG_0042 (frame).jpg"), output);
        Assert.Equal((360, 640, "yuvj420p"), await Picture(output));
        Assert.DoesNotContain("rotation", await TestFfmpeg.ProbeRawAsync("-show_streams", "-show_frames", "-of", "json", output), StringComparison.OrdinalIgnoreCase);
        var bytes = System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output));
        Assert.DoesNotContain("48.8577", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain("Exif", bytes, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("4/3", 320)] // as AVCHD's 1440 × 1080, shown 1920 wide
    [InlineData("100/1", 480)] // never more than twice as wide
    public async Task A_video_of_oblong_pixels_gives_the_picture_as_players_show_it(string pixel, int width)
    {
        var input = _dir.Combine("camcorder.mp4");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", $"testsrc2=size=240x180:rate=25:duration=1,setsar={pixel}",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-f", "mp4", input);

        Assert.Equal((width, 180, "yuvj420p"), await Picture(await Op().RunAsync(input, CancellationToken.None)));
    }

    [Fact]
    public async Task A_clip_of_one_picture_gives_it()
    {
        var input = _dir.Combine("blink.mp4");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25", "-frames:v", "1",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-f", "mp4", input);

        Assert.Equal((320, 240, "yuvj420p"), await Picture(await Op().RunAsync(input, CancellationToken.None)));
    }

    [Fact]
    public async Task A_video_whose_sound_goes_on_long_after_the_picture_still_gives_one()
    {
        var input = _dir.Combine("song.mkv");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=1", "-f", "lavfi", "-i", "sine=duration=6",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-f", "matroska", input);

        Assert.Equal((320, 240, "yuvj420p"), await Picture(await Op().RunAsync(input, CancellationToken.None)));
        Assert.Equal(["song (frame).jpg", "song.mkv"], Names());
    }

    [Fact]
    public async Task Percent_signs_in_the_name_and_the_folder_are_kept_as_they_are()
    {
        // ffmpeg's image2 reads %03d in an output's name as the picture's number.
        var folder = Directory.CreateDirectory(_dir.Combine("100%d %05d")).FullName;
        var input = Path.Combine(folder, "50%off %03d.mp4");
        File.Copy(await Fixtures.SmallClipAsync(), input);

        Assert.Equal(Path.Combine(folder, "50%off %03d (frame).jpg"), await Op().RunAsync(input, CancellationToken.None));
        Assert.Equal(Path.Combine(folder, "50%off %03d (frame) (1).jpg"), await Op().RunAsync(input, CancellationToken.None));
        Assert.Equal(3, Directory.GetFiles(folder).Length);
        Assert.Empty(Names());
    }

    [Fact]
    public async Task An_8k_video_is_decoded_with_2_threads_and_saved_at_4k()
    {
        var calls = new List<IReadOnlyList<string>>();
        var eightK = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            if (tool != TestFfmpeg.Instance.FfprobePath)
            {
                calls.Add(arguments);
                return new ExternalToolResult(1, "", "stopped by the test", false, false);
            }

            var run = await TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
            var json = System.Text.RegularExpressions.Regex.Replace(run.StandardOutput, @"""width"": \d+", @"""width"": 7680");
            return run with { StandardOutput = System.Text.RegularExpressions.Regex.Replace(json, @"""height"": \d+", @"""height"": 4320") };
        });
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");

        await Assert.ThrowsAsync<MediaException>(() => Op(eightK).RunAsync(input, CancellationToken.None));

        var arguments = calls[0].ToList();
        Assert.Equal("2", arguments[arguments.IndexOf("-threads") + 1]);
        Assert.True(arguments.IndexOf("-ss") < arguments.IndexOf("-i"));
        Assert.Contains("scale=3840:2160", arguments[arguments.IndexOf("-vf") + 1], StringComparison.Ordinal);
        // The middle, then the first picture.
        Assert.Equal([true, false], calls.Select(call => call.Contains("-ss")));
        Assert.Equal(["clip.mp4"], Names());
    }

    [Theory]
    [InlineData("holiday.mp4", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nreal.mp4\n#EXT-X-ENDLIST\n")]
    [InlineData("holiday.mkv", "ffconcat version 1.0\nfile real.mp4\n")]
    public async Task A_disguised_playlist_is_refused_and_nothing_is_written(string name, string content)
    {
        await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "real.mp4");
        var input = _dir.File(name, content);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.UnreadableMessage, e.Message);
        Assert.Equal([name, "real.mp4"], Names());
    }

    [Fact]
    public async Task A_failure_leaves_no_partial_output_and_a_file_without_video_is_refused()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var written = 0;
        var failing = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
            if (tool != TestFfmpeg.Instance.FfmpegPath)
                return run;
            written += Directory.GetFiles(_dir.Path, "*.partial").Length;
            return run with { ExitCode = 1 };
        });

        await Assert.ThrowsAsync<MediaException>(() => Op(failing).RunAsync(input, CancellationToken.None));

        Assert.Equal(2, written); // the middle, then the first picture
        Assert.Equal(["clip.mp4"], Names());

        var song = _dir.Combine("song.mp4");
        await TestFfmpeg.RunRawAsync("-i", await Fixtures.WavAsync(), "-c:a", "aac", "-f", "mp4", song);
        var e = await Assert.ThrowsAsync<MediaException>(() => Op().RunAsync(song, CancellationToken.None));
        Assert.Equal(MediaException.NoVideoMessage, e.Message);
    }

    private IEnumerable<string?> Names() => Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal);

    // One second of 1280 × 720 in one colour, BT.709 as HD video is.
    private static Task SolidAsync(string colour, string path, bool tagged = true) => TestFfmpeg.RunRawAsync(
        "-f", "lavfi", "-i", $"color=c={colour}:size=1280x720:rate=25:duration=1",
        "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setparams=range=tv:"
            + (tagged ? "colorspace=bt709:color_primaries=bt709:color_trc=bt709" : "colorspace=unknown:color_primaries=unknown:color_trc=unknown"),
        "-c:v", "libx264", "-preset", "ultrafast", "-f", "mp4", path);

    private static async Task<(int Width, int Height, string? PixelFormat)> Picture(string path)
    {
        var json = await TestFfmpeg.ProbeRawAsync("-show_entries", "stream=width,height,pix_fmt,codec_name", "-of", "csv=p=0", path);
        var fields = json.Trim().Split(',');
        Assert.Equal("mjpeg", fields[0]);
        return (int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture), fields[3]);
    }

    // The red, green and blue of the first pixel, as a picture viewer shows it.
    private async Task<(int Red, int Green, int Blue)> Pixel(string path, params string[] toRgb)
    {
        var raw = _dir.Combine($"{Guid.NewGuid():N}.rgb");
        await TestFfmpeg.RunRawAsync(["-i", path, .. toRgb.Length > 0 ? toRgb : ["-vf", "format=rgb24"], "-frames:v", "1", "-f", "rawvideo", raw]);
        var bytes = await File.ReadAllBytesAsync(raw);
        File.Delete(raw);
        return (bytes[0], bytes[1], bytes[2]);
    }

    private static void Near((int Red, int Green, int Blue) expected, (int Red, int Green, int Blue) actual) =>
        Assert.True(Math.Abs(expected.Red - actual.Red) <= 6 && Math.Abs(expected.Green - actual.Green) <= 6
            && Math.Abs(expected.Blue - actual.Blue) <= 6, $"{actual} instead of {expected}");
}
