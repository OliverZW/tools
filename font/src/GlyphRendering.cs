using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtFont;

internal enum GradientMode { Replace, Blend }

internal sealed record GradientEffect(bool Enabled = false, uint Start = 0xffffffff, uint End = 0xffb8a5ff,
    int Angle = 90, GradientMode Mode = GradientMode.Replace, int Strength = 50);
internal sealed record BoldEffect(bool Enabled = false, int Width = 1);
internal sealed record ItalicEffect(bool Enabled = false, int Angle = 12);
internal sealed record OutlineEffect(bool Enabled = false, uint Color = 0xff000000, int Width = 1);
internal sealed record ShadowEffect(bool Enabled = false, uint Color = 0x99000000, int X = 2, int Y = 2, int Blur = 2);

internal sealed record FontEffects(GradientEffect? Gradient = null, BoldEffect? Bold = null, ItalicEffect? Italic = null,
    OutlineEffect? Outline = null, ShadowEffect? Shadow = null)
{
    public static FontEffects Empty { get; } = new();
    public static FontEffects Defaults { get; } = new(new GradientEffect(), new BoldEffect(), new ItalicEffect(),
        new OutlineEffect(), new ShadowEffect());
    public bool IsActive => Gradient?.Enabled == true || Bold?.Enabled == true || Italic?.Enabled == true ||
        Outline?.Enabled == true || Shadow?.Enabled == true;

    public FontEffects Resolve(FontEffects? overrides) => overrides is null ? this : new(
        overrides.Gradient ?? Gradient, overrides.Bold ?? Bold, overrides.Italic ?? Italic,
        overrides.Outline ?? Outline, overrides.Shadow ?? Shadow);

    public static bool IsValid(FontEffects? effects) => effects is null ||
        ((effects.Gradient is null || effects.Gradient is { Angle: >= 0 and <= 359, Strength: >= 0 and <= 100 } gradient &&
              Enum.IsDefined(gradient.Mode) && gradient.Start >> 24 == 255 && gradient.End >> 24 == 255) &&
         effects.Bold is null or { Width: >= 1 and <= 16 } &&
         effects.Italic is null or { Angle: >= -45 and <= 45 } &&
         effects.Outline is null or { Width: >= 1 and <= 16 } &&
         effects.Shadow is null or { X: >= -64 and <= 64, Y: >= -64 and <= 64, Blur: >= 0 and <= 24 });
}

internal readonly record struct FontMetrics(int Size, int LineHeight, int Baseline)
{
    public int YOffset(Glyph glyph) => glyph.IsSpace ? 0 : glyph.YOffset ?? Baseline + GlyphTop(glyph);
    internal static int GlyphTop(Glyph glyph) => glyph.SourceMetrics?.TopFromBaseline ?? -glyph.Bounds.Height;
}

internal readonly record struct StyledGlyph(FontEffects Effects, Crop Bounds, int XOffset, int YOffset, int Advance);

internal sealed class FontLayout
{
    public FontMetrics Metrics { get; }
    public IReadOnlyDictionary<Guid, StyledGlyph> Glyphs { get; }

