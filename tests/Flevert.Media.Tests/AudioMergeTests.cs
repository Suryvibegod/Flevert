using System.Globalization;
using System.Text.Json;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary><c>Merge into one file</c> for audio (docs/specs/media.md, "Merge into one").</summary>
public sealed class AudioMergeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IBatchOperation Op(Ffmpeg? ffmpeg = null) => AudioMerge.Create(ffmpeg ?? TestFfmpeg.Instance).OfType<IBatchOperation>().Single();

    private static Task<string> Merge(params string[] inputs) => Op().RunAsync(inputs, null, CancellationToken.None);

    [Fact]
    public void It_is_one_entry_for_every_audio_type()
    {
        Assert.Equal(("audio.merge", "Merge into one file"), (Op().Id, Op().MenuPath));
        Assert.Equal(MediaJob.AudioExtensions, Op().Extensions);
        Assert.IsNotAssignableFrom<IMenuPlacement>(Op());
    }

    [Fact]
    public async Task Files_of_different_type_rate_and_channels_are_joined_in_the_order_given()
    {
        // Not in the order of their names, so it is the runner's order that is proven.
        string[] inputs =
        [
            await Tone("c.wav", 400, 2, "-ar", "44100", "-ac", "1"),
            await Tone("a.mp3", 1600, 1.5, "-ar", "48000", "-ac", "2"),
            await Tone("b.flac", 800, 2.5, "-ar", "22050", "-ac", "1"),
        ];
        var reports = new List<FileProgress>();

        var output = await Op().RunAsync(inputs, new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(_dir.Combine("c (merged).m4a"), output);
        var info = await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None);
        Assert.Equal(6, info.Duration.TotalSeconds, 0.2);
        var audio = Assert.Single(info.Audio);
        Assert.Equal(("aac", 48_000, 2), (audio.Codec, audio.SampleRate, audio.Channels));
        Assert.Equal(400, await Frequency(output, 0.5), 20.0);
        Assert.Equal(1600, await Frequency(output, 2.5), 40.0);
        Assert.Equal(800, await Frequency(output, 4.5), 20.0);
        Assert.NotEmpty(reports);
    }

    [Fact]
    public async Task Recordings_that_all_say_when_they_were_made_are_joined_in_that_order()
    {
        var later = await Tone("a.m4a", 400, 1.5, "-metadata", "creation_time=2026-07-14T10:30:00Z");
        var earlier = await Tone("b.m4a", 1600, 1.5, "-metadata", "creation_time=2026-07-14T09:30:00Z");

        var output = await Merge(later, earlier);

        // Named after the first file selected, as Explorer shows them.
        Assert.Equal(_dir.Combine("a (merged).m4a"), output);
        Assert.Equal(1600, await Frequency(output, 0.5), 40.0);
        Assert.Equal(400, await Frequency(output, 2), 20.0);
    }

    [Fact]
    public async Task One_recording_that_does_not_say_when_it_was_made_keeps_the_order_given_for_all()
    {
        var later = await Tone("a.m4a", 400, 1.5, "-metadata", "creation_time=2026-07-14T10:30:00Z");
        var earlier = await Tone("b.m4a", 1600, 1.5, "-metadata", "creation_time=2026-07-14T09:30:00Z");
        var unknown = await Tone("c.wav", 800, 1.5);

        var output = await Merge(later, earlier, unknown);

        Assert.Equal(400, await Frequency(output, 0.5), 20.0);
        Assert.Equal(1600, await Frequency(output, 2), 40.0);
        Assert.Equal(800, await Frequency(output, 3.5), 20.0);
    }

    [Fact]
    public async Task Only_the_artist_and_album_every_file_shares_are_kept()
    {
        var one = await Tone("1.mp3", 400, 1, "-metadata", "title=Chapter 1", "-metadata", "track=1", "-metadata", "artist=An \"Ann\" Lê",
            "-metadata", "album=Disc 1", "-metadata", "comment=one", "-metadata", "location=+10.7+106.6/");
        var two = await Tone("2.mp3", 400, 1, "-metadata", "title=Chapter 2", "-metadata", "track=2", "-metadata", "artist=An \"Ann\" Lê",
            "-metadata", "album=Disc 2");

        var tags = (await TestFfmpeg.Instance.ProbeAsync(await Merge(one, two), CancellationToken.None)).Tags;

        Assert.Equal("An \"Ann\" Lê", tags.GetValueOrDefault("artist"));
        Assert.Empty(tags.Keys.Intersect(["title", "track", "album", "comment", "location", "creation_time"]));
    }

    [Fact]
    public async Task Cover_art_is_left_out()
    {
        var plain = await Tone("plain.wav", 400, 1);
        var withCover = _dir.Combine("cover.mp3");
        await TestFfmpeg.RunRawAsync("-i", plain, "-f", "lavfi", "-i", "color=red:size=64x64:duration=1:rate=1", "-map", "0", "-map", "1",
            "-c:a", "libmp3lame", "-c:v", "mjpeg", "-frames:v", "1", "-disposition:v", "attached_pic", "-f", "mp3", withCover);
        Assert.Equal(1, (await TestFfmpeg.Instance.ProbeAsync(withCover, CancellationToken.None)).OtherStreams);

        var info = await TestFfmpeg.Instance.ProbeAsync(await Merge(withCover, plain), CancellationToken.None);

        Assert.Equal((1, 0), (info.Audio.Count, info.OtherStreams));
        Assert.Equal(2, info.Duration.TotalSeconds, 0.2);
    }

    [Fact]
    public async Task A_recording_whose_sound_changes_part_way_fails_rather_than_lose_sound()
    {
        // Two MP3s put end to end as bytes, the second at another rate: ffmpeg set its filters up again there, started
        // the joining over and wrote 6 s of 8 without an error.
        var first = await Tone("x.mp3", 400, 2, "-ar", "44100", "-ac", "2", "-write_xing", "0", "-id3v2_version", "0");
        var second = await Tone("y.mp3", 800, 2, "-ar", "48000", "-ac", "1", "-write_xing", "0", "-id3v2_version", "0");
        var changing = _dir.Combine("changing.mp3");
        await File.WriteAllBytesAsync(changing, [.. await File.ReadAllBytesAsync(first), .. await File.ReadAllBytesAsync(second)]);
        var before = await Tone("before.wav", 1600, 2);
        var after = await Tone("last.wav", 3000, 2);

        var e = await Assert.ThrowsAsync<MediaException>(() => Merge(before, changing, after));

        Assert.Equal(AudioMerge.MergeFailedMessage, e.Message);
        AssertOnly(before, changing, after, first, second);
    }

    [Theory]
    [InlineData("notes.mp3", "Shopping list: milk, eggs.\n")]
    [InlineData("list.mp3", "ffconcat version 1.0\nfile good.wav\n")]
    [InlineData("list.m4a", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\ngood.wav\n#EXT-X-ENDLIST\n")]
    public async Task A_file_that_cannot_be_used_is_named_and_nothing_is_written(string name, string content)
    {
        var good = await Tone("good.wav", 400, 1);
        var bad = _dir.File(name, content);

        var e = await Assert.ThrowsAsync<BatchInputException>(() => Merge(good, bad));

        Assert.Equal((bad, MediaException.UnreadableMessage), (e.InputPath, e.Message));
        AssertOnly(good, bad);
    }

    [Fact]
    public async Task A_video_without_sound_named_m4a_is_named()
    {
        var good = await Tone("good.wav", 400, 1);
        var silent = _dir.Combine("silent.m4a");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "testsrc2=size=64x64:rate=5:duration=1", "-c:v", "libx264", "-f", "mp4", silent);

        var e = await Assert.ThrowsAsync<BatchInputException>(() => Merge(good, silent));

        Assert.Equal((silent, MediaException.NoSoundMessage), (e.InputPath, e.Message));
        AssertOnly(good, silent);
    }

    [Fact]
    public async Task One_file_alone_is_refused_without_naming_it()
    {
        var e = await Assert.ThrowsAsync<BatchInputException>(() => Merge(_dir.File("one.mp3")));

        Assert.Equal((null, AudioMerge.NeedsTwoMessage), (e.InputPath, e.Message));
    }

    [Fact]
    public async Task More_than_50_files_are_refused_before_any_is_read()
    {
        var never = Fake((_, _) => throw new InvalidOperationException("a tool was started"));
        var inputs = Enumerable.Range(1, 51).Select(i => _dir.Combine($"{i}.mp3")).ToArray();

        var e = await Assert.ThrowsAsync<BatchInputException>(() => Op(never).RunAsync(inputs, null, CancellationToken.None));

        Assert.Equal((null, AudioMerge.TooManyFilesMessage), (e.InputPath, e.Message));
    }

    [Fact]
    public async Task More_than_12_hours_in_total_are_refused_before_anything_is_encoded()
    {
        string[] inputs = [_dir.File("1.mp3"), _dir.File("2.mp3")];

        var e = await Assert.ThrowsAsync<BatchInputException>(() =>
            Op(Fake((_, _) => throw new InvalidOperationException("ffmpeg was started"), seconds: 21_601)).RunAsync(inputs, null, CancellationToken.None));

        Assert.Equal((null, AudioMerge.TooLongTogetherMessage), (e.InputPath, e.Message));
        AssertOnly(inputs);
    }

    [Fact]
    public async Task Fifty_files_with_long_paths_are_joined_with_one_input_each_and_no_concat_list()
    {
        var tone = await Tone("tone.wav", 400, 0.2);
        // As long as Explorer lets a path get (259 characters).
        var inputs = Enumerable.Range(1, 50).Select(i => _dir.Combine(i.ToString("00", CultureInfo.InvariantCulture).PadRight(255 - _dir.Path.Length - 1, 'n') + ".wav")).ToArray();
        foreach (var input in inputs)
            File.Copy(tone, input);
        IReadOnlyList<string> arguments = [];
        var spy = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, (tool, args, timeout, line, ct) =>
        {
            if (tool == TestFfmpeg.Instance.FfmpegPath)
                arguments = args;
            return TestFfmpeg.Instance.Run(tool, args, timeout, line, ct);
        });

        var output = await Op(spy).RunAsync(inputs, null, CancellationToken.None);

        Assert.Equal(10, (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)).Duration.TotalSeconds, 0.2);
        Assert.Equal(inputs.Select(Ffmpeg.FileUrl), arguments.Where((_, i) => i > 0 && arguments[i - 1] == "-i"));
        Assert.DoesNotContain("-f concat", string.Join(' ', arguments), StringComparison.Ordinal);
        Assert.Equal(50, arguments.Count(a => a == Ffmpeg.Demuxers));
        Assert.DoesNotContain("concat", Ffmpeg.Demuxers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paths_too_long_together_for_a_windows_command_line_are_refused_clearly()
    {
        var folder = Path.Combine([_dir.Path, .. Enumerable.Repeat(new string('d', 200), 4)]);
        Directory.CreateDirectory(folder);
        var inputs = Enumerable.Range(1, 50).Select(i => Path.Combine(folder, $"{i}.mp3")).ToArray();
        foreach (var input in inputs)
            await File.WriteAllTextAsync(input, "x");

        var e = await Assert.ThrowsAsync<BatchInputException>(() =>
            Op(Fake((_, _) => throw new InvalidOperationException("ffmpeg was started"))).RunAsync(inputs, null, CancellationToken.None));

        Assert.Equal((null, AudioMerge.PathsTooLongMessage), (e.InputPath, e.Message));
        Assert.Equal(50, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task A_failure_while_joining_speaks_of_the_files_and_leaves_no_partial_output()
    {
        string[] inputs = [_dir.File("1.mp3"), _dir.File("2.mp3")];
        var failing = Fake((_, arguments) =>
        {
            File.WriteAllText(arguments[^1]["file:".Length..], "half");
            return new ExternalToolResult(1, "", "Conversion failed!", false, false);
        });

        var e = await Assert.ThrowsAsync<MediaException>(() => Op(failing).RunAsync(inputs, null, CancellationToken.None));

        Assert.Equal(AudioMerge.MergeFailedMessage, e.Message);
        Assert.IsType<FfmpegException>(e.InnerException);
        AssertOnly(inputs);
    }

    [Fact]
    public async Task A_percent_sign_in_the_name_is_kept()
    {
        var output = await Merge(await Tone("50%off.wav", 400, 1), await Tone("60%d.wav", 400, 1));

        Assert.Equal(_dir.Combine("50%off (merged).m4a"), output);
        Assert.True(File.Exists(output));
    }

    private void AssertOnly(params string[] inputs) =>
        Assert.Equal(inputs.Order(StringComparer.Ordinal), Directory.GetFiles(_dir.Path).Order(StringComparer.Ordinal));

    // A sine tone whose type goes by the name's extension.
    private async Task<string> Tone(string name, int frequency, double seconds, params string[] options)
    {
        var path = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", string.Create(CultureInfo.InvariantCulture, $"sine=frequency={frequency}:sample_rate=48000:duration={seconds}"),
            .. options, "file:" + path]);
        return path;
    }

    // ffprobe answers "an MP3 of so many seconds" without reading the file; ffmpeg is what the test says.
    private static Ffmpeg Fake(Func<string, IReadOnlyList<string>, ExternalToolResult> ffmpeg, int seconds = 1) =>
        new(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, (tool, arguments, _, _, _) =>
            Task.FromResult(tool == TestFfmpeg.Instance.FfprobePath
                ? new ExternalToolResult(0, JsonSerializer.Serialize(new
                {
                    streams = new[] { new { index = 0, codec_type = "audio", codec_name = "mp3", channels = 2, sample_rate = "44100" } },
                    format = new { duration = seconds.ToString(CultureInfo.InvariantCulture) },
                }), "", false, false)
                : ffmpeg(tool, arguments)));

    // The pitch of half a second of a pure tone from a time on: it crosses zero upwards once a cycle.
    private async Task<double> Frequency(string path, double from)
    {
        var raw = Path.Combine(_dir.Path, $"{Guid.NewGuid():N}.raw");
        await TestFfmpeg.RunRawAsync("-ss", from.ToString(CultureInfo.InvariantCulture), "-t", "0.5", "-i", path, "-ac", "1", "-ar", "48000", "-f", "s16le", raw);
        var bytes = await File.ReadAllBytesAsync(raw);
        File.Delete(raw);
        var samples = Enumerable.Range(0, bytes.Length / 2).Select(i => BitConverter.ToInt16(bytes, i * 2)).ToArray();
        var crossings = samples.Zip(samples.Skip(1)).Count(pair => pair.First < 0 && pair.Second >= 0);
        return crossings / (samples.Length / 48_000.0);
    }
}
