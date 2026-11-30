using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

internal sealed class SpriteImage
{
    public const long MaxProjectPngBytes = 320L * 1024 * 1024;
    private static readonly BitmapCache Decoded = new(96L * 1024 * 1024);
    private readonly Guid _id = Guid.NewGuid();
    // Snapshots share this handle. Windows removes the temporary PNG when its last handle closes.
    private readonly FileStream _png;
    private Area Full => new(0, 0, Width, Height);

    private SpriteImage(FileStream png, BitmapSource bitmap, CancellationToken token)
    {
        _png = png;
        Width = bitmap.PixelWidth;
        Height = bitmap.PixelHeight;
        (Opaque, Hash) = Inspect(bitmap, token);
    }

    public int Width { get; }
    public int Height { get; }
    public Area Opaque { get; }
    public string Hash { get; }
    public BitmapSource Bitmap => Preview(Full, Math.Max(Width, Height));
    public BitmapSource Thumbnail => Preview(Full, 64);

    public static void ClearDecodedCache() => Decoded.Clear();

    public static SpriteImage FromFile(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        var bitmap = Pixels.DecodeFrame(file, out var isPng);
        if (!isPng || file.Length > MaxProjectPngBytes)
            return Store(bitmap, token);
        file.Position = 0;
        return Store(bitmap, token, file);
    }

    public static SpriteImage FromProject(Stream input, CancellationToken token)
    {
        var png = TemporaryPng();
        try
        {
            Copy(input, png, token);
            png.Position = 0;
            var bitmap = Pixels.DecodeFrame(png, out var isPng);
            if (!isPng)
            {
                bitmap = Pixels.CopyBitmap(bitmap, new Area(0, 0, bitmap.PixelWidth, bitmap.PixelHeight));
                png.SetLength(0);
                png.Position = 0;
                Pixels.WritePng(bitmap, png);
            }
            return new SpriteImage(png, bitmap, token);
        }
        catch
        {
            png.Dispose();
            throw;
        }
    }

    public static SpriteImage Store(BitmapSource bitmap, CancellationToken token, Stream? pngSource = null)
    {
        token.ThrowIfCancellationRequested();
        Pixels.CheckSize(bitmap.PixelWidth, bitmap.PixelHeight);
        bitmap = Pixels.Normalize(bitmap);
        var png = TemporaryPng();
        try
        {
            if (pngSource is null)
                Pixels.WritePng(bitmap, png);
            else
                Copy(pngSource, png, token);
            return new SpriteImage(png, bitmap, token);
        }
        catch
        {
            png.Dispose();
            throw;
        }
    }

