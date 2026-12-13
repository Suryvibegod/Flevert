using Flevert.Core;
using ImageMagick;

namespace Flevert.Image.Tests;

public sealed class PictureResizeTests : IDisposable
{
    private static readonly string Portrait = Path.Combine(AppContext.BaseDirectory, "fixtures", "portrait-gps.heic");
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(string size) => PictureTools.All.Single(op => op.Id == $"image.resize-{size}");

    [Theory]
    [InlineData("half", "Resize/Half size")]
    [InlineData("1920", "Resize/1920 px (Full HD)")]
    [InlineData("1280", "Resize/1280 px (email, web)")]
    public void Each_size_is_offered_for_every_readable_picture_except_gif(string size, string menuPath)
    {
        var op = Op(size);

        Assert.Equal(menuPath, op.MenuPath);
        Assert.Equal(ImageFile.ReadableExtensions.Where(e => e != ".gif").Order(StringComparer.Ordinal), op.Extensions.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("half", 301, 200, 151, 100)]
    [InlineData("half", 200, 1, 100, 1)]
    [InlineData("1920", 2400, 1800, 1920, 1440)]
    [InlineData("1920", 1200, 2400, 960, 1920)]
    [InlineData("1280", 2560, 1440, 1280, 720)]
    public async Task The_long_side_gets_the_chosen_size_and_the_shape_stays(string size, int width, int height, int newWidth, int newHeight)
    {
        var input = TwoColours("photo.jpg", (uint)width, (uint)height);

        var output = await Op(size).RunAsync(input, CancellationToken.None);

        Assert.Equal("photo (resized).jpg", Path.GetFileName(output));
        using var result = new MagickImage(output);
        Assert.Equal(((uint)newWidth, (uint)newHeight), (result.Width, result.Height));
        AssertColour(MagickColors.Red, result, newWidth / 8, newHeight / 2);
        AssertColour(MagickColors.Blue, result, newWidth * 7 / 8, newHeight / 2);
    }

    [Theory]
    [InlineData("1920", 1920, 1080)]
    [InlineData("1280", 300, 200)]
    [InlineData("half", 1, 1)]
    public async Task A_picture_already_that_small_is_skipped(string size, int width, int height)
    {
        var input = TwoColours("small.png", (uint)width, (uint)height);

        var skipped = await Assert.ThrowsAsync<OperationSkippedException>(() => Op(size).RunAsync(input, CancellationToken.None));

        Assert.Contains($"{width} x {height}", skipped.Message, StringComparison.Ordinal);
        Assert.Equal(["small.png"], _dir.FileNames());
    }

    [Theory]
    [InlineData("a.JPEG", "a (resized).JPEG", MagickFormat.Jpeg)]
    [InlineData("a.png", "a (resized).png", MagickFormat.Png)]
    [InlineData("a.webp", "a (resized).webp", MagickFormat.WebP)]
    [InlineData("a.avif", "a (resized).avif", MagickFormat.Avif)]
    [InlineData("a.bmp", "a (resized).bmp", MagickFormat.Bmp)]
    [InlineData("a.tif", "a (resized).tif", MagickFormat.Tiff)]
    [InlineData("50%off %d.jpg", "50%off %d (resized).jpg", MagickFormat.Jpeg)]
    public async Task The_result_has_the_same_type_and_name(string name, string expected, MagickFormat format)
    {
        var input = TwoColours(name, 160, 80);

        var output = await Op("half").RunAsync(input, CancellationToken.None);

        Assert.Equal(expected, Path.GetFileName(output));
        Assert.Equal(format, ImageFile.RealFormat(output));
        using var images = ImageFile.Read(output);
        Assert.Equal((80u, 40u), (images[0].Width, images[0].Height));
        AssertColour(MagickColors.Red, images[0], 10, 20);
        AssertColour(MagickColors.Blue, images[0], 70, 20);
    }

    [Fact]
    public async Task A_portrait_phone_photo_becomes_an_upright_jpg_without_location_or_camera()
    {
        var input = _dir.Combine("IMG_0001.HEIC");
        File.Copy(Portrait, input);
        using (var source = new MagickImage(input))
            Assert.NotNull(source.GetExifProfile()!.GetValue(ExifTag.GPSLatitude)); // control

        var output = await Op("half").RunAsync(input, CancellationToken.None);

        Assert.Equal("IMG_0001 (resized).jpg", Path.GetFileName(output));
        using var result = new MagickImage(output);
        Assert.Equal((120u, 160u), (result.Width, result.Height));
        AssertColour(MagickColors.White, result, 25, 20);
        Assert.Null(result.GetExifProfile());
        Assert.DoesNotContain("SecretPhone", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transparency_and_the_colour_profile_are_kept()
    {
        var input = _dir.Combine("logo.png");
        using (var image = new MagickImage(MagickColors.Transparent, 100, 100))
        {
            image.SetProfile(ColorProfiles.AdobeRGB1998);
            image.Write(input, MagickFormat.Png);
        }

        var output = await Op("half").RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        using var pixels = result.GetPixels();
        Assert.Equal(0, pixels.GetPixel(25, 25).ToColor()!.A);
        Assert.Equal(ColorProfiles.AdobeRGB1998.ToByteArray(), result.GetColorProfile()!.ToByteArray());
    }

    // A black-and-white scan has one bit per pixel; shrunk at that depth its text would break up instead of turning grey.
    [Theory]
    [InlineData("scan.tif", MagickFormat.Tiff)]
    [InlineData("scan.png", MagickFormat.Png)]
    public async Task A_black_and_white_scan_gets_grey_edges(string name, MagickFormat format)
    {
        var input = _dir.Combine(name);
        using (var image = new MagickImage(MagickColors.White, 200, 100))
        {
            using (var scan = image.GetPixels())
            {
                for (var y = 0; y < 100; y++)
                {
                    for (var x = y % 2; x < 200; x += 2)
                        scan.SetPixel(x, y, [0, 0, 0]);
                }
            }

            image.ColorType = ColorType.Bilevel;
            image.Settings.Compression = format == MagickFormat.Tiff ? CompressionMethod.Group4 : CompressionMethod.Zip;
            image.Write(input, format);
        }

        var output = await Op("half").RunAsync(input, CancellationToken.None);

        using var result = new MagickImage(output);
        using var pixels = result.GetPixels();
        Assert.InRange(pixels.GetPixel(50, 25).ToColor()!.R, 64, 224);
    }

    [Fact]
    public async Task An_animated_webp_stays_an_animation()
    {
        var input = _dir.Combine("anim.webp");
        using (var animation = new MagickImageCollection())
        {
            foreach (var colour in new[] { MagickColors.Red, MagickColors.Lime, MagickColors.Blue })
                animation.Add(new MagickImage(colour, 64, 32) { AnimationDelay = 10 });
            animation.Write(input, MagickFormat.WebP);
        }

        var output = await Op("half").RunAsync(input, CancellationToken.None);

        using var result = new MagickImageCollection(output);
        Assert.Equal(3, result.Count);
        Assert.Equal((32u, 16u), (result[0].Width, result[0].Height));
    }

    [Fact]
    public async Task A_corrupt_file_is_refused_and_nothing_is_written()
    {
        var input = _dir.File("broken.jpg", "this is not a picture");

        await Assert.ThrowsAnyAsync<MagickException>(() => Op("half").RunAsync(input, CancellationToken.None));

        Assert.Equal(["broken.jpg"], _dir.FileNames());
    }

    /// <summary>Red on the left half, blue on the right.</summary>
    private string TwoColours(string name, uint width, uint height)
    {
        var path = _dir.Combine(name);
        using var image = new MagickImage(MagickColors.Red, width, height);
        using var blue = new MagickImage(MagickColors.Blue, Math.Max(1, width / 2), height);
        image.Composite(blue, Gravity.East, CompositeOperator.Copy);
        // As bytes: given the path, ImageMagick would replace the "%d" in a test's file name.
        File.WriteAllBytes(path, image.ToByteArray(ImageFile.FormatOf(Path.GetExtension(name))));
        return path;
    }

    private static void AssertColour(MagickColor expected, IMagickImage<byte> image, int x, int y)
    {
        using var pixels = image.GetPixels();
        var actual = pixels.GetPixel(x, y).ToColor()!;
        Assert.True(
            Math.Abs(expected.R - actual.R) <= 12 && Math.Abs(expected.G - actual.G) <= 12 && Math.Abs(expected.B - actual.B) <= 12,
            $"({x}, {y}) is {actual}, expected {expected}");
    }
}
