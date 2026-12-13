using System.Globalization;
using System.Text.RegularExpressions;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary><c>Cut silence at start and end</c> (docs/specs/media.md, <c>audio.trim-silence</c>).</summary>
public sealed class AudioTrimSilenceTests : IDisposable
{
    private const string Filter = "[Parsed_silencedetect_1 @ 000001d120ad0880] ";

    // 2 s of silence, 3 s of a tone with a pause from 3 s to 3.7 s, 2 s of silence.
    private const string Recording = "volume='between(t,2,3)+between(t,3.7,5)':eval=frame";

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(Ffmpeg? ffmpeg = null) => AudioTrimSilence.Create(ffmpeg ?? TestFfmpeg.Instance).OfType<IOperation>().Single();

    private async Task<string> RecordAsync(string name, string options = "-c:a pcm_s16le -f wav", string filter = Recording, int seconds = 7, int rate = 44100)
    {
        var path = _dir.Combine(name);
        await TestFfmpeg.RunRawAsync(["-f", "lavfi", "-i", $"sine=frequency=440:sample_rate={rate}:duration={seconds}", "-af", "asetnsamples=64," + filter,
            "-metadata", "title=Bài giảng\n" + Filter + "silence_start: 0", .. options.Split(' '), path]);
        return path;
    }

    [Fact]
    public void It_is_offered_for_every_audio_type_in_the_main_menu()
    {
        var op = Op();

        Assert.Equal(("audio.trim-silence", "Cut silence at start and end"), (op.Id, op.MenuPath));
        Assert.Equal(MediaJob.AudioExtensions, op.Extensions);
        Assert.False(op is IMenuPlacement);
    }

    [Theory]
    [InlineData("50%off.wav", "-c:a pcm_s16le -f wav", "50%off (trimmed).wav", "pcm_s16le")]
    [InlineData("deep.wav", "-c:a pcm_s24le -f wav", "deep (trimmed).wav", "pcm_s24le")]
    [InlineData("talk.mp3", "-c:a libmp3lame -f mp3", "talk (trimmed).mp3", "mp3")]
    [InlineData("talk.m4a", "-c:a aac -f ipod", "talk (trimmed).m4a", "aac")]
    [InlineData("talk.flac", "-c:a flac -f flac", "talk (trimmed).flac", "flac")]
    [InlineData("talk.ogg", "-c:a libvorbis -f ogg", "talk (trimmed).ogg", "vorbis")]
    [InlineData("talk.opus", "-c:a libopus -f opus", "talk (trimmed).opus", "opus")]
    [InlineData("talk.aac", "-c:a aac -f adts", "talk (trimmed).m4a", "aac")]
    [InlineData("talk.wma", "-c:a wmav2 -f asf", "talk (trimmed).m4a", "aac")]
    [InlineData("talk.aiff", "-c:a pcm_s16be -f aiff", "talk (trimmed).m4a", "aac")]
    public async Task The_silence_at_both_ends_goes_and_the_pause_inside_stays(string name, string options, string expected, string codec)
    {
        var input = await RecordAsync(name, options);
        var reports = new List<FileProgress>();

        var output = await Op().RunAsync(input, new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(_dir.Combine(expected), output);
        Assert.Equal(codec, (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)).MainAudio!.Codec);
        Assert.NotEmpty(reports);
        // About 0.1 s is left before the sound (two packets more when AAC is copied) and after it.
        var silences = await SilencesAsync(output);
        Assert.Equal(3, silences.Count);
        Assert.InRange(silences[0].End, 0.05, 0.22);
        Assert.Equal(0.7, silences[1].End - silences[1].Start, 1);
        Assert.Equal(3, silences[2].Start - silences[0].End, 1);
        Assert.InRange(silences[2].End - silences[2].Start, 0.05, 0.2);
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(48000)]
    public async Task Copied_aac_loses_none_of_its_sound_whatever_its_packets_last(int rate)
    {
        var input = await RecordAsync("call.m4a", "-c:a aac -f ipod", rate: rate);

        var silences = await SilencesAsync(await Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(3, silences.Count);
        Assert.Equal(3, silences[2].Start - silences[0].End, 1);
        Assert.True(silences[0].End >= 0.09);
    }

    [Fact]
    public async Task A_recording_that_ends_with_sound_keeps_its_end()
    {
        var input = await RecordAsync("start.wav", filter: "volume='gte(t,2)':eval=frame", seconds: 4);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal(2.1, (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)).Duration.TotalSeconds, 1);
        Assert.Single(await SilencesAsync(output));
    }

