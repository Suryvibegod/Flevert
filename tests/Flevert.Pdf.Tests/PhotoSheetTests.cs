using ImageMagick;
using Flevert.Core;
using Flevert.Core.Menu;
using Flevert.Image;

namespace Flevert.Pdf.Tests;

/// <summary><c>Photos on one A4 page</c>: two or four pictures to a page, such as both sides of an ID card.</summary>
public sealed class PhotoSheetTests : IDisposable
{
    private const double PointsPerMm = 72 / 25.4;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
    private static readonly MagickColor[] Colours =
        [new(255, 0, 0), new(0, 0, 255), new(0, 255, 0), new(255, 0, 255), new(0, 255, 255)];

    private readonly TempDir _dir = new();

    static PhotoSheetTests() => MagickSetup.EnsureInitialized();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Both_entries_are_in_the_second_picture_menu_and_take_what_combine_into_pdf_takes()
    {
        Assert.Equal(
            [("pdf.photo-sheet-2", "Photos on one A4 page/2 per page"), ("pdf.photo-sheet-4", "Photos on one A4 page/4 per page")],
            PhotoSheet.Create().Select(op => (op.Id, op.MenuPath)));
        Assert.All(PhotoSheet.Create(), op =>
        {
            Assert.IsAssignableFrom<IBatchOperation>(op);
            Assert.Same(MenuCascade.PictureTools, Assert.IsAssignableFrom<IMenuPlacement>(op).Cascade);
            Assert.Equal(new ImagesToPdf().Extensions.Order(), op.Extensions.Order());
        });
    }

    [Theory]
    [InlineData(2, 1, 1)]
    [InlineData(2, 2, 1)]
    [InlineData(2, 3, 2)]
    [InlineData(2, 5, 3)]
    [InlineData(4, 1, 1)]
    [InlineData(4, 2, 1)]
    [InlineData(4, 3, 1)]
    [InlineData(4, 5, 2)]
    public async Task Pictures_fill_the_cells_in_order_keep_their_shape_and_go_on_to_further_a4_pages(int perPage, int count, int pages)
    {
        var inputs = Enumerable.Range(0, count).Select(i => Solid($"card {i + 1}.png", 1200, 900, Colours[i])).ToList();

        var output = await Run(perPage, inputs);

        Assert.Equal(_dir.Combine("card 1 (A4 sheet).pdf"), output);
        using var pdf = PdfDocument.Open(output);
        Assert.Equal(pages, pdf.PageCount);
        for (var page = 0; page < pages; page++)
        {
            var size = pdf.GetPageSize(page);
            Assert.Equal((210.0, 297.0), (Math.Round(size.Width / PointsPerMm, 1), Math.Round(size.Height / PointsPerMm, 1)));
            var shown = pdf.Render(page, 72); // a pixel is a point
            for (var slot = 0; slot < perPage; slot++)
            {
                var picture = (page * perPage) + slot;
                var cell = Cell(perPage, slot);
                if (picture >= count)
                {
                    Assert.Null(Ink(shown, cell)); // an unused cell stays white
                    continue;
                }

                var scale = Math.Min(cell.Width / 1200, cell.Height / 900);
                AssertCentred(cell, 1200 * scale, 900 * scale, Ink(shown, cell));
                var (r, g, b, _) = TestPdf.Pixel(shown, (int)(cell.X + (cell.Width / 2)), (int)(cell.Y + (cell.Height / 2)));
                Assert.Equal((Colours[picture].R, Colours[picture].G, Colours[picture].B), (r, g, b));
            }

            AssertOnlyCellsHoldInk(shown, perPage);
        }
    }

