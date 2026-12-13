using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary>Trim: the engine behind every Trim entry, and "Keep the first 30 s / 60 s" (docs/specs/media.md, "Trim").</summary>
public sealed class MediaTrimTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(string id) => MediaOperations.Create(TestFfmpeg.Instance).OfType<IOperation>().Single(op => op.Id == id);

    private static Task<string> Trim(string input, bool isVideo, double start, double end, IProgress<FileProgress>? progress = null, Ffmpeg? ffmpeg = null) =>
        MediaTrim.RunAsync(ffmpeg ?? TestFfmpeg.Instance, input, isVideo,
            (_, _) => Task.FromResult(new TrimRange(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end))), progress, CancellationToken.None);

    private static async Task<double> Duration(string path) =>
        (await TestFfmpeg.Instance.ProbeAsync(path, CancellationToken.None)).Duration.TotalSeconds;

    private string[] Files() => [.. Directory.GetFiles(_dir.Path).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    [Fact]
    public void The_presets_are_offered_for_every_type_the_video_ones_in_the_second_menu()
    {
        var all = MediaOperations.Create(TestFfmpeg.Instance);
        foreach (var (kind, extensions, cascade) in new[]
                 {
                     ("video", MediaJob.VideoExtensions, MenuCascade.VideoTools), ("audio", MediaJob.AudioExtensions, MenuCascade.Main),
                 })
        {
            var presets = all.Where(op => op.Id == $"{kind}.trim-30" || op.Id == $"{kind}.trim-60").ToList();

            Assert.Equal(["Trim/Keep the first 30 s", "Trim/Keep the first 60 s"], presets.Select(op => op.MenuPath));
            Assert.All(presets, op => Assert.Equal(extensions, op.Extensions));
            Assert.All(presets, op => Assert.Equal(cascade, op is IMenuPlacement placed ? placed.Cascade : MenuCascade.Main));
        }
    }

    [Theory]
    [InlineData("video.trim-30", 30)]
    [InlineData("video.trim-60", 60)]
    public async Task A_preset_keeps_the_start_of_a_video(string id, int seconds)
    {
        var input = _dir.Combine("50%off.mp4");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=10:duration=62", "-f", "lavfi", "-i", "sine=duration=62",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-metadata", "title=Long", "-f", "mp4", input);
        var percents = new List<int>();

        var output = await Op(id).RunAsync(input, new SyncProgress(p => percents.Add(p.Position)), CancellationToken.None);

        Assert.Equal(_dir.Combine("50%off (trimmed).mp4"), output);
        var probe = await VideoConvertTests.Probe(output);
        Assert.Equal(["h264", "aac"], probe.Streams.Select(s => s.Codec));
        Assert.InRange(probe.Duration, seconds - 0.1, seconds + 0.1);
        Assert.Equal("Long", probe.Tags["title"]);
        Assert.Equal(100, percents[^1]);
        Assert.Equal(percents.Order(), percents);
    }

    [Theory]
    [InlineData("audio.trim-30", 30)]
    [InlineData("audio.trim-60", 60)]
    public async Task A_preset_keeps_the_start_of_a_recording(string id, int seconds)
    {
        var input = _dir.Combine("50%off.mp3");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "sine=duration=62", "-c:a", "libmp3lame", "-metadata", "title=Long", input);

        var output = await Op(id).RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("50%off (trimmed).mp3"), output);
        var probe = await AudioConvertTests.Probe(output);
        Assert.Equal(["mp3"], probe.Codecs);
        Assert.InRange(probe.Duration, seconds - 0.1, seconds + 0.1);
        Assert.Equal("Long", probe.Tags["title"]);
    }

    [Fact]
    public async Task A_file_not_longer_than_the_preset_is_skipped_and_nothing_is_written()
    {
        var video = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        // 30 s of sound, which MP3's whole frames make a little longer.
        var audio = _dir.Combine("tone.mp3");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "sine=duration=30", "-c:a", "libmp3lame", audio);

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Op("video.trim-30").RunAsync(video, CancellationToken.None));
        await Assert.ThrowsAsync<OperationSkippedException>(() => Op("audio.trim-30").RunAsync(audio, CancellationToken.None));
        await Assert.ThrowsAsync<OperationSkippedException>(() => Op("audio.trim-60").RunAsync(audio, CancellationToken.None));

        Assert.Equal("This file is not longer than 30 seconds, so there is nothing to trim.", e.Message);
        Assert.Equal(["clip.mp4", "tone.mp3"], Files());
    }

    [Theory]
    [InlineData(".mp4", "-c:v libx264 -preset ultrafast -bf 2 -g 250 -c:a aac")]
    [InlineData(".mov", "-c:v libx264 -preset ultrafast -g 250 -c:a aac")]
    [InlineData(".mkv", "-c:v libx264 -preset ultrafast -bf 2 -g 250 -c:a aac")]
    [InlineData(".webm", "-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -g 250 -c:a libopus")]
    [InlineData(".avi", "-c:v mpeg4 -g 250 -c:a libmp3lame")]
    [InlineData(".wmv", "-c:v wmv2 -g 250 -c:a wmav2")]
    [InlineData(".mts", "-c:v libx264 -preset ultrafast -bf 2 -g 60 -sc_threshold 0 -c:a ac3 -f mpegts")]
    public async Task A_video_is_cut_at_the_frame_whatever_its_type_and_keyframes(string extension, string make)
    {
        // Black, then white at 3 s, with key frames far apart: 2 s to 4 s is 25 black frames and 25 white ones.
        var input = _dir.Combine("clip" + extension);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", "color=black:size=320x240:rate=25:duration=3", "-f", "lavfi", "-i", "color=white:size=320x240:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=sample_rate=48000:duration=6", "-filter_complex", "[0][1]concat=n=2:v=1:a=0,format=yuv420p[v]", "-map", "[v]", "-map", "2", .. make.Split(' '), input]);

        var output = await Trim(input, isVideo: true, 2, 4);

        Assert.Equal(_dir.Combine("clip (trimmed).mp4"), output);
        Assert.InRange(await Duration(output), 1.9, 2.1);
        // One byte for each frame: its mean brightness.
        var raw = _dir.Combine("frames.raw");
        await TestFfmpeg.RunRawAsync("-i", output, "-map", "0:v", "-vf", "scale=1:1:flags=area,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", raw);
        var frames = await File.ReadAllBytesAsync(raw);
        Assert.InRange(frames.Count(luma => luma < 128), 24, 26);
        Assert.InRange(frames.Count(luma => luma >= 128), 24, 26);
    }

    [Theory]
    [InlineData(".mp3", ".mp3", "mp3", "-c:a libmp3lame -f mp3")]
    [InlineData(".wav", ".wav", "pcm_s16le", "-c:a pcm_s16le -f wav")]
    [InlineData(".m4a", ".m4a", "aac", "-c:a aac -f ipod")]
    [InlineData(".flac", ".flac", "flac", "-c:a flac -f flac")]
    [InlineData(".ogg", ".ogg", "vorbis", "-c:a libvorbis -f ogg")]
    [InlineData(".opus", ".opus", "opus", "-c:a libopus -f opus")]
    [InlineData(".aac", ".m4a", "aac", "-c:a aac -f adts")]
    [InlineData(".wma", ".m4a", "aac", "-c:a wmav2 -f asf")]
    [InlineData(".aiff", ".wav", "pcm_s16le", "-c:a pcm_s16be -f aiff")]
    [InlineData(".aif", ".wav", "pcm_s16le", "-c:a pcm_s16be -f aiff")]
    public async Task A_recording_is_cut_exactly_in_its_own_type(string extension, string written, string codec, string make)
    {
        // Silence, then a tone from 3 s: 2 s to 4 s is a second of each.
        var input = _dir.Combine("voice" + extension);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", "aevalsrc=0.5*sin(2*PI*440*t)*gte(t\\,3):s=48000:d=6", "-ac", "2", .. make.Split(' '), input]);

        var output = await Trim(input, isVideo: false, 2, 4);

        Assert.Equal(_dir.Combine("voice (trimmed)" + written), output);
        var probe = await AudioConvertTests.Probe(output);
        Assert.Equal([codec], probe.Codecs);
        Assert.InRange(probe.Duration, 1.9, 2.1);
        var raw = _dir.Combine("samples.raw");
        await TestFfmpeg.RunRawAsync("-i", output, "-ac", "1", "-ar", "8000", "-f", "s16le", raw);
        var bytes = await File.ReadAllBytesAsync(raw);
        var samples = Enumerable.Range(0, bytes.Length / 2).Select(i => Math.Abs((int)BitConverter.ToInt16(bytes, i * 2))).ToList();
        Assert.InRange(samples.FindIndex(sample => sample > 1000) / 8000.0, 0.9, 1.1);
    }

    [Fact]
    public async Task A_raw_aac_longer_than_ffprobe_guesses_is_still_trimmed_by_a_preset()
    {
        // A loud start and a quiet rest: ffprobe reads 5 minutes as about half a minute, which the preset would skip.
        var input = _dir.Combine("radio.aac");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "anoisesrc=d=20:a=0.8,apad=whole_dur=300", "-ar", "44100", "-ac", "2", "-c:a", "aac", "-f", "adts", input);
        Assert.True(await Duration(input) < 60);

        var output = await Op("audio.trim-60").RunAsync(input, CancellationToken.None);

        Assert.InRange(await Duration(output), 59.9, 60.1);
    }

    [Fact]
    public async Task A_phone_video_stays_upright_and_loses_where_it_was_filmed()
    {
        var input = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "IMG_0042.MOV");

        var output = await Trim(input, isVideo: true, 1, 3.5);

        var json = await TestFfmpeg.ProbeRawAsync("-show_format", "-show_streams", "-of", "json", output);
        Assert.DoesNotContain("48.8577", json, StringComparison.Ordinal);
        // The tag (Apple's key too), not the pixels' "chroma_location".
        Assert.DoesNotContain("\"location", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("quicktime.location", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Display Matrix", json, StringComparison.Ordinal);
        var probe = await VideoConvertTests.Probe(output);
        Assert.Equal((360, 640), (probe.Streams[0].Width, probe.Streams[0].Height));
        Assert.InRange(probe.Duration, 2.4, 2.6);
        Assert.StartsWith("2026-07-14T09:30:00", probe.Tags["creation_time"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_range_is_asked_once_with_the_length_of_the_file_and_the_run_is_timed_by_the_part_kept()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var runs = new List<(IReadOnlyList<string> Arguments, TimeSpan Timeout)>();
        var ffmpeg = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, (tool, arguments, timeout, line, ct) =>
        {
            if (tool == TestFfmpeg.Instance.FfmpegPath)
                runs.Add((arguments, timeout));
            return TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
        });
        var asked = new List<double>();

        await MediaTrim.RunAsync(ffmpeg, input, isVideo: true, (info, _) =>
        {
            asked.Add(info.Duration.TotalSeconds);
            return Task.FromResult(new TrimRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5)));
        }, null, CancellationToken.None);

        Assert.Equal(4, Assert.Single(asked), 1);
        var (arguments, timeout) = Assert.Single(runs);
        Assert.Equal(Ffmpeg.TimeoutFor(TimeSpan.FromSeconds(1.5)), timeout);
        var before = arguments.TakeWhile(argument => argument != "-i").ToList();
        Assert.Equal("1", before[before.IndexOf("-ss") + 1]);
        Assert.Equal("1.5", before[before.IndexOf("-t") + 1]);
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(1, 11)]
    public async Task A_part_that_is_not_inside_the_file_is_refused_and_nothing_is_written(double start, double end)
    {
        var input = await Fixtures.CopyAsync(Fixtures.WavAsync(), _dir, "tone.wav");

        var e = await Assert.ThrowsAsync<MediaException>(() => Trim(input, isVideo: false, start, end));

        Assert.Equal(MediaTrim.OutsideMessage, e.Message);
        Assert.Equal(["tone.wav"], Files());
    }

    [Theory]
    [InlineData("video.trim-30", "holiday.mp4", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.wav\n#EXT-X-ENDLIST\n")]
    [InlineData("video.trim-30", "holiday.mkv", "ffconcat version 1.0\nfile private.wav\n")]
    [InlineData("audio.trim-30", "song.mp3", "ffconcat version 1.0\nfile private.wav\n")]
    [InlineData("audio.trim-30", "song.aac", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.wav\n#EXT-X-ENDLIST\n")]
    public async Task A_disguised_playlist_is_refused_and_nothing_is_written(string id, string name, string content)
    {
        await Fixtures.CopyAsync(Fixtures.WavAsync(), _dir, "private.wav");
        var input = _dir.File(name, content);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op(id).RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.UnreadableMessage, e.Message);
        Assert.Equal(new[] { name, "private.wav" }.Order(StringComparer.Ordinal), Files());
    }

    [Fact]
    public async Task A_run_that_fails_midway_leaves_no_partial_output()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var failing = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
            return tool == TestFfmpeg.Instance.FfmpegPath ? new ExternalToolResult(1, "", "Conversion failed!", false, false) : run;
        });

        await Assert.ThrowsAsync<MediaException>(() => Trim(input, isVideo: true, 1, 2, ffmpeg: failing));

        Assert.Equal(["clip.mp4"], Files());
    }
}
