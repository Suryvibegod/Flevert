using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary>Make volume even, for video and audio (docs/specs/media.md, "Make volume even").</summary>
public sealed partial class MediaNormalizeTests : IDisposable
{
    // Quiet speech, more or less: a tone whose loudness changes, far below -16 LUFS.
    private const string Quiet = "aevalsrc='0.05*(0.6+0.4*sin(2*PI*0.5*t))*sin(2*PI*440*t)':s=48000:d=5";
    private const string Picture = "testsrc2=size=320x240:rate=25:duration=5";

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(string id) => MediaOperations.Create(TestFfmpeg.Instance).OfType<IOperation>().Single(op => op.Id == id);

    private string[] Files => [.. Directory.GetFiles(_dir.Path).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    [Fact]
    public void The_video_entry_is_in_the_second_menu_and_the_audio_one_in_the_main_menu()
    {
        Assert.Equal(MenuCascade.VideoTools, Assert.IsAssignableFrom<IMenuPlacement>(Op("video.normalize")).Cascade);
        Assert.False(Op("audio.normalize") is IMenuPlacement);
        Assert.Equal(["Make volume even", "Make volume even"], new[] { Op("video.normalize").MenuPath, Op("audio.normalize").MenuPath });
        Assert.Equal(MediaJob.VideoExtensions, Op("video.normalize").Extensions);
        Assert.Equal(MediaJob.AudioExtensions, Op("audio.normalize").Extensions);
    }

    [Theory]
    [InlineData(".mp4", "-c:v libx264 -preset ultrafast -c:a aac -f mp4", "aac")]
    [InlineData(".m4v", "-c:v libx264 -preset ultrafast -c:a aac -f mp4", "aac")]
    [InlineData(".mov", "-c:v libx264 -preset ultrafast -c:a aac -f mov", "aac")]
    [InlineData(".3gp", "-c:v libx264 -preset ultrafast -c:a aac -f 3gp", "aac")]
    [InlineData(".mkv", "-c:v libx264 -preset ultrafast -c:a ac3 -f matroska", "aac")]
    [InlineData(".webm", "-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -b:v 200k -c:a libopus -f webm", "opus")]
    [InlineData(".avi", "-c:v mpeg4 -c:a libmp3lame -f avi", "mp3")]
    [InlineData(".wmv", "-c:v wmv2 -c:a wmav2 -f asf", "wmav2")]
    [InlineData(".mts", "-c:v libx264 -preset ultrafast -c:a ac3 -f mpegts -mpegts_m2ts_mode 1", "aac")]
    [InlineData(".m2ts", "-c:v libx264 -preset ultrafast -c:a ac3 -f mpegts -mpegts_m2ts_mode 1", "aac")]
    public async Task A_quiet_video_gets_even_sound_and_keeps_its_picture_and_container(string extension, string make, string codec)
    {
        var input = await VideoAsync("clip" + extension, make);

        var output = await Op("video.normalize").RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine($"clip (even volume){extension}"), output);
        Assert.InRange((await LoudnessAsync(output)).Integrated, -17, -15);
        var probe = await ProbeAsync(output);
        Assert.Equal([(await ProbeAsync(input)).Codecs[0], codec], probe.Codecs);
        Assert.Equal(48_000, probe.SampleRate);
        Assert.Equal(5, probe.Duration, 0.3);
        // MTS loses its SEI (a camcorder's place and time) and gets new parameter sets per packet: compare the pictures.
        if (extension is ".mts" or ".m2ts")
            Assert.Equal(await HashAsync(input, "-fps_mode", "passthrough"), await HashAsync(output, "-fps_mode", "passthrough"));
        else
            Assert.Equal(await HashAsync(input, "-c", "copy"), await HashAsync(output, "-c", "copy"));
    }