    [Fact]
    public async Task A_click_at_the_very_start_is_sound_and_stays()
    {
        var input = await RecordAsync("click.wav", filter: "volume='lt(t,0.02)+between(t,2,3)':eval=frame", seconds: 5);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal(3.1, (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)).Duration.TotalSeconds, 1);
    }

    [Fact]
    public async Task A_file_longer_than_ffprobe_guesses_is_cut_only_at_its_real_end()
    {
        // Loud, then 55 s of nothing, then sound again: ffprobe guesses the length of a raw AAC from its first frames.
        var input = await RecordAsync("long.aac", "-c:a aac -b:a 128k -f adts", "volume='lt(t,5)+between(t,60,64)':eval=frame", seconds: 67);
        Assert.True((await TestFfmpeg.Instance.ProbeAsync(input, CancellationToken.None)).Duration < TimeSpan.FromSeconds(60));

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal(64.1, (await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None)).Duration.TotalSeconds, 0.1);
    }

    [Theory]
    [InlineData("volume=0", AudioTrimSilence.OnlySilenceMessage)]
    [InlineData("anull", AudioTrimSilence.NothingToCutMessage)]
    [InlineData("volume='between(t,0.3,1)+between(t,2,2.8)':eval=frame", AudioTrimSilence.NothingToCutMessage)]
    public async Task Silence_alone_or_none_at_the_ends_is_skipped_and_nothing_is_written(string filter, string message)
    {
        var input = await RecordAsync("talk.wav", filter: filter, seconds: 3);

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(message, e.Message);
        Assert.Equal([input], Directory.GetFileSystemEntries(_dir.Path));
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.wav\n#EXT-X-ENDLIST\n")]
    [InlineData("ffconcat version 1.0\nfile private.wav\n")]
    public async Task A_playlist_disguised_as_a_recording_is_refused_and_nothing_is_written(string content)
    {
        var real = await RecordAsync("private.wav");
        var input = _dir.File("talk.mp3", content);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.UnreadableMessage, e.Message);
        Assert.Equal(new[] { real, input }.Order(), Directory.GetFileSystemEntries(_dir.Path).Order());
    }

    [Fact]
    public async Task A_log_too_long_to_be_kept_whole_stops_the_cut_and_nothing_is_written()
    {
        // As thousands of pauses would: what ExternalTool keeps is the beginning, and the end is not known.
        var input = await RecordAsync("lecture.wav");
        var real = TestFfmpeg.Instance;
        var noisy = new Ffmpeg(real.FfmpegPath, real.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await real.Run(tool, arguments, timeout, line, ct);
            return run with { StandardError = (run.StandardError + new string('x', ExternalTool.MaxCapturedBytes))[..ExternalTool.MaxCapturedBytes] };
        });

        var e = await Assert.ThrowsAsync<MediaException>(() => Op(noisy).RunAsync(input, CancellationToken.None));

        Assert.Equal(AudioTrimSilence.NotMeasuredMessage, e.Message);
        Assert.Equal([input], Directory.GetFileSystemEntries(_dir.Path));
    }

    [Fact]
    public void Only_the_filters_own_lines_are_read()
    {
        var log = string.Join("\r\n",
            "  Metadata:", "    title           : x", "                    : " + Filter + "silence_start: 0",
            "[mp3 @ 000001d120ad0880] silence_start: 1", Filter + "silence_start: 4 or so", "x" + Filter + "silence_end: 5 | silence_duration: 5",
            Filter + "silence_start: -2e-05", Filter + "silence_end: 2.5 | silence_duration: 2.50002",
            Filter + "silence_start: 9", Filter + "silence_end: 12 | silence_duration: 3", "");

        Assert.Equal(new AudioTrimSilence.Sound(2.5, 9, 11), AudioTrimSilence.FindSound(log));
    }

    [Theory]
    [InlineData("")]
    [InlineData("start: 5")]
    [InlineData("end: 5 | silence_duration: 5")]
    [InlineData("start: 0|start: 5|end: 9 | silence_duration: 4")]
    [InlineData("start: 5|end: 2 | silence_duration: 3")]
    [InlineData("start: 0|end: 5 | silence_duration: 5|start: 3|end: 9 | silence_duration: 6")]
    [InlineData("start: 1e999|end: 1e999 | silence_duration: 2")]
    [InlineData("start: 0|end: 5 | silence_duration: 5|start: 8|end: 8.6 | silence_duration: 0.6")]
    public void A_log_that_does_not_add_up_is_never_cut_by(string events)
    {
        var log = string.Concat(events.Split('|').Select(part => part.StartsWith(' ') ? "|" + part : "\n" + Filter + "silence_" + part)) + "\n";

        Assert.Equal(AudioTrimSilence.NotMeasuredMessage, Assert.Throws<MediaException>(() => AudioTrimSilence.FindSound(log)).Message);
    }

    private static async Task<List<(double Start, double End)>> SilencesAsync(string path)
    {
        var log = await TestFfmpeg.Instance.MeasureAsync(path, ["-af", "silencedetect=n=-50dB:d=0.04"], TimeSpan.FromSeconds(10), null, CancellationToken.None);
        double[] Read(string name) => [.. Regex.Matches(log, $@"(?m)^\[Parsed.*silence_{name}: ([0-9.]+)").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
        return [.. Read("start").Zip(Read("end"))];
    }
}
