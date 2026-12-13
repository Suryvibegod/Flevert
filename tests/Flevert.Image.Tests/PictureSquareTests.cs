using Flevert.Core;
using ImageMagick;

namespace Flevert.Image.Tests;

public sealed class PictureSquareTests : IDisposable
{
    private static readonly string Portrait = Path.Combine(AppContext.BaseDirectory, "fixtures", "portrait-gps.heic");
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(string edges) => PictureTools.All.Single(op => op.Id == $"image.square-{edges}");

    [Theory]
    [InlineData("white", "Make square/White edges")]
    [InlineData("blur", "Make square/Blurred edges")]
    public void Both_are_offered_for_every_readable_picture_except_gif(string edges, string menuPath)
    {
        var op = Op(edges);

        Assert.Equal(menuPath, op.MenuPath);
        Assert.Equal(ImageFile.ReadableExtensions.Where(e => e != ".gif").Order(StringComparer.Ordinal), op.Extensions.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("white", 400, 200)]
    [InlineData("white", 200, 400)]
    [InlineData("blur", 400, 200)]
    [InlineData("blur", 200, 400)]
    [InlineData("blur", 400, 1)]
    public async Task The_whole_picture_is_centred_on_a_square_of_its_long_side(string edges, int width, int height)
    {
        var input = Bordered("50%off %d.png", (uint)width, (uint)height);

        var output = await Op(edges).RunAsync(input, CancellationToken.None);

        Assert.Equal("50%off %d (square).jpg", Path.GetFileName(output));
        using var result = new MagickImage(output);
        Assert.Equal(MagickFormat.Jpeg, result.Format);
        Assert.Equal((400u, 400u), (result.Width, result.Height));
        if (height == 1)
            return; // too thin to check colours after JPG

        // Nothing is cropped: the green ends of the picture are still there, at both ends and in the middle of the square.
        var (left, top) = ((400 - width) / 2, (400 - height) / 2);
        AssertColour(MagickColors.Lime, result, left + 4, top + 4);
        AssertColour(MagickColors.Lime, result, left + width - 5, top + height - 5);
        AssertColour(MagickColors.Red, result, 200, 200);

        var edge = width > height ? (X: 200, Y: 20) : (X: 20, Y: 200);
        if (edges == "white")
        {
            AssertColour(MagickColors.White, result, edge.X, edge.Y);
            AssertColour(MagickColors.White, result, 399 - edge.X, 399 - edge.Y);
        }
    }

    [Fact]
    public async Task Blurred_edges_show_the_picture_enlarged_without_its_detail()
    {
        // One-pixel stripes: left half red/black, right half blue/black. Blurred they are an even dark red and dark blue.
        var input = _dir.Combine("stripes.png");
        using (var image = new MagickImage(MagickColors.Black, 400, 200))
        {
            using (var pixels = image.GetPixels())
            {
                for (var x = 0; x < 400; x += 2)
                {
                    for (var y = 0; y < 200; y++)
                        pixels.SetPixel(x, y, x < 200 ? [255, 0, 0] : [0, 0, 255]);
                }
            }

            image.Write(input, MagickFormat.Png);
        }

        var output = await Op("blur").RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        using var colours = result.GetPixels();
        foreach (var y in new[] { 10, 390 })
        {
            var (left, right) = (colours.GetPixel(20, y).ToColor()!, colours.GetPixel(380, y).ToColor()!);
            Assert.InRange(left.R, 80, 200);
            Assert.InRange(left.B, 0, 40);
            Assert.InRange(right.B, 80, 200);
            Assert.InRange(right.R, 0, 40);
            Assert.True(Math.Abs(left.R - colours.GetPixel(21, y).ToColor()!.R) < 10, "the stripes should be blurred away");
        }
    }

    [Theory]
    [InlineData("white")]
    [InlineData("blur")]
    public async Task A_portrait_phone_photo_is_upright_and_loses_its_location_and_camera(string edges)
    {
        var input = _dir.Combine("IMG_0001.HEIC");
        File.Copy(Portrait, input);
        using (var source = new MagickImage(input))
            Assert.NotNull(source.GetExifProfile()!.GetValue(ExifTag.GPSLatitude)); // control

        var output = await Op(edges).RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        Assert.Equal((320u, 320u), (result.Width, result.Height));
        AssertColour(MagickColors.White, result, 40 + 50, 40); // its white block, top-left when upright
        Assert.Null(result.GetExifProfile());
        Assert.DoesNotContain("SecretPhone", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(output)), StringComparison.Ordinal);
        // 4:2:0 like the photo; 4:4:4 would only make the file larger.
        Assert.StartsWith("2x2", result.GetAttribute("jpeg:sampling-factor"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("white")]
    [InlineData("blur")]
    public async Task Transparent_parts_become_white_and_the_colour_profile_is_kept(string edges)
    {
        var input = _dir.Combine("logo.png");
        using (var image = new MagickImage(MagickColors.Transparent, 100, 50))
        {
            image.SetProfile(ColorProfiles.AdobeRGB1998);
            image.Write(input, MagickFormat.Png);
        }

        var output = await Op(edges).RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        foreach (var y in new[] { 2, 50, 97 })
            AssertColour(MagickColors.White, result, 50, y);
        Assert.Equal(ColorProfiles.AdobeRGB1998.ToByteArray(), result.GetColorProfile()!.ToByteArray());
    }

    // A grey picture's canvas must not turn its greys into something else.
    [Theory]
    [InlineData("white")]
    [InlineData("blur")]
    public async Task A_grey_picture_keeps_its_greys(string edges)
    {
        var input = _dir.Combine("grey.jpg");
        using (var image = new MagickImage(new MagickColor(100, 100, 100), 100, 50))
        {
            image.ColorType = ColorType.Grayscale;
            image.Write(input, MagickFormat.Jpeg);
        }

        var output = await Op(edges).RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        AssertColour(new MagickColor(100, 100, 100), result, 50, 50);
        AssertColour(edges == "white" ? MagickColors.White : new MagickColor(100, 100, 100), result, 50, 5);
    }

    // A scan is read at one bit per pixel, which must not turn its blurred edges into dots.
    [Theory]
    [InlineData("white", 255)]
    [InlineData("blur", 128)]
    public async Task A_black_and_white_scan_gets_smooth_edges(string edges, byte expected)
    {
        var input = _dir.Combine("scan.tif");
        using (var image = new MagickImage(MagickColors.White, 400, 200))
        {
            using (var scan = image.GetPixels())
            {
                for (var x = 0; x < 400; x += 2)
                {
                    for (var y = 0; y < 200; y++)
                        scan.SetPixel(x, y, [0, 0, 0]);
                }
            }

            image.ColorType = ColorType.Bilevel;
            image.Settings.Compression = CompressionMethod.Group4;
            image.Write(input, MagickFormat.Tiff);
        }

        var output = await Op(edges).RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        AssertColour(new MagickColor(expected, expected, expected), result, 200, 10);
        AssertColour(new MagickColor(expected, expected, expected), result, 101, 390);
    }

    // The memory set aside for a file counts its own pixels, so a long strip cannot be given a canvas many times its size.
    [Theory]
    [InlineData(4000, 3000, 4000)]
    [InlineData(4096, 10, 4096)]
    [InlineData(10_000, 1_000, 4472)]
    [InlineData(40_000, 100, 4096)]
    [InlineData(12_000, 9_000, 12_000)]
    [InlineData(25_000, 16_000, 20_000)]
    public void The_square_is_the_long_side_unless_the_canvas_would_be_huge(int width, int height, int edge) =>
        Assert.Equal((uint)edge, PictureSquare.Edge((uint)width, (uint)height));

    [Theory]
    [InlineData("white")]
    [InlineData("blur")]
    public async Task A_very_long_panorama_is_shrunk_to_fit_its_square(string edges)
    {
        var input = Bordered("pano.png", 6000, 100);

        var output = await Op(edges).RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        Assert.Equal((4096u, 4096u), (result.Width, result.Height));
        AssertColour(MagickColors.Red, result, 2048, 2048);
        AssertColour(MagickColors.Lime, result, 3, 2048);
        AssertColour(MagickColors.Lime, result, 4092, 2048);
    }

    [Theory]
    [InlineData("white")]
    [InlineData("blur")]
    public async Task A_square_picture_is_skipped(string edges)
    {
        var input = Bordered("square.png", 100, 100);

        var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() => Op(edges).RunAsync(input, CancellationToken.None));

        Assert.Contains("already square", skipped.Message, StringComparison.Ordinal);
        Assert.Equal(["square.png"], _dir.FileNames());
    }

    [Theory]
    [InlineData("white")]
    [InlineData("blur")]
    public async Task A_corrupt_file_is_refused_and_nothing_is_written(string edges)
    {
        var input = _dir.File("broken.jpg", "this is not a picture");

        await Assert.ThrowsAnyAsync<MagickException>(() => Op(edges).RunAsync(input, CancellationToken.None));

        Assert.Equal(["broken.jpg"], _dir.FileNames());
    }

    /// <summary>Red with a lime frame, so a cropped side shows.</summary>
    private string Bordered(string name, uint width, uint height)
    {
        var path = _dir.Combine(name);
        using var image = new MagickImage(MagickColors.Lime, width, height);
        if (Math.Min(width, height) > 40)
        {
            using var inside = new MagickImage(MagickColors.Red, width - 40, height - 40);
            image.Composite(inside, 20, 20, CompositeOperator.Copy);
        }

        // As bytes: given the path, ImageMagick would replace the "%d" in a test's file name.
        File.WriteAllBytes(path, image.ToByteArray(ImageFile.FormatOf(Path.GetExtension(name))));
        return path;
    }

    private static void AssertColour(MagickColor expected, MagickImage image, int x, int y)
    {
        using var pixels = image.GetPixels();
        var actual = pixels.GetPixel(x, y).ToColor()!;
        Assert.True(
            Math.Abs(expected.R - actual.R) <= 12 && Math.Abs(expected.G - actual.G) <= 12 && Math.Abs(expected.B - actual.B) <= 12,
            $"({x}, {y}) is {actual}, expected {expected}");
    }
}
