using Flevert.Core;
using ImageMagick;

namespace Flevert.Image.Tests;

/// <summary>Browsers on Windows often save a JPEG as .jfif (a few old tools as .jpe): the same file under another name.</summary>
public sealed class JfifTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static IOperation Op(string id) => ImageOperations.All.Single(op => op.Id == id);

    private string Jpeg(string name, MagickFormat format = MagickFormat.Jpeg, uint width = 320, uint height = 240, uint quality = 95)
    {
        var path = _dir.Combine(name);
        using var image = new MagickImage(MagickColors.SteelBlue, width, height);
        image.AddNoise(NoiseType.Gaussian);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "TestCam");
        image.SetProfile(exif);
        image.Quality = quality;
        using var file = File.Create(path);
        image.Write(file, format);
        return path;
    }

    [Theory]
    [InlineData(".jfif")]
    [InlineData(".jpe")]
    public void It_gets_every_picture_operation_except_to_gif_which_would_be_the_17th_entry(string extension) =>
        Assert.Equal(
            ImageOperations.All.Select(op => op.Id).Where(id => id != "image.to-gif"),
            ImageOperations.All.Where(op => op.Extensions.Contains(extension)).Select(op => op.Id));

    [Theory]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    public void A_jpg_is_still_not_offered_jpg(string extension) =>
        Assert.DoesNotContain(extension, Op("image.to-jpg").Extensions);

    [Theory]
    [InlineData("ảnh 50%off.jfif", "ảnh 50%off.jpg")]
    [InlineData("SCAN.JPE", "SCAN.jpg")]
    public async Task To_jpg_copies_the_jpeg_byte_for_byte(string name, string expected)
    {
        var input = Jpeg(name);

        var output = await Op("image.to-jpg").RunAsync(input, CancellationToken.None);

        Assert.Equal(expected, Path.GetFileName(output));
        Assert.Equal(await File.ReadAllBytesAsync(input), await File.ReadAllBytesAsync(output));
    }

    [Fact]
    public async Task To_jpg_never_replaces_a_jpg_that_is_there()
    {
        var input = Jpeg("photo.jfif");
        _dir.File("photo.jpg", "someone else's");

        var output = await Op("image.to-jpg").RunAsync(input, CancellationToken.None);

        Assert.Equal("photo (1).jpg", Path.GetFileName(output));
        Assert.Equal("someone else's", await File.ReadAllTextAsync(_dir.Combine("photo.jpg")));
    }

    [Fact]
    public async Task To_jpg_encodes_a_jfif_that_really_holds_a_png()
    {
        var input = Jpeg("download.jfif", MagickFormat.Png);

        var output = await Op("image.to-jpg").RunAsync(input, CancellationToken.None);

        Assert.Equal([0xFF, 0xD8, 0xFF], (await File.ReadAllBytesAsync(output))[..3]);
    }

    [Fact]
    public async Task To_jpg_refuses_a_jpeg_cut_off_before_its_picture()
    {
        var whole = await File.ReadAllBytesAsync(Jpeg("whole.jpg"));
        File.Delete(_dir.Combine("whole.jpg"));
        var frame = whole.AsSpan().IndexOf(new byte[] { 0xFF, 0xC0 });
        Assert.True(frame > 0);
        var input = _dir.Combine("photo.jfif");
        await File.WriteAllBytesAsync(input, whole[..(frame + 19)]);

        await Assert.ThrowsAnyAsync<MagickException>(() => Op("image.to-jpg").RunAsync(input, CancellationToken.None));

        Assert.Equal(["photo.jfif"], _dir.FileNames());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // starts like a JPEG and holds none: it must not be copied under a name that says it is one
    public async Task To_jpg_refuses_a_file_that_is_no_picture_and_leaves_nothing(bool startsLikeAJpeg)
    {
        var input = _dir.Combine("photo.jfif");
        var script = "push graphic-context\nviewbox 0 0 8 8\npop graphic-context\n"u8.ToArray();
        await File.WriteAllBytesAsync(input, startsLikeAJpeg ? [0xFF, 0xD8, 0xFF, .. script] : script);

        await Assert.ThrowsAnyAsync<MagickException>(() => Op("image.to-jpg").RunAsync(input, CancellationToken.None));
        await Assert.ThrowsAnyAsync<MagickException>(
            () => new ImageConvert(".jpg", MagickFormat.Jpeg, quality: 92).RunAsync(input, CancellationToken.None));

        Assert.Equal(["photo.jfif"], _dir.FileNames());
    }

    // The extension is what other programs refuse, so it is not kept; .jpeg and .JPG keep the user's spelling.
    [Theory]
    [InlineData("photo.jfif", "image.compress-strong", "photo (compressed).jpg")]
    [InlineData("photo.JPE", "image.compress-strong", "photo (compressed).jpg")]
    [InlineData("photo.jfif", "image.compress-under-500kb", "photo (under 500 KB).jpg")]
    [InlineData("photo.jfif", "image.strip-metadata", "photo (no metadata).jpg")]
    [InlineData("photo.jpe", "image.strip-metadata", "photo (no metadata).jpg")]
    [InlineData("photo.jpeg", "image.strip-metadata", "photo (no metadata).jpeg")]
    [InlineData("photo.JPG", "image.compress-strong", "photo (compressed).JPG")]
    public async Task Compress_and_remove_hidden_info_write_a_jpg(string name, string id, string expected)
    {
        var input = Jpeg(name);

        var output = await Op(id).RunAsync(input, CancellationToken.None);

        Assert.Equal(expected, Path.GetFileName(output));
        Assert.Equal([0xFF, 0xD8, 0xFF], (await File.ReadAllBytesAsync(output))[..3]);
        using var result = new MagickImage(output, MagickFormat.Jpeg);
        Assert.Equal((320u, 240u), (result.Width, result.Height));
        Assert.Null(result.GetExifProfile());
    }
}
