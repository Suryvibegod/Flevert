using System.Globalization;
using System.Text.RegularExpressions;

namespace Flevert.Pdf;

/// <summary>
/// The pages of <c>Keep pages…</c> as the user typed them: <c>1-3, 5, 8-</c>. Parts are separated by commas or semicolons;
/// a part is a page, or a range with a hyphen or an en dash, open at either end (<c>8-</c> to the last page, <c>-3</c>
/// from the first) and read backwards when its first page is the higher (<c>5-1</c>). A page named twice is kept twice.
/// </summary>
/// <remarks>
/// The text is read into numbers here and never goes further: <see cref="For"/> writes the list again for qpdf from those
/// numbers, checked against the pages the PDF has.
/// </remarks>
public sealed partial class PageList
{
    /// <summary>The most characters the list holds: room for a long list of single pages.</summary>
    public const int MaxLength = 4_000;

    public const string EmptyMessage = "Type the pages to keep, such as 1-3, 5, 8-.";
    public const string NotPagesMessage =
        "Use page numbers and ranges separated by commas, such as 1-3, 5, 8- (8- means from page 8 to the end).";
    public const string NoPageZeroMessage = "Pages are counted from 1: there is no page 0.";
    public static readonly string TooLongMessage =
        string.Create(CultureInfo.InvariantCulture, $"The list of pages can be at most {MaxLength} characters.");
    public static readonly string TooManyMessage = string.Create(CultureInfo.InvariantCulture,
        $"The list adds up to more than {PdfDocument.MaxPages} pages; Flevert writes at most {PdfDocument.MaxPages}.");

    // null: open at that end. A number too long for an int is int.MaxValue, past the end of every PDF.
    private readonly record struct Part(int? First, int? Last);

    private readonly List<Part> _parts;

    private PageList(List<Part> parts) => _parts = parts;

    /// <summary>The list typed, or <c>null</c> with the <paramref name="problem"/> for the user.</summary>
    public static PageList? Parse(string text, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(text);
        problem = null;
        if (text.Length > MaxLength)
        {
            problem = TooLongMessage;
            return null;
        }

        var parts = new List<Part>();
        foreach (var typed in text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var match = PartSyntax().Match(typed);
            if (!match.Success)
            {
                problem = NotPagesMessage;
                return null;
            }

            var first = Number(match.Groups["first"]);
            var last = match.Groups["dash"].Success ? Number(match.Groups["last"]) : first;
            // A dash alone names no page.
            if (first is null && last is null)
                problem = NotPagesMessage;
            else if (first == 0 || last == 0)
                problem = NoPageZeroMessage;
            if (problem is not null)
                return null;
            parts.Add(new Part(first, last));
        }

        if (parts.Count > 0)
            return new PageList(parts);
        problem = EmptyMessage;
        return null;
    }

    /// <summary>Why <paramref name="text"/> cannot be used for a PDF of <paramref name="pageCount"/> pages, or <c>null</c>.</summary>
    public static string? Problem(string text, int pageCount)
    {
        if (Parse(text, out var problem) is { } list)
            list.For(pageCount, out problem);
        return problem;
    }

    /// <summary>The pages of this list in a PDF of <paramref name="pageCount"/> pages, or <c>null</c> with the
    /// <paramref name="problem"/>: a page the PDF does not have, or too many pages in all.</summary>
    public PageSelection? For(int pageCount, out string? problem)
    {
        var ranges = new List<(int First, int Last)>(_parts.Count);
        long total = 0;
        foreach (var part in _parts)
        {
            var (first, last) = (part.First ?? 1, part.Last ?? pageCount);
            // An open end is in the PDF, so the higher typed number is the page it lacks.
            if (Math.Max(part.First ?? 1, part.Last ?? 1) is var highest && highest > pageCount)
            {
                problem = NoSuchPageMessage(highest, pageCount);
                return null;
            }

            ranges.Add((first, last));
            total += Math.Abs((long)last - first) + 1;
        }

        if (total > PdfDocument.MaxPages)
        {
            problem = TooManyMessage;
            return null;
        }

        problem = null;
        return new PageSelection(ranges, (int)total);
    }

    /// <summary>The reason when the list names a page past the end.</summary>
    public static string NoSuchPageMessage(int page, int pageCount) => string.Create(CultureInfo.InvariantCulture,
        $"This PDF has {pageCount} {(pageCount == 1 ? "page" : "pages")}: there is no page {(page == int.MaxValue ? "with a number that high" : page.ToString(CultureInfo.InvariantCulture))}.");

    private static int? Number(Group digits) =>
        !digits.Success ? null
        : int.TryParse(digits.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number
        : int.MaxValue;

    [GeneratedRegex(@"^(?<first>[0-9]+)?(?:\s*(?<dash>[-\u2013])\s*(?<last>[0-9]+)?)?\z")]
    private static partial Regex PartSyntax();
}

/// <summary>Pages of one PDF, every one of which it has, in the order they are kept.</summary>
public sealed class PageSelection
{
    private readonly List<(int First, int Last)> _ranges;

    internal PageSelection(List<(int First, int Last)> ranges, int count) => (_ranges, Count) = (ranges, count);

    /// <summary>How many pages are kept, a page named twice counted twice.</summary>
    public int Count { get; }

    /// <summary>The list in qpdf's syntax, written from the numbers: <c>1-3,5,8-12</c>.</summary>
    public string Range => string.Join(',', _ranges.Select(range => range.First == range.Last
        ? range.First.ToString(CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"{range.First}-{range.Last}")));

    /// <summary>Whether these are all the <paramref name="pageCount"/> pages in the order they are in already.</summary>
    public bool IsWholeDocument(int pageCount)
    {
        var next = 1;
        foreach (var (first, last) in _ranges)
        {
            if (first != next || last < first)
                return false;
            next = last + 1;
        }

        return next == pageCount + 1;
    }
}
