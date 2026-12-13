using Flevert.Core;
using ImageMagick;

namespace Flevert.Image;

/// <summary>
/// <c>Clean up page photo</c>: a phone photo of a page becomes white paper with dark text. The brightness of the paper is
/// estimated everywhere (see <see cref="PaperLight"/>) and divided out of every colour on its own, which also removes the
/// yellow or blue tint of the light; ink and stamps keep their colour. Always a JPG, upright and without hidden info.
/// </summary>
internal sealed class PictureCleanPage : IOperation
{
    private const uint JpegQuality = 92;

    // A gentle stretch after the division, as shares of the paper's brightness: paper grain and the last of the uneven light
    // go to white, faded print gets a little darker.
    private const float Black = 0.06f;
    private const float White = 0.90f;

    internal static IEnumerable<IOperation> Create() => [new PictureCleanPage()];

    public string Id => "image.clean-page";

    public string MenuPath => "Clean up page photo";

    /// <summary>Everything readable except GIF, which holds no photos of pages.</summary>
    public IReadOnlyCollection<string> Extensions { get; } =
        [.. ImageFile.ReadableExtensions.Where(e => ImageFile.FormatOf(e) != MagickFormat.Gif)];

    public Task<string> RunAsync(string inputPath, CancellationToken ct)
    {
        var desired = Path.Combine(Path.GetDirectoryName(inputPath)!, Path.GetFileNameWithoutExtension(inputPath) + " (clean).jpg");
        return OutputPath.WriteAtomicallyAsync(desired, (temp, token) => ImageFile.RunAsync(() =>
        {
            // Read off the caller's thread. A TIFF of several pages fails rather than losing all but the first.
            var source = ImageFile.RealFormat(inputPath);
            var lossyPhoto = ImageFile.IsLossyPhotoSource(inputPath, source);
            using var images = source == MagickFormat.Tiff ? ImageFile.ReadFirstPage(inputPath) : ImageFile.Read(inputPath, allFrames: false);
            ImageFile.StopOnCancel(images, token);

            var image = images[0];
            ImageMetadata.AutoOrient(image);
            ImageMetadata.StripExceptColourProfile(image);
            ImageMetadata.ToSrgb(image);
            ImageMetadata.FlattenOntoWhite(image);
            if (image.ColorSpace is not (ColorSpace.sRGB or ColorSpace.Gray))
                image.ColorSpace = ColorSpace.sRGB; // Lab and the like: the numbers must be brightness to be divided

            Clean(image, token);

            image.Quality = JpegQuality;
            ImageMetadata.PhotoSubsamplingForJpeg(image, lossyPhoto, MagickFormat.Jpeg);
            ImageFile.Write(image, temp, MagickFormat.Jpeg);
        }, token), ct);
    }

    /// <summary>
    /// Divides the paper's light out of the pixels, in place and a row at a time: besides the image itself this takes only
    /// the small light map, well inside the three copies <see cref="MemoryBudget.EstimateNeed"/> reserves.
    /// </summary>
    private static void Clean(IMagickImage<byte> image, CancellationToken ct)
    {
        var light = PaperLight.Estimate(image);
        ct.ThrowIfCancellationRequested();

        var width = (int)image.Width;
        var height = (int)image.Height;
        using var pixels = image.GetPixelsUnsafe();
        var channels = PaperLight.ColourChannels(pixels);
        var stride = (int)pixels.Channels;
        var scale = 255f / (White - Black);
        var row = new float[light.Width];

        for (var y = 0; y < height; y++)
        {
            if (y % 64 == 0)
                ct.ThrowIfCancellationRequested();

            var line = pixels.GetArea(0, y, (uint)width, 1) ?? throw new InvalidOperationException("The picture's pixels could not be read.");
            for (var c = 0; c < channels.Length; c++)
            {
                light.GainRow(c, (y + 0.5f) * light.Height / height - 0.5f, row);
                var step = (float)light.Width / width;
                var last = light.Width - 1;
                var at = channels[c];
                for (var x = 0; x < width; x++, at += stride)
                {
                    var position = Math.Clamp((x + 0.5f) * step - 0.5f, 0, last);
                    var left = (int)position;
                    var right = left < last ? left + 1 : last;
                    var gain = row[left] + (row[right] - row[left]) * (position - left);
                    line[at] = (byte)Math.Clamp((line[at] * gain - Black) * scale + 0.5f, 0, 255);
                }
            }

            pixels.SetArea(0, y, (uint)width, 1, line);
        }
    }

