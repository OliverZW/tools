using System.Buffers;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AtlasEditor;

public readonly record struct Area(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public bool Fits(int width, int height) =>
        X >= 0 && Y >= 0 && W > 0 && H > 0 && (long)X + W <= width && (long)Y + H <= height;
    public bool Overlaps(Area other) =>
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
    public bool Contains(Area other) =>
        X <= other.X && Y <= other.Y && Right >= other.Right && Bottom >= other.Bottom;
    public Int32Rect AsPixels() => new(X, Y, W, H);
    public Rect AsRect() => new(X, Y, W, H);
    public override string ToString() => $"{X}, {Y}, {W}, {H}";
}

public enum TrimMode { Auto, None, Manual }

public sealed record Placement(int Page, int X, int Y, bool Rotated = false, bool Locked = false);

public sealed record Sprite
{
    internal Sprite(Guid id, string name, SpriteImage asset, Area opaque,
        TrimMode trim = TrimMode.Auto, Area manual = default, Placement? position = null)
    {
        Id = id;
        Name = name;
        Asset = asset;
        Opaque = opaque;
        Trim = trim;
        Manual = manual;
        Position = position;
    }

    public Sprite(Guid Id, string Name, BitmapSource Image, Area Opaque,
        TrimMode Trim = TrimMode.Auto, Area Manual = default, Placement? Position = null)
        : this(Id, Name, SpriteImage.Store(Image, default), Opaque, Trim, Manual, Position) { }

    public Guid Id { get; init; }
    public string Name { get; init; }
    public BitmapSource Image { get => Asset.Bitmap; init => Asset = SpriteImage.Store(value, default); }
    public Area Opaque { get; init; }
    public TrimMode Trim { get; init; }
    public Area Manual { get; init; }
    public Placement? Position { get; init; }
    internal SpriteImage Asset { get; init; }

    public void Deconstruct(out Guid Id, out string Name, out BitmapSource Image, out Area Opaque,
        out TrimMode Trim, out Area Manual, out Placement? Position) =>
        (Id, Name, Image, Opaque, Trim, Manual, Position) =
            (this.Id, this.Name, this.Image, this.Opaque, this.Trim, this.Manual, this.Position);

    public int Width => Asset.Width;
    public int Height => Asset.Height;
    public Area Bounds => Trim switch
    {
        TrimMode.None => new Area(0, 0, Width, Height),
        TrimMode.Manual => Manual,
        _ => Opaque
    };

    public Area Footprint(Placement position) => new(position.X, position.Y,
        position.Rotated ? Bounds.H : Bounds.W, position.Rotated ? Bounds.W : Bounds.H);
}

public sealed record PackSettings(
    int MaxWidth = 2048, int MaxHeight = 2048, int Gap = 2, int Margin = 2, int Extrude = 1,
    bool PowerOfTwo = false, bool Square = false, bool Multiple = true, bool Rotate = true)
{
    public static bool IsPowerOfTwo(int value) => (value & (value - 1)) == 0;

    public void Validate()
    {
        if (MaxWidth is < 16 or > 8192 || MaxHeight is < 16 or > 8192)
            throw new InvalidDataException("最大页尺寸必须在 16 到 8192 像素之间。");
        if (Gap is < 0 or > 128 || Margin is < 0 or > 128 || Extrude is < 0 or > 32 ||
            Math.Min(MaxWidth, MaxHeight) <= 2 * (Margin + Extrude))
            throw new InvalidDataException("间距、页边距或外扩无效，或已经占满页面。");
    }

    private int PageLimit(int maximum) => PowerOfTwo ? 1 << BitOperations.Log2((uint)maximum) : maximum;
    public int WidthLimit => PageLimit(Square ? Math.Min(MaxWidth, MaxHeight) : MaxWidth);
    public int HeightLimit => Square ? WidthLimit : PageLimit(MaxHeight);
}

