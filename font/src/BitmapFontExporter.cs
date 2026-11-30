using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtFont;

internal sealed class FontExportException(string message, Guid? glyphId = null) : Exception(message)
{
    public Guid? GlyphId { get; } = glyphId;
}

internal static class BitmapFontExporter
{
    private const int MaxSide = 4096;
    private const int Border = 1;
    private const int PixelSize = 4;

    private readonly record struct Area(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width;
        public int Bottom => Y + Height;
        public bool Intersects(Area other) =>
            X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
        public bool Contains(Area other) =>
            X <= other.X && Y <= other.Y && Right >= other.Right && Bottom >= other.Bottom;
    }

    internal sealed record Placement(Glyph Glyph, Crop Bounds);
    internal sealed record Atlas(int Width, int Height, List<Placement> Placements);
    internal sealed record Prepared(FontFace Font, IReadOnlyDictionary<Guid, SourceImage> Images, FontLayout Layout, Atlas Atlas);

    public const string InvalidFileName = "Cocos 字体的导出文件名不能包含空白或等号。";

    public static bool IsCompatibleFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return !string.IsNullOrEmpty(name) && !name.Any(character => char.IsWhiteSpace(character) || character == '=');
    }

    private static FontLayout Validate(FontFace font, IReadOnlyDictionary<Guid, SourceImage> images)
    {
        if (!font.Glyphs.Any(glyph => !glyph.IsSpace))
            throw new FontExportException("请至少添加一个有图片的字形。");
        var layout = new FontLayout(font);
        var metrics = layout.Metrics;
        if (metrics.Baseline > metrics.LineHeight)
            throw new FontExportException("基线不能大于行高，请调整字体参数。");

        var seen = new HashSet<char>();
        for (var index = 0; index < font.Glyphs.Count; index++)
        {
            var glyph = font.Glyphs[index];
            if (glyph.Character is not char character)
                throw new FontExportException($"第 {index + 1} 个字形尚未绑定字符。", glyph.Id);
            if (!seen.Add(character))
                throw new FontExportException($"字符「{character}」重复出现在第 {index + 1} 个字形。", glyph.Id);
            if (glyph.IsSpace)
                continue;
            if (!images.TryGetValue(glyph.ImageId!.Value, out var source) || !glyph.Bounds.Fits(source.Width, source.Height))
                throw new FontExportException($"第 {index + 1} 个字形的裁切区域无效。", glyph.Id);
            var bounds = layout.Glyphs[glyph.Id].Bounds;
            if (bounds.Width > MaxSide - 2 * Border || bounds.Height > MaxSide - 2 * Border)
                throw new FontExportException($"「{character}」渲染后超出单页图集尺寸，请调整裁切区域或效果。", glyph.Id);
        }
        return layout;
    }

    public static Prepared Prepare(FontFace font, IReadOnlyDictionary<Guid, SourceImage> images)
    {
        var layout = Validate(font, images);
        return new Prepared(font, images, layout,
            Pack(font.Glyphs.Select(glyph => (glyph, layout.Glyphs[glyph.Id].Bounds))));
    }

    public static void Export(Prepared prepared, string fontPath, bool overwrite, IReadOnlySet<string>? confirmedTargets = null)
    {
        if (!IsCompatibleFileName(fontPath))
            throw new FontExportException(InvalidFileName);
        var imagePath = Path.ChangeExtension(fontPath, ".png");
        var stage = Path.Combine(Path.GetDirectoryName(fontPath)!, $".artfont-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        var keepStage = false;
        try
        {
            var stagedImage = Path.Combine(stage, "atlas.png");
            var stagedFont = Path.Combine(stage, "font.fnt");
            WriteImage(prepared, stagedImage);
            WriteFont(prepared, Path.GetFileName(imagePath), stagedFont);

            var published = new Stack<(string Path, string? Backup)>();
            try
            {
                PublishOne(stagedImage, imagePath);
                PublishOne(stagedFont, fontPath);
            }
            catch (Exception exception)
            {
                try
                {
                    foreach (var output in published)
                    {
                        if (output.Backup is null)
                            File.Delete(output.Path);
                        else
                            File.Move(output.Backup, output.Path, overwrite: true);
                    }
                }
                catch (Exception rollbackException)
                {
                    keepStage = true;
                    throw new IOException($"未能恢复旧文件，导出暂存文件保留在 {stage}。{rollbackException.Message}", exception);
                }
                throw;
            }

            void PublishOne(string source, string destination)
            {
                if (overwrite && (confirmedTargets is null || confirmedTargets.Contains(destination)) && File.Exists(destination))
                {
                    var backup = source + ".bak";
                    File.Replace(source, destination, backup);
                    published.Push((destination, backup));
                }
                else
                {
                    File.Move(source, destination);
                    published.Push((destination, null));
                }
            }
        }
        finally
        {
            if (!keepStage)
            {
                foreach (var file in Directory.EnumerateFiles(stage))
                    File.Delete(file);
                Directory.Delete(stage);
            }
        }
    }

    internal static Atlas Pack(IEnumerable<(Glyph Glyph, Crop Bounds)> glyphs, CancellationToken token = default)
    {
        var ordered = glyphs
            .OrderByDescending(item => Math.Max(item.Bounds.Width, item.Bounds.Height))
            .ThenByDescending(item => Math.Min(item.Bounds.Width, item.Bounds.Height))
            .ThenBy(item => item.Glyph.Character).ToArray();
        var widths = ordered.Select(item => Math.Max(1, item.Bounds.Width) + 2 * Border).ToArray();
        var heights = ordered.Select(item => Math.Max(1, item.Bounds.Height) + 2 * Border).ToArray();
        var area = widths.Select((width, index) => (long)width * heights[index]).Sum();
        var minimumWidth = widths.Max();
        var minimumHeight = heights.Max();
        var sizes = Enumerable.Range(2, 11).Select(power => 1 << power).ToArray();
        var candidates = from width in sizes where width >= minimumWidth
                         from height in sizes where height >= minimumHeight && (long)width * height >= area
                         orderby width * height, Math.Max(width, height), width
                         select (width, height);
        foreach (var (width, height) in candidates)
        {
            token.ThrowIfCancellationRequested();
            var free = new List<Area> { new(0, 0, width, height) };
            var placements = new List<Placement>(ordered.Length);
            for (var index = 0; index < ordered.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var best = FindArea(free, widths[index], heights[index]);
                if (best is not Area used)
                    break;
                SplitFreeAreas(free, used);
                placements.Add(new Placement(ordered[index].Glyph,
                    new Crop(used.X + Border, used.Y + Border, used.Width - 2 * Border, used.Height - 2 * Border)));
            }
            if (placements.Count == ordered.Length)
                return new Atlas(width, height, placements);
        }
        throw new FontExportException("字形装不进 4096 × 4096 的单页图集，请减少字形数量或缩小裁切区域。");
    }

    private static Area? FindArea(List<Area> free, int width, int height)
    {
        Area? best = null;
        var bestScore = (int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue);
        foreach (var area in free)
        {
            var dx = area.Width - width;
            var dy = area.Height - height;
            if (dx < 0 || dy < 0)
                continue;
            var score = (Math.Min(dx, dy), Math.Max(dx, dy), area.Y, area.X);
            if (score.CompareTo(bestScore) < 0)
            {
                best = new Area(area.X, area.Y, width, height);
                bestScore = score;
            }
        }
        return best;
    }

    private static void SplitFreeAreas(List<Area> free, Area used)
    {
        for (var index = free.Count - 1; index >= 0; index--)
        {
            var area = free[index];
            if (!area.Intersects(used))
                continue;
            free.RemoveAt(index);
            if (used.X > area.X)
                free.Add(new Area(area.X, area.Y, used.X - area.X, area.Height));
            if (used.Right < area.Right)
                free.Add(new Area(used.Right, area.Y, area.Right - used.Right, area.Height));
            if (used.Y > area.Y)
                free.Add(new Area(area.X, area.Y, area.Width, used.Y - area.Y));
            if (used.Bottom < area.Bottom)
                free.Add(new Area(area.X, used.Bottom, area.Width, area.Bottom - used.Bottom));
        }
        for (var index = free.Count - 1; index >= 0; index--)
        {
            for (var other = 0; other < free.Count; other++)
            {
                if (other == index || !free[other].Contains(free[index]))
                    continue;
                free.RemoveAt(index);
                break;
            }
        }
    }

    private static void WriteImage(Prepared prepared, string path)
    {
        var atlas = prepared.Atlas;
        var stride = atlas.Width * PixelSize;
        var pixels = new byte[stride * atlas.Height];
        foreach (var group in atlas.Placements.Where(placement => !placement.Glyph.IsSpace).GroupBy(placement => placement.Glyph.ImageId!.Value))
        {
            var source = prepared.Images[group.Key].Bitmap;
            foreach (var (glyph, bounds) in group)
            {
                var offset = bounds.Y * stride + bounds.X * PixelSize;
                var style = prepared.Layout.Glyphs[glyph.Id];
                if (style.Effects.IsActive)
                    GlyphRenderer.Render(source, glyph, style).CopyPixels(pixels, stride, offset);
                else
                    source.CopyPixels(glyph.Bounds.ToPixels(), pixels, stride, offset);
            }
        }
        var bitmap = BitmapSource.Create(atlas.Width, atlas.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void WriteFont(Prepared prepared, string imageName, string path)
    {
        var atlas = prepared.Atlas;
        var metrics = prepared.Layout.Metrics;
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            NewLine = "\n",
        };
        writer.WriteLine(FormattableString.Invariant($"info face=\"{prepared.Font.Settings.Name}\" size={metrics.Size} bold=0 italic=0 charset=\"\" unicode=1 stretchH=100 smooth=1 aa=1 padding=0,0,0,0 spacing=0,0 outline=0"));
        writer.WriteLine(FormattableString.Invariant($"common lineHeight={metrics.LineHeight} base={metrics.Baseline} scaleW={atlas.Width} scaleH={atlas.Height} pages=1 packed=0 alphaChnl=0 redChnl=0 greenChnl=0 blueChnl=0"));
        writer.WriteLine($"page id=0 file=\"{imageName}\"");
        writer.WriteLine($"chars count={atlas.Placements.Count.ToString(CultureInfo.InvariantCulture)}");
        foreach (var (glyph, bounds) in atlas.Placements.OrderBy(placement => placement.Glyph.Character))
        {
            var style = prepared.Layout.Glyphs[glyph.Id];
            writer.WriteLine(FormattableString.Invariant(
                $"char id={(int)glyph.Character!.Value} x={bounds.X} y={bounds.Y} width={bounds.Width} height={bounds.Height} xoffset={style.XOffset} yoffset={style.YOffset} xadvance={style.Advance} page=0 chnl=15"));
        }
        writer.WriteLine("kernings count=0");
    }
}
