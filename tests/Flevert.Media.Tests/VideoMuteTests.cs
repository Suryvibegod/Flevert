using Flevert.Core;
using Flevert.Core.Menu;
using static Flevert.Media.Tests.VideoConvertTests;

namespace Flevert.Media.Tests;

/// <summary>Remove sound (docs/specs/media.md, <c>video.mute</c>).</summary>
public sealed class VideoMuteTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op() => VideoMute.Create(TestFfmpeg.Instance).OfType<IOperation>().Single();

    [Fact]
    public void It_is_offered_for_every_video_type_in_the_menu_of_video_tools()
    {
        Assert.Equal(("video.mute", "Remove sound"), (Op().Id, Op().MenuPath));
        Assert.Equal(MediaJob.VideoExtensions, Op().Extensions);
        Assert.Equal(MenuCascade.VideoTools, Assert.IsAssignableFrom<IMenuPlacement>(Op()).Cascade);
    }

    [Fact]
    public async Task A_phone_video_loses_its_sound_and_where_it_was_filmed_and_keeps_its_pictures_its_rotation_and_its_date()
    {
        var input = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "IMG_0042.MOV");
        var reports = new List<int>();

        var output = await Op().RunAsync(input, new SyncProgress(report => reports.Add(report.Position)), CancellationToken.None);

        Assert.Equal(_dir.Combine("IMG_0042 (no sound).MOV"), output);
        var json = await TestFfmpeg.ProbeRawAsync("-show_format", "-show_streams", "-of", "json", output);
        Assert.DoesNotContain("48.8577", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"location", json, StringComparison.OrdinalIgnoreCase); // a tag, not "chroma_location"
        Assert.DoesNotContain("ISO6709", json, StringComparison.OrdinalIgnoreCase);
        var probe = await Probe(output);
        Assert.Equal(["h264"], probe.Streams.Select(s => s.Codec));
        Assert.StartsWith("2026-07-14T09:30:00", probe.Tags["creation_time"], StringComparison.Ordinal);
        Assert.Equal(4, probe.Duration, 1);
        // Copied, so still stored sideways and turned upright by the display matrix, as the original is.
        var (before, after) = ((await Info(input)).Video!, (await Info(output)).Video!);
        Assert.NotEqual(0, before.Rotation);
        Assert.Equal((before.Rotation, 640, 360), (after.Rotation, after.Width, after.Height));
        Assert.Equal(await PacketsHash(input), await PacketsHash(output));
        Assert.Equal(100, reports[^1]);
        Assert.Equal(reports.Order(), reports);
    }

    [Theory]
    [InlineData(".mp4", "mp4", "mov,mp4,m4a,3gp,3g2,mj2")]
    [InlineData(".m4v", "mp4", "mov,mp4,m4a,3gp,3g2,mj2")]
    [InlineData(".mkv", "matroska", "matroska,webm")]
    [InlineData(".webm", "webm", "matroska,webm")]
    [InlineData(".avi", "avi", "avi")]
    [InlineData(".wmv", "asf", "asf")]
    [InlineData(".3gp", "3gp", "mov,mp4,m4a,3gp,3g2,mj2")]
    [InlineData(".mts", "mpegts", "mpegts")]
    [InlineData(".m2ts", "mpegts", "mpegts")]
    public async Task Each_container_is_written_again_as_itself_with_the_same_pictures(string extension, string muxer, string format)
    {
        var input = _dir.Combine("clip" + extension);
        string[] codecs = extension switch
        {
            ".webm" => ["-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "libopus"],
            ".wmv" => ["-c:v", "wmv2", "-c:a", "wmav2"],
            _ => ["-c:v", "libx264", "-preset", "ultrafast", "-c:a", extension == ".avi" ? "libmp3lame" : "aac"],
        };
        string[] packets = extension is ".mts" or ".m2ts" ? ["-mpegts_m2ts_mode", "1"] : [];
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=2", "-f", "lavfi", "-i", "sine=duration=2",
            "-pix_fmt", "yuv420p", .. codecs, .. packets, "-f", muxer, input]);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("clip (no sound)" + extension), output);
        var probe = await Probe(output);
        Assert.Equal(format, probe.Format);
        Assert.Single(probe.Streams);
        Assert.Equal(await PicturesHash(input), await PicturesHash(output));
        if (packets.Length > 0)
            Assert.Equal(0x47, (await File.ReadAllBytesAsync(output))[4]); // AVCHD's 192-byte packets: 4 bytes, then the sync byte
    }

    [Fact]
    public async Task What_a_camcorder_writes_into_h264_itself_about_the_place_is_removed_too()
    {
        // AVCHD keeps its GPS in SEI messages, where x264 signs its streams as well (security review, SEC-2).
        var input = _dir.Combine("camcorder.m2ts");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=2", "-f", "lavfi", "-i", "sine=duration=2",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "ac3", "-mpegts_m2ts_mode", "1", "-f", "mpegts", input);
        Assert.Contains("x264 - core", await Latin1(input), StringComparison.Ordinal);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.DoesNotContain("x264 - core", await Latin1(output), StringComparison.Ordinal);
    }

    [WindowsFact]
    public async Task Every_sound_track_goes_and_nothing_is_said_about_a_kept_one()
    {
        var input = await Fixtures.CopyAsync(Fixtures.TwoAudioMkvAsync(), _dir, "film.mkv");
        using var logs = new TempDir();

        var outcome = await new Runner(new RunLog(logs.Path)).RunAsync(Op(), [input], null, CancellationToken.None);

        Assert.Null(Assert.Single(outcome.Results).Note);
        Assert.Equal(["vp9"], (await Probe(_dir.Combine("film (no sound).mkv"))).Streams.Select(s => s.Codec));
    }

    [Fact]
    public async Task A_video_without_sound_is_skipped_and_nothing_is_written()
    {
        var input = _dir.Combine("silent.mp4");
        await TestFfmpeg.RunRawAsync("-i", await Fixtures.SmallClipAsync(), "-an", "-c", "copy", "-f", "mp4", input);

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal("This video already has no sound.", e.Message);
        Assert.Equal(["silent.mp4"], Names());
    }

    [Fact]
    public async Task A_file_without_video_is_refused()
    {
        var input = _dir.Combine("song.mp4");
        await TestFfmpeg.RunRawAsync("-i", await Fixtures.WavAsync(), "-c:a", "aac", "-f", "mp4", input);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.NoVideoMessage, e.Message);
    }

    [Fact]
    public async Task A_name_with_a_percent_sign_is_kept_and_a_taken_one_gets_a_number()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "50%off.mp4");

        Assert.Equal(_dir.Combine("50%off (no sound).mp4"), await Op().RunAsync(input, CancellationToken.None));
        Assert.Equal(_dir.Combine("50%off (no sound) (1).mp4"), await Op().RunAsync(input, CancellationToken.None));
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
    public async Task A_failure_leaves_no_partial_output()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var written = false;
        var failing = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
            if (tool != TestFfmpeg.Instance.FfmpegPath)
                return run;
            written = Directory.GetFiles(_dir.Path, "*.partial").Length == 1;
            return run with { ExitCode = 1 };
        });

        await Assert.ThrowsAsync<MediaException>(() =>
            VideoMute.Create(failing).OfType<IOperation>().Single().RunAsync(input, CancellationToken.None));

        Assert.True(written);
        Assert.Equal(["clip.mp4"], Names());
    }

    private IEnumerable<string?> Names() => Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal);

    private static Task<MediaInfo> Info(string path) => TestFfmpeg.Instance.ProbeAsync(path, CancellationToken.None);

    private static async Task<string> Latin1(string path) => System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));

    // MD5 of the picture's packets as they are, and of the pictures they decode to.
    private static Task<string> PacketsHash(string path) => Hash("-i", path, "-map", "0:v:0", "-c", "copy");

    private static Task<string> PicturesHash(string path) => Hash("-i", path, "-map", "0:v:0", "-fps_mode", "passthrough");

    private static async Task<string> Hash(params string[] arguments)
    {
        var run = await TestFfmpeg.Instance.Run(TestFfmpeg.Instance.FfmpegPath, ["-hide_banner", "-nostdin", "-v", "error", .. arguments, "-f", "md5", "-"],
            TimeSpan.FromMinutes(1), null, CancellationToken.None);
        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("MD5=", run.StandardOutput, StringComparison.Ordinal);
        return run.StandardOutput.Trim();
    }
}