    /// <summary>
    /// How bright blank paper is at each place of a photo, per colour channel, on a grid of at most
    /// <see cref="MaxEdge"/> cells. Text is wiped out by a morphological closing. What is then left darker than the page is
    /// either a shadow, which fades in gradually, or something printed (a photo, a solid stamp) or the desk, which starts
    /// at an edge: those take the light of the paper around them, so they stay dark instead of turning white.
    /// </summary>
    private sealed class PaperLight
    {
        private const int MaxEdge = 400;

        // Averages at least this many pixels a side into a cell, so the closing does not pick out the grain of small photos.
        private const int MinCell = 4;

        // On an A4 page: marks up to about 18 mm thick are text to wipe out.
        private const double TextShare = 0.03;

        // The brightest twentieth is blank paper; a photo darker than this there shows no page.
        private const double PaperPercentile = 0.95;
        private const float DarkestPaper = 30;

        private const float SeedShare = 0.85f;

        // Paper this bright is taken for paper wherever it is. Darker than that, it must fade in: a drop to this share within
        // EdgeReach cells either way (about 3 mm on A4) is the edge of something printed, or of the page. Measured over
        // several cells because a slanted edge falls only a little from one cell to the next.
        private const float SharpDrop = 0.6f;
        private const int EdgeReach = 2;
        private const float DeepestShadow = 0.2f;

        // How far a channel's share of the brightness may be from the page's: light and shade differ a little in tint.
        private const float TintTolerance = 0.25f;

        private readonly float[][] _gains;

        private PaperLight(float[][] gains, int width, int height) => (_gains, Width, Height) = (gains, width, height);

        public int Width { get; }

        public int Height { get; }

        /// <summary>Where red, green and blue (or the only grey) are inside a pixel; other channels are left alone.</summary>
        public static int[] ColourChannels(IUnsafePixelCollection<byte> pixels) =>
            pixels.GetChannelIndex(PixelChannel.Green) is { } green && pixels.GetChannelIndex(PixelChannel.Blue) is { } blue
                ? [(int)(pixels.GetChannelIndex(PixelChannel.Red) ?? 0), (int)green, (int)blue]
                : [(int)(pixels.GetChannelIndex(PixelChannel.Red) ?? 0)];

        /// <summary>Writes the factors that turn paper into 1 along the grid line at <paramref name="y"/> (in cells).</summary>
        public void GainRow(int channel, float y, float[] row)
        {
            var gains = _gains[channel];
            y = Math.Clamp(y, 0, Height - 1);
            var top = (int)y;
            var bottom = Math.Min(top + 1, Height - 1);
            for (var x = 0; x < Width; x++)
                row[x] = gains[top * Width + x] + (gains[bottom * Width + x] - gains[top * Width + x]) * (y - top);
        }

        public static PaperLight Estimate(IMagickImage<byte> image)
        {
            var longest = Math.Max(image.Width, image.Height);
            var reduction = Math.Max(MinCell, longest / (double)MaxEdge);
            var width = (int)Math.Max(1, Math.Round(image.Width / reduction));
            var height = (int)Math.Max(1, Math.Round(image.Height / reduction));

            var planes = ReadSmall(image, width, height);
            var radius = Math.Max(1, (int)Math.Round(Math.Max(width, height) * TextShare));
            for (var c = 0; c < planes.Length; c++)
                planes[c] = Close(planes[c], width, height, radius);

            var paper = FindPaper(planes, width, height);
            var gains = new float[planes.Length][];
            for (var c = 0; c < planes.Length; c++)
            {
                var filled = FillGaps(planes[c], paper, width, height);
                // Twice, so the light has no steps that would show on the page.
                filled = Blur(Blur(filled, width, height, 2), width, height, 2);
                gains[c] = Array.ConvertAll(filled, v => 1 / Math.Max(v, 1));
            }

            return new PaperLight(gains, width, height);
        }

