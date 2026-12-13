using Flevert.Core;
using Flevert.Core.Menu;

namespace Flevert.Pdf;

/// <summary>
/// <c>Photos on one A4 page</c>: the selected pictures, two (one above the other) or four (two by two) to a portrait A4
/// page, in <c>&lt;first name&gt; (A4 sheet).pdf</c> beside the first. Its main use is both sides of an ID card on one
/// page for an application. Further pictures go on further pages; one picture alone takes the first cell.
/// </summary>
/// <remarks>
/// <see cref="ImagesToPdf"/> does the work, so pictures are read, turned upright, freed of their metadata and refused
/// (all or nothing, naming the bad one) exactly as in <c>Combine into PDF</c>; only where they land differs.
/// </remarks>
public sealed class PhotoSheet : IBatchOperation, IMenuPlacement
{
    private readonly PhotoSheetLayout _layout;
    private readonly ImagesToPdf _images;

    private PhotoSheet(int perPage)
    {
        _layout = new PhotoSheetLayout(perPage);
        _images = new ImagesToPdf(_layout);
    }

    public string Id => $"pdf.photo-sheet-{_layout.PerPage}";

    public string MenuPath => $"Photos on one A4 page/{_layout.PerPage} per page";

    public MenuCascade Cascade => MenuCascade.PictureTools;

    public IReadOnlyCollection<string> Extensions => _images.Extensions;

    public Task<string> RunAsync(IReadOnlyList<string> inputPaths, IProgress<FileProgress>? progress, CancellationToken ct) =>
        _images.RunAsync(inputPaths, progress, ct);

    internal static IEnumerable<IMenuOperation> Create() => [new PhotoSheet(2), new PhotoSheet(4)];
}

/// <summary>Where the pictures of a <see cref="PhotoSheet"/> go on its A4 pages, in points.</summary>
internal sealed class PhotoSheetLayout
{
    private const double PointsPerMm = 72 / 25.4;

    /// <summary>Room for what home printers cannot print, and for a hole punch.</summary>
    private const double Margin = 15 * PointsPerMm;

    /// <summary>White between two pictures, to tell them apart or cut them out.</summary>
    private const double Gap = 10 * PointsPerMm;

    private readonly int _columns;
    private readonly double _cellWidth;
    private readonly double _cellHeight;

    public PhotoSheetLayout(int perPage)
    {
        _columns = perPage switch
        {
            2 => 1,
            4 => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(perPage), perPage, "A sheet holds 2 or 4 pictures."),
        };
        PerPage = perPage;
        var rows = perPage / _columns;
        _cellWidth = (Page.Width - (2 * Margin) - ((_columns - 1) * Gap)) / _columns;
        _cellHeight = (Page.Height - (2 * Margin) - ((rows - 1) * Gap)) / rows;
    }

    public static PdfPageSize Page { get; } = new(210 * PointsPerMm, PdfBuilder.A4LongSide);

    public int PerPage { get; }

    /// <summary>How many pages <paramref name="pictures"/> take.</summary>
    public int Pages(int pictures) => (pictures + PerPage - 1) / PerPage;

    /// <summary>
    /// The size a picture is shown at: as large as its cell allows, but not past <see cref="PdfBuilder.DefaultDpi"/>,
    /// where its pixels would start to show. The resolution the file claims is left out of it: one side of a card
    /// scanned and the other photographed would otherwise come out at very different sizes.
    /// </summary>
    public PdfPageSize Fit(int pixelWidth, int pixelHeight, int orientation)
    {
        var size = PdfBuilder.PageSize(pixelWidth, pixelHeight, orientation, dpi: null);
        var scale = Math.Min(1, Math.Min(_cellWidth / size.Width, _cellHeight / size.Height));
        return new PdfPageSize(size.Width * scale, size.Height * scale);
    }

    /// <summary>
    /// The bottom-left corner, from the page's own, of a picture of <paramref name="size"/> centred in cell
    /// <paramref name="slot"/>: cells go left to right, then down.
    /// </summary>
    public (double X, double Y) Corner(PdfPageSize size, int slot)
    {
        var left = Margin + (slot % _columns * (_cellWidth + Gap));
        var bottom = Page.Height - Margin - _cellHeight - (slot / _columns * (_cellHeight + Gap));
        return (left + ((_cellWidth - size.Width) / 2), bottom + ((_cellHeight - size.Height) / 2));
    }
}
