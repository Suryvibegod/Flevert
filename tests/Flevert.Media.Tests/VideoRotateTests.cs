using System.Collections.Concurrent;
using Flevert.Core;
using Flevert.Core.Menu;
using static Flevert.Media.Tests.VideoConvertTests;

namespace Flevert.Media.Tests;

/// <summary>
/// Rotate (docs/specs/media.md, v1.3.1): which way a picture turns is checked by decoding it, as a player shows it, and
/// reading which colour each corner has. Read clockwise from the top left, the clip's corners are red, green, blue, white.
/// </summary>
public sealed class VideoRotateTests : IDisposable
{
    private const string Upright = "RGBW";
    private static readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> Clips = new();
    private static readonly int[] Clockwise = [0, 1, 3, 2];
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(string id, Ffmpeg? ffmpeg = null) =>
        MediaOperations.Create(ffmpeg ?? TestFfmpeg.Instance).OfType<IOperation>().Single(op => op.Id == id);

    [Fact]
    public async Task The_place_a_camcorder_keeps_in_the_picture_stream_does_not_survive()
    {
        var input = _dir.Combine("camcorder.mp4");
        await TestFfmpeg.RunRawAsync("-i", await Fixtures.SmallClipAsync(), "-c:v", "libx264", "-preset", "ultrafast",
            "-bsf:v", "h264_metadata=sei_user_data=17ee8c60f84d11d98cd60800200c9a66+MDPM+48.8577+002.2950", "-c:a", "copy", "-f", "mp4", input);
        Assert.Contains("MDPM+48.8577", System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(input)), StringComparison.Ordinal);

        var output = await MediaOperations.Create(TestFfmpeg.Instance).OfType<IOperation>().Single(op => op.Id == "video.rotate-right")
            .RunAsync(input, CancellationToken.None);

        Assert.DoesNotContain("MDPM", System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_three_turns_are_offered_for_every_video_type_in_the_second_menu()
    {
        var operations = MediaOperations.Create(TestFfmpeg.Instance).Where(op => op.MenuPath.StartsWith("Rotate/", StringComparison.Ordinal)).ToList();

        Assert.Equal(["video.rotate-right", "video.rotate-left", "video.rotate-180"], operations.Select(op => op.Id));
        Assert.Equal(["Rotate/Right 90°", "Rotate/Left 90°", "Rotate/180°"], operations.Select(op => op.MenuPath));
        Assert.All(operations, op => Assert.Equal(MediaJob.VideoExtensions, op.Extensions));
        Assert.All(operations, op => Assert.Equal(MenuCascade.VideoTools, Assert.IsAssignableFrom<IMenuPlacement>(op).Cascade));
    }

    [Theory]
    [InlineData("video.rotate-right", 0, "WRGB")]
    [InlineData("video.rotate-left", 0, "GBWR")]
    [InlineData("video.rotate-180", 0, "BWRG")]
    // Already turned 90° counterclockwise, as ffmpeg counts (shown GBWR).
    [InlineData("video.rotate-right", 90, "RGBW")]
    [InlineData("video.rotate-left", 90, "BWRG")]
    [InlineData("video.rotate-180", 90, "WRGB")]
    // Upside down (shown BWRG).
    [InlineData("video.rotate-right", 180, "GBWR")]
    [InlineData("video.rotate-left", 180, "WRGB")]
    [InlineData("video.rotate-180", 180, "RGBW")]
    // 90° clockwise, as most phones held upright (shown WRGB).
    [InlineData("video.rotate-right", 270, "BWRG")]
    [InlineData("video.rotate-left", 270, "RGBW")]
    [InlineData("video.rotate-180", 270, "GBWR")]
    public async Task An_mp4_is_shown_turned_from_how_it_was_shown_and_its_packets_are_the_inputs(string id, int rotation, string shown)
    {
        var input = await Clip("clip.mp4", "mp4", "-display_rotation", $"{rotation}");

        var output = await Op(id).RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("clip (rotated).mp4"), output);
        Assert.Equal(shown, await Corners(output));
        Assert.Equal(await PacketsHash(input), await PacketsHash(output));
    }

    [Theory]
    [InlineData("video.rotate-right", 0)]
    [InlineData("video.rotate-left", 0)]
    [InlineData("video.rotate-180", 0)]
    [InlineData("video.rotate-right", 90)]
    [InlineData("video.rotate-left", 90)]
    [InlineData("video.rotate-180", 270)]
    public async Task A_video_shown_mirrored_stays_mirrored_and_turns_the_right_way(string id, int rotation)
    {
        var input = await Clip("selfie.mov", "mov", "-display_rotation", $"{rotation}", "-display_hflip");
        var before = await Corners(input);
        Assert.DoesNotContain(before, Upright + Upright, StringComparison.Ordinal); // counterclockwise: mirrored

        var output = await Op(id).RunAsync(input, CancellationToken.None);

        var steps = id switch { "video.rotate-right" => 1, "video.rotate-180" => 2, _ => 3 };
        Assert.Equal(before[^steps..] + before[..^steps], await Corners(output));
        Assert.Equal(await PacketsHash(input), await PacketsHash(output));
    }