        private static float[][] ReadSmall(IMagickImage<byte> image, int width, int height)
        {
            using var small = image.CloneAndMutate(copy => copy.Scale(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true }));
            using var pixels = small.GetPixelsUnsafe();
            var channels = ColourChannels(pixels);
            var stride = (int)pixels.Channels;
            var values = pixels.GetArea(0, 0, (uint)width, (uint)height) ?? throw new InvalidOperationException("The picture's pixels could not be read.");
            return Array.ConvertAll(channels, channel =>
            {
                var plane = new float[width * height];
                for (var i = 0; i < plane.Length; i++)
                    plane[i] = values[i * stride + channel];
                return plane;
            });
        }

        /// <summary>
        /// The brightest value around each cell, then the darkest of those: dark marks narrower than the window vanish and
        /// shadows keep their place. The first step runs past the borders, or the page would come out too bright (and so
        /// end up grey) where a shadow reaches the border.
        /// </summary>
        private static float[] Close(float[] source, int width, int height, int radius)
        {
            var paddedWidth = width + 2 * radius;
            var paddedHeight = height + 2 * radius;
            var across = new float[paddedWidth * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < paddedWidth; x++)
                {
                    var brightest = 0f;
                    for (var i = Math.Max(0, x - 2 * radius); i <= Math.Min(width - 1, x); i++)
                        brightest = Math.Max(brightest, source[y * width + i]);
                    across[y * paddedWidth + x] = brightest;
                }

            var bright = new float[paddedWidth * paddedHeight];
            for (var y = 0; y < paddedHeight; y++)
                for (var i = Math.Max(0, y - 2 * radius); i <= Math.Min(height - 1, y); i++)
                    for (var x = 0; x < paddedWidth; x++)
                        bright[y * paddedWidth + x] = Math.Max(bright[y * paddedWidth + x], across[i * paddedWidth + x]);

            var narrowed = new float[width * paddedHeight];
            for (var y = 0; y < paddedHeight; y++)
                for (var x = 0; x < width; x++)
                {
                    var darkest = float.MaxValue;
                    for (var i = x; i <= x + 2 * radius; i++)
                        darkest = Math.Min(darkest, bright[y * paddedWidth + i]);
                    narrowed[y * width + x] = darkest;
                }

            var closed = new float[width * height];
            Array.Fill(closed, float.MaxValue);
            for (var y = 0; y < height; y++)
                for (var i = y; i <= y + 2 * radius; i++)
                    for (var x = 0; x < width; x++)
                        closed[y * width + x] = Math.Min(closed[y * width + x], narrowed[i * width + x]);
            return closed;
        }

        private static bool[] FindPaper(float[][] planes, int width, int height)
        {
            var count = width * height;
            var luma = new float[count];
            for (var i = 0; i < count; i++)
                luma[i] = planes.Length == 1 ? planes[0][i] : 0.299f * planes[0][i] + 0.587f * planes[1][i] + 0.114f * planes[2][i];

            var sorted = luma.Order().ToArray();
            var level = sorted[(int)((count - 1) * PaperPercentile)];
            if (level < DarkestPaper)
                throw new InvalidOperationException("The picture is too dark to find a page in it. Take the photo again with more light.");

            var bright = Enumerable.Range(0, count).Where(i => luma[i] >= level * SeedShare).ToList();
            var tint = Array.ConvertAll(planes, plane => bright.Average(i => plane[i] / luma[i]));
            bool HasPaperTint(int i) => planes.Select((plane, c) => Math.Abs(plane[i] / Math.Max(luma[i], 1) - tint[c])).All(d => d <= TintTolerance);

            var brightest = Spread(luma, width, height, EdgeReach, Math.Max);
            var darkest = Spread(luma, width, height, EdgeReach, Math.Min);

            var paper = new bool[count];
            var next = new Queue<int>();
            void Add(int i)
            {
                if (paper[i] || luma[i] < level * DeepestShadow || darkest[i] < brightest[i] * SharpDrop || !HasPaperTint(i))
                    return;
                paper[i] = true;
                next.Enqueue(i);
            }

            for (var i = 0; i < count; i++)
                if (luma[i] >= level * SharpDrop)
                    Add(i);

            while (next.TryDequeue(out var i))
            {
                if (i % width > 0)
                    Add(i - 1);
                if (i % width < width - 1)
                    Add(i + 1);
                if (i >= width)
                    Add(i - width);
                if (i < count - width)
                    Add(i + width);
            }

            // The cells along an edge mix paper with what is beside it.
            var pure = ShrinkOnce(ShrinkOnce(paper, width), width);
            return pure.Contains(true) ? pure : paper.Contains(true) ? paper : Array.ConvertAll(paper, _ => true);
        }

