using Flevert.Core;
using Flevert.Core.Menu;
using static Flevert.Media.Tests.VideoConvertTests;

namespace Flevert.Media.Tests;

/// <summary>Send by &gt; Email, WhatsApp, Messenger (docs/specs/media.md, v1.3.1; success criterion 6).</summary>
public sealed class VideoShareTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Send_by_offers_three_services_in_the_video_tools_menu()
    {
        var share = VideoShare.Create(TestFfmpeg.Instance).Cast<VideoShare>().ToList();

        Assert.Equal(["Send by/Email (18 MB)", "Send by/WhatsApp (16 MB)", "Send by/Messenger (25 MB)"], share.Select(op => op.MenuPath));
        Assert.Equal(["video.share-email", "video.share-whatsapp", "video.share-messenger"], share.Select(op => op.Id));
        Assert.Equal([18_000_000L, 16_000_000L, 25_000_000L], share.Select(op => op.LimitBytes));
        Assert.All(share, op => Assert.Equal(MenuCascade.VideoTools, op.Cascade));
        Assert.All(share, op => Assert.Equal(MediaJob.VideoExtensions, op.Extensions));
        Assert.All(share, op => Assert.Equal(1, op.MaxParallel));
    }

    [Theory]
    [InlineData("email", "clip (for email).mp4")]
    [InlineData("whatsapp", "clip (for WhatsApp).mp4")]
    [InlineData("messenger", "clip (for Messenger).mp4")]
    public async Task The_video_comes_out_under_the_limit_named_for_the_service(string name, string expected)
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var limit = new FileInfo(input).Length / 3;

        var output = await Share(name, limit).RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine(expected), output);
        Assert.True(new FileInfo(output).Length < limit, $"{new FileInfo(output).Length} of {limit} bytes");
        var probe = await Probe(output);
        Assert.Equal(["h264", "aac"], probe.Streams.Select(s => s.Codec));
        Assert.Equal(4, probe.Duration, 1);
        Assert.Empty(Directory.GetFileSystemEntries(Passes));
    }

    [Fact]
    public async Task Progress_runs_to_100_over_both_passes()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var reports = new List<int>();

        await Share("email", new FileInfo(input).Length / 3)
            .RunAsync(input, new SyncProgress(report => reports.Add(report.Position)), CancellationToken.None);

        Assert.Equal(100, reports[^1]);
        Assert.Equal(reports.Order(), reports);
    }

    [Theory]
    [InlineData("email", "This video is already under 18 MB: you can send it by email as it is.")]
    [InlineData("whatsapp", "This video is already under 16 MB: you can send it by WhatsApp as it is.")]
    [InlineData("messenger", "This video is already under 25 MB: you can send it by Messenger as it is.")]
    public async Task A_video_already_under_the_limit_is_skipped_and_can_be_sent_as_it_is(string name, string message)
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");

        var e = await Assert.ThrowsAsync<OperationSkippedException>(() => Share(name).RunAsync(input, CancellationToken.None));

        Assert.Equal(message, e.Message);
        AssertOnly("clip.mp4");
    }

    [Fact]
    public async Task A_video_of_exactly_the_limit_is_made_smaller()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var limit = new FileInfo(input).Length;

        var output = await Share("email", limit).RunAsync(input, CancellationToken.None);

        Assert.True(new FileInfo(output).Length < limit, $"{new FileInfo(output).Length} of {limit} bytes");
    }

    [Fact]
    public async Task A_video_too_long_for_the_limit_fails_saying_what_to_do_and_nothing_is_written()
    {
        // 4 s in 20 000 bytes leave less than 100 kbit/s.
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");

        var e = await Assert.ThrowsAsync<MediaException>(() => Share("whatsapp", 20_000).RunAsync(input, CancellationToken.None));

        Assert.Equal("Too long to fit under 16 MB for WhatsApp: the picture would be too poor to watch. Trim it first, or send a link to it.", e.Message);
        AssertOnly("clip.mp4");
    }

    [Fact]
    public async Task An_output_that_never_fits_fails_and_leaves_nothing_behind()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "clip.mp4");
        var limit = new FileInfo(input).Length / 3;
        // Every second pass comes out at the limit, as if x264 overshot.
        var overshooting = new Ffmpeg(TestFfmpeg.Instance.FfmpegPath, TestFfmpeg.Instance.FfprobePath, async (tool, arguments, timeout, line, ct) =>
        {
            var run = await TestFfmpeg.Instance.Run(tool, arguments, timeout, line, ct);
            var at = arguments.ToList().IndexOf("-pass");
            if (at >= 0 && arguments[at + 1] == "2")
            {
                await using var output = File.OpenWrite(arguments[^1]["file:".Length..]);
                output.SetLength(limit);
            }

            return run;
        });

        var e = await Assert.ThrowsAsync<MediaException>(() => Share("messenger", limit, overshooting).RunAsync(input, CancellationToken.None));

        Assert.Equal("Flevert could not make this video smaller than 25 MB for Messenger. Trim it first, or send a link to it.", e.Message);
        AssertOnly("clip.mp4");
        Assert.Empty(Directory.GetFileSystemEntries(Passes));
    }

    [Fact]
    public async Task Where_a_phone_video_was_filmed_is_not_sent_with_it()
    {
        var input = await Fixtures.CopyAsync(Fixtures.PhoneMovAsync(), _dir, "phone.mov");
        Assert.Contains("48.8577", await Tags(input), StringComparison.Ordinal);

        var output = await Share("whatsapp", new FileInfo(input).Length / 3).RunAsync(input, CancellationToken.None);

        var tags = await Tags(output);
        Assert.DoesNotContain("48.8577", tags, StringComparison.Ordinal);
        Assert.DoesNotContain("location", tags, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_percent_sign_in_the_name_is_kept()
    {
        var input = await Fixtures.CopyAsync(Fixtures.SmallClipAsync(), _dir, "50%off.mp4");

        var output = await Share("email", new FileInfo(input).Length / 3).RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("50%off (for email).mp4"), output);
        Assert.True(File.Exists(output));
    }

    [Theory]
    [InlineData("holiday.mp4", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nprivate.wav\n#EXT-X-ENDLIST\n")]
    [InlineData("holiday.mkv", "ffconcat version 1.0\nfile private.wav\n")]
    public async Task A_playlist_naming_another_recording_is_refused_and_nothing_is_written(string name, string content)
    {
        await Fixtures.CopyAsync(Fixtures.WavAsync(), _dir, "private.wav");
        var input = _dir.File(name, content);

        var e = await Assert.ThrowsAsync<MediaException>(() => Share("email", 10).RunAsync(input, CancellationToken.None));

        Assert.Equal(MediaException.UnreadableMessage, e.Message);
        AssertOnly(name, "private.wav");
    }

    private string Passes => _dir.Combine("passes");

    private VideoShare Share(string name, long? limitBytes = null, Ffmpeg? ffmpeg = null) =>
        new(ShareTarget.All.Single(target => target.Name == name), ffmpeg ?? TestFfmpeg.Instance, limitBytes, Passes);

    private void AssertOnly(params string[] names) =>
        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    private static Task<string> Tags(string path) =>
        TestFfmpeg.ProbeRawAsync("-show_entries", "format_tags:stream_tags", "-of", "json", path);
}