    public FontLayout(FontFace font)
    {
        var settings = font.Settings;
        var effects = settings.Effects ?? FontEffects.Empty;
        var shapes = font.Glyphs.Select(glyph =>
        {
            var effective = glyph.IsSpace ? FontEffects.Empty :
                glyph.UseCustomEffects ? FontEffects.Defaults.Resolve(glyph.Effects) : effects;
            return (Glyph: glyph, Effects: effective, Bounds: GlyphRenderer.Measure(glyph.Bounds, effective));
        }).ToArray();
        var tallest = font.Glyphs.Select(glyph => glyph.Bounds.Height).DefaultIfEmpty().Max();
        var sourceMetrics = settings.SourceMetrics;
        var size = settings.Size ?? sourceMetrics?.Size ?? (tallest == 0 ? 32 : tallest);
        var lineHeight = settings.LineHeight ?? Math.Max(sourceMetrics?.LineHeight ?? 0, Math.Max(size, tallest));
        var baseline = settings.Baseline ?? sourceMetrics?.Baseline ?? Math.Min(lineHeight, tallest == 0 ? size : tallest);
        if (settings.Baseline is null)
        {
            foreach (var (glyph, _, bounds) in shapes)
            {
                if (!glyph.IsSpace && glyph.YOffset is null && (bounds.Y < 0 || sourceMetrics is not null))
                    baseline = Math.Max(baseline, -FontMetrics.GlyphTop(glyph) - bounds.Y);
            }
            if (settings.LineHeight is int manualHeight)
                baseline = Math.Min(baseline, manualHeight);
        }

        if (settings.LineHeight is null)
        {
            foreach (var (glyph, _, bounds) in shapes)
            {
                if (!glyph.IsSpace && (glyph.SourceMetrics is not null || bounds.Y < 0 || bounds.Y + bounds.Height > glyph.Bounds.Height))
                    lineHeight = Math.Max(lineHeight, (glyph.YOffset ?? baseline + FontMetrics.GlyphTop(glyph)) + bounds.Y + bounds.Height);
            }
            if (sourceMetrics is { } nominal)
                lineHeight = Math.Max(lineHeight, baseline + nominal.LineHeight - nominal.Baseline);
            if (settings.Baseline is null && baseline > (tallest == 0 ? size : tallest))
                lineHeight = Math.Max(lineHeight, baseline);
        }
        Metrics = new FontMetrics(size, lineHeight, baseline);
        Glyphs = shapes.ToDictionary(shape => shape.Glyph.Id, shape =>
        {
            var (glyph, effective, bounds) = shape;
            var leftPadding = glyph.Advance is null ? Math.Max(0, -bounds.X) : 0;
            var rightPadding = Math.Max(0, bounds.X + bounds.Width - glyph.Bounds.Width);
            var defaultAdvance = glyph.SourceMetrics is { } source ? source.Advance + leftPadding + rightPadding :
                glyph.IsSpace ? Math.Max(1, size / 2) : bounds.Width;
            var advance = glyph.Advance ?? defaultAdvance;
            return new StyledGlyph(effective, bounds, glyph.XOffset + leftPadding + bounds.X,
                Metrics.YOffset(glyph) + bounds.Y, advance);
        });
    }
}

internal static class GlyphRenderer
{
    private const int PixelBytes = 4;
    internal const int MaxSide = 4094;

    public static Crop Measure(Crop crop, FontEffects effects)
    {
        if (crop.Width == 0 || crop.Height == 0)
            return default;
        var body = BodyBounds(crop, effects);
        var outline = Expand(body, effects.Outline is { Enabled: true } stroke ? stroke.Width : 0);
        if (effects.Shadow is not { Enabled: true } shadow)
            return outline;
        var shadowBounds = Expand(outline with { X = outline.X + shadow.X, Y = outline.Y + shadow.Y }, shadow.Blur);
        var left = Math.Min(outline.X, shadowBounds.X);
        var top = Math.Min(outline.Y, shadowBounds.Y);
        var right = Math.Max(outline.X + outline.Width, shadowBounds.X + shadowBounds.Width);
        var bottom = Math.Max(outline.Y + outline.Height, shadowBounds.Y + shadowBounds.Height);
        return new Crop(left, top, right - left, bottom - top);
    }

    public static BitmapSource Render(SourceImage source, Glyph glyph, StyledGlyph style)
        => Render(source.Bitmap, glyph, style);

