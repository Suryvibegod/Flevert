using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Pdf;

internal static class PdfKeepPagesMenu
{
    /// <summary>Windows only so far: the Linux app has no dialog that asks for the pages, and an entry that always fails
    /// is worse than none.</summary>
    internal static IEnumerable<IMenuOperation> Create() =>
        OperatingSystem.IsWindows() ? [new PdfKeepPages(Qpdf.NextToApp)] : [];
}

/// <param name="InputPath">The PDF the pages are of.</param>
/// <param name="PageCount">How many pages it has.</param>
/// <param name="AnsweredInProgress">Files of this batch that already have their pages and are still being worked on; the
/// dialog leaves them out of the count it offers the pages for, as for a watermark (<see cref="WatermarkQuestion"/>).</param>
public sealed record KeepPagesQuestion(string InputPath, int PageCount, int AnsweredInProgress);

/// <param name="Pages">The list as typed, or <c>null</c> when the user chose Cancel.</param>
/// <param name="Files">How many files of the batch the answer is for, the one asked about included.</param>
public sealed record KeepPagesAnswer(string? Pages, int Files);

/// <summary>Asks the user which pages to keep: the dialog of flevert.exe, or a fake in tests.</summary>
public interface IKeepPagesPrompt
{
    /// <exception cref="InvalidOperationException">There is no way to ask (flevert.exe runs without windows).</exception>
    Task<KeepPagesAnswer> AskAsync(KeepPagesQuestion question, CancellationToken ct);
}

/// <summary>The messages of the question, and the prompt that needs no window.</summary>
public static class KeepPagesPrompts
{
    public const string NoWindowMessage =
        "Flevert asks which pages to keep only in a window, and it runs without windows here (FLEVERT_HEADLESS), so this PDF was left as it is.";

    public const string NoPagesMessage = "No pages to keep were given.";

    /// <summary>Refuses every question, at once: nothing may wait for an answer no one can give.</summary>
    public static IKeepPagesPrompt NoWindow { get; } = new NoWindowPrompt();

    private sealed class NoWindowPrompt : IKeepPagesPrompt
    {
        public Task<KeepPagesAnswer> AskAsync(KeepPagesQuestion question, CancellationToken ct) =>
            Task.FromException<KeepPagesAnswer>(new InvalidOperationException(NoWindowMessage));
    }
}

/// <summary>
/// The pages to keep in one batch, as <see cref="BatchWatermarks"/> for the text of a watermark: one question at a time,
/// and an answer given for N files serves the next N − 1 files without asking again. Whether each file has those pages is
/// for the operation to check.
/// </summary>
#pragma warning disable CA1001 // Like BatchWatermarks: the semaphore has no wait handle, and a file still waiting when the batch ends must not throw from Release.
public sealed class BatchKeepPages(IKeepPagesPrompt prompt)
#pragma warning restore CA1001
{
    private readonly SemaphoreSlim _asking = new(1, 1);
    private readonly Lock _gate = new();
    private PageList? _shared;
    private int _remaining;
    private int _inUse;

    /// <summary>The pages for <paramref name="inputPath"/>, or <c>null</c> when the user chose Cancel for it. Call
    /// <see cref="Done"/> when the file is finished.</summary>
    public async Task<PageList?> GetAsync(string inputPath, int pageCount, CancellationToken ct)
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

            var answer = await prompt.AskAsync(new KeepPagesQuestion(inputPath, pageCount, inUse), ct).ConfigureAwait(false);
            string? problem = null;
            var pages = answer.Pages is { } typed ? PageList.Parse(typed, out problem) : null;
            if (problem is not null)
                throw new InvalidOperationException(problem);
            lock (_gate)
            {
                _shared = pages;
                _remaining = Math.Max(answer.Files, 1) - 1;
                return Take(pages);
            }
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <summary>A file that got its pages is finished.</summary>
    public void Done()
    {
        lock (_gate)
            _inUse--;
    }

    // Under _gate.
    private PageList? Take(PageList? pages)
    {
        if (pages is not null)
            _inUse++;
        return pages;
    }
}

/// <summary>
/// <c>Keep pages…</c> in Flevert: more PDF tools: asks which pages to keep (<see cref="PageList"/>), once for the batch
/// when the user agrees, and writes <c>&lt;name&gt; (pages).pdf</c> with those pages in the order typed, so it drops pages
/// and puts them in another order too. The pages themselves are copied as they are. Cancel skips the file. Without a
/// window (FLEVERT_HEADLESS) each file fails at once, saying why.
/// </summary>
/// <remarks>
/// The pages are counted before the question, so a PDF that cannot be used (a password, damage) fails without asking, and
/// the dialog can say how many pages there are. A list given for all files is checked against each: a PDF without one of
/// its pages fails, with nothing written, rather than come out with fewer pages than asked for.
/// <para>
/// People send part of a document this way, so the result is a new PDF of the kept pages, without the bookmarks,
/// attachments and document information of the original, and without the pictures only a dropped page draws.
/// A form's answers become part of the pages first (<see cref="FormRemoval"/>): qpdf copies a field with its whole group,
/// the answers on dropped pages included.
/// </para>
/// </remarks>
public sealed class PdfKeepPages : IOperation, IMenuPlacement
{
    public const string OperationId = "pdf.keep-pages";
    public const string AllPagesMessage = "These are all the pages, in the order they are in already: there is nothing to change.";

