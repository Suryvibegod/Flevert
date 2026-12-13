using System.Globalization;
using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Media.Tests;

/// <summary>
/// <c>Trim &gt; Choose start and end…</c>: the times typed, one question for the batch when the user agrees, and what
/// happens without an answer (docs/specs/media.md, "Trim"). The cut itself is <see cref="MediaTrim"/>'s: a fake here.
/// </summary>
public sealed class MediaTrimAskTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public void It_is_under_trim_in_the_video_tools_and_in_the_audio_menu()
    {
        var video = Assert.IsType<MediaTrimChoose>(Assert.Single(MediaTrimAsk.ForVideo(TestFfmpeg.Instance)));
        var audio = Assert.IsType<MediaTrimChoose>(Assert.Single(MediaTrimAsk.ForAudio(TestFfmpeg.Instance)));

        Assert.Equal(("video.trim", "Trim/Choose start and end…", MenuCascade.VideoTools), (video.Id, video.MenuPath, video.Cascade));
        Assert.Equal(("audio.trim", "Trim/Choose start and end…", MenuCascade.Main), (audio.Id, audio.MenuPath, audio.Cascade));
        Assert.Equal(MediaJob.VideoExtensions, video.Extensions);
        Assert.Equal(MediaJob.AudioExtensions, audio.Extensions);
        Assert.Equal("video.trim", video.WithPrompt(TrimPrompts.NoWindow).Id);
        Assert.Equal("audio.trim", audio.WithPrompt(TrimPrompts.NoWindow).Id);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("90", 90_000)]
    [InlineData("90.5", 90_500)]
    [InlineData(" 90 ", 90_000)]
    [InlineData("1:30", 90_000)]
    [InlineData("01:30.25", 90_250)]
    [InlineData("0:05", 5_000)]
    [InlineData("1:5", 65_000)]
    [InlineData("75:00", 4_500_000)]
    [InlineData("1:02:03", 3_723_000)]
    [InlineData("1:02:03.004", 3_723_004)]
    [InlineData("000000", 0)]
    public void Seconds_minutes_and_hours_are_read(string text, int milliseconds)
    {
        Assert.True(TrimPrompts.TryParse(text, out var time));
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), time);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("-1:30")]
    [InlineData("abc")]
    [InlineData("90s")]
    [InlineData("90,5")]
    [InlineData("1e3")]
    [InlineData("0x10")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1 30")]
    [InlineData("1: 30")]
    [InlineData(".")]
    [InlineData(".5")]
    [InlineData("5.")]
    [InlineData("1.2.3")]
    [InlineData("1.5:30")]
    [InlineData(":")]
    [InlineData(":30")]
    [InlineData("1:")]
    [InlineData("1::30")]
    [InlineData("1:60")]
    [InlineData("1:60:00")]
    [InlineData("1:00:60")]
    [InlineData("1:2:3:4")]
    [InlineData("1:030")]
    [InlineData("\u0663\u0660")] // Arabic-Indic digits
    [InlineData("\uFF11:\uFF13\uFF10")] // full-width digits
    [InlineData("1\uFF1A30")] // full-width colon
    [InlineData("3\u200B0")] // zero-width space
    [InlineData("30\n-i x")]
    [InlineData("30%")]
    [InlineData("99999999999999999999")]
    [InlineData("99999999999999999999:00")]
    [InlineData("99999999999999999999:00:00")]
    [InlineData("0.99999999999999999999999999999999999")]
    public void Anything_else_is_not_a_time(string text)
    {
        Assert.False(TrimPrompts.TryParse(text, out var time));
        Assert.Equal(TimeSpan.Zero, time);
    }

    [Fact]
    public void The_largest_time_that_can_be_typed_does_not_overflow()
    {
        Assert.True(TrimPrompts.TryParse("999999:59:59.999999", out var time));
        Assert.True(time > MediaInfo.MaxDuration);
        Assert.Equal(new TrimProblem(TrimPrompts.PastTheEndMessage(Minute), AtEnd: true), TrimPrompts.Problem("", "999999:59:59", Minute, 1, out _));
    }

    [Fact]
    public void The_decimal_point_does_not_follow_the_language_of_windows()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("vi-VN");

            Assert.True(TrimPrompts.TryParse("1:30.5", out var time));
            Assert.Equal(TimeSpan.FromSeconds(90.5), time);
            Assert.Equal("1:30.5", TrimPrompts.Text(time));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void An_empty_start_is_the_beginning_and_an_empty_end_the_end_of_each_file()
    {
        Assert.Null(TrimPrompts.Problem("", "0:30", Minute, 1, out var fromBeginning));
        Assert.Equal(Range(0, 30), fromBeginning);

        // Not this file's length: the same answer may be used for a longer one.
        Assert.Null(TrimPrompts.Problem("10", " ", Minute, 3, out var toEnd));
        Assert.Equal(new TrimRange(TimeSpan.FromSeconds(10), TrimPrompts.EndOfFile), toEnd);
    }

    [Theory]
    [InlineData("x", "30", TrimPrompts.StartNotATimeMessage, false)]
    [InlineData("-1", "30", TrimPrompts.StartNotATimeMessage, false)]
    [InlineData("10", "x", TrimPrompts.EndNotATimeMessage, true)]
    [InlineData("30", "30", TrimPrompts.EndBeforeStartMessage, true)]
    [InlineData("30", "10", TrimPrompts.EndBeforeStartMessage, true)]
    [InlineData("", "0", TrimPrompts.EndBeforeStartMessage, true)]
    [InlineData("", "", TrimPrompts.WholeFileMessage, false)]
    [InlineData("0", "1:00", TrimPrompts.WholeFileMessage, false)]
    [InlineData("0:59", "1:00", null, false)]
    public void The_dialog_says_what_is_wrong_and_in_which_field(string start, string end, string? message, bool atEnd)
    {
        Assert.Equal(message is null ? null : new TrimProblem(message, atEnd), TrimPrompts.Problem(start, end, Minute, 1, out _));
    }

    [Fact]
    public void A_time_past_the_length_is_refused_for_one_file_but_an_end_may_suit_the_longer_ones_of_a_batch()
    {
        var past = TrimPrompts.PastTheEndMessage(Minute);
        Assert.Equal(new TrimProblem(past, AtEnd: true), TrimPrompts.Problem("10", "1:01", Minute, 1, out _));
        Assert.Equal(new TrimProblem(past, AtEnd: false), TrimPrompts.Problem("1:00", "", Minute, 1, out _));
        Assert.Equal(new TrimProblem(past, AtEnd: false), TrimPrompts.Problem("1:30", "2:00", Minute, 4, out _));

        Assert.Null(TrimPrompts.Problem("10", "2:00", Minute, 4, out var range));
        Assert.Equal(Range(10, 120), range);
    }

    [Theory]
    [InlineData(5_000, "0:05")]
    [InlineData(90_000, "1:30")]
    [InlineData(29_970, "0:29.97")]
    [InlineData(3_723_456, "1:02:03.45")] // rounded down, so the length shown is never past the end
    [InlineData(43_200_000, "12:00:00")]
    public void The_length_is_shown_as_it_can_be_typed_back(int milliseconds, string text)
    {
        var length = TimeSpan.FromMilliseconds(milliseconds);

        Assert.Equal(text, TrimPrompts.Text(length));
        Assert.True(TrimPrompts.TryParse(text, out var typed));
        Assert.True(typed <= length);
    }

    [Fact]
    public async Task Five_files_ask_once_when_the_times_are_for_all_of_them()
    {
        var prompt = new FakePrompt(Answer(10, 30, files: 5));
        var cut = new FakeTrim(_ => Minute);
        var op = Op(cut, prompt);

        await Task.WhenAll(Enumerable.Range(1, 5).Select(i => op.RunAsync($@"C:\clips\{i}.mp4", CancellationToken.None)));

        Assert.Equal(Minute, Assert.Single(prompt.Questions).Duration);
        Assert.Equal(Enumerable.Repeat(Range(10, 30), 5), cut.Written.Select(w => w.Range));
        Assert.All(cut.Written, w => Assert.True(w.IsVideo));
    }

    [Fact]
    public async Task Times_for_one_file_are_asked_again_for_the_next_and_files_in_progress_are_counted()
    {
        var prompt = new FakePrompt(Answer(10, 30));
        var slow = new TaskCompletionSource();
        var cut = new FakeTrim(_ => Minute) { BeforeWriting = path => path == @"C:\a.mp4" ? slow.Task : Task.CompletedTask };
        var op = Op(cut, prompt);

        var first = op.RunAsync(@"C:\a.mp4", CancellationToken.None);
        await op.RunAsync(@"C:\b.mp4", CancellationToken.None);
        slow.SetResult();
        await first;
        await op.RunAsync(@"C:\c.mp4", CancellationToken.None);

        Assert.Equal([0, 1, 0], prompt.Questions.Select(q => q.AnsweredInProgress));
        Assert.Equal([@"C:\a.mp4", @"C:\b.mp4", @"C:\c.mp4"], prompt.Questions.Select(q => q.InputPath));
    }

    [Fact]
    public async Task Shared_times_are_held_to_the_length_of_each_file_and_one_too_short_fails_alone()
    {
        var prompt = new FakePrompt(Answer(10, 50, files: 4));
        var lengths = new Dictionary<string, int> { [@"C:\a.mp4"] = 60, [@"C:\b.mp4"] = 20, [@"C:\short.mp4"] = 10, [@"C:\c.mp4"] = 120 };
        var cut = new FakeTrim(path => TimeSpan.FromSeconds(lengths[path]));
        var op = Op(cut, prompt);

        await op.RunAsync(@"C:\a.mp4", CancellationToken.None);
        await op.RunAsync(@"C:\b.mp4", CancellationToken.None);
        var failure = await Assert.ThrowsAsync<MediaException>(() => op.RunAsync(@"C:\short.mp4", CancellationToken.None));
        await op.RunAsync(@"C:\c.mp4", CancellationToken.None);

        Assert.Equal(TrimPrompts.TooShortMessage(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)), failure.Message);
        Assert.Equal([Range(10, 50), Range(10, 20), Range(10, 50)], cut.Written.Select(w => w.Range));
        Assert.Single(prompt.Questions);
    }

    [Fact]
    public async Task An_end_left_empty_is_the_end_of_each_file_and_not_of_the_first()
    {
        var prompt = new FakePrompt(new TrimAnswer(new TrimRange(TimeSpan.FromSeconds(5), TrimPrompts.EndOfFile), 2));
        var cut = new FakeTrim(path => TimeSpan.FromSeconds(path == @"C:\a.mp3" ? 20 : 90));
        var op = Op(cut, prompt, isVideo: false);

        await op.RunAsync(@"C:\a.mp3", CancellationToken.None);
        await op.RunAsync(@"C:\b.mp3", CancellationToken.None);

        Assert.Equal([Range(5, 20), Range(5, 90)], cut.Written.Select(w => w.Range));
        Assert.All(cut.Written, w => Assert.False(w.IsVideo));
    }

    [Fact]
    public async Task A_file_no_longer_than_the_part_to_keep_is_skipped()
    {
        var cut = new FakeTrim(_ => TimeSpan.FromSeconds(20));
        var op = Op(cut, new FakePrompt(Answer(0, 30)));

        var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() => op.RunAsync(@"C:\a.mp4", CancellationToken.None));

        Assert.Equal(TrimPrompts.NothingToCutMessage, skipped.Message);
        Assert.Empty(cut.Written);
    }

    [Fact]
    public async Task A_file_that_fails_is_no_longer_counted_as_in_progress()
    {
        var prompt = new FakePrompt(Answer(30, 40));
        var op = Op(new FakeTrim(_ => TimeSpan.FromSeconds(20)), prompt);

        await Assert.ThrowsAsync<MediaException>(() => op.RunAsync(@"C:\a.mp4", CancellationToken.None));
        await Assert.ThrowsAsync<MediaException>(() => op.RunAsync(@"C:\b.mp4", CancellationToken.None));

        Assert.Equal([0, 0], prompt.Questions.Select(q => q.AnsweredInProgress));
    }

    [Fact]
    public async Task Cancel_skips_the_file_and_cancel_for_all_skips_them_all_with_one_question()
    {
        var prompt = new FakePrompt(new TrimAnswer(null, 3));
        var cut = new FakeTrim(_ => Minute);
        var op = Op(cut, prompt);

        foreach (var file in new[] { @"C:\a.mp4", @"C:\b.mp4", @"C:\c.mp4" })
        {
            var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() => op.RunAsync(file, CancellationToken.None));
            Assert.Equal(TrimPrompts.NoTimesMessage, skipped.Message);
        }

        Assert.Single(prompt.Questions);
        Assert.Empty(cut.Written);
    }

    [Fact]
    public async Task A_cancelled_batch_asks_nothing()
    {
        var prompt = new FakePrompt(Answer(10, 30));
        var op = Op(new FakeTrim(_ => Minute), prompt);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => op.RunAsync(@"C:\a.mp4", new CancellationToken(canceled: true)));

        Assert.Empty(prompt.Questions);
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(10, 10)]
    [InlineData(20, 10)]
    public async Task A_prompt_cannot_hand_over_times_out_of_order(int start, int end)
    {
        var cut = new FakeTrim(_ => Minute);
        var op = Op(cut, new FakePrompt(Answer(start, end)));

        await Assert.ThrowsAsync<ArgumentException>(() => op.RunAsync(@"C:\a.mp4", CancellationToken.None));

        Assert.Empty(cut.Written);
    }

    [Fact]
    public async Task Without_a_window_each_file_fails_at_once_rather_than_wait()
    {
        // FLEVERT_HEADLESS: flevert.exe keeps the catalog's operation, which has no window to ask in.
        var cut = new FakeTrim(_ => Minute);
        var op = new MediaTrimChoose(isVideo: true, cut.RunAsync);

        foreach (var file in new[] { @"C:\a.mp4", @"C:\b.mp4" })
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => op.RunAsync(file, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TrimPrompts.NoWindowMessage, failure.Message);
        }

        Assert.Empty(cut.Written);
    }

    private static MediaTrimChoose Op(FakeTrim cut, ITrimPrompt prompt, bool isVideo = true) =>
        new MediaTrimChoose(isVideo, cut.RunAsync).WithPrompt(prompt);

    private static TrimRange Range(double start, double end) => new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end));

    private static TrimAnswer Answer(double start, double end, int files = 1) => new(Range(start, end), files);

    private sealed class FakePrompt(TrimAnswer answer) : ITrimPrompt
    {
        public List<TrimQuestion> Questions { get; } = [];

        public async Task<TrimAnswer> AskAsync(TrimQuestion question, CancellationToken ct)
        {
            lock (Questions)
                Questions.Add(question);
            await Task.Yield();
            return answer;
        }
    }

    /// <summary>Stands in for <see cref="MediaTrim.RunAsync"/>: asks for the range, then notes it instead of cutting.</summary>
    private sealed class FakeTrim(Func<string, TimeSpan> length)
    {
        public List<(string Path, bool IsVideo, TrimRange Range)> Written { get; } = [];

        public Func<string, Task> BeforeWriting { get; init; } = _ => Task.CompletedTask;

        public async Task<string> RunAsync(
            string inputPath, bool isVideo, Func<MediaInfo, CancellationToken, Task<TrimRange>> choose, IProgress<FileProgress>? progress, CancellationToken ct)
        {
            var range = await choose(new MediaInfo(length(inputPath), null, [], new Dictionary<string, string>(), null), ct);
            await BeforeWriting(inputPath);
            lock (Written)
                Written.Add((inputPath, isVideo, range));
            return inputPath;
        }
    }
}
