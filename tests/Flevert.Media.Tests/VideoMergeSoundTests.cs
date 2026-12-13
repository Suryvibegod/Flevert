using Flevert.Core;

namespace Flevert.Media.Tests;

/// <summary>A clip whose sound changes part way (recordings put end to end) must never lose a part of the merge silently.</summary>
public sealed class VideoMergeSoundTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task A_clip_whose_sound_changes_rate_and_channels_midway_stops_the_merge_and_writes_nothing()
    {
        var parts = new List<byte>();
        foreach (var (rate, channels) in new[] { (48_000, 2), (22_050, 1) })
        {
            var part = _dir.Combine($"part-{rate}.ts");
            await TestFfmpeg.RunRawAsync("-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=2", "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate={rate}:duration=2",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "mp2", "-ac", $"{channels}", "-f", "mpegts", part);
            parts.AddRange(await File.ReadAllBytesAsync(part));
            File.Delete(part);
        }

        var joined = _dir.Combine("a.mts");
        await File.WriteAllBytesAsync(joined, [.. parts]);
        var other = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "b.mp4");
        var merge = MediaOperations.Create(TestFfmpeg.Instance).OfType<IBatchOperation>().Single(op => op.Id == "video.merge");

        await Assert.ThrowsAsync<MediaException>(() => merge.RunAsync([joined, other], null, CancellationToken.None));

        Assert.Equal(["a.mts", "b.mp4"], Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }
}
