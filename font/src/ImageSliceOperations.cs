using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ArtFont;

internal sealed record ImageSlice(Guid Id, Crop Bounds);

internal sealed record SliceDetection(bool HasTransparency, Crop[] Bounds);

internal sealed class SliceExportException(int writtenCount, Exception innerException)
    : IOException(innerException.Message, innerException)
{
    public int WrittenCount { get; } = writtenCount;
}

internal static class ImageSliceOperations
{
    private const int MaxRegions = 65535;
    private readonly record struct Run(int Left, int Right, Component Component);

    private sealed class Component(int left, int right, int y)
    {
        private Component? _parent;
        private int _rank;
        private int _left = left;
        private int _right = right;
        private int _top = y;
        public int Bottom { get; private set; } = y;
        public bool Emitted { get; set; }
        public Crop Bounds => new(_left, _top, _right - _left + 1, Bottom - _top + 1);

        public Component Root()
        {
            if (_parent is not null)
                _parent = _parent.Root();
            return _parent ?? this;
        }

        public void Include(int left, int right, int top, int bottom)
        {
            _left = Math.Min(_left, left);
            _right = Math.Max(_right, right);
            _top = Math.Min(_top, top);
            Bottom = Math.Max(Bottom, bottom);
        }

        public static Component Join(Component first, Component second)
        {
            if (first == second)
                return first;
            if (first._rank < second._rank)
                (first, second) = (second, first);
            if (first._rank == second._rank)
                first._rank++;
            second._parent = first;
            first.Include(second._left, second._right, second._top, second.Bottom);
            return first;
        }
    }

    public static SliceDetection Detect(SourceImage image, CancellationToken token = default)
    {
        // Keep only runs from two adjacent scanlines, so working memory scales with image width.
        var scanline = new byte[image.Width * 4];
        List<Run> previous = [];
        List<Run> current = [];
        var regions = new List<Crop>();
        var hasTransparency = false;
        var bitmap = image.Decode(token);
        for (var y = 0; y < image.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            bitmap.CopyPixels(new Int32Rect(0, y, image.Width, 1), scanline, scanline.Length, 0);
            current.Clear();
            var previousIndex = 0;
            for (var x = 0; x < image.Width;)
            {
                if (scanline[4 * x + 3] == 0)
                {
                    hasTransparency = true;
                    x++;
                    continue;
                }

                var left = x;
                do
                {
                    hasTransparency |= scanline[4 * x + 3] < 255;
                    x++;
                } while (x < image.Width && scanline[4 * x + 3] != 0);
                var right = x - 1;

                // Runs one pixel apart on neighboring rows share a diagonal neighbor.
                while (previousIndex < previous.Count && previous[previousIndex].Right < left - 1)
                    previousIndex++;
                Component? component = null;
                for (var index = previousIndex; index < previous.Count && previous[index].Left <= right + 1; index++)
                {
                    var neighbor = previous[index].Component.Root();
                    component = component is null ? neighbor : Component.Join(component, neighbor);
                }
                component ??= new Component(left, right, y);
                component.Include(left, right, y, y);
                current.Add(new Run(left, right, component));
            }

            Complete(previous, y);
            (previous, current) = (current, previous);
        }
        Complete(previous, image.Height);
        return new SliceDetection(hasTransparency, hasTransparency ? Order(regions, bounds => bounds) : []);

        void Complete(List<Run> runs, int nextRow)
        {
            foreach (var run in runs)
            {
                var component = run.Component.Root();
                if (component.Emitted || component.Bottom >= nextRow)
                    continue;
                if (regions.Count == MaxRegions)
                    throw new InvalidDataException("检测到超过 65535 个独立区域，请手动框选需要的字形。");
                component.Emitted = true;
                regions.Add(component.Bounds);
            }
        }
    }

    private sealed record Row<T>(Crop Anchor, List<T> Items);

    public static T[] Order<T>(IEnumerable<T> items, Func<T, Crop> getBounds)
    {
        var rows = new List<Row<T>>();
        var active = new List<Row<T>>();
        foreach (var item in items.OrderBy(item => getBounds(item).Y).ThenBy(item => getBounds(item).X))
        {
            var bounds = getBounds(item);
            active.RemoveAll(row => row.Anchor.Y + row.Anchor.Height <= bounds.Y);
            Row<T>? best = null;
            var bestOverlap = 0.0;
            foreach (var row in active)
            {
                var anchor = row.Anchor;
                var overlap = Math.Min(anchor.Y + anchor.Height, bounds.Y + bounds.Height) - bounds.Y;
                var fraction = (double)overlap / Math.Max(anchor.Height, bounds.Height);
                if (fraction >= 0.5 && fraction > bestOverlap)
                {
                    best = row;
                    bestOverlap = fraction;
                }
            }
            if (best is null)
            {
                best = new Row<T>(bounds, []);
                active.Add(best);
                rows.Add(best);
            }
            best.Items.Add(item);
        }
        return rows.SelectMany(row => row.Items.OrderBy(item => getBounds(item).X).ThenBy(item => getBounds(item).Y)).ToArray();
    }

    public static int Export(SourceImage image, IReadOnlyList<Crop> bounds, string directory)
    {
        if (bounds.Any(crop => !crop.Fits(image.Width, image.Height)))
            throw new InvalidDataException("选框超出了原图边界。");

        var name = Path.GetFileNameWithoutExtension(image.Entry.Name);
        var written = 0;
        var number = 1;
        try
        {
            var bitmap = image.Bitmap;
            foreach (var crop in bounds)
            {
                var temporary = Path.Combine(directory, $".artfont-slice-{Guid.NewGuid():N}.tmp");
                var ownsTemporary = false;
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew))
                    {
                        ownsTemporary = true;
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap, crop.ToPixels())));
                        encoder.Save(stream);
                    }
                    while (true)
                    {
                        var suffix = $"_{(number++).ToString("D3", CultureInfo.InvariantCulture)}.png";
                        var length = Math.Min(255 - suffix.Length, name.Length);
                        if (length < name.Length && char.IsHighSurrogate(name[length - 1]))
                            length--;
                        var path = Path.Combine(directory, name[..length] + suffix);
                        try
                        {
                            File.Move(temporary, path);
                            ownsTemporary = false;
                            written++;
                            break;
                        }
                        catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
                    }
                }
                finally
                {
                    if (ownsTemporary)
                    {
                        try { File.Delete(temporary); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new SliceExportException(written, error);
        }
        return written;
    }
}