    [Theory]
    [InlineData(".mp3", "-c:a libmp3lame -f mp3", ".mp3", "mp3")]
    [InlineData(".wav", "-c:a pcm_s16le -f wav", ".wav", "pcm_s16le")]
    [InlineData(".m4a", "-c:a aac -f ipod", ".m4a", "aac")]
    [InlineData(".flac", "-c:a flac -f flac", ".flac", "flac")]
    [InlineData(".ogg", "-c:a libvorbis -f ogg", ".ogg", "vorbis")]
    [InlineData(".opus", "-c:a libopus -f opus", ".opus", "opus")]
    [InlineData(".aac", "-c:a aac -f adts", ".m4a", "aac")]
    [InlineData(".wma", "-c:a wmav2 -f asf", ".m4a", "aac")]
    [InlineData(".aiff", "-c:a pcm_s16be -f aiff", ".m4a", "aac")]
    [InlineData(".aif", "-c:a pcm_s16be -f aiff", ".m4a", "aac")]
    public async Task A_quiet_recording_comes_out_at_minus_16_in_its_own_type_or_m4a(string extension, string make, string outputExtension, string codec)
    {
        var input = await AudioAsync("lecture" + extension, Quiet, [.. make.Split(' '), "-metadata", "title=Lecture"]);

        var output = await Op("audio.normalize").RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("lecture (even volume)" + outputExtension), output);
        var loudness = await LoudnessAsync(output);
        Assert.InRange(loudness.Integrated, -17, -15);
        Assert.True(loudness.Peak <= -0.5, $"{loudness}");
        var probe = await ProbeAsync(output);
        Assert.Equal([codec], probe.Codecs);
        Assert.Equal(48_000, probe.SampleRate);
        Assert.Equal(5, probe.Duration, 0.2);
        if (extension is not (".aac" or ".aiff" or ".aif"))
            Assert.Equal("Lecture", (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)) is var info
                && info.Tags.TryGetValue("title", out var title) ? title : info.MainAudio!.Tags.GetValueOrDefault("title"));
    }

    [Theory]
    [InlineData("aevalsrc='sgn(sin(2*PI*3000*t))':s=48000:d=4:c=stereo")] // louder than 0 LUFS, loudnorm's highest measured_I
    [InlineData("aevalsrc='(0.01+0.5*gt(mod(t,4),2))*sin(2*PI*440*t)':s=48000:d=12")] // whispers, then shouts
    [InlineData("aevalsrc='0.02*sin(2*PI*440*t)+0.9*lt(mod(t,1),0.002)':s=48000:d=6")] // quiet, with loud clicks
    public async Task Very_loud_uneven_and_clicking_sound_comes_out_at_minus_16_too(string source)
    {
        var input = await AudioAsync("sound.wav", source, "-c:a", "pcm_s16le");

        var output = await Op("audio.normalize").RunAsync(input, CancellationToken.None);

        Assert.InRange((await LoudnessAsync(output)).Integrated, -17, -15);
    }

    [Theory]
    [InlineData("video.normalize", ".webm", "-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -b:v 200k -c:a libopus -f webm", "opus")]
    [InlineData("audio.normalize", ".opus", "-vn -c:a libopus -f opus", "opus")]
    [InlineData("video.normalize", ".wmv", "-c:v wmv2 -c:a ac3 -f asf", "wmav2")]
    [InlineData("video.normalize", ".avi", "-c:v mpeg4 -c:a ac3 -f avi", "mp3")]
    [InlineData("video.normalize", ".mkv", "-c:v libx264 -preset ultrafast -c:a ac3 -f matroska", "aac")]
    public async Task Surround_sound_becomes_a_layout_the_codec_takes(string id, string extension, string make, string codec)
    {
        // AC-3's 5.1 decodes as 5.1(side), which Opus refuses; WMA takes two channels.
        var input = _dir.Combine("film" + extension);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", Picture, "-f", "lavfi", "-i", Quiet, "-af", "aformat=channel_layouts=5.1",
            .. make.Split(' '), input]);

        var output = await Op(id).RunAsync(input, CancellationToken.None);

        Assert.Equal(codec, (await ProbeAsync(output)).Codecs[^1]);
        Assert.InRange((await LoudnessAsync(output)).Integrated, -17.5, -14.5);
    }

    [Fact]
    public async Task A_phone_video_keeps_its_rotation_and_date_but_not_where_it_was_filmed()
    {
        var input = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "phone.mov");

        var output = await Op("video.normalize").RunAsync(input, CancellationToken.None);

        var json = await TestFfmpeg.ProbeRawAsync("-print_format", "json", "-show_format", "-show_streams", output);
        Assert.DoesNotContain("48.8577", json, StringComparison.Ordinal);
        Assert.DoesNotContain("+48.8577", System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output)), StringComparison.Ordinal);
        var (before, after) = (MediaInfo.Parse(await TestFfmpeg.ProbeRawAsync("-print_format", "json", "-show_format", "-show_streams", input)), MediaInfo.Parse(json));
        Assert.NotEqual(0, after.Video!.Rotation);
        Assert.Equal(before.Video!.Rotation, after.Video.Rotation);
        Assert.StartsWith("2026-07-14T09:30:00", after.Tags["creation_time"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camcorders_place_in_the_picture_stream_is_dropped()
    {
        var input = await VideoAsync("camcorder.mp4",
            "-c:v libx264 -preset ultrafast -bsf:v h264_metadata=sei_user_data=17ee8c60f84d11d98cd60800200c9a66+MDPM+48.8577 -c:a aac -f mp4");

        var output = await Op("video.normalize").RunAsync(input, CancellationToken.None);

        Assert.DoesNotContain("MDPM", System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("video.normalize", "50%off.mp4", "50%off (even volume).mp4")]
    [InlineData("audio.normalize", "50%off.mp3", "50%off (even volume).mp3")]
    public async Task A_percent_in_the_name_is_kept(string id, string name, string expected)
    {
        var input = id[0] == 'v'
            ? await VideoAsync(name, "-c:v libx264 -preset ultrafast -c:a aac -f mp4")
            : await AudioAsync(name, Quiet, "-c:a", "libmp3lame");

        Assert.Equal(_dir.Combine(expected), await Op(id).RunAsync(input, CancellationToken.None));
        Assert.Equal(new[] { name, expected }.Order(StringComparer.Ordinal), Files);
    }

    [Fact]
    public async Task Progress_goes_from_0_to_100_over_both_passes_and_never_back()
    {
        var input = await AudioAsync("lecture.wav", Quiet, "-c:a", "pcm_s16le");
        var seen = new List<int>();

        await Op("audio.normalize").RunAsync(input, new SyncProgress(p => seen.Add(p.Position)), CancellationToken.None);

        Assert.Contains(50, seen);
        Assert.Equal(100, seen[^1]);
        Assert.Equal(seen.Order(), seen);
    }

    [Fact]
    public async Task A_file_that_is_already_even_is_skipped()
    {
        var input = await AudioAsync("lecture.wav", Quiet, "-c:a", "pcm_s16le");
        var even = await Op("audio.normalize").RunAsync(input, CancellationToken.None);

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Op("audio.normalize").RunAsync(even, CancellationToken.None));

        Assert.Equal(MediaNormalize.AlreadyEvenMessage, e.Message);
        Assert.Equal(2, Files.Length);
    }

    [Theory]
    [InlineData("anullsrc=d=3", MediaNormalize.SilentMessage)]
    [InlineData("sine=frequency=440:duration=0.2", MediaNormalize.TooShortMessage)]
    public async Task Silence_and_a_blip_are_skipped_with_the_reason(string source, string message)
    {
        var input = await AudioAsync("nothing.wav", source, "-c:a", "pcm_s16le");

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Op("audio.normalize").RunAsync(input, CancellationToken.None));

        Assert.Equal(message, e.Message);
        Assert.Equal(["nothing.wav"], Files);
    }

    [Fact]
    public async Task A_video_without_sound_is_skipped_and_a_sound_file_without_any_fails_clearly()
    {
        var silent = _dir.Combine("silent.mp4");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", Picture, "-c:v", "libx264", "-preset", "ultrafast", "-f", "mp4", silent);
        File.Copy(silent, _dir.Combine("silent.m4a"));

        var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() => Op("video.normalize").RunAsync(silent, CancellationToken.None));
        var failed = await Assert.ThrowsAsync<MediaException>(() => Op("audio.normalize").RunAsync(_dir.Combine("silent.m4a"), CancellationToken.None));

        Assert.Equal(MediaNormalize.NoSoundMessage, skipped.Message);
        Assert.Equal(MediaException.NoSoundMessage, failed.Message);
        Assert.Equal(["silent.m4a", "silent.mp4"], Files);
    }

    [Theory]
    [InlineData("video.normalize", "film.mkv", "ffconcat version 1.0\nfile private.wav\n")]
    [InlineData("video.normalize", "film.mp4", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.wav\n#EXT-X-ENDLIST\n")]
    [InlineData("audio.normalize", "song.mp3", "ffconcat version 1.0\nfile private.wav\n")]
    public async Task A_playlist_naming_another_recording_is_refused_and_nothing_is_written(string id, string name, string content)
    {
        await Fixtures.CopyAsync(Fixtures.WavAsync(), _dir, "private.wav");
        var input = _dir.File(name, content);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op(id).RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.UnreadableMessage, e.Message);
        Assert.Equal(new[] { name, "private.wav" }.Order(StringComparer.Ordinal), Files);
    }

    [Fact]
    public async Task A_second_pass_that_fails_leaves_no_partial_output()
    {
        var input = await AudioAsync("lecture.wav", Quiet, "-c:a", "pcm_s16le");
        var real = TestFfmpeg.Instance;
        var failing = new Ffmpeg(real.FfmpegPath, real.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await real.Run(tool, arguments, timeout, line, ct);
            return arguments.Contains("-fs") ? run with { ExitCode = 1 } : run;
        });

        var e = await Assert.ThrowsAsync<MediaException>(() =>
            MediaNormalize.ForAudio(failing).OfType<IOperation>().Single().RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.ToolFailedMessage, e.Message);
        Assert.Equal(["lecture.wav"], Files);
    }

    [Fact]
    public async Task A_title_that_looks_like_the_measurement_changes_nothing()
    {
        var title = Log("-5.00", "-1.00", "1.00", "-15.00", "9.00");
        var input = await AudioAsync("lecture.mp3", Quiet, "-c:a", "libmp3lame", "-metadata", "title=" + title);

        var output = await Op("audio.normalize").RunAsync(input, CancellationToken.None);

        Assert.InRange((await LoudnessAsync(output)).Integrated, -17, -15);
    }

    [Fact]
    public void Only_the_last_block_of_the_log_is_read()
    {
        var read = Loudness.Parse(Log("-5.00", "-1.00", "1.00", "-15.00", "9.00") + "\n" + Log("-30.10", "-12.00", "4.20", "-40.50", "-0.30")
            + "\n[out#0/null @ 00] video:0KiB audio:1125KiB\n");

        Assert.Equal(new Loudness(-30.1, -12, 4.2, -40.5, -0.3), read);
    }

    [Theory]
    [InlineData("-30:linear=false", "-12", "4", "-40", "0")] // an option smuggled in
    [InlineData("-30,amovie=secret.wav", "-12", "4", "-40", "0")]
    [InlineData("nan", "-12", "4", "-40", "0")]
    [InlineData("1e1", "-12", "4", "-40", "0")]
    [InlineData("-30", "inf", "4", "-40", "0")]
    [InlineData("-30", "-12", "-1", "-40", "0")]
    [InlineData("-30", "-12", "4", "-140", "0")]
    [InlineData("-30", "-12", "4", "-40", "100")]
    [InlineData("-100", "-12", "4", "-40", "0")]
    public void Anything_but_numbers_loudnorm_takes_is_refused(string i, string tp, string lra, string thresh, string offset)
    {
        Assert.Equal(MediaNormalize.NotMeasuredMessage, Assert.Throws<MediaException>(() => Loudness.Parse(Log(i, tp, lra, thresh, offset))).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no measurement")]
    [InlineData("} {")]
    [InlineData("{ not json }")]
    [InlineData("{ \"input_i\" : -20 }")]
    public void A_log_without_the_measurement_is_refused(string log) =>
        Assert.Equal(MediaNormalize.NotMeasuredMessage, Assert.Throws<MediaException>(() => Loudness.Parse(log)).Message);

    [Fact]
    public void A_log_cut_short_is_refused_since_its_end_held_the_measurement()
    {
        // ExternalTool keeps the first megabyte: what is left may be a block from the file's own text.
        var log = Log("-30.10", "-12.00", "4.20", "-40.50", "-0.30") + new string('x', ExternalTool.MaxCapturedBytes);

        Assert.Equal(MediaNormalize.NotMeasuredMessage, Assert.Throws<MediaException>(() => Loudness.Parse(log)).Message);
    }

    [Fact]
    public void The_second_pass_is_one_chain_in_plain_numbers_whatever_the_language_of_windows()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            Assert.Equal("loudnorm=I=-16:TP=-1.5:LRA=11:measured_I=-30.1:measured_TP=-12:measured_LRA=4.2:measured_thresh=-40.5:offset=-0.3:linear=true,aresample=48000",
                new Loudness(-30.1, -12, 4.2, -40.5, -0.3).Filter);
            // Louder than loudnorm can be told: turned down first, and the measurement with it.
            Assert.Equal("volume=-20dB,loudnorm=I=-16:TP=-1.5:LRA=11:measured_I=-14:measured_TP=-17.5:measured_LRA=0:measured_thresh=-24:offset=0:linear=true,aresample=48000",
                new Loudness(6, 2.5, 0, -4, 0).Filter);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static string Log(string i, string tp, string lra, string thresh, string offset) =>
        $$"""
        [Parsed_loudnorm_0 @ 00000166a7548100]
        {
        	"input_i" : "{{i}}",
        	"input_tp" : "{{tp}}",
        	"input_lra" : "{{lra}}",
        	"input_thresh" : "{{thresh}}",
        	"output_i" : "-15.95",
        	"normalization_type" : "dynamic",
        	"target_offset" : "{{offset}}"
        }
        """;

    private async Task<string> VideoAsync(string name, string make)
    {
        var path = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", Picture, "-f", "lavfi", "-i", Quiet, "-pix_fmt", "yuv420p", .. make.Split(' '), path]);
        return path;
    }

    private async Task<string> AudioAsync(string name, string source, params string[] make)
    {
        var path = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", source, .. make, path]);
        return path;
    }

    // Measured again with another filter than the one that set it.
    private static async Task<(double Integrated, double Peak)> LoudnessAsync(string path)
    {
        var log = await TestFfmpeg.Instance.MeasureAsync(path, ["-map", "0:a:0", "-af", "ebur128=peak=true:framelog=quiet"], TimeSpan.FromSeconds(10), null, CancellationToken.None);
        return (Last(Integrated(), log), Last(Peak(), log));

        static double Last(Regex regex, string log) => double.Parse(regex.Matches(log)[^1].Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static async Task<string> HashAsync(string path, params string[] how)
    {
        var output = Path.Combine(Path.GetTempPath(), "flevert-tests", Guid.NewGuid().ToString("N") + ".md5");
        await TestFfmpeg.RunRawAsync(["-i", path, "-map", "0:v:0", .. how, "-f", "md5", output]);
        var hash = await File.ReadAllTextAsync(output);
        File.Delete(output);
        return hash;
    }

    private static async Task<(string[] Codecs, int SampleRate, double Duration)> ProbeAsync(string path)
    {
        using var json = JsonDocument.Parse(await TestFfmpeg.ProbeRawAsync("-print_format", "json", "-show_format", "-show_streams", path));
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToList();
        return ([.. streams.Select(s => s.GetProperty("codec_name").GetString()!)],
            int.Parse(streams[^1].GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture),
            double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"I:\s+(-?[\d.]+) LUFS")]
    private static partial Regex Integrated();

    [GeneratedRegex(@"Peak:\s+(-?[\d.]+) dBFS")]
    private static partial Regex Peak();
}
