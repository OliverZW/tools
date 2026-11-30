using System.Buffers;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtFont;

internal sealed record BuiltinTypeface(string Name, string FileName, string LicenseFile, string Example)
{
    public static IReadOnlyList<BuiltinTypeface> All { get; } =
    [
        new("Noto Sans SC Regular", "NotoSansSC-Regular.otf", "NotoSansSC-OFL.txt", "字体 0123 Abc"),
        new("Bungee Regular", "Bungee-Regular.ttf", "Bungee-OFL.txt", "ABC 0123"),
        new("Noto Serif SC Regular", "NotoSerifSC-Regular.otf", "NotoSerifSC-OFL.txt", "字体 0123 Abc"),
        new("Press Start 2P", "PressStart2P-Regular.ttf", "PressStart2P-OFL.txt", "ABC 0123"),
        new("Barlow Condensed Bold", "BarlowCondensed-Bold.ttf", "BarlowCondensed-OFL.txt", "ABC 0123"),
        new("Rajdhani SemiBold", "Rajdhani-SemiBold.ttf", "Rajdhani-OFL.txt", "ABC 0123"),
    ];

    private static Uri Resource(string fileName) =>
        new($"pack://application:,,,/ArtFont;component/assets/fonts/{fileName}", UriKind.Absolute);

    public GlyphTypeface Load() => new(Resource(FileName));

    public FontSource Source => new(Name, Resource(FileName), Example);