    public static BitmapSource Render(BitmapSource source, Glyph glyph, StyledGlyph style)
    {
        var crop = glyph.Bounds;
        var effects = style.Effects;
        if (!effects.IsActive)
            return new CroppedBitmap(source, crop.ToPixels());

        var bounds = style.Bounds;
        if (bounds.Width > MaxSide || bounds.Height > MaxSide)
            throw new InvalidOperationException("样式处理后的字形超出单页图集尺寸。");

        var original = new byte[crop.Width * crop.Height * PixelBytes];
        source.CopyPixels(crop.ToPixels(), original, crop.Width * PixelBytes, 0);
        var width = bounds.Width;
        var height = bounds.Height;
        var pixels = new byte[width * height * PixelBytes];
        var colors = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
        var input = MemoryMarshal.Cast<byte, uint>(original.AsSpan());
        var shear = Shear(effects);
        for (var y = 0; y < crop.Height; y++)
        {
            var shift = Shift(shear, crop.Height - 1 - y);
            var row = (y - bounds.Y) * width + shift - bounds.X;
            for (var x = 0; x < crop.Width; x++)
            {
                var color = input[y * crop.Width + x];
                if (color >> 24 != 0)
                    colors[row + x] = color;
            }
        }
        if (effects.Bold is { Enabled: true } bold)
            Thicken(colors, width, height, bold.Width);
        if (effects.Gradient is { Enabled: true } gradient)
            ApplyGradient(pixels, bounds, BodyBounds(crop, effects), gradient);

        var outline = effects.Outline is { Enabled: true } stroke ? stroke : null;
        var shadow = effects.Shadow is { Enabled: true } drop ? drop : null;
        if (outline is not null || shadow is not null)
            Composite(pixels, width, height, outline, shadow);

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * PixelBytes);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Thicken(Span<uint> pixels, int width, int height, int radius)
    {
        // A centered sliding maximum along each axis keeps the original color when alpha is tied.
        var line = new uint[Math.Max(width, height)];
        var queue = new int[line.Length];
        for (var y = 0; y < height; y++)
            ThickenLine(pixels, y * width, width, 1, radius, line, queue);
        for (var x = 0; x < width; x++)
            ThickenLine(pixels, x, height, width, radius, line, queue);
    }

    private static void ThickenLine(Span<uint> pixels, int start, int length, int stride, int radius, uint[] line, int[] queue)
    {
        var head = 0;
        var tail = 0;
        var next = 0;
        for (var x = 0; x < length; x++)
        {
            while (next < length && next <= x + radius)
            {
                var alpha = pixels[start + next * stride] >> 24;
                while (tail > head && (pixels[start + queue[tail - 1] * stride] >> 24) <= alpha)
                    tail--;
                queue[tail++] = next++;
            }
            if (queue[head] < x - radius)
                head++;
            var neighbor = pixels[start + queue[head] * stride];
            var existing = pixels[start + x * stride];
            line[x] = (existing >> 24) >= (neighbor >> 24) ? existing : neighbor;
        }
        for (var x = 0; x < length; x++)
            pixels[start + x * stride] = line[x];
    }

    private static void ApplyGradient(byte[] pixels, Crop bounds, Crop body, GradientEffect gradient)
    {
        var angle = gradient.Angle * Math.PI / 180;
        var dx = Math.Cos(angle);
        var dy = Math.Sin(angle);
        var extent = Math.Abs(dx) * (body.Width - 1) + Math.Abs(dy) * (body.Height - 1);
        var origin = Math.Min(0, dx * (body.Width - 1)) + Math.Min(0, dy * (body.Height - 1));
        var strength = gradient.Mode == GradientMode.Replace ? 1 : gradient.Strength / 100.0;
        for (var y = 0; y < body.Height; y++)
        {
            for (var x = 0; x < body.Width; x++)
            {
                var offset = ((body.Y - bounds.Y + y) * bounds.Width + body.X - bounds.X + x) * PixelBytes;
                if (pixels[offset + 3] == 0)
                    continue;
                var progress = extent < 1e-9 ? 0 : Math.Clamp((x * dx + y * dy - origin) / extent, 0, 1);
                for (var channel = 0; channel < 3; channel++)
                {
                    var first = Channel(gradient.Start, channel);
                    var last = Channel(gradient.End, channel);
                    var color = first + (last - first) * progress;
                    var value = pixels[offset + channel];
                    pixels[offset + channel] = (byte)Math.Round(value + (color - value) * strength);
                }
            }
        }
    }

    private static Crop BodyBounds(Crop crop, FontEffects effects)
    {
        var skew = Shift(Shear(effects), crop.Height - 1);
        var bold = effects.Bold is { Enabled: true } weight ? weight.Width : 0;
        return Expand(new Crop(Math.Min(0, skew), 0, crop.Width + Math.Abs(skew), crop.Height), bold);
    }