public sealed record AtlasExportOptions(bool Custom, string? Directory = null, string? Prefix = null);

public sealed record AtlasProject(string Name, PackSettings Settings, Sprite[] Sprites, AtlasExportOptions? Export = null)
{
    public static AtlasProject Empty { get; } = new("atlas", new PackSettings(), []);
}

internal sealed record AtlasFolder(Guid Id, AtlasProject Atlas);

internal sealed record AtlasLibrary(AtlasFolder[] Folders, string? ExportDirectory = null)
{
    public static AtlasLibrary Empty { get; } = new([]);
    public static AtlasLibrary FromAtlas(AtlasProject atlas) => new([new AtlasFolder(Guid.NewGuid(), atlas)]);
}

public sealed record AtlasPage(int Number, int Width, int Height, Sprite[] Sprites);
public sealed record LayoutIssue(Guid SpriteId, string Message);
public sealed record ImportResult(Sprite[] Sprites, string[] Failures, int SkippedDuplicates);
public sealed record WorkProgress(int Done, int Total, string Message);

public static class Pixels
{
    public const int MaxDimension = 8192;

    public static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || width > MaxDimension || height > MaxDimension)
            throw new InvalidDataException($"图片尺寸 {width}×{height} 超出 1～{MaxDimension} 像素。");
    }

    public static BitmapSource Load(string path)
    {
        using var file = File.OpenRead(path);
        return Load(file);
    }

    public static BitmapSource Load(Stream stream) => Load(stream, out _);

    internal static BitmapSource Load(Stream stream, out bool isPng)
    {
        var decoded = DecodeFrame(stream, out isPng);
        // A frozen BitmapFrame can still keep dispatcher-bound decoder state when another thread crops it.
        return CopyBitmap(decoded, new Area(0, 0, decoded.PixelWidth, decoded.PixelHeight));
    }

    internal static BitmapSource DecodeFrame(Stream stream, out bool isPng)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        isPng = decoder is PngBitmapDecoder;
        var frame = decoder.Frames[0];
        CheckSize(frame.PixelWidth, frame.PixelHeight);
        return Normalize(frame);
    }

    public static BitmapSource Normalize(BitmapSource image)
    {
        var bitmap = image.Format == PixelFormats.Bgra32
            ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        bitmap.Freeze();
        return bitmap;
    }

    public static BitmapSource Bitmap(int width, int height, byte[] data)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, data, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public static BitmapSource Crop(BitmapSource image, Area area)
    {
        if (!area.Fits(image.PixelWidth, image.PixelHeight))
            throw new InvalidDataException("裁切范围超出原图。");
        var crop = new CroppedBitmap(image, area.AsPixels());
        crop.Freeze();
        return crop;
    }

    public static byte[] Read(BitmapSource image, Area? area = null)
    {
        var bounds = area ?? new Area(0, 0, image.PixelWidth, image.PixelHeight);
        var stride = bounds.W * 4;
        var pixels = new byte[stride * bounds.H];
        image.CopyPixels(bounds.AsPixels(), pixels, stride, 0);
        return pixels;
    }

    internal static BitmapSource CopyBitmap(BitmapSource image, Area area)
    {
        var stride = checked(area.W * 4);
        var bytes = checked(stride * area.H);
        if (bytes > 4 * 1024 * 1024)
            return Bitmap(area.W, area.H, Read(image, area));
        var pixels = ArrayPool<byte>.Shared.Rent(bytes);
        try
        {
            image.CopyPixels(area.AsPixels(), pixels, stride, 0);
            return Bitmap(area.W, area.H, pixels);
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    public static Sprite Create(string name, BitmapSource image, CancellationToken token = default) =>
        Create(name, SpriteImage.Store(image, token));

    internal static Sprite Create(string name, SpriteImage asset) => new(Guid.NewGuid(), name, asset, asset.Opaque);

    public static void WritePng(BitmapSource image, Stream stream)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }
}