    public string ReadLicense()
    {
        using var stream = Application.GetResourceStream(Resource(LicenseFile)).Stream;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

internal static class BuiltinFontGenerator
{
    public const int DefaultSize = 48;
    public const int MinSize = 8;
    public const int MaxSize = 256;

    internal sealed record Generated(FontFace Font, SourceImage Image);
    internal sealed record CharacterSelection(char[] Characters, string[] Unsupported)
    {
        public string? Error
        {
            get
            {
                if (Unsupported.Length > 0)
                {
                    var list = string.Join("、", Unsupported.Take(16));
                    return "所选字库或工程字符范围不支持 " + list + (Unsupported.Length > 16 ? $" 等 {Unsupported.Length} 个字符。" : "。");
                }
                return Characters.Any(character => character != ' ') ? null : "至少输入一个可见字符。";
            }
        }
    }

    private sealed record Outline(Glyph Glyph, Geometry Shape, int Left, int Top);

    public static CharacterSelection ReadCharacters(GlyphTypeface font, string text)
    {
        var characters = new List<char>();
        var unsupported = new List<string>();
        var seen = new HashSet<int>();
        var map = font.CharacterToGlyphMap;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done)
            {
                var invalid = remaining[0];
                if (seen.Add(invalid))
                    unsupported.Add($"U+{(int)invalid:X4}");
                remaining = remaining[1..];
                continue;
            }
            remaining = remaining[consumed..];
            if (rune.Value is '\n' or '\r' or '\t' || !seen.Add(rune.Value))
                continue;
            if (rune.IsBmp && (rune.Value == ' ' || FontProject.IsVisibleCharacter((char)rune.Value)) &&
                map.TryGetValue(rune.Value, out var glyph) && glyph != 0)
                characters.Add((char)rune.Value);
            else
                unsupported.Add(Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) ? $"U+{rune.Value:X4}" : $"「{rune}」(U+{rune.Value:X4})");
        }
        return new CharacterSelection(characters.ToArray(), unsupported.ToArray());
    }

    public static DrawingImage Preview(GlyphTypeface typeface, IEnumerable<char> characters, int size, Brush fill)
    {
        var drawing = new DrawingGroup();
        var map = typeface.CharacterToGlyphMap;
        var advances = typeface.AdvanceWidths;
        using (var context = drawing.Open())
        {
            double x = 0;
            foreach (var character in characters.Take(12))
            {
                var index = map[character];
                if (character != ' ')
                {
                    context.PushTransform(new TranslateTransform(x, 0));
                    context.DrawGeometry(fill, null, typeface.GetGlyphOutline(index, size, size));
                    context.Pop();
                }
                x += advances[index] * size;
            }
        }
        return new DrawingImage(drawing);
    }

    public static Task<Generated> GenerateAsync(BuiltinTypeface typeface, int size, string text, CancellationToken token = default)
        => GenerateAsync(typeface.Source, size, text, token);

    public static Task<Generated> GenerateAsync(FontSource typeface, int size, string text, CancellationToken token = default)
        => FontSource.OnFontThread(() => Generate(typeface, size, text, token), token);

    private static Generated Generate(FontSource catalog, int size, string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (size is < MinSize or > MaxSize)
            throw new InvalidDataException($"字号应在 {MinSize}–{MaxSize} px 之间。");
        var typeface = catalog.Load();
        var selection = ReadCharacters(typeface, text);
        if (selection.Error is { } error)
            throw new InvalidDataException(error);

        var imageId = Guid.NewGuid();
        var glyphs = new List<Glyph>();
        var outlines = new Dictionary<Guid, Outline>();
        var map = typeface.CharacterToGlyphMap;
        var advances = typeface.AdvanceWidths;
        long requiredPixels = 0;
        foreach (var character in selection.Characters)
        {
            token.ThrowIfCancellationRequested();
            var index = map[character];
            var advance = (int)Math.Round(advances[index] * size, MidpointRounding.AwayFromZero);
            if (character == ' ')
            {
                glyphs.Add(new Glyph(Guid.NewGuid(), null, default, character, SourceMetrics: new GlyphSourceMetrics(0, 0, advance)));
                continue;
            }
            var outline = typeface.GetGlyphOutline(index, size, size);
            var bounds = outline.Bounds;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                throw new InvalidDataException($"「{character}」(U+{(int)character:X4}) 没有可生成的字形轮廓。");
            var left = (int)Math.Floor(bounds.Left);
            var top = (int)Math.Floor(bounds.Top);
            var width = (int)Math.Ceiling(bounds.Right) - left;
            var height = (int)Math.Ceiling(bounds.Bottom) - top;
            requiredPixels += (long)(width + 2) * (height + 2);
            if (requiredPixels > 4096L * 4096)
                throw new FontExportException("这些字形装不进 4096 × 4096 的图集，请缩小字号或减少字符。");
            var glyph = new Glyph(Guid.NewGuid(), imageId, new Crop(0, 0, width, height), character, XOffset: left,
                SourceMetrics: new GlyphSourceMetrics(left, top, advance));
            glyphs.Add(glyph);
            outlines.Add(glyph.Id, new Outline(glyph, outline, left, top));
        }
        var atlas = BitmapFontExporter.Pack(glyphs.Select(glyph => (glyph, glyph.Bounds)), token);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            foreach (var (glyph, bounds) in atlas.Placements)
            {
                token.ThrowIfCancellationRequested();
                if (glyph.IsSpace)
                    continue;
                var outline = outlines[glyph.Id];
                context.PushTransform(new TranslateTransform(bounds.X - outline.Left, bounds.Y - outline.Top));
                context.DrawGeometry(Brushes.White, null, outline.Shape);
                context.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(atlas.Width, atlas.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        token.ThrowIfCancellationRequested();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new MemoryStream();
        encoder.Save(png);
        token.ThrowIfCancellationRequested();
        png.Position = 0;
        var image = SourceImage.Read(new ImageEntry(imageId, catalog.Name + ".png"), png);
        var baseline = Math.Max((int)Math.Ceiling(typeface.Baseline * size), -outlines.Values.Min(outline => outline.Top));
        var descent = Math.Max((int)Math.Ceiling((typeface.Height - typeface.Baseline) * size),
            outlines.Values.Max(outline => outline.Top + outline.Glyph.Bounds.Height));
        var metrics = new FontMetrics(size, baseline + Math.Max(0, descent), baseline);
        var font = new FontFace(Guid.NewGuid()) { Settings = new FontSettings(catalog.Name, SourceMetrics: metrics) };
        var positions = atlas.Placements.ToDictionary(placement => placement.Glyph.Id, placement => placement.Bounds);
        font.Glyphs.AddRange(glyphs.Select(glyph => glyph.IsSpace ? glyph : glyph with { Bounds = positions[glyph.Id] }));
        return new Generated(font, image);
    }
}
