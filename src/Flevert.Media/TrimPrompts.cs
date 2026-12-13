using System.Globalization;
using System.Text.RegularExpressions;

namespace Flevert.Media;

/// <param name="InputPath">The file the times are for.</param>
/// <param name="Duration">How long it is.</param>
/// <param name="AnsweredInProgress">Files of this batch that already have their times and are still being worked on; the
/// dialog leaves them out of the count it offers the times for ("Use these times for all 4 files").</param>
public sealed record TrimQuestion(string InputPath, TimeSpan Duration, int AnsweredInProgress);

/// <param name="Range">The part to keep, or <c>null</c> when the user chose Cancel. Its end is
/// <see cref="TrimPrompts.EndOfFile"/> when left empty, and may be past a file's length: each file is held to its own.</param>
/// <param name="Files">How many files of the batch the answer is for, the one asked about included.</param>
public sealed record TrimAnswer(TrimRange? Range, int Files);

/// <param name="Message">Why the dialog does not let OK through.</param>
/// <param name="AtEnd">Whether the End field is the one to correct, rather than Start.</param>
public sealed record TrimProblem(string Message, bool AtEnd);

/// <summary>Asks the user which part to keep: the dialog of flevert.exe, or a fake in tests.</summary>
public interface ITrimPrompt
{
    /// <exception cref="InvalidOperationException">There is no way to ask (flevert.exe runs without windows).</exception>
    Task<TrimAnswer> AskAsync(TrimQuestion question, CancellationToken ct);
}

/// <summary>How the times typed are read, the checks the dialog makes before it lets OK through, and the prompt that needs no window.</summary>
public static partial class TrimPrompts
{
    public const string NoWindowMessage =
        "Flevert asks for the start and end only in a window, and it runs without windows here (FLEVERT_HEADLESS), so this file was left as it is.";

    public const string NoTimesMessage = "No start and end were given.";

    public const string StartNotATimeMessage =
        "Flevert cannot read the start: type minutes and seconds, such as 1:30, or seconds, such as 90.5.";

    public const string EndNotATimeMessage =
        "Flevert cannot read the end: type minutes and seconds, such as 1:30, or seconds, such as 90.5.";

    public const string EndBeforeStartMessage = "The end must come after the start.";

    public const string WholeFileMessage = "That is the whole file, so there is nothing to cut: type a later start or an earlier end.";

    internal const string NothingToCutMessage = "This file is no longer than the part to keep, so there is nothing to cut.";

    /// <summary>The end when the field is left empty: the end of each file, whatever its length.</summary>
    public static readonly TimeSpan EndOfFile = TimeSpan.MaxValue;

    /// <summary>Longer than any time <see cref="TryParse"/> takes.</summary>
    public const int FieldMaxLength = 32;

    /// <summary>The reason for a time past the length of the file.</summary>
    public static string PastTheEndMessage(TimeSpan duration) => $"The file is only {Text(duration)} long: type an earlier time.";

    internal static string TooShortMessage(TimeSpan duration, TimeSpan start) =>
        $"This file is only {Text(duration)} long and the part to keep starts at {Text(start)}, so nothing would be left: trim it on its own, with an earlier start.";

    /// <summary>Refuses every question, at once: nothing may wait for an answer no one can give.</summary>
    public static ITrimPrompt NoWindow { get; } = new NoWindowPrompt();

    /// <summary>
    /// Reads seconds (<c>90</c>, <c>90.5</c>), <c>mm:ss</c> or <c>h:mm:ss</c>, with a fraction or not. Only the digits 0–9,
    /// <c>:</c> and <c>.</c> count, whatever the language of Windows, so a time means the same everywhere.
    /// </summary>
    public static bool TryParse(string text, out TimeSpan time)
    {
        ArgumentNullException.ThrowIfNull(text);
        time = TimeSpan.Zero;
        var match = Time().Match(text.Trim());
        if (!match.Success)
            return false;
        // At most six digits before the point: the largest time is far below what a TimeSpan holds.
        var hours = Number(match.Groups["h"]);
        var minutes = Number(match.Groups["m"]);
        var seconds = Number(match.Groups["s"]);
        if ((match.Groups["m"].Success && seconds >= 60) || (match.Groups["h"].Success && minutes >= 60))
            return false;
        time = new TimeSpan((long)(((((hours * 60) + minutes) * 60) + seconds) * TimeSpan.TicksPerSecond));
        return true;

        static decimal Number(Group part) =>
            part.Success ? decimal.Parse(part.ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) : 0;
    }

