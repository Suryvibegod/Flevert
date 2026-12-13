using System.Globalization;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary>Merge videos (docs/specs/media.md, "Merge into one"; success criterion 5).</summary>
public sealed class VideoMergeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IBatchOperation Op(Ffmpeg? ffmpeg = null) =>
        MediaOperations.Create(ffmpeg ?? TestFfmpeg.Instance).OfType<IBatchOperation>().Single(op => op.Id == "video.merge");

    private static Task<string> Merge(params string[] inputs) => Op().RunAsync(inputs, null, CancellationToken.None);

    [Fact]
    public void Merge_is_offered_for_every_video_type_in_the_second_menu()
    {
        Assert.Equal("Merge videos", Op().MenuPath);
        Assert.Equal(MediaJob.VideoExtensions, Op().Extensions);
        Assert.Same(MenuCascade.VideoTools, Assert.IsAssignableFrom<IMenuPlacement>(Op()).Cascade);
    }

    [Fact]
    public async Task Clips_of_different_sizes_rates_and_sound_join_in_the_order_they_were_recorded()
    {
        // Given in the order of the names; recorded green, red, blue. Red has no sound.
        var blue = await Clip("a.mp4", "blue", "320x240", 25, 2, 660, "2026-07-14T12:00:00Z");
        var green = await Clip("b.mp4", "lime", "640x360", 30, 3, 440, "2026-07-14T10:00:00Z");
        var red = await Clip("c.mkv", "red", "240x320", 60, 2, null, "2026-07-14T11:00:00Z");
        var runs = new List<string[]>();
        var recording = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, (tool, arguments, timeout, line, ct) =>
        {
            runs.Add([.. arguments]);
            return TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
        });
        var percents = new List<FileProgress>();

        var output = await Op(recording).RunAsync([blue, green, red], new SyncProgress(percents.Add), CancellationToken.None);

        Assert.Equal(_dir.Combine("b (merged).mp4"), output);
        Assert.Equal(FileProgress.Percent(100), percents[^1]);
        var probe = await VideoConvertTests.Probe(output);
        Assert.Equal(["h264", "aac"], probe.Streams.Select(s => s.Codec));
        Assert.Equal((640, 360, "yuv420p"), (probe.Streams[0].Width, probe.Streams[0].Height, probe.Streams[0].PixelFormat));
        Assert.InRange(probe.Duration, 6.8, 7.2);
        Assert.StartsWith("2026-07-14T10:00:00", probe.Tags["creation_time"], StringComparison.Ordinal);
        Assert.Equal(["green", "green", "red", "red", "blue", "blue"],
            [await Colour(output, 0.2), await Colour(output, 2.8), await Colour(output, 3.2), await Colour(output, 4.8), await Colour(output, 5.2), await Colour(output, 6.8)]);
        // The sound stays with its picture: a tone under green and blue, silence under red.
        Assert.True(await Loudness(output, 0.3, 2.4) > -40);
        Assert.True(await Loudness(output, 3.2, 1.6) < -70);
        Assert.True(await Loudness(output, 5.2, 1.6) > -40);
        // Never the concat demuxer: its list could name any file.
        var encode = Assert.Single(runs, arguments => arguments.Contains("-filter_complex"));
        Assert.DoesNotContain(runs, arguments => arguments.Zip(arguments.Skip(1)).Any(pair => pair is ("-f", "concat")));
        Assert.Equal(3, encode.Count(argument => argument == "-i"));
        Assert.Equal(3, encode.Count(argument => argument == Ffmpeg.Demuxers));
    }

    [Fact]
    public async Task When_one_clip_has_no_recording_time_all_keep_the_order_given()
    {
        var blue = await Clip("a.mp4", "blue", "320x240", 25, 1, null, "2026-07-14T12:00:00Z");
        var red = await Clip("b.mp4", "red", "320x240", 25, 1, null, null);
        var green = await Clip("c.mp4", "lime", "320x240", 25, 1, null, "2026-07-14T10:00:00Z");

        var output = await Merge(blue, red, green);

        Assert.Equal(_dir.Combine("a (merged).mp4"), output);
        Assert.Equal(["blue", "red", "green"], [await Colour(output, 0.5), await Colour(output, 1.5), await Colour(output, 2.5)]);
        // No clip has sound: no silent track is made up.
        Assert.Equal(["h264"], (await VideoConvertTests.Probe(output)).Streams.Select(s => s.Codec));
    }

    [Fact]
    public async Task Where_a_phone_video_was_filmed_does_not_survive_and_its_picture_is_upright()
    {
        var first = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "50%off.mov");
        var second = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "IMG_2.mov");

        var output = await Merge(first, second);

        Assert.Equal(_dir.Combine("50%off (merged).mp4"), output);
        var json = await TestFfmpeg.ProbeRawAsync("-show_format", "-show_streams", "-of", "json", output);
        Assert.DoesNotContain("48.8577", json, StringComparison.Ordinal);
        // Not the colour samples' place in the picture, which H.264 names (chroma_location).
        Assert.DoesNotContain("location", json.Replace("chroma_location", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        var probe = await VideoConvertTests.Probe(output);
        Assert.Equal((360, 640), (probe.Streams[0].Width, probe.Streams[0].Height));
        Assert.InRange(probe.Duration, 7.8, 8.2);
    }

    [Fact]
    public async Task Hdr_and_anamorphic_clips_join_with_an_ordinary_one()
    {
        var wide = _dir.Combine("dv.avi");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "color=red:size=720x576:rate=25:duration=1", "-vf", "setsar=64/45,setfield=tff",
            "-c:v", "mpeg4", "-flags", "+ildct+ilme", "-f", "avi", wide);
        var hdr = await Fixtures.CopyAsync(Fixtures.HlgMovAsync(), _dir, "hdr.mov");

        var output = await Merge(wide, hdr);

        var probe = await VideoConvertTests.Probe(output);
        Assert.Equal((1280, 720, "yuv420p"), (probe.Streams[0].Width, probe.Streams[0].Height, probe.Streams[0].PixelFormat));
        Assert.InRange(probe.Duration, 4.8, 5.2);
        // 720 × 576 of 64:45 pixels is 16:9 and fills the picture: no bars at the left edge.
        Assert.Equal("red", await Colour(output, 0.5, "crop=40:ih:10:0,"));
    }

    [Fact]
    public async Task A_recording_whose_picture_changes_size_midway_loses_nothing_of_the_others()
    {
        // ffmpeg rebuilt the whole graph at the change, and 2 s went missing without an error.
        string[] streamed = ["-c:v", "libx264", "-preset", "ultrafast", "-f", "mpegts"];
        var (large, small) = (_dir.Combine("large.ts"), _dir.Combine("small.ts"));
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", "color=red:size=640x360:rate=30:duration=2", .. streamed, large]);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", "color=lime:size=320x240:rate=30:duration=2", .. streamed[..^2], "-output_ts_offset", "2", "-f", "mpegts", small]);
        var changing = _dir.Combine("b.mts");
        await File.WriteAllBytesAsync(changing, [.. await File.ReadAllBytesAsync(large), .. await File.ReadAllBytesAsync(small)]);

        var output = await Merge(await Clip("a.mp4", "blue", "640x360", 30, 2, null, null), changing);

        Assert.InRange((await VideoConvertTests.Probe(output)).Duration, 5.8, 6.2);
        Assert.Equal(["blue", "red", "green"], [await Colour(output, 1), await Colour(output, 3), await Colour(output, 5)]);
    }

    [Fact]
    public async Task Eight_full_hd_clips_join_within_the_memory_cap()
    {
        var source = await Fixtures.CopyAsync(Fixtures.Video1080pAsync(), _dir, "source.mp4");
        var inputs = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            inputs.Add(_dir.Combine(string.Create(CultureInfo.InvariantCulture, $"clip {i}.mp4")));
            await TestFfmpeg.RunRawAsync("-t", "1", "-i", source, "-c", "copy", "-f", "mp4", inputs[i]);
        }

        var output = await Merge([.. inputs]);

        Assert.InRange((await VideoConvertTests.Probe(output)).Duration, 7.6, 8.4);
    }

    [Theory]
    [InlineData("holiday.mp4", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\ngood.mp4\n#EXT-X-ENDLIST\n")]
    [InlineData("holiday.mkv", "ffconcat version 1.0\nfile good.mp4\n")]
    public async Task A_disguised_list_is_named_and_nothing_is_written(string name, string content)
    {
        var good = await Clip("good.mp4", "red", "320x240", 25, 1, null, null);
        var bad = _dir.File(name, content);

        var e = await Assert.ThrowsAsync<BatchInputException>(() => Merge(good, bad));

        Assert.Equal((bad, MediaException.UnreadableMessage), (e.InputPath, e.Message));
        OnlyInputs(good, bad);
    }

    [Fact]
    public async Task A_file_without_a_picture_is_named()
    {
        var good = await Clip("good.mp4", "red", "320x240", 25, 1, null, null);
        var sound = await Fixtures.CopyAsync(Fixtures.M4aAsync(), _dir, "sound.mp4");

        var e = await Assert.ThrowsAsync<BatchInputException>(() => Merge(good, sound));

        Assert.Equal((sound, MediaException.NoVideoMessage), (e.InputPath, e.Message));
        OnlyInputs(good, sound);
    }

    [Fact]
    public async Task One_video_and_more_than_fifty_are_refused_naming_none()
    {
        var one = _dir.File("a.mp4");

        var few = await Assert.ThrowsAsync<BatchInputException>(() => Merge(one));
        var many = await Assert.ThrowsAsync<BatchInputException>(() => Merge([.. Enumerable.Repeat(one, 51)]));

        Assert.Equal((null, VideoMerge.NeedsTwoMessage), (few.InputPath, few.Message));
        Assert.Equal((null, VideoMerge.TooManyMessage), (many.InputPath, many.Message));
    }

    [Fact]
    public async Task Videos_of_more_than_twelve_hours_together_are_refused()
    {
        var first = _dir.File("a.mp4");
        var second = _dir.File("b.mp4");
        var claiming = Claiming("""{"streams":[{"index":0,"codec_type":"video","width":320,"height":240}],"format":{"duration":"25000"}}""");

        var e = await Assert.ThrowsAsync<BatchInputException>(() => Op(claiming).RunAsync([first, second], null, CancellationToken.None));

        Assert.Equal((null, VideoMerge.TooLongTogetherMessage), (e.InputPath, e.Message));
        OnlyInputs(first, second);
    }

    [Fact]
    public async Task Running_out_of_memory_says_to_merge_fewer_and_leaves_nothing_behind()
    {
        var first = _dir.File("a.mp4");
        var second = _dir.File("b.mp4");
        var hungry = Claiming("""{"streams":[{"index":0,"codec_type":"video","width":320,"height":240}],"format":{"duration":"5"}}""",
            new ExternalToolResult(1, "", "", false, false) { MemoryLimitExceeded = true });

        var e = await Assert.ThrowsAsync<MediaException>(() => Op(hungry).RunAsync([first, second], null, CancellationToken.None));

        Assert.Equal(VideoMerge.TooMuchMemoryMessage, e.Message);
        OnlyInputs(first, second);
    }

    [Fact]
    public void Fifty_hdr_clips_in_a_deep_folder_never_pass_the_length_of_a_command_line()
    {
        var info = new MediaInfo(TimeSpan.FromSeconds(1234.567), new VideoTrack(0, "hevc", 3840, 2160, 90, true, 59.94),
            [new AudioTrack(1, "aac", 2, 48000, null, true, null, new Dictionary<string, string>())], new Dictionary<string, string>(), null);
        VideoMerge.Clip[] clips = [.. Enumerable.Range(0, 50).Select(i => new VideoMerge.Clip(@"C:\" + new string('x', 100), info))];

        VideoMerge.RequireCommandLine(clips, VideoMerge.Graph(clips, (1080, 1920)));

        clips = [.. clips.Select(clip => clip with { Path = @"C:\" + new string('x', 500) })];
        Assert.Equal(VideoMerge.NamesTooLongMessage,
            Assert.Throws<BatchInputException>(() => VideoMerge.RequireCommandLine(clips, VideoMerge.Graph(clips, (1080, 1920)))).Message);
    }

    [Fact]
    public void The_picture_takes_the_largest_clip_of_the_way_up_that_lasts_longest()
    {
        static VideoMerge.Clip Of(int width, int height, int seconds) => new("x", new MediaInfo(TimeSpan.FromSeconds(seconds),
            new VideoTrack(0, "h264", width, height, 0, false, 30), [], new Dictionary<string, string>(), null));

        Assert.Equal((1080, 1920), VideoMerge.Canvas([Of(3840, 2160, 5), Of(720, 1280, 4), Of(2160, 3840, 4)]));
        Assert.Equal((1280, 720), VideoMerge.Canvas([Of(1280, 721, 9), Of(2160, 3840, 4)]));
    }

    private static Ffmpeg Claiming(string probe, ExternalToolResult? encode = null) =>
        new(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, (tool, _, _, _, _) =>
            Task.FromResult(tool == TestFfmpeg.Instance.FfprobePath ? new ExternalToolResult(0, probe, "", false, false) : encode!));

    private void OnlyInputs(params string[] inputs) =>
        Assert.Equal(inputs.Order(StringComparer.Ordinal), Directory.GetFileSystemEntries(_dir.Path).Order(StringComparer.Ordinal));

    private async Task<string> Clip(string name, string colour, string size, int rate, int seconds, int? tone, string? recorded)
    {
        var path = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync([
            "-f", "lavfi", "-i", string.Create(CultureInfo.InvariantCulture, $"color={colour}:size={size}:rate={rate}:duration={seconds}"),
            .. tone is null ? (string[])[] : ["-f", "lavfi", "-i", string.Create(CultureInfo.InvariantCulture, $"sine=frequency={tone}:sample_rate=44100:duration={seconds}")],
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac",
            .. recorded is null ? (string[])[] : ["-metadata", $"creation_time={recorded}"], path]);
        return path;
    }

    // Which of red, green and blue the middle of the picture is at a time, from one pixel written as text.
    private static async Task<string> Colour(string video, double at, string crop = "crop=40:40,")
    {
        var pixel = Path.Combine(Path.GetTempPath(), "flevert-tests", $"{Guid.NewGuid():N}.rgb");
        try
        {
            await TestFfmpeg.RunRawAsync("-ss", at.ToString(CultureInfo.InvariantCulture), "-i", video, "-frames:v", "1",
                "-vf", crop + "scale=1:1:flags=area,format=rgb24", "-f", "rawvideo", pixel);
            var rgb = await File.ReadAllBytesAsync(pixel);
            return (rgb[0] > 200, rgb[1] > 200, rgb[2] > 200) switch
            {
                (true, false, false) => "red",
                (false, true, false) => "green",
                (false, false, true) => "blue",
                _ => string.Join(',', rgb),
            };
        }
        finally
        {
            File.Delete(pixel);
        }
    }

    // The mean volume in dB of a part of the sound.
    private static async Task<double> Loudness(string video, double from, double seconds)
    {
        var log = await TestFfmpeg.Instance.MeasureAsync(video,
            ["-vn", "-af", string.Create(CultureInfo.InvariantCulture, $"atrim=start={from}:duration={seconds},volumedetect")],
            TimeSpan.FromSeconds(10), null, CancellationToken.None);
        var start = log.LastIndexOf("mean_volume: ", StringComparison.Ordinal) + "mean_volume: ".Length;
        return double.Parse(log[start..log.IndexOf(" dB", start, StringComparison.Ordinal)], CultureInfo.InvariantCulture);
    }
}