    [Fact]
    public async Task A_turned_phone_photo_is_upright_in_its_cell_and_its_camera_and_location_stay_out_of_the_pdf()
    {
        // Stored 1280 x 960 with EXIF orientation 6: upright 960 x 1280, its red block (top-left as stored) at the top right.
        var phone = _dir.Combine("front.jpg");
        File.WriteAllBytes(phone, TestJpeg.Make(1280, 960, image => TestJpeg.SetOrientation(image, 6, TestJpeg.PhoneExif(6))));
        Assert.Contains("SecretPhoneMake", TestJpeg.Latin1(File.ReadAllBytes(phone)), StringComparison.Ordinal); // control
        var heic = _dir.Combine("rear.heic");
        File.Copy(TestPdf.Fixture("portrait-gps.heic"), heic);

        var output = await Run(2, [phone, heic]);

        var bytes = File.ReadAllBytes(output);
        Assert.True(bytes.AsSpan().IndexOf(JpegSegments.Strip(File.ReadAllBytes(phone)).Bytes) >= 0, "the JPEG is not embedded as it is");
        foreach (var secret in new[] { "SecretPhoneMake", "SecretPhoneModel", "Exif", "PDFium", "CreationDate" })
            Assert.DoesNotContain(secret, TestJpeg.Latin1(bytes), StringComparison.Ordinal);

        using var pdf = PdfDocument.Open(output);
        Assert.Equal(1, pdf.PageCount);
        var shown = pdf.Render(0, 72);
        var cell = Cell(2, 0);
        var (width, height) = (cell.Height * 960 / 1280, cell.Height);
        var (left, top) = (cell.X + ((cell.Width - width) / 2), cell.Y);
        var (redR, _, redB, _) = TestPdf.Pixel(shown, (int)(left + (width * 0.75)), (int)(top + (height * 0.25)));
        var (blueR, _, blueB, _) = TestPdf.Pixel(shown, (int)(left + (width * 0.25)), (int)(top + (height * 0.75)));
        Assert.True(redR > 200 && redB < 60, "the red block is not at the top right");
        Assert.True(blueB > 200 && blueR < 60, "the blue block is not at the bottom left");
        Assert.Equal((255, 255, 255, 255), TestPdf.Pixel(shown, (int)(left - 5), (int)(top + (height / 2)))); // not stretched across the cell
    }

    [Fact]
    public async Task A_small_picture_is_not_enlarged_past_150_dots_an_inch_whatever_resolution_it_claims()
    {
        var plain = Solid("a.png", 300, 200, Colours[0]);
        var tagged = Solid("b.png", 300, 200, Colours[1], new Density(600, 600, DensityUnit.PixelsPerInch));

        using var pdf = PdfDocument.Open(await Run(2, [plain, tagged]));

        var shown = pdf.Render(0, 72);
        AssertCentred(Cell(2, 0), 144, 96, Ink(shown, Cell(2, 0)));
        AssertCentred(Cell(2, 1), 144, 96, Ink(shown, Cell(2, 1)));
    }