    /// <summary>A time as it can be typed back, to the hundredth of a second and rounded down: a length shown is never past the end.</summary>
    public static string Text(TimeSpan time)
    {
        var whole = time.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
        var hundredths = time.Milliseconds / 10;
        return hundredths == 0 ? whole : whole + string.Create(CultureInfo.InvariantCulture, $".{hundredths:00}").TrimEnd('0');
    }

    /// <summary>
    /// Why the times typed cannot be used, or <c>null</c> when they can, with the <paramref name="range"/> they name: an
    /// empty start is the beginning, an empty end the end of the file.
    /// </summary>
    /// <param name="duration">The length of the file asked about.</param>
    /// <param name="files">How many files the answer is for: with several, the end may be past this one, for the longer ones.</param>
    public static TrimProblem? Problem(string start, string end, TimeSpan duration, int files, out TrimRange range)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(end);
        var from = TimeSpan.Zero;
        var to = EndOfFile;
        range = new TrimRange(from, to);
        if (!string.IsNullOrWhiteSpace(start) && !TryParse(start, out from))
            return new TrimProblem(StartNotATimeMessage, AtEnd: false);
        var hasEnd = !string.IsNullOrWhiteSpace(end);
        if (hasEnd && !TryParse(end, out to))
            return new TrimProblem(EndNotATimeMessage, AtEnd: true);
        if (from >= duration)
            return new TrimProblem(PastTheEndMessage(duration), AtEnd: false);
        if (to <= from)
            return new TrimProblem(EndBeforeStartMessage, AtEnd: true);
        if (hasEnd && to > duration && files <= 1)
            return new TrimProblem(PastTheEndMessage(duration), AtEnd: true);
        if (from == TimeSpan.Zero && (!hasEnd || (to >= duration && files <= 1)))
            return new TrimProblem(WholeFileMessage, AtEnd: false);
        range = new TrimRange(from, to);
        return null;
    }

    [GeneratedRegex(
        @"^(?:(?:(?<h>[0-9]{1,6}):)?(?<m>[0-9]{1,6}):(?<s>[0-9]{1,2}(?:\.[0-9]{1,9})?)|(?<s>[0-9]{1,6}(?:\.[0-9]{1,9})?))\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Time();

    private sealed class NoWindowPrompt : ITrimPrompt
    {
        public Task<TrimAnswer> AskAsync(TrimQuestion question, CancellationToken ct) =>
            Task.FromException<TrimAnswer>(new InvalidOperationException(NoWindowMessage));
    }
}

/// <summary>
/// The times of one batch, as <c>BatchWatermarks</c> for the watermark text: one question at a time, and an answer given
/// for N files serves the next N − 1 files without asking again.
/// </summary>
#pragma warning disable CA1001 // Like BatchWatermarks: the semaphore has no wait handle, and a file still waiting when the batch ends must not throw from Release.
internal sealed class BatchTrims(ITrimPrompt prompt)
#pragma warning restore CA1001
{
    private readonly SemaphoreSlim _asking = new(1, 1);
    private readonly Lock _gate = new();
    private TrimRange? _shared;
    private int _remaining;
    private int _inUse;

    /// <summary>The part of <paramref name="inputPath"/> to keep, not yet held to its length, or <c>null</c> when the user
    /// chose Cancel for it. Call <see cref="Done"/> when a file that got one is finished.</summary>
    public async Task<TrimRange?> GetAsync(string inputPath, TimeSpan duration, CancellationToken ct)
    {
        await _asking.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int inUse;
            lock (_gate)
            {
                if (_remaining > 0)
                {
                    _remaining--;
                    return Take(_shared);
                }

                inUse = _inUse;
            }

            var answer = await prompt.AskAsync(new TrimQuestion(inputPath, duration, inUse), ct).ConfigureAwait(false);
            if (answer.Range is { } range && (range.Start < TimeSpan.Zero || range.End <= range.Start))
                throw new ArgumentException(TrimPrompts.EndBeforeStartMessage, nameof(inputPath));
            lock (_gate)
            {
                _shared = answer.Range;
                _remaining = Math.Max(answer.Files, 1) - 1;
                return Take(answer.Range);
            }
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <summary>A file that got its times is finished.</summary>
    public void Done()
    {
        lock (_gate)
            _inUse--;
    }

    // Under _gate.
    private TrimRange? Take(TrimRange? range)
    {
        if (range is not null)
            _inUse++;
        return range;
    }
}
