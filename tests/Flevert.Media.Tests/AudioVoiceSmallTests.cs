using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary><c>Small file for voice</c> (docs/specs/media.md, <c>audio.voice-small</c>).</summary>
public sealed class AudioVoiceSmallTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op() => AudioVoiceSmall.Create(TestFfmpeg.Instance).OfType<IOperation>().Single();

    [Fact]
    public void It_is_offered_for_every_audio_type_in_the_main_menu()
    {
        var op = Op();

        Assert.Equal(("audio.voice-small", "Small file for voice"), (op.Id, op.MenuPath));
        Assert.Equal(MediaJob.AudioExtensions, op.Extensions);
        Assert.False(op is IMenuPlacement);
    }

    [Theory]
    [InlineData("talk.wav", "talk (voice).mp3")]
    [InlineData("50%off.wav", "50%off (voice).mp3")]
    public async Task A_recording_becomes_a_small_mono_mp3_with_its_title(string name, string expected)
    {
        var input = await Fixtures.CopyAsync(Fixtures.WavAsync(), _dir, name);
        var reports = new List<FileProgress>();

        var output = await Op().RunAsync(input, new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(_dir.Combine(expected), output);
        var info = await TestFfmpeg.Instance.ProbeAsync(output, CancellationToken.None);
        Assert.Equal(("mp3", 1), (info.MainAudio!.Codec, info.MainAudio.Channels));
        Assert.InRange(info.MainAudio.BitRate!.Value, 47_000, 49_000);
        Assert.Equal(10, info.Duration.TotalSeconds, 1);
        Assert.Equal("Tone", info.Tags["title"]);
        Assert.NotEmpty(reports);
    }

    [Fact]
    public async Task Rumble_below_a_voice_is_turned_down()
    {
        var rumble = _dir.Combine("rumble.wav");
        await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "sine=frequency=20:sample_rate=44100:duration=3", "-f", "wav", rumble);

        var output = await Op().RunAsync(rumble, CancellationToken.None);

        Assert.True(await MaxVolume(output) < await MaxVolume(rumble) - 12);
    }

    [Fact]
    public async Task A_file_that_would_not_get_smaller_is_skipped_and_nothing_is_written()
    {
        var input = _dir.Combine("call.opus");
        await TestFfmpeg.RunRawAsync("-i", await Fixtures.WavAsync(), "-ac", "1", "-c:a", "libopus", "-b:a", "16k", "-f", "opus", input);

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(AudioVoiceSmall.NotSmallerMessage, e.Message);
        Assert.Equal([input], Directory.GetFileSystemEntries(_dir.Path));
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.wav\n#EXT-X-ENDLIST\n")]
    [InlineData("ffconcat version 1.0\nfile private.wav\n")]
    public async Task A_playlist_disguised_as_a_recording_is_refused_and_nothing_is_written(string content)
    {
        var real = await Fixtures.CopyAsync(Fixtures.WavAsync(), _dir, "private.wav");
        var input = _dir.File("talk.mp3", content);

        var e = await Assert.ThrowsAsync<MediaException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.UnreadableMessage, e.Message);
        Assert.Equal(new[] { real, input }.Order(), Directory.GetFileSystemEntries(_dir.Path).Order());
    }

    private static async Task<double> MaxVolume(string path)
    {
        var log = await TestFfmpeg.Instance.MeasureAsync(path, ["-af", "volumedetect"], TimeSpan.FromSeconds(10), null, CancellationToken.None);
        var value = log.Split("max_volume: ")[1].Split(" dB")[0];
        return double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
