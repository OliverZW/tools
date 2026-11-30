using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtFont;

internal sealed record SourceImage
{
    private const long BitmapBudget = 96L * 1024 * 1024;
    private const int ThumbnailSide = 64;
    private readonly Asset _asset;
    private static readonly BitmapCache Decoded = new();
    private static readonly SemaphoreSlim DecodeSlots = new(2);

    private SourceImage(ImageEntry entry, Asset asset) => (Entry, _asset) = (entry, asset);

    public ImageEntry Entry { get; init; }
    public int Width => _asset.Width;
    public int Height => _asset.Height;
    public Crop FullBounds => new(0, 0, Width, Height);
    public BitmapSource Bitmap => Decode(default);
    internal object Identity => _asset;
    internal string PixelFingerprint => _asset.Fingerprint;
    internal byte[] Original
    {
        get
        {
            using var stream = new MemoryStream();
            WriteOriginal(stream);
            return stream.ToArray();
        }
    }

    public void WriteOriginal(Stream target) => _asset.WriteOriginal(target);
    public BitmapSource Thumbnail(Crop? bounds = null) => _asset.Thumbnail(bounds);
    public bool TryGetBitmap(out BitmapSource? bitmap) => _asset.TryGetBitmap(out bitmap);
    public BitmapSource Decode(CancellationToken token) => _asset.Decode(token);
    public static void ClearBitmapCache() => Decoded.Clear();
    internal static long DecodedBytes => Decoded.Bytes;