    private static Crop Expand(Crop bounds, int radius) =>
        new(bounds.X - radius, bounds.Y - radius, bounds.Width + radius * 2, bounds.Height + radius * 2);

    private static double Shear(FontEffects effects) =>
        effects.Italic is { Enabled: true } slant ? Math.Tan(slant.Angle * Math.PI / 180) : 0;

    private static int Shift(double shear, int y) => (int)Math.Round(shear * y, MidpointRounding.AwayFromZero);
    private static int Channel(uint color, int index) => (int)((color >> (8 * index)) & 255);
    private static int Multiply(int a, int b) => (a * b + 127) / 255;

    private static void Composite(byte[] pixels, int width, int height, OutlineEffect? outline, ShadowEffect? shadow)
    {
        var body = new byte[width * height];
        for (var i = 0; i < body.Length; i++)
            body[i] = pixels[i * PixelBytes + 3];
        var stroke = outline is null ? body : Filter(body, width, height, outline.Width, blur: false);
        byte[]? shadowMask = null;
        if (shadow is not null)
        {
            var shifted = new byte[body.Length];
            for (var y = 0; y < height; y++)
            {
                var sourceY = y - shadow.Y;
                if (sourceY >= 0 && sourceY < height)
                {
                    var span = width - Math.Abs(shadow.X);
                    if (span > 0)
                        Array.Copy(stroke, sourceY * width + Math.Max(0, -shadow.X), shifted, y * width + Math.Max(0, shadow.X), span);
                }
            }
            shadowMask = shadow.Blur == 0 ? shifted : Filter(shifted, width, height, shadow.Blur, blur: true);
        }

        for (var i = 0; i < body.Length; i++)
        {
            var offset = i * PixelBytes;
            var fillAlpha = body[i];
            var strokeAlpha = outline is null ? 0 : Multiply(stroke[i], Channel(outline.Color, 3));
            var shadowAlpha = shadowMask is null ? 0 : Multiply(shadowMask[i], Channel(shadow!.Color, 3));
            var outlinePart = Multiply(strokeAlpha, 255 - fillAlpha);
            var shadowPart = Multiply(Multiply(shadowAlpha, 255 - strokeAlpha), 255 - fillAlpha);
            var alpha = Math.Min(255, fillAlpha + outlinePart + shadowPart);
            if (alpha == 0)
                continue;
            for (var channel = 0; channel < 3; channel++)
            {
                var sum = pixels[offset + channel] * fillAlpha + Channel(outline?.Color ?? 0, channel) * outlinePart +
                    Channel(shadow?.Color ?? 0, channel) * shadowPart;
                pixels[offset + channel] = (byte)Math.Min(255, (sum + alpha / 2) / alpha);
            }
            pixels[offset + 3] = (byte)alpha;
        }
    }

    private static byte[] Filter(byte[] source, int width, int height, int radius, bool blur)
    {
        var temporary = new byte[source.Length];
        var result = new byte[source.Length];
        var queue = new int[Math.Max(width, height)];
        for (var y = 0; y < height; y++)
            Pass(source, temporary, y * width, width, 1);
        for (var x = 0; x < width; x++)
            Pass(temporary, result, x, height, width);
        return result;

        void Pass(byte[] input, byte[] output, int start, int count, int stride)
        {
            var head = 0;
            var tail = 0;
            var added = 0;
            var sum = 0;
            var window = radius * 2 + 1;
            for (var index = 0; index < count; index++)
            {
                while (added < count && added <= index + radius)
                {
                    var sample = input[start + added * stride];
                    if (blur)
                        sum += sample;
                    else
                    {
                        while (tail > head && input[start + queue[tail - 1] * stride] <= sample)
                            tail--;
                        queue[tail++] = added;
                    }
                    added++;
                }
                var expired = index - radius - 1;
                if (blur)
                {
                    if (expired >= 0)
                        sum -= input[start + expired * stride];
                    output[start + index * stride] = (byte)((sum + window / 2) / window);
                }
                else
                {
                    if (queue[head] <= expired)
                        head++;
                    output[start + index * stride] = input[start + queue[head] * stride];
                }
            }
        }
    }
}
