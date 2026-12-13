using Flevert.Core;
using Flevert.Core.Menu;
using static Flevert.Pdf.Tests.TestPdf;

namespace Flevert.Pdf.Tests;

/// <summary>
/// <c>Keep pages…</c>: the list the user types (<see cref="PageList"/>), and the PDF of those pages, asked once for the
/// batch when the user agrees, like the watermark's text.
/// </summary>
public sealed class PdfKeepPagesTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static PdfKeepPages Op(IKeepPagesPrompt prompt) => new PdfKeepPages(Qpdf.NextToApp).WithPrompt(prompt);

    private string Pdf(string name, params int[] widths)
    {
        var path = _dir.Combine(name);
        WriteWidths(path, widths);
        return path;
    }

    [Theory]
    [InlineData("3", "3", 1)]
    [InlineData("1-3, 5, 8-", "1-3,5,8-10", 7)]
    [InlineData("1-3;5 ; 7", "1-3,5,7", 5)]
    [InlineData("-3", "1-3", 3)]
    [InlineData("8-", "8-10", 3)]
    [InlineData("10-", "10", 1)]
    [InlineData("4-4", "4", 1)]
    [InlineData("5-1", "5-1", 5)]
    [InlineData("  2 - 4 , 1 ", "2-4,1", 4)]
    [InlineData("2\u20134, 9\u2013", "2-4,9-10", 5)] // en dash
    [InlineData("1,2,", "1,2", 2)]
    [InlineData("007", "7", 1)]
    [InlineData("1, 1, 1-2", "1,1,1-2", 4)]
    public void The_list_is_written_again_from_its_numbers(string typed, string range, int count)
    {
        var pages = PageList.Parse(typed, out var problem)!.For(10, out var missing)!;

        Assert.Null(problem);
        Assert.Null(missing);
        Assert.Equal((range, count), (pages.Range, pages.Count));
        Assert.True(Qpdf.IsPageRange(pages.Range));
        Assert.Null(PageList.Problem(typed, 10));
    }

    [Theory]
    [InlineData("", PageList.EmptyMessage)]
    [InlineData(" , ;", PageList.EmptyMessage)]
    [InlineData("-", PageList.NotPagesMessage)]
    [InlineData("1 3", PageList.NotPagesMessage)] // pages 1 and 3, or 13?
    [InlineData("1-2-3", PageList.NotPagesMessage)]
    [InlineData("--3", PageList.NotPagesMessage)]
    [InlineData("all", PageList.NotPagesMessage)]
    [InlineData("z", PageList.NotPagesMessage)] // qpdf's last page
    [InlineData("r1", PageList.NotPagesMessage)]
    [InlineData("1-5:even", PageList.NotPagesMessage)]
    [InlineData("1 --encrypt", PageList.NotPagesMessage)]
    [InlineData("1\n@C:\\a.txt", PageList.NotPagesMessage)]
    [InlineData("\u0661", PageList.NotPagesMessage)] // an Arabic digit
    [InlineData("0", PageList.NoPageZeroMessage)]
    [InlineData("0-3", PageList.NoPageZeroMessage)]
    public void Anything_but_a_list_of_pages_is_refused_with_a_reason(string typed, string problem)
    {
        Assert.Null(PageList.Parse(typed, out var found));
        Assert.Equal(problem, found);
        Assert.Equal(problem, PageList.Problem(typed, 10));
    }

    [Theory]
    [InlineData("11", "This PDF has 10 pages: there is no page 11.")]
    [InlineData("11-", "This PDF has 10 pages: there is no page 11.")]
    [InlineData("1-12", "This PDF has 10 pages: there is no page 12.")]
    [InlineData("-12", "This PDF has 10 pages: there is no page 12.")]
    [InlineData("99999999999999999999", "This PDF has 10 pages: there is no page with a number that high.")]
    public void A_page_the_pdf_does_not_have_is_named(string typed, string problem) =>
        Assert.Equal(problem, PageList.Problem(typed, 10));

    [Fact]
    public void The_result_holds_at_most_the_pages_flevert_works_with()
    {
        Assert.Null(PageList.Problem("1-1000, 1000-1", 1_000));
        Assert.Equal(PageList.TooManyMessage, PageList.Problem("1-1000, 1000-1, 1", 1_000));
        Assert.Equal(PageList.TooLongMessage, PageList.Problem(new string('1', PageList.MaxLength + 1), 10));
    }

    [Fact]
    public void It_is_keep_pages_in_the_second_pdf_menu()
    {
        var op = new PdfKeepPages(Qpdf.NextToApp);

        Assert.Equal(("pdf.keep-pages", "Keep pages…"), (op.Id, op.MenuPath));
        Assert.Equal(MenuCascade.PdfTools, op.Cascade);
        Assert.Equal([".pdf"], op.Extensions);
        Assert.Equal(OperatingSystem.IsWindows(), MenuOperations.All.OfType<PdfKeepPages>().Any());
    }

    [Theory]
    [InlineData("1-2, 4-", new[] { 101, 102, 104, 105 })]
    [InlineData("5-1", new[] { 105, 104, 103, 102, 101 })]
    [InlineData("3, 1", new[] { 103, 101 })]
    [InlineData("2, 2, 1", new[] { 102, 102, 101 })]
    public async Task The_pdf_holds_the_pages_typed_in_that_order(string typed, int[] widths)
    {
        var input = Pdf("Hợp đồng 50%off.pdf", 101, 102, 103, 104, 105);
        var original = await File.ReadAllBytesAsync(input);
        var prompt = new FakePrompt(new KeepPagesAnswer(typed, 1));

        var output = await Op(prompt).RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine("Hợp đồng 50%off (pages).pdf"), output);
        Assert.Equal(widths, PageWidths(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input));
        Assert.Equal(new KeepPagesQuestion(input, 5, 0), Assert.Single(prompt.Questions));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_of_a_dropped_page_stays_in_the_file(bool sharedDictionary)
    {
        // Both pages list both pictures, in one dictionary they share or each in its own; each draws one. The document
        // has a bookmark and information of its own.
        var input = _dir.Combine("hồ sơ.pdf");
        const string list = "<< /XObject << /Im1 7 0 R /Im2 8 0 R >> >>";
        var resources = sharedDictionary ? "3 0 R" : list;
        const string image = "/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8";
        ToolPdf.Write(input,
        [
            ToolPdf.Ascii("<< /Type /Catalog /Pages 2 0 R /Outlines 11 0 R >>"),
            ToolPdf.Ascii("<< /Type /Pages /Count 2 /Kids [4 0 R 5 0 R] >>"),
            ToolPdf.Ascii(list),
            ToolPdf.Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 101 100] /Resources {resources} /Contents 6 0 R /Annots [10 0 R] >>"),
            ToolPdf.Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 102 100] /Resources {resources} /Contents 9 0 R >>"),
            ToolPdf.Stream("", "q 50 0 0 50 0 0 cm /Im1 Do Q"u8.ToArray()),
            ToolPdf.Stream(image, "KEPT PICTURE"u8.ToArray()),
            ToolPdf.Stream(image, "DROPPED PICT"u8.ToArray()),
            ToolPdf.Stream("", "q 60 0 0 60 0 0 cm /Im2 Do Q"u8.ToArray()),
            ToolPdf.Ascii("<< /Type /Annot /Subtype /Link /Rect [0 0 9 9] /Dest [5 0 R /Fit] >>"), // to the dropped page
            ToolPdf.Ascii("<< /Type /Outlines /First 12 0 R /Last 12 0 R /Count 1 >>"),
            ToolPdf.Ascii("<< /Title (DROPPED TITLE) /Parent 11 0 R /Dest [5 0 R /Fit] >>"),
            ToolPdf.Ascii("<< /Title (DROPPED INFO) >>"),
        ], " /Info 13 0 R");

        var output = await Op(new FakePrompt(new KeepPagesAnswer("1", 1))).RunAsync(input, CancellationToken.None);

        Assert.Equal([101], PageWidths(output));
        // Uncompressed, so a title in an object stream would be seen too.
        var text = await QdfText(output);
        Assert.Contains("KEPT PICTURE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("DROPPED", text, StringComparison.Ordinal);
        Assert.DoesNotContain("60 0 0 60", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("KEPTVALUE", "(DROPPEDVALUE)", "DROPPEDVALUE", false)]
    [InlineData("KEPTVALUE", "<FEFF004401AF1EDF006E0067>", "Dưởng", false)] // UTF-16, as form fillers store Vietnamese
    [InlineData("KEPTVALUE", "(DROPPEDVALUE)", "DROPPEDVALUE", true)] // in object streams
    [InlineData(null, "(DROPPEDVALUE)", "DROPPEDVALUE", false)] // the kept field is not filled in, and has no drawing
    public async Task The_answers_of_a_dropped_page_do_not_stay_with_a_field_of_their_group(string? kept, string dropped, string droppedText, bool packed)
    {
        // qpdf copies a kept page's field with its whole group: form.a brings form.b of the other page, answer included.
        var input = _dir.Combine(packed ? "plain.pdf" : "form.pdf");
        WriteGroupedForm(input, kept, dropped);
        if (packed)
        {
            var plain = input;
            input = _dir.Combine("form.pdf");
            await Qpdf.NextToApp.TransformAsync(plain, input, ["--object-streams=generate"], CancellationToken.None);
        }

        using var logs = new TempDir();
        var outcome = await new Runner(new RunLog(logs.Path)).RunAsync(
            Op(new FakePrompt(new KeepPagesAnswer("1", 1))), [input], null, CancellationToken.None);

        var result = Assert.Single(outcome.Results);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(PdfKeepPages.FormNote, result.Note);
        Assert.Equal([101], PageWidths(result.Output!));
        var text = await QdfText(result.Output!);
        // Every string of the file as text, whatever its encoding.
        var objects = System.Text.RegularExpressions.Regex.Unescape((await QpdfObjects(result.Output!)).GetRawText());
        foreach (var gone in new[] { droppedText, "/FT", "/Widget", "(form)", "u:form" })
        {
            Assert.DoesNotContain(gone, text, StringComparison.Ordinal);
            Assert.DoesNotContain(gone, objects, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("DROPPEDDRAWN", text, StringComparison.Ordinal);
        if (kept is not null)
            Assert.Contains($"({kept}) Tj", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_flevert_cannot_draw_fails_with_nothing_written()
    {
        // Viewers are asked to draw the answers, and qpdf cannot draw these letters: nothing safe to write.
        var input = _dir.Combine("form.pdf");
        WriteGroupedForm(input, "KEPTVALUE", "<FEFF004401AF1EDF006E0067>", needAppearances: true);

        var ex = await Assert.ThrowsAsync<PdfException>(() =>
            Op(new FakePrompt(new KeepPagesAnswer("1", 1))).RunAsync(input, CancellationToken.None));

        Assert.Equal(PdfFlatten.CannotRedrawMessage, ex.Message);
        Assert.Equal(["form.pdf"], FileNames(_dir.Path));
    }

    [Fact]
    public async Task A_field_that_cannot_be_taken_out_fails_with_nothing_written()
    {
        // The kept page's field, not filled in, is written inside the page itself: it is no object Flevert can replace.
        var input = _dir.Combine("form.pdf");
        WriteGroupedForm(input, null, "(DROPPEDVALUE)", inline: true);

        var ex = await Assert.ThrowsAsync<PdfException>(() =>
            Op(new FakePrompt(new KeepPagesAnswer("1", 1))).RunAsync(input, CancellationToken.None));

        Assert.Equal(FormRemoval.FieldLeftMessage, ex.Message);
        Assert.Equal(["form.pdf"], FileNames(_dir.Path));
    }

    // Two pages with a text field each, form.a and form.b, in one group; a field with an answer has its drawing.
    private static void WriteGroupedForm(string path, string? a, string b, bool needAppearances = false, bool inline = false)
    {
        const string appearance = "/Type /XObject /Subtype /Form /BBox [0 0 90 20] /Resources << /Font << /Helv 6 0 R >> >>";
        byte[] Widget(string name, int page, string answer) => ToolPdf.Ascii(
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T ({name}) /Parent 5 0 R /P {page} 0 R /F 4 /Rect [5 5 95 25] /DA (/Helv 12 Tf 0 g){answer} >>");
        var first = Widget("a", 3, a is null ? "" : $" /V ({a}) /AP << /N 9 0 R >>");
        ToolPdf.Write(path,
        [
            ToolPdf.Ascii("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 6 0 R >> >>"
                + (needAppearances ? " /NeedAppearances true" : "") + " >> >>"),
            ToolPdf.Ascii("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>"),
            ToolPdf.Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 101 100] /Resources << >> /Annots ["
                + (inline ? System.Text.Encoding.ASCII.GetString(first) : "7 0 R") + "] >>"),
            ToolPdf.Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 102 100] /Resources << >> /Annots [8 0 R] >>"),
            ToolPdf.Ascii("<< /T (form) /Kids [7 0 R 8 0 R] >>"),
            ToolPdf.Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            first,
            Widget("b", 4, $" /V {b} /AP << /N 10 0 R >>"),
            ToolPdf.Stream(appearance, ToolPdf.Ascii($"/Tx BMC q BT /Helv 12 Tf 0 g 2 5 Td ({a}) Tj ET Q EMC")),
            ToolPdf.Stream(appearance, "/Tx BMC q BT /Helv 12 Tf 0 g 2 5 Td (DROPPEDDRAWN) Tj ET Q EMC"u8.ToArray()),
        ]);
    }

    [Fact]
    public async Task An_answer_for_all_files_is_asked_once_and_fails_only_the_file_without_those_pages()
    {
        var first = Pdf("a.pdf", 101, 102, 103);
        var tooShort = Pdf("b.pdf", 201, 202);
        var longer = Pdf("c.pdf", 301, 302, 303, 304);
        var prompt = new FakePrompt(new KeepPagesAnswer("3-", 3));
        var op = Op(prompt);

        var ofFirst = await op.RunAsync(first, CancellationToken.None);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => op.RunAsync(tooShort, CancellationToken.None));
        var ofLonger = await op.RunAsync(longer, CancellationToken.None);

        Assert.Equal("This PDF has 2 pages: there is no page 3.", failure.Message);
        Assert.Single(prompt.Questions);
        Assert.Equal([103], PageWidths(ofFirst));
        Assert.Equal([303, 304], PageWidths(ofLonger));
        Assert.Equal(["a (pages).pdf", "a.pdf", "b.pdf", "c (pages).pdf", "c.pdf"], FileNames(_dir.Path));
    }

    [Fact]
    public async Task An_answer_for_one_file_is_asked_again_for_the_next()
    {
        var prompt = new FakePrompt(new KeepPagesAnswer("2", 1));
        var op = Op(prompt);

        await op.RunAsync(Pdf("a.pdf", 101, 102), CancellationToken.None);
        await op.RunAsync(Pdf("b.pdf", 201, 202, 203), CancellationToken.None);

        Assert.Equal([2, 3], prompt.Questions.Select(q => q.PageCount));
    }

    [Fact]
    public async Task Cancel_for_all_skips_them_all_with_one_question()
    {
        var prompt = new FakePrompt(new KeepPagesAnswer(null, 2));
        var op = Op(prompt);

        foreach (var file in new[] { Pdf("a.pdf", 101, 102), Pdf("b.pdf", 201, 202) })
        {
            var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() => op.RunAsync(file, CancellationToken.None));
            Assert.Equal(KeepPagesPrompts.NoPagesMessage, skipped.Message);
        }

        Assert.Single(prompt.Questions);
        Assert.Equal(["a.pdf", "b.pdf"], FileNames(_dir.Path));
    }

    [Theory]
    [InlineData("1-")]
    [InlineData("1, 2-3")]
    public async Task All_the_pages_in_their_order_leave_nothing_to_do(string typed)
    {
        var input = Pdf("a.pdf", 101, 102, 103);

        var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() =>
            Op(new FakePrompt(new KeepPagesAnswer(typed, 1))).RunAsync(input, CancellationToken.None));

        Assert.Equal(PdfKeepPages.AllPagesMessage, skipped.Message);
        Assert.Equal(["a.pdf"], FileNames(_dir.Path));
    }

    [Fact]
    public async Task Without_a_window_it_fails_clearly_rather_than_wait()
    {
        var input = Pdf("a.pdf", 101, 102);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PdfKeepPages(Qpdf.NextToApp).RunAsync(input, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(KeepPagesPrompts.NoWindowMessage, failure.Message);
        Assert.Equal(["a.pdf"], FileNames(_dir.Path));
    }

    [Fact]
    public async Task A_password_protected_pdf_fails_with_the_password_message_without_a_question()
    {
        var input = _dir.Combine("locked.pdf");
        File.Copy(Fixture("password-protected.pdf"), input);
        var prompt = new FakePrompt(new KeepPagesAnswer("1", 1));

        var ex = await Assert.ThrowsAsync<PdfException>(() => Op(prompt).RunAsync(input, CancellationToken.None));

        Assert.Equal((PdfError.PasswordRequired, PdfException.NeedsPasswordMessage), (ex.Error, ex.Message));
        Assert.Empty(prompt.Questions);
        Assert.Equal(["locked.pdf"], FileNames(_dir.Path));
    }

    [Fact]
    public async Task A_signed_pdf_gets_the_note_that_its_signature_is_not_valid_in_the_output()
    {
        var input = MaliciousPdf.Write("signed", _dir.Combine("signed.pdf"));
        var count = await Qpdf.NextToApp.CountPagesAsync(input, CancellationToken.None);
        using var logs = new TempDir();

        // Page 1 twice: something to change, however many pages there are.
        var outcome = await new Runner(new RunLog(logs.Path)).RunAsync(
            Op(new FakePrompt(new KeepPagesAnswer("1, 1", 1))), [input], null, CancellationToken.None);

        var result = Assert.Single(outcome.Results);
        Assert.True(result.Succeeded, result.Error);
        Assert.True(count >= 1);
        Assert.Contains(PdfSignature.NotValidNote, result.Note, StringComparison.Ordinal);
    }

    private sealed class FakePrompt(KeepPagesAnswer answer) : IKeepPagesPrompt
    {
        public List<KeepPagesQuestion> Questions { get; } = [];

        public async Task<KeepPagesAnswer> AskAsync(KeepPagesQuestion question, CancellationToken ct)
        {
            Questions.Add(question);
            await Task.Yield();
            return answer;
        }
    }
}