    public const string FormNote = "This PDF had a form: the answers on the kept pages stay as text, but the form can no longer be filled in.";

    private readonly Qpdf _qpdf;
    private readonly BatchKeepPages _pages;

    /// <param name="prompt">Asked for the pages; without one, every file fails with <see cref="KeepPagesPrompts.NoWindowMessage"/>.</param>
    public PdfKeepPages(Qpdf qpdf, IKeepPagesPrompt? prompt = null)
    {
        ArgumentNullException.ThrowIfNull(qpdf);
        _qpdf = qpdf;
        _pages = new BatchKeepPages(prompt ?? KeepPagesPrompts.NoWindow);
    }

    public string Id => OperationId;

    public string MenuPath => "Keep pages…";

    public MenuCascade Cascade => MenuCascade.PdfTools;

    public IReadOnlyCollection<string> Extensions { get; } = [".pdf"];

    // Like the rotations: one single-threaded qpdf per file, mostly reading and writing (PdfRotate.MaxParallel).
    public int MaxParallel => 4;

    /// <summary>Where the operation's private folders go: the user's temporary folder, or a test's.</summary>
    internal string ScratchRoot { get; init; } = Path.GetTempPath();

    /// <summary>A copy that asks <paramref name="prompt"/>, once per batch where the user agrees.</summary>
    public PdfKeepPages WithPrompt(IKeepPagesPrompt prompt) => new(_qpdf, prompt) { ScratchRoot = ScratchRoot };

    public async Task<string> RunAsync(string inputPath, CancellationToken ct)
    {
        // Refuses more than PdfDocument.MaxPages, walking the page tree (a /Count may lie).
        var total = await _qpdf.CountPagesAsync(inputPath, ct).ConfigureAwait(false);
        if (total == 0)
            throw new PdfException(PdfError.NoPages, "This PDF has no pages.");

        var pages = await _pages.GetAsync(inputPath, total, ct).ConfigureAwait(false)
            ?? throw new OperationSkippedException(KeepPagesPrompts.NoPagesMessage);
        try
        {
            return await KeepAsync(inputPath, pages, total, ct).ConfigureAwait(false);
        }
        finally
        {
            _pages.Done();
        }
    }

    private async Task<string> KeepAsync(string inputPath, PageList pages, int total, CancellationToken ct)
    {
        var kept = pages.For(total, out var problem) ?? throw new InvalidOperationException(problem);
        if (kept.IsWholeDocument(total))
            throw new OperationSkippedException(AllPagesMessage);
        var signed = await PdfSignature.IsSignedAsync(inputPath, ct).ConfigureAwait(false);

        var desired = Path.Combine(Path.GetDirectoryName(inputPath)!, Path.GetFileNameWithoutExtension(inputPath) + " (pages).pdf");
        var form = false;
        var output = await OutputPath.WriteAtomicallyAsync(desired, async (temp, token) => form = await WriteAsync(inputPath, kept, temp, token).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        if (form)
            OutputNote.Add(FormNote);
        if (signed)
            OutputNote.Add(PdfSignature.NotValidNote);
        return output;
    }

    // Whether the PDF had a form, which the result has not.
    private async Task<bool> WriteAsync(string inputPath, PageSelection kept, string outputPath, CancellationToken ct)
    {
        var scratch = Path.Combine(Path.GetFullPath(ScratchRoot), $"flevert-{Guid.NewGuid():N}");
        PrivateFolder.Create(scratch);
        try
        {
            var withoutForm = await FormRemoval.CopyWithoutFormAsync(_qpdf, inputPath, scratch, ct).ConfigureAwait(false);
            var repaired = await _qpdf.SelectPagesAsync(withoutForm ?? inputPath, kept.Range, outputPath, keepDocument: false, ct, removeUnused: true)
                .ConfigureAwait(false);
            await PdfRepair.CheckAsync(_qpdf, repaired, kept.Count, outputPath, ct).ConfigureAwait(false);
            if (withoutForm is not null)
                await FormRemoval.RequireNoneAsync(_qpdf, outputPath, scratch, ct).ConfigureAwait(false);
            return withoutForm is not null;
        }
        finally
        {
            try
            {
                // Only Flevert's and qpdf's files are in it: nobody else can add to it, so nothing in it is a link.
                Directory.Delete(scratch, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left in the temporary folder, readable only by this user, SYSTEM and administrators.
            }
        }
    }
}