    [Theory]
    [InlineData("clip.MOV", "mov", "mov")]
    [InlineData("clip.m4v", "mp4", "mp4")]
    [InlineData("clip.3gp", "3gp", "3gp")]
    [InlineData("50%off.mp4", "mp4", "mp4")]
    public async Task The_types_that_are_copied_keep_their_type_and_their_name(string name, string muxer, string format)
    {
        var input = await Clip(name, muxer);

        var output = await Op("video.rotate-right").RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine($"{Path.GetFileNameWithoutExtension(name)} (rotated){Path.GetExtension(name)}"), output);
        Assert.Contains(format, (await Probe(output)).Format, StringComparison.Ordinal);
        Assert.Equal("WRGB", await Corners(output));
        Assert.Equal(await PacketsHash(input), await PacketsHash(output));
    }

    [Theory]
    [InlineData("video.rotate-right", "clip.mkv", "matroska", 0, "WRGB")]
    [InlineData("video.rotate-left", "clip.mkv", "matroska", 0, "GBWR")]
    [InlineData("video.rotate-180", "clip.mkv", "matroska", 0, "BWRG")]
    [InlineData("video.rotate-right", "clip.mkv", "matroska", 90, "RGBW")]
    [InlineData("video.rotate-left", "clip.avi", "avi", 0, "GBWR")]
    [InlineData("video.rotate-right", "clip.mts", "mpegts", 0, "WRGB")]
    [InlineData("video.rotate-right", "50%off.m2ts", "mpegts", 0, "WRGB")]
    [InlineData("video.rotate-right", "clip.webm", "webm", 0, "WRGB")]
    [InlineData("video.rotate-right", "clip.wmv", "asf", 0, "WRGB")]
    public async Task The_other_types_become_an_mp4_whose_pixels_are_turned(string id, string name, string muxer, int rotation, string shown)
    {
        var input = await Clip(name, muxer, "-display_rotation", $"{rotation}");

        var output = await Op(id).RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine($"{Path.GetFileNameWithoutExtension(name)} (rotated).mp4"), output);
        Assert.Equal(shown, await Corners(output));
        Assert.Equal(["h264", "aac"], (await Probe(output)).Streams.Select(s => s.Codec));
        var video = (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)).Video!;
        Assert.Equal(0, video.Rotation);
        Assert.Equal(shown is "WRGB" or "GBWR" ? (240, 320) : (320, 240), (video.Width, video.Height));
    }

    [Theory]
    [InlineData("IMG_0042.MOV", "mov")]
    [InlineData("IMG_0042.mkv", "matroska")]
    public async Task Where_a_phone_video_was_filmed_is_left_out_and_its_date_kept(string name, string muxer)
    {
        var input = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync(["-i", await Fixtures.PhoneMovAsync(), "-map", "0", "-c", "copy", "-map_metadata", "0",
            .. muxer == "mov" ? (string[])["-movflags", "use_metadata_tags"] : [], "-f", muxer, input]);
        Assert.Contains("48.8577", await Bytes(input), StringComparison.Ordinal);

        var output = await Op("video.rotate-left").RunAsync(input, CancellationToken.None);

        Assert.DoesNotContain("48.8577", await Bytes(output), StringComparison.Ordinal);
        Assert.StartsWith("2026-07-14T09:30:00", (await Probe(output)).Tags["creation_time"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_picture_and_the_first_sound_are_copied_and_progress_reaches_the_end()
    {
        var input = _dir.Combine("film.mp4");
        var subtitles = _dir.File("film.srt", "1\n00:00:00,000 --> 00:00:01,000\nPrivate words\n");
        await TestFfmpeg.RunRawAsync("-i", await Clip("plain.mp4", "mp4"), "-i", subtitles, "-map", "0:v", "-map", "0:a", "-map", "0:a", "-map", "1",
            "-c", "copy", "-c:s", "mov_text", "-f", "mp4", input);
        var reports = new List<FileProgress>();

        var output = await Op("video.rotate-right").RunAsync(input, new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(["h264", "aac"], (await Probe(output)).Streams.Select(s => s.Codec));
        Assert.Equal(FileProgress.Percent(100), reports[^1]);
    }

    [Theory]
    [InlineData("holiday.mp4", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.mp4\n#EXT-X-ENDLIST\n")]
    [InlineData("holiday.mkv", "ffconcat version 1.0\nfile private.mp4\n")]
    [InlineData("holiday.mov", "ffconcat version 1.0\nfile private.mp4\n")]
    public async Task A_playlist_naming_another_video_is_refused_and_nothing_is_written(string name, string content)
    {
        await Clip("private.mp4", "mp4");
        var input = _dir.File(name, content);

        foreach (var id in (string[])["video.rotate-right", "video.rotate-left", "video.rotate-180"])
        {
            var e = await Assert.ThrowsAsync<MediaException>(() => Op(id).RunAsync(input, CancellationToken.None));
            Assert.Equal(MediaException.UnreadableMessage, e.Message);
        }

        Assert.Equal([name, "private.mp4"], Files());
    }

    [Theory]
    [InlineData("song.mp4", "mp4")]
    [InlineData("song.mkv", "matroska")]
    public async Task A_file_with_sound_only_is_refused(string name, string muxer)
    {
        var input = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "sine=duration=1", "-c:a", "aac", "-f", muxer, input);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op("video.rotate-right").RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.NoVideoMessage, e.Message);
        Assert.Equal([name], Files());
    }

    [Theory]
    [InlineData("clip.mp4", "mp4")]
    [InlineData("clip.mkv", "matroska")]
    public async Task Nothing_is_left_behind_when_ffmpeg_fails_after_writing(string name, string muxer)
    {
        var input = await Clip(name, muxer);
        var wrote = false;
        var failing = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
            if (tool != TestFfmpeg.Instance.FfmpegPath)
                return run;
            wrote = Directory.GetFiles(_dir.Path).Length == 2;
            return run with { ExitCode = 1 };
        });

        await Assert.ThrowsAsync<MediaException>(() => Op("video.rotate-right", failing).RunAsync(input, CancellationToken.None));

        Assert.True(wrote);
        Assert.Equal([name], Files());
    }

    private IEnumerable<string?> Files() => Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal);

    private static async Task<string> Bytes(string path) => System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));

    // A copy of a clip, made once for every test that asks for the same one.
    private async Task<string> Clip(string name, string muxer, params string[] shown)
    {
        var path = _dir.Combine(name);
        var made = Clips.GetOrAdd(string.Join(' ', [muxer, .. shown]), _ => new Lazy<Task<byte[]>>(() => MakeClip(muxer, shown)));
        await File.WriteAllBytesAsync(path, await made.Value);
        return path;
    }

    // One second of 320 x 240, a colour in each corner, in the codecs its container takes; shown as the options say.
    private static async Task<byte[]> MakeClip(string muxer, string[] shown)
    {
        using var dir = new TempDir();
        var plain = dir.Combine("plain");
        string[] codecs = muxer switch
        {
            "webm" => ["-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "libopus"],
            "asf" => ["-c:v", "wmv2", "-b:v", "1M", "-c:a", "wmav2"],
            _ => ["-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac"],
        };
        await TestFfmpeg.RunRawAsync(
            ["-f", "lavfi", "-i", "color=c=red:size=320x240:rate=10:duration=1,drawbox=x=160:y=0:w=160:h=120:color=lime:t=fill,"
                + "drawbox=x=160:y=120:w=160:h=120:color=blue:t=fill,drawbox=x=0:y=120:w=160:h=120:color=white:t=fill",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1", .. codecs, "-pix_fmt", "yuv420p", "-f", muxer, plain]);
        if (shown.Length == 0)
            return await File.ReadAllBytesAsync(plain);
        var turned = dir.Combine("turned");
        await TestFfmpeg.RunRawAsync([.. shown, "-i", plain, "-map", "0", "-c", "copy", "-f", muxer, turned]);
        return await File.ReadAllBytesAsync(turned);
    }

    // The first picture as a player shows it (ffmpeg applies the rotation), one pixel a corner, clockwise from the top left.
    private async Task<string> Corners(string path)
    {
        var output = _dir.Combine(Guid.NewGuid().ToString("N") + ".rgb");
        await TestFfmpeg.RunRawAsync("-i", path, "-map", "0:v:0", "-frames:v", "1", "-vf", "format=rgb24,scale=2:2:flags=area", "-f", "rawvideo", output);
        var pixels = await File.ReadAllBytesAsync(output);
        File.Delete(output);
        return string.Concat(Clockwise.Select(i => (pixels[i * 3] > 128, pixels[(i * 3) + 1] > 128, pixels[(i * 3) + 2] > 128) switch
        {
            (true, false, false) => 'R',
            (false, true, false) => 'G',
            (false, false, true) => 'B',
            (true, true, true) => 'W',
            _ => '?',
        }));
    }

    // The hash of each stream's packets as stored: equal only when they were copied, not encoded again.
    private async Task<string> PacketsHash(string path)
    {
        var output = _dir.Combine(Guid.NewGuid().ToString("N") + ".hash");
        await TestFfmpeg.RunRawAsync("-i", path, "-map", "0:v:0", "-map", "0:a:0", "-c", "copy", "-f", "streamhash", output);
        var hash = (await File.ReadAllTextAsync(output)).Trim();
        File.Delete(output);
        return hash;
    }
}