    [Fact]
    public async Task A_damaged_picture_is_named_and_nothing_is_written()
    {
        var good = Solid("front.png", 300, 200, Colours[0]);
        var header = _dir.Combine("rear.png");
        File.WriteAllText(header, "not a picture");
        var cut = _dir.Combine("rear cut.jpg");
        File.WriteAllBytes(cut, TestJpeg.Make(640, 480)[..^400]); // found only once the first picture is on the page

        foreach (var bad in new[] { header, cut })
        {
            var error = await Assert.ThrowsAsync<BatchInputException>(() => Run(2, [good, bad]));
            Assert.Equal(bad, error.InputPath);
            Assert.Equal(["front.png", "rear cut.jpg", "rear.png"],
                Directory.GetFileSystemEntries(_dir.Path).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task The_page_limit_counts_sheets_not_pictures_and_a_sheet_already_there_is_kept()
    {
        var inputs = Enumerable.Range(0, 5).Select(i => Solid($"{i + 1}.png", 60, 40, Colours[i])).ToList();
        File.WriteAllText(_dir.Combine("1 (A4 sheet).pdf"), "someone else's");
        var layout = new PhotoSheetLayout(2);

        var error = await Assert.ThrowsAsync<PdfException>(
            () => new ImagesToPdf(MemoryBudget.Shared, maxPages: 2, sheet: layout).RunAsync(inputs, null, CancellationToken.None).WaitAsync(Wait));
        var output = await new ImagesToPdf(MemoryBudget.Shared, maxPages: 2, sheet: layout)
            .RunAsync(inputs.Take(4).ToList(), null, CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(PdfError.TooManyPages, error.Error);
        Assert.Equal(_dir.Combine("1 (A4 sheet) (1).pdf"), output);
        Assert.Equal("someone else's", File.ReadAllText(_dir.Combine("1 (A4 sheet).pdf")));
        using var pdf = PdfDocument.Open(output);
        Assert.Equal(2, pdf.PageCount);
        var check = await ExternalTool.RunAsync(Qpdf.NextToApp.ExePath, ["--check", output], TimeSpan.FromSeconds(30));
        Assert.True(check.ExitCode == 0, check.StandardOutput + check.StandardError);
    }

    // The cell as the page is seen, in points from its top-left corner: 15 mm margins, 10 mm between cells.
    private static (double X, double Y, double Width, double Height) Cell(int perPage, int slot)
    {
        var (column, row) = perPage == 2 ? (0, slot) : (slot % 2, slot / 2);
        var width = perPage == 2 ? 180 : 85;
        return ((15 + (column * 95)) * PointsPerMm, (15 + (row * 138.5)) * PointsPerMm, width * PointsPerMm, 128.5 * PointsPerMm);
    }

    // The box around everything that is not white in the cell; null when it is all white.
    private static (int Left, int Top, int Right, int Bottom)? Ink(PdfBitmap page, (double X, double Y, double Width, double Height) cell)
    {
        (int Left, int Top, int Right, int Bottom)? box = null;
        for (var y = (int)cell.Y; y < (int)(cell.Y + cell.Height); y++)
        {
            for (var x = (int)cell.X; x < (int)(cell.X + cell.Width); x++)
            {
                if (IsWhite(page, x, y))
                    continue;
                box = box is { } b ? (Math.Min(b.Left, x), Math.Min(b.Top, y), Math.Max(b.Right, x + 1), Math.Max(b.Bottom, y + 1)) : (x, y, x + 1, y + 1);
            }
        }

        return box;
    }

    private static void AssertCentred((double X, double Y, double Width, double Height) cell, double width, double height, (int Left, int Top, int Right, int Bottom)? ink)
    {
        Assert.NotNull(ink);
        var (left, top) = (cell.X + ((cell.Width - width) / 2), cell.Y + ((cell.Height - height) / 2));
        double[] expected = [left, top, left + width, top + height];
        double[] actual = [ink.Value.Left, ink.Value.Top, ink.Value.Right, ink.Value.Bottom];
        Assert.True(expected.Zip(actual, (e, a) => Math.Abs(e - a)).Max() < 2,
            $"expected {string.Join(", ", expected)}, got {string.Join(", ", actual)}");
    }

    private static void AssertOnlyCellsHoldInk(PdfBitmap page, int perPage)
    {
        var cells = Enumerable.Range(0, perPage).Select(slot => Cell(perPage, slot)).ToList();
        for (var y = 0; y < page.Height; y += 3)
        {
            for (var x = 0; x < page.Width; x += 3)
            {
                var inCell = cells.Any(c => x > c.X - 2 && x < c.X + c.Width + 2 && y > c.Y - 2 && y < c.Y + c.Height + 2);
                Assert.True(inCell || IsWhite(page, x, y), $"something is drawn outside the cells at {x}, {y}");
            }
        }
    }

    private static bool IsWhite(PdfBitmap page, int x, int y)
    {
        var (r, g, b, _) = TestPdf.Pixel(page, x, y);
        return r > 250 && g > 250 && b > 250;
    }

    private string Solid(string name, uint width, uint height, MagickColor colour, Density? density = null)
    {
        var path = _dir.Combine(name);
        using var image = new MagickImage(colour, width, height);
        if (density is not null)
            image.Density = density;
        File.WriteAllBytes(path, image.ToByteArray(MagickFormat.Png));
        return path;
    }

    private static Task<string> Run(int perPage, IReadOnlyList<string> inputs) =>
        PhotoSheet.Create().OfType<IBatchOperation>().Single(op => op.Id == $"pdf.photo-sheet-{perPage}")
            .RunAsync(inputs, null, CancellationToken.None).WaitAsync(Wait);
}