    private static FileStream TemporaryPng() => new(
        Path.Combine(Path.GetTempPath(), $"AtlasEditor-{Guid.NewGuid():N}.png"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);

    public void WritePng(Stream destination, CancellationToken token)
    {
        lock (_png)
        {
            _png.Position = 0;
            Copy(_png, destination, token);
        }
    }

    public bool MatchesPng(Stream candidate, long length, CancellationToken token)
    {
        const int blockSize = 32 * 1024;
        lock (_png)
        {
            if (_png.Length != length)
                return false;
            var buffer = ArrayPool<byte>.Shared.Rent(2 * blockSize);
            try
            {
                _png.Position = 0;
                while (length > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(blockSize, length);
                    var stored = buffer.AsSpan(0, count);
                    var incoming = buffer.AsSpan(blockSize, count);
                    _png.ReadExactly(stored);
                    candidate.ReadExactly(incoming);
                    if (!stored.SequenceEqual(incoming))
                        return false;
                    length -= count;
                }
                return true;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
    }

    private static void Copy(Stream source, Stream destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, count);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private BitmapSource Decode()
    {
        lock (_png)
        {
            _png.Position = 0;
            return Pixels.Load(_png);
        }
    }

    public byte[] ReadPixels(Area bounds)
    {
        lock (_png)
        {
            _png.Position = 0;
            return Pixels.Read(Pixels.DecodeFrame(_png, out _), bounds);
        }
    }

    public BitmapSource Preview(Area area, int maxEdge)
    {
        var limit = Math.Min(maxEdge, Math.Max(area.W, area.H));
        var key = new PreviewKey(_id, area, limit);
        if (Decoded.TryGet(key, out var cached))
            return cached;
        var originalKey = new PreviewKey(_id, Full, Math.Max(Width, Height));
        var bitmap = Decoded.TryGet(originalKey, out var original) ? original : Decode();
        if (area != Full)
            bitmap = Pixels.Crop(bitmap, area);
        var scale = limit / (double)Math.Max(area.W, area.H);
        if (scale < 1)
        {
            var width = Math.Max(1, Math.Round(area.W * scale));
            var height = Math.Max(1, Math.Round(area.H * scale));
            bitmap = new TransformedBitmap(bitmap, new ScaleTransform(width / area.W, height / area.H));
        }
        if (area != Full || scale < 1)
        {
            var compact = Pixels.Normalize(bitmap);
            bitmap = Pixels.CopyBitmap(compact, new Area(0, 0, compact.PixelWidth, compact.PixelHeight));
        }
        return Decoded.Add(key, bitmap);
    }

    private static (Area Opaque, string Hash) Inspect(BitmapSource bitmap, CancellationToken token)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var stride = width * 4;
        const int rowsPerBlock = 32;
        var pixels = ArrayPool<byte>.Shared.Rent(Math.Min(rowsPerBlock, height) * stride);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int left = width, top = height, right = -1, bottom = -1;
        try
        {
            for (var y = 0; y < height; y += rowsPerBlock)
            {
                token.ThrowIfCancellationRequested();
                var rows = Math.Min(rowsPerBlock, height - y);
                bitmap.CopyPixels(new Int32Rect(0, y, width, rows), pixels, stride, 0);
                hash.AppendData(pixels.AsSpan(0, rows * stride));
                for (var row = 0; row < rows; row++)
                for (var x = 0; x < width; x++)
                {
                    if (pixels[row * stride + 4 * x + 3] == 0)
                        continue;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y + row);
                    bottom = y + row;
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
        var bounds = right < 0 ? new Area((width - 1) / 2, (height - 1) / 2, 1, 1) :
            new Area(left, top, right - left + 1, bottom - top + 1);
        return (bounds, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private readonly record struct PreviewKey(Guid Id, Area Bounds, int Limit);

    private sealed class BitmapCache(long capacity)
    {
        private sealed record Entry(PreviewKey Key, BitmapSource Bitmap, long Bytes);
        private readonly object _gate = new();
        private readonly Dictionary<PreviewKey, LinkedListNode<Entry>> _entries = [];
        private readonly LinkedList<Entry> _recent = [];
        private long _bytes;

        public bool TryGet(PreviewKey key, out BitmapSource bitmap)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var entry))
                {
                    _recent.Remove(entry);
                    _recent.AddFirst(entry);
                    bitmap = entry.Value.Bitmap;
                    return true;
                }
                bitmap = null!;
                return false;
            }
        }

        public BitmapSource Add(PreviewKey key, BitmapSource bitmap)
        {
            var bytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
            if (bytes > capacity)
                return bitmap;
            lock (_gate)
            {
                if (TryGet(key, out var existing))
                    return existing;
                while (_bytes + bytes > capacity && _recent.Last is { } oldest)
                {
                    _bytes -= oldest.Value.Bytes;
                    _entries.Remove(oldest.Value.Key);
                    _recent.RemoveLast();
                }
                _entries.Add(key, _recent.AddFirst(new Entry(key, bitmap, bytes)));
                _bytes += bytes;
                return bitmap;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
                _recent.Clear();
                _bytes = 0;
            }
        }
    }
}
