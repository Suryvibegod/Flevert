using Flevert.Core;
using ImageMagick;

namespace Flevert.Image;

/// <summary>
/// <c>Make square/&lt;Edges&gt;</c>: a JPG with the whole picture, upright, in the middle of a square of its long side, for
/// shops and social networks that crop anything else. The room left over is white, or the picture itself enlarged and
/// blurred. Metadata is removed except the colour profile, like <see cref="ImageCompress"/> does.
/// </summary>
internal sealed class PictureSquare(string id, string label, bool blurred) : IOperation
{
    // The blurred background is made at this size and then enlarged: blurring 12 megapixels directly takes far longer and
    // looks the same.
    private const uint BlurEdge = 160;
    private const double BlurSigma = 7;

    // A square this large is always allowed (48 MB of pixels). Above it the canvas may hold at most twice the picture's
    // pixels, so that picture and canvas stay within the three copies MemoryBudget sets aside for the file.
    private const uint FreeEdge = 4096;
    private const double MaxCanvasShare = 2;

    internal static IEnumerable<IOperation> Create() =>
    [
        new PictureSquare("image.square-white", "White edges", blurred: false),
        new PictureSquare("image.square-blur", "Blurred edges", blurred: true),
    ];

    public string Id => id;

    public string MenuPath => $"Make square/{label}";

    public IReadOnlyCollection<string> Extensions => PictureResize.PictureExtensions;

    public Task<string> RunAsync(string inputPath, CancellationToken ct)
    {
        var desired = Path.Combine(Path.GetDirectoryName(inputPath)!, $"{Path.GetFileNameWithoutExtension(inputPath)} (square).jpg");
        return OutputPath.WriteAtomicallyAsync(desired, (temp, token) => ImageFile.RunAsync(() =>
        {
            var source = ImageFile.RealFormat(inputPath);
            // The result is one JPG: for a TIFF, its one real page (thumbnails skipped; a second page fails).
            using var images = source == MagickFormat.Tiff
                ? ImageFile.ReadFirstPage(inputPath)
                : ImageFile.Read(inputPath, allFrames: false);
            ImageFile.StopOnCancel(images, token);
            var image = images[0];
            ImageMetadata.AutoOrient(image);
            if (image.Width == image.Height)
                throw new OperationSkippedException($"The picture is already square: {image.Width} x {image.Height} pixels.");

            ImageMetadata.StripExceptColourProfile(image);
            ImageMetadata.ToSrgb(image);
            ImageMetadata.FlattenOntoWhite(image);
            ImageMetadata.PhotoSubsamplingForJpeg(image, ImageFile.IsLossyPhotoSource(inputPath, source), MagickFormat.Jpeg);
            image.ResetPage(); // an offset on a larger canvas (PNG, TIFF) would move the picture off the middle

            var edge = Edge(image.Width, image.Height);
            if (edge < Math.Max(image.Width, image.Height))
                image.Resize(new MagickGeometry(edge, edge)); // keeps the aspect ratio

            if (!blurred)
            {
                image.Extent(edge, edge, Gravity.Center, MagickColors.White);
                Write(image, temp);
                return;
            }

            using var canvas = Background(image, edge, token);
            canvas.Composite(image, Gravity.Center, CompositeOperator.Copy);
            Write(canvas, temp);
        }, token), ct);
    }

    /// <summary>
    /// The side of the square: the picture's long side, unless that canvas would take far more memory than the picture
    /// itself (a 10 000 x 1 000 panorama) or pass the pixel limit. The picture is then shrunk to fit.
    /// </summary>
    internal static uint Edge(uint width, uint height)
    {
        var affordable = Math.Max(FreeEdge, Math.Sqrt(MaxCanvasShare * width * height));
        return (uint)Math.Min(Math.Max(width, height), Math.Min(affordable, Math.Sqrt(MagickSetup.MaxArea)));
    }

    /// <summary>The middle of the picture, filling the square, strongly blurred.</summary>
    private static IMagickImage<byte> Background(IMagickImage<byte> image, uint edge, CancellationToken ct)
    {
        var background = image.Clone();
        try
        {
            ImageFile.StopOnCancel([background], ct); // its own callback; the clone would otherwise call the original's
            var shortSide = Math.Min(image.Width, image.Height);
            background.Crop(shortSide, shortSide, Gravity.Center);
            background.ResetPage();
            background.Resize(new MagickGeometry(BlurEdge, BlurEdge) { IgnoreAspectRatio = true });
            background.GaussianBlur(0, BlurSigma);
            background.FilterType = FilterType.Cubic; // smooth: a sharper filter would show the small copy's pixels
            background.Resize(new MagickGeometry(edge, edge) { IgnoreAspectRatio = true });
            return background;
        }
        catch
        {
            background.Dispose();
            throw;
        }
    }

    private static void Write(IMagickImage<byte> image, string path)
    {
        image.Quality = 92; // as Convert to JPG
        ImageFile.Write(image, path, MagickFormat.Jpeg);
    }
}
