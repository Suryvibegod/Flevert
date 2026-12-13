using Flevert.Core;
using ImageMagick;

namespace Flevert.Image.Tests;

public sealed class PictureCleanPageTests : IDisposable
{
    private const int PageWidth = 900;
    private const int PageHeight = 1200;

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op() => PictureTools.All.Single(op => op.Id == "image.clean-page");

    [Fact]
    public void Cleaning_a_page_is_offered_for_every_readable_picture_except_gif()
    {
        Assert.Equal("Clean up page photo", Op().MenuPath);
        Assert.Equal(
            ImageFile.ReadableExtensions.Where(e => e != ".gif").Order(StringComparer.Ordinal),
            Op().Extensions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Paper_turns_white_in_light_and_shade_and_ink_keeps_its_colour()
    {
        var input = _dir.Combine("page.jpg");
        Page(input);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal("page (clean).jpg", Path.GetFileName(output));
        using var before = new MagickImage(input);
        using var after = new MagickImage(output);
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
        Assert.True(Luma(before, 60, 1150) < 130, "control: the corner is in shade");
        foreach (var (x, y) in new[] { (850, 30), (450, 60), (30, 600), (60, 1150), (10, 1190), (880, 1180), (450, 1010) })
            Assert.True(Luma(after, x, y) > 245, $"paper at {x},{y} is {Luma(after, x, y):F0}");
        foreach (var (x, y) in new[] { (200, 105), (200, 985), (704, 505) })
            Assert.True(Luma(after, x, y) < 90, $"text at {x},{y} is {Luma(after, x, y):F0}");

        var (red, green, blue) = Colour(after, 650, 800);
        Assert.True(red > 150 && green < 110 && blue < 110, $"stamp is {red:F0},{green:F0},{blue:F0}");
        (red, green, blue) = Colour(after, 300, 1105);
        Assert.True(blue > red + 60 && blue > green + 40, $"ink is {red:F0},{green:F0},{blue:F0}");
    }

    [Theory]
    [InlineData(45, 45, 45)]
    [InlineData(110, 110, 110)] // a mid-grey picture, in the shade darker than any of the text in the light
    [InlineData(40, 70, 130)]
    [InlineData(190, 40, 40)]
    public async Task A_large_picture_printed_on_the_page_does_not_turn_white(byte r, byte g, byte b)
    {
        var input = _dir.Combine("page.png");
        Page(input, MagickFormat.Png, picture: (r, g, b));

        var output = await Op().RunAsync(input, CancellationToken.None);

        using var after = new MagickImage(output);
        var want = 0.299 * r + 0.587 * g + 0.114 * b;
        foreach (var (x, y) in new[] { (150, 250), (300, 400), (440, 590) })
            Assert.True(Math.Abs(Luma(after, x, y) - want) < 50, $"picture at {x},{y} is {Luma(after, x, y):F0}, was printed as {want:F0}");
        // Evenly printed, so it must come out even, without a seam where the light was filled in from two sides.
        var across = Enumerable.Range(0, 12).Select(i => Luma(after, 120 + i * 30, 420)).ToList();
        Assert.True(across.Max() - across.Min() < want * 0.12 + 3, $"uneven picture: {string.Join(' ', across.Select(l => (int)l))}");
        Assert.True(Luma(after, 60, 420) > 245, "paper beside the picture");
    }

    // A slanted edge passes through every brightness in between, a little per cell: the picture's own darkness was once
    // followed down that slope as if it were a shadow, and most of the picture turned white.
    [Fact]
    public async Task A_printed_picture_stays_dark_on_a_page_lying_askew_on_a_desk()
    {
        var input = _dir.Combine("askew.jpg");
        Page(input, picture: (70, 90, 110), change: image =>
        {
            image.BackgroundColor = new MagickColor(112, 72, 44);
            image.Rotate(6);
            image.Blur(0, 1);
        });

        var output = await Op().RunAsync(input, CancellationToken.None);

        using var before = new MagickImage(input);
        using var after = new MagickImage(output);
        foreach (var (x, y) in new[] { (110, 220), (200, 300), (300, 420), (300, 600), (490, 620) })
        {
            var (toX, toY) = Turned(x, y, before);
            var luma = Luma(after, toX, toY);
            Assert.True(luma is > 50 and < 130, $"picture at {x},{y} is {luma:F0}");
        }

        foreach (var (x, y) in new[] { (850, 30), (450, 60), (60, 1150), (450, 1010) })
        {
            var (toX, toY) = Turned(x, y, before);
            Assert.True(Luma(after, toX, toY) > 245, $"paper at {x},{y} is {Luma(after, toX, toY):F0}");
        }
    }

    private static (int X, int Y) Turned(int x, int y, MagickImage turned)
    {
        var (sin, cos) = Math.SinCos(6 * Math.PI / 180);
        double fromX = x - PageWidth / 2, fromY = y - PageHeight / 2;
        return ((int)(turned.Width / 2 + fromX * cos - fromY * sin), (int)(turned.Height / 2 + fromX * sin + fromY * cos));
    }

    [Fact]
    public async Task A_sideways_phone_photo_comes_out_upright_without_location_but_with_its_colour_profile()
    {
        var input = _dir.Combine("IMG_1.jpg");
        Page(input, change: image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "SecretCamMake");
            exif.SetValue(ExifTag.GPSLatitudeRef, "N");
            exif.SetValue(ExifTag.GPSLatitude, [new Rational(48, 1), new Rational(51, 1), new Rational(30, 1)]);
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            image.SetProfile(exif);
            image.SetProfile(ColorProfiles.SRGB);
            image.Orientation = Orientation.RightTop;
        });
        using (var check = new MagickImage(input))
            Assert.NotNull(check.GetExifProfile()?.GetValue(ExifTag.GPSLatitude));

        var output = await Op().RunAsync(input, CancellationToken.None);

        using var after = new MagickImage(output);
        Assert.Equal(((uint)PageHeight, (uint)PageWidth), (after.Width, after.Height));
        Assert.Null(after.GetExifProfile());
        Assert.NotNull(after.GetColorProfile());
        Assert.DoesNotContain("SecretCamMake", System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output)), StringComparison.Ordinal);
        // A quarter turn clockwise moves the stamp from (650, 800) to (1200 - 800, 650).
        var (red, green, _) = Colour(after, PageHeight - 800, 650);
        Assert.True(red > 150 && green < 110, $"stamp is {red:F0},{green:F0}");
    }

    [Theory]
    [InlineData("scan 50%off %d.png", "scan 50%off %d (clean).jpg", MagickFormat.Png)]
    [InlineData("page.webp", "page (clean).jpg", MagickFormat.WebP)]
    [InlineData("page.tif", "page (clean).jpg", MagickFormat.Tiff)]
    [InlineData("page.bmp", "page (clean).jpg", MagickFormat.Bmp)]
    public async Task Other_picture_types_also_become_a_jpg_beside_the_original(string name, string expected, MagickFormat format)
    {
        var input = _dir.Combine(name);
        Page(input, format);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal(_dir.Combine(expected), output);
        using var after = new MagickImage(output);
        Assert.Equal(MagickFormat.Jpeg, after.Format);
        Assert.True(Luma(after, 60, 1150) > 245);
    }

    [Fact]
    public async Task An_iphone_photo_becomes_an_upright_jpg_without_location()
    {
        var input = _dir.Combine("IMG_0001.HEIC");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "portrait-gps.heic"), input);

        var output = await Op().RunAsync(input, CancellationToken.None);

        Assert.Equal("IMG_0001 (clean).jpg", Path.GetFileName(output));
        using var after = new MagickImage(output);
        Assert.True(after.Height > after.Width);
        Assert.Null(after.GetExifProfile());
    }

    [Fact]
    public async Task A_grey_scan_and_a_transparent_picture_are_cleaned_too()
    {
        var grey = _dir.Combine("grey.jpg");
        Page(grey, change: image => image.ColorSpace = ColorSpace.Gray);
        var clear = _dir.Combine("clear.png");
        Page(clear, MagickFormat.Png, change: image => image.Alpha(AlphaAction.Set));

        foreach (var input in new[] { grey, clear })
        {
            using var after = new MagickImage(await Op().RunAsync(input, CancellationToken.None));
            Assert.True(Luma(after, 60, 1150) > 245, input);
            Assert.True(Luma(after, 200, 105) < 90, input);
        }
    }

    [Fact]
    public async Task Tiny_pictures_work_and_a_black_one_says_why_it_cannot()
    {
        var tiny = _dir.Combine("tiny.png");
        using (var image = new MagickImage(MagickColors.LightGray, 1, 3))
            image.Write(tiny, MagickFormat.Png);
        using (var after = new MagickImage(await Op().RunAsync(tiny, CancellationToken.None)))
            Assert.Equal((1u, 3u), (after.Width, after.Height));

        var black = _dir.Combine("black.png");
        using (var image = new MagickImage(MagickColors.Black, 200, 200))
            image.Write(black, MagickFormat.Png);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Op().RunAsync(black, CancellationToken.None));
        Assert.Contains("too dark", error.Message, StringComparison.Ordinal);
        Assert.Equal(["black.png", "tiny (clean).jpg", "tiny.png"], _dir.FileNames());
    }

    [Fact]
    public async Task A_corrupt_file_is_refused_and_leaves_nothing_behind()
    {
        var input = _dir.File("broken.jpg", "this is not a picture");

        await Assert.ThrowsAnyAsync<MagickException>(() => Op().RunAsync(input, CancellationToken.None));

        Assert.Equal(["broken.jpg"], _dir.FileNames());
    }

    /// <summary>
    /// A page under warm light that falls off to the left, with a soft shadow over the lower left corner, some grain, lines
    /// of dark strokes, a red ring (a stamp) and a line of blue ink.
    /// </summary>
    private static void Page(
        string path, MagickFormat format = MagickFormat.Jpeg, (byte R, byte G, byte B)? picture = null, Action<MagickImage>? change = null)
    {
        var random = new Random(1);
        var bytes = new byte[PageWidth * PageHeight * 3];
        for (var y = 0; y < PageHeight; y++)
        {
            for (var x = 0; x < PageWidth; x++)
            {
                var (r, g, b) = (255, 255, 255);
                var stamp = Math.Sqrt(Math.Pow(x - 600, 2) + Math.Pow(y - 800, 2));
                if (picture is { } p && x is > 100 and < 500 && y is > 200 and < 640)
                    (r, g, b) = p;
                else if (stamp is > 40 and < 60)
                    (r, g, b) = (205, 45, 50);
                else if (x is > 100 and < 600 && y is >= 1100 and < 1110)
                    (r, g, b) = (40, 60, 190);
                else if (x is > 100 and < 800 && y is > 90 and < 1000 && y % 40 is >= 20 and < 30 && x % 14 < 9 && stamp > 80)
                    (r, g, b) = (40, 40, 45);

                var shadow = 1 / (1 + Math.Exp((x + (PageHeight - y) - 450) / 30.0));
                var light = (0.65 + 0.35 * x / PageWidth) * (1 - 0.45 * shadow);
                var grain = random.Next(-4, 5);
                var at = (y * PageWidth + x) * 3;
                bytes[at] = (byte)Math.Clamp(r * 0.90 * light + grain, 0, 255);
                bytes[at + 1] = (byte)Math.Clamp(g * 0.86 * light + grain, 0, 255);
                bytes[at + 2] = (byte)Math.Clamp(b * 0.76 * light + grain, 0, 255);
            }
        }

        using var image = new MagickImage(bytes, new PixelReadSettings(PageWidth, PageHeight, StorageType.Char, PixelMapping.RGB));
        image.Quality = 92;
        change?.Invoke(image);
        File.WriteAllBytes(path, image.ToByteArray(format)); // given the path, ImageMagick would read "%d" in it as a number
    }

    private static double Luma(MagickImage image, int x, int y)
    {
        var (r, g, b) = Colour(image, x, y);
        return 0.299 * r + 0.587 * g + 0.114 * b;
    }

    /// <summary>The average of 5 x 5 pixels, so grain does not decide.</summary>
    private static (double R, double G, double B) Colour(MagickImage image, int x, int y)
    {
        using var pixels = image.GetPixels();
        double r = 0, g = 0, b = 0;
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var colour = pixels.GetPixel(x + dx, y + dy).ToColor()!;
                (r, g, b) = (r + colour.R / 25.0, g + colour.G / 25.0, b + colour.B / 25.0);
            }
        }

        return (r, g, b);
    }
}