    public static bool IsImagePath(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    public static SourceImage ReadFile(string path)
    {
        if (!IsImagePath(path))
            throw new InvalidDataException("请选择 PNG 或 JPG 图片。");
        using var stream = File.OpenRead(path);
        return Read(new ImageEntry(Guid.NewGuid(), Path.GetFileName(path)), stream);
    }

    public static SourceImage Read(ImageEntry entry, byte[] original)
    {
        using var stream = new MemoryStream(original, writable: false);
        return Read(entry, stream);
    }

    public static SourceImage Read(ImageEntry entry, Stream original, long? expectedLength = null)
    {
        var temporary = new FileStream(Path.Combine(Path.GetTempPath(), $"ArtFont-image-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                int read;
                while ((read = original.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (temporary.Length + read > ProjectStore.MaxImageBytes)
                        throw new InvalidDataException("图片文件超过 100 MB。");
                    temporary.Write(buffer, 0, read);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            if (temporary.Length == 0 || expectedLength is long length && temporary.Length != length)
                throw new InvalidDataException("图片为空或长度与工程记录不符。");
            var frame = ReadFrame(temporary, BitmapCacheOption.OnDemand);
            return new SourceImage(entry, new Asset(temporary, frame.PixelWidth, frame.PixelHeight));
        }
        catch
        {
            temporary.Dispose();
            throw;
        }
    }

    private static BitmapFrame ReadFrame(Stream input, BitmapCacheOption option)
    {
        try
        {
            input.Position = 0;
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, option);
            if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder))
                throw new InvalidDataException("请选择 PNG 或 JPG 图片。");
            var frame = decoder.Frames[0];
            if (frame.PixelWidth > 16384 || frame.PixelHeight > 16384 ||
                (long)frame.PixelWidth * frame.PixelHeight > 64_000_000)
                throw new InvalidDataException("原图过大，请先缩小到 6400 万像素以内，且每边最多 16384 像素。");
            return frame;
        }
        catch (Exception exception) when (exception is FileFormatException or NotSupportedException)
        {
            throw new InvalidDataException("无法解码图片，文件可能已损坏。", exception);
        }
    }

    public static BitmapSource DetachedCrop(BitmapSource source, Crop crop, int maxSide = int.MaxValue)
    {
        BitmapSource preview = new CroppedBitmap(source, crop.ToPixels());
        var side = Math.Max(crop.Width, crop.Height);
        if (side > maxSide)
        {
            var scale = (double)maxSide / side;
            preview = new TransformedBitmap(preview, new ScaleTransform(Math.Max(scale, 1.0 / crop.Width),
                Math.Max(scale, 1.0 / crop.Height)));
        }
        if (preview.Format != PixelFormats.Bgra32)
            preview = new FormatConvertedBitmap(preview, PixelFormats.Bgra32, null, 0);
        var stride = preview.PixelWidth * 4;
        var buffer = ArrayPool<byte>.Shared.Rent(stride * preview.PixelHeight);
        try
        {
            preview.CopyPixels(buffer, stride, 0);
            var detached = BitmapSource.Create(preview.PixelWidth, preview.PixelHeight, 96, 96, PixelFormats.Bgra32, null, buffer, stride);
            detached.Freeze();
            return detached;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private readonly record struct CacheKey(Guid Asset, Crop? Bounds, bool Thumbnail);

    private sealed class Asset(FileStream original, int width, int height)
    {
        private readonly Guid _id = Guid.NewGuid();
        private readonly object _gate = new();
        private readonly WeakReference<BitmapSource> _lastDecode = new(null!);
        private string? _fingerprint;
        public int Width { get; } = width;
        public int Height { get; } = height;
        private CacheKey FullKey => new(_id, null, false);

        public bool TryGetBitmap(out BitmapSource? bitmap) =>
            Decoded.TryGet(FullKey, out bitmap) || _lastDecode.TryGetTarget(out bitmap);

        public BitmapSource Decode(CancellationToken token)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (TryGetBitmap(out var cached))
                    return cached!;
                var generation = Decoded.Generation;
                DecodeSlots.Wait(token);
                try
                {
                    BitmapSource bitmap = ReadFrame(original, BitmapCacheOption.OnLoad);
                    if (bitmap.Format != PixelFormats.Bgra32)
                        bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                    bitmap.Freeze();
                    token.ThrowIfCancellationRequested();
                    _lastDecode.SetTarget(bitmap);
                    Decoded.Add(FullKey, bitmap, generation);
                    return bitmap;
                }
                finally { DecodeSlots.Release(); }
            }
        }

        public BitmapSource Thumbnail(Crop? bounds)
        {
            var full = new Crop(0, 0, Width, Height);
            var key = new CacheKey(_id, bounds == full ? null : bounds, true);
            lock (_gate)
            {
                if (Decoded.TryGet(key, out var cached))
                    return cached!;
                BitmapSource small;
                var generation = Decoded.Generation;
                if (key.Bounds is not null || TryGetBitmap(out _))
                    small = DetachedCrop(Decode(default), bounds ?? full, ThumbnailSide);
                else
                {
                    original.Position = 0;
                    var preview = new BitmapImage();
                    preview.BeginInit();
                    preview.CacheOption = BitmapCacheOption.OnLoad;
                    preview.StreamSource = original;
                    if (Math.Max(Width, Height) > ThumbnailSide)
                    {
                        if (Width >= Height) preview.DecodePixelWidth = ThumbnailSide;
                        else preview.DecodePixelHeight = ThumbnailSide;
                    }
                    preview.EndInit();
                    small = DetachedCrop(preview, new Crop(0, 0, preview.PixelWidth, preview.PixelHeight));
                }
                Decoded.Add(key, small, generation);
                return small;
            }
        }

        public void WriteOriginal(Stream target)
        {
            lock (_gate)
            {
                original.Position = 0;
                original.CopyTo(target);
            }
        }

        public string Fingerprint
        {
            get
            {
                lock (_gate)
                {
                    if (_fingerprint is not null)
                        return _fingerprint;
                    var bitmap = Decode(default);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var row = new byte[Width * 4];
                    for (var y = 0; y < Height; y++)
                    {
                        bitmap.CopyPixels(new Int32Rect(0, y, Width, 1), row, row.Length, 0);
                        hash.AppendData(row);
                    }
                    return _fingerprint = $"{Width}×{Height}:{Convert.ToHexString(hash.GetHashAndReset())}";
                }
            }
        }
    }

    private sealed class BitmapCache
    {
        private readonly object _gate = new();
        private readonly Dictionary<CacheKey, LinkedListNode<(CacheKey Key, BitmapSource Image, long Cost)>> _items = [];
        private readonly LinkedList<(CacheKey Key, BitmapSource Image, long Cost)> _recent = [];
        private long _bytes;
        private int _generation;
        public long Bytes { get { lock (_gate) return _bytes; } }
        public int Generation { get { lock (_gate) return _generation; } }

        public bool TryGet(CacheKey key, out BitmapSource? bitmap)
        {
            lock (_gate)
            {
                bitmap = null;
                if (!_items.TryGetValue(key, out var node))
                    return false;
                _recent.Remove(node);
                _recent.AddFirst(node);
                bitmap = node.Value.Image;
                return true;
            }
        }

        public void Add(CacheKey key, BitmapSource image, int generation)
        {
            var cost = (long)image.PixelWidth * image.PixelHeight * 4;
            if (cost > BitmapBudget)
                return;
            lock (_gate)
            {
                if (generation != _generation || _items.ContainsKey(key))
                    return;
                while (_bytes + cost > BitmapBudget && _recent.Last is { } oldest)
                {
                    _recent.RemoveLast();
                    _items.Remove(oldest.Value.Key);
                    _bytes -= oldest.Value.Cost;
                }
                _items.Add(key, _recent.AddFirst((key, image, cost)));
                _bytes += cost;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _items.Clear();
                _recent.Clear();
                _bytes = 0;
                _generation++;
            }
        }
    }
}