        /// <summary>The brightest or darkest value (<paramref name="pick"/>) in a square around each cell.</summary>
        private static float[] Spread(float[] source, int width, int height, int reach, Func<float, float, float> pick)
        {
            var result = (float[])source.Clone();
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    for (var i = Math.Max(0, y - reach); i <= Math.Min(height - 1, y + reach); i++)
                        for (var j = Math.Max(0, x - reach); j <= Math.Min(width - 1, x + reach); j++)
                            result[y * width + x] = pick(result[y * width + x], source[i * width + j]);
            return result;
        }

        private static bool[] ShrinkOnce(bool[] mask, int width)
        {
            var smaller = new bool[mask.Length];
            for (var i = 0; i < mask.Length; i++)
                smaller[i] = mask[i]
                    && (i % width == 0 || mask[i - 1]) && (i % width == width - 1 || mask[i + 1])
                    && (i < width || mask[i - width]) && (i >= mask.Length - width || mask[i + width]);
            return smaller;
        }

        /// <summary>
        /// Gives every cell that is not paper the average of the paper nearest to it, then evens those cells out: where the
        /// averages from two sides met, a seam ran through the printed photo.
        /// </summary>
        private static float[] FillGaps(float[] values, bool[] paper, int width, int height)
        {
            var filled = (float[])values.Clone();
            var known = (bool[])paper.Clone();
            for (var radius = 4; known.Contains(false); radius *= 2)
            {
                var weights = Blur(Array.ConvertAll(paper, p => p ? 1f : 0f), width, height, radius);
                var sums = Blur([.. values.Select((v, i) => paper[i] ? v : 0f)], width, height, radius);
                for (var i = 0; i < filled.Length; i++)
                {
                    if (known[i] || weights[i] < 0.001f)
                        continue;
                    filled[i] = sums[i] / weights[i];
                    known[i] = true;
                }

                if (radius > width + height)
                    break; // every window covers the whole grid by now
            }

            for (var radius = 32; radius > 1; radius /= 2)
            {
                for (var pass = 0; pass < 4; pass++)
                {
                    var even = Blur(filled, width, height, radius);
                    for (var i = 0; i < filled.Length; i++)
                        filled[i] = paper[i] ? values[i] : even[i];
                }
            }

            return filled;
        }

        /// <summary>The average of a square window, cut off at the borders.</summary>
        private static float[] Blur(float[] source, int width, int height, int radius)
        {
            var across = new float[source.Length];
            for (var y = 0; y < height; y++)
                BlurLine(source, across, y * width, 1, width, radius);
            var result = new float[source.Length];
            for (var x = 0; x < width; x++)
                BlurLine(across, result, x, width, height, radius);
            return result;
        }

        private static void BlurLine(float[] source, float[] target, int start, int step, int length, int radius)
        {
            double sum = 0;
            for (var i = 0; i < Math.Min(radius, length); i++)
                sum += source[start + i * step];
            for (var i = 0; i < length; i++)
            {
                if (i + radius < length)
                    sum += source[start + (i + radius) * step];
                if (i - radius - 1 >= 0)
                    sum -= source[start + (i - radius - 1) * step];
                var count = Math.Min(i + radius, length - 1) - Math.Max(i - radius, 0) + 1;
                target[start + i * step] = (float)(sum / count);
            }
        }
    }
}
