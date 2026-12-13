using Flevert.Core;
using ImageMagick;

namespace Flevert.Image;

/// <summary>
/// <c>Resize/&lt;Size&gt;</c>: a smaller copy in the same format, upright, its long side at the chosen size and its shape
/// kept; never an enlarged one. Metadata is removed except the colour profile, like <see cref="ImageCompress"/> does: these
/// copies are made to be sent.
/// </summary>
/// <param name="id">Stable operation id; never derived from <paramref name="label"/>, which is display text.</param>
/// <param name="maxEdge">The long side of the result in pixels, or <c>null</c> for half of what the picture has.</param>
internal sealed class PictureResize(string id, string label, uint? maxEdge) : IOperation
{
    internal static IEnumerable<IOperation> Create() =>
    [
        new PictureResize("image.resize-half", "Half size", maxEdge: null),
        new PictureResize("image.resize-1920", "1920 px (Full HD)", 1920),
        new PictureResize("image.resize-1280", "1280 px (email, web)", 1280),
    ];

    /// <summary>Every picture type but GIF, whose 256 colours and frame differences do not survive resampling well.</summary>
    internal static IReadOnlyCollection<string> PictureExtensions { get; } =
        [.. ImageFile.ReadableExtensions.Where(e => ImageFile.FormatOf(e) != MagickFormat.Gif)];

    public string Id => id;

    public string MenuPath => $"Resize/{label}";

    public IReadOnlyCollection<string> Extensions => PictureExtensions;

    // The output's extension comes from what the file really holds, so it is opened before the output is named.
    public Task<string> RunAsync(string inputPath, CancellationToken ct) => Task.Run(async () =>
    {
        var source = ImageFile.RealFormat(inputPath);
        // HEIC/HEIF cannot be written here.
        var target = source is MagickFormat.Heic or MagickFormat.Heif ? MagickFormat.Jpeg : source;
        var desired = Path.Combine(
            Path.GetDirectoryName(inputPath)!,
            $"{Path.GetFileNameWithoutExtension(inputPath)} (resized){ImageFile.ExtensionFor(target, inputPath)}");

        return await OutputPath.WriteAtomicallyAsync(desired, (temp, token) => ImageFile.RunAsync(() =>
        {
            // The one real page of a TIFF (thumbnails skipped; a second page fails); every frame of an animation.
            using var images = source == MagickFormat.Tiff
                ? ImageFile.ReadFirstPage(inputPath)
                : ImageFile.Read(inputPath, allFrames: ImageFile.IsAnimationFormat(source));
            ImageFile.StopOnCancel(images, token);
            if (images.Count > 1)
                ImageFile.Coalesce(images, token);

            var lossyPhoto = ImageFile.IsLossyPhotoSource(inputPath, source);
            var losslessWebP = source == MagickFormat.WebP && !lossyPhoto;
            foreach (var image in images)
            {
                Shrink(image);
                SetEncoding(image, target, lossyPhoto, losslessWebP);
            }

            if (images.Count > 1)
                ImageFile.Write(images, temp, target);
            else
                ImageFile.Write(images[0], temp, target);
        }, token), ct).ConfigureAwait(false);
    }, ct);

    private void Shrink(IMagickImage<byte> image)
    {
        ImageMetadata.AutoOrient(image);
        var longSide = Math.Max(image.Width, image.Height);
        var edge = maxEdge ?? (longSide + 1) / 2;
        if (edge >= longSide)
            throw new OperationSkippedException($"The picture is already this small: {image.Width} x {image.Height} pixels.");

        ImageMetadata.StripExceptColourProfile(image);
        ImageMetadata.ToSrgb(image);
        image.ResetPage(); // an offset on a larger canvas (PNG, TIFF) would no longer match the pixels
        // ImageMagick's default filter: Lanczos, or Mitchell with transparency, where Lanczos leaves rings.
        image.Resize(new MagickGeometry(Scale(image.Width, edge, longSide), Scale(image.Height, edge, longSide)) { IgnoreAspectRatio = true });
        // A black-and-white scan is read at one bit per pixel; the greys of its smaller copy need all eight.
        image.Depth = 8;
    }

    private static uint Scale(uint side, uint edge, uint longSide) =>
        (uint)Math.Max(1, Math.Round((double)side * edge / longSide, MidpointRounding.AwayFromZero));

    // The qualities of Convert to (ImageOperations), so a resized picture looks as good as a converted one.
    private static void SetEncoding(IMagickImage<byte> image, MagickFormat target, bool lossyPhoto, bool losslessWebP)
    {
        switch (target)
        {
            case MagickFormat.Jpeg:
                ImageMetadata.FlattenOntoWhite(image); // a HEIC can have transparency
                ImageMetadata.PhotoSubsamplingForJpeg(image, lossyPhoto, target);
                image.Quality = 92;
                break;
            case MagickFormat.WebP:
                image.Quality = 90;
                if (losslessWebP)
                    image.Settings.SetDefine(MagickFormat.WebP, "lossless", "true"); // a screenshot or a drawing
                break;
            case MagickFormat.Avif:
                image.Quality = 80;
                break;
            case MagickFormat.Tiff:
                image.Settings.Compression = CompressionMethod.Zip; // the writer's default is none
                break;
        }
    }
}
