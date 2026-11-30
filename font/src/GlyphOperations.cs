using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace ArtFont;

internal static class GlyphGrid
{
    internal readonly record struct Suggestion(int X, int Y, int Columns, int Rows, int Width, int Height, int GapX, int GapY, bool Fixed);
    private readonly record struct Band(int Start, int End);
    private readonly record struct ProjectedAxis(Band[] Bands, int Origin, int Size, int Gap)
    {
        public int Count => Bands.Length;

        public bool Fits(Axis axis) => axis.Count == Count && Bands.Select((band, index) =>
            band.Start >= axis.Start(index) && band.End <= axis.Start(index) + axis.Length(index)).All(fits => fits);
    }

    public static Suggestion FullImage(SourceImage source) => new(0, 0, 1, 1, source.Width, source.Height, 0, 0, false);

    public static Suggestion Estimate(SourceImage source, CancellationToken token)
    {
        var columns = new bool[source.Width];
        var rows = new bool[source.Height];
        var scanline = new byte[source.Width * 4];
        var bitmap = source.Decode(token);
        for (var y = 0; y < rows.Length; y++)
        {
            token.ThrowIfCancellationRequested();
            bitmap.CopyPixels(new Int32Rect(0, y, source.Width, 1), scanline, scanline.Length, 0);
            for (var x = 0; x < columns.Length; x++)
            {
                if (scanline[x * 4 + 3] != 0)
                    rows[y] = columns[x] = true;
            }
        }

        if (Project(columns) is not { } horizontal || Project(rows) is not { } vertical ||
            (long)horizontal.Count * vertical.Count is <= 1 or > 65535)
            return FullImage(source);

        var xAxis = horizontal;
        var yAxis = vertical;
        var suggestion = new Suggestion(xAxis.Origin, yAxis.Origin, xAxis.Count, yAxis.Count,
            xAxis.Size, yAxis.Size, xAxis.Gap, yAxis.Gap, false);

        try
        {
            if (xAxis.Fits(EvenAxis(source.Width, xAxis.Origin, xAxis.Gap, xAxis.Count, "列")) &&
                yAxis.Fits(EvenAxis(source.Height, yAxis.Origin, yAxis.Gap, yAxis.Count, "行")))
                return suggestion;
        }
        catch (InvalidDataException)
        {
            // The inferred gaps can still fit a fixed-size layout with unused pixels at the edge.
        }

        if (xAxis.Fits(FixedAxis(source.Width, xAxis.Origin, xAxis.Gap, xAxis.Size, "宽")) &&
            yAxis.Fits(FixedAxis(source.Height, yAxis.Origin, yAxis.Gap, yAxis.Size, "高")))
            return suggestion with { Fixed = true };
        return FullImage(source);
    }

    private static ProjectedAxis? Project(bool[] occupied)
    {
        var bands = new List<Band>();
        for (var index = 0; index < occupied.Length;)
        {
            if (!occupied[index])
            {
                index++;
                continue;
            }
            var start = index++;
            while (index < occupied.Length && occupied[index])
                index++;
            bands.Add(new Band(start, index));
        }
        if (bands.Count == 0)
            return null;
        if (bands.Count == 1)
            return new ProjectedAxis(bands.ToArray(), 0, occupied.Length, 0);

        var steps = bands.Zip(bands.Skip(1), (left, right) => right.Start - left.Start).Order().ToArray();
        var pitch = (steps[(steps.Length - 1) / 2] + steps[steps.Length / 2] + 1) / 2;
        // Use a common stride while allowing for small differences in how glyphs are aligned.
        var starts = bands.Select((band, index) => band.Start - index * pitch).ToArray();
        if (starts.Max() - starts.Min() > Math.Max(1, pitch / 10))
            return null;
        var origin = Math.Max(0, starts.Min());
        var size = bands.Select((band, index) => band.End - origin - index * pitch).Max();
        if (size > pitch || origin + (bands.Count - 1) * pitch + size > occupied.Length)
            return null;
        return new ProjectedAxis(bands.ToArray(), origin, size, pitch - size);
    }

    public static Crop[] ByCount(SourceImage source, int x, int y, int columns, int rows, int gapX, int gapY) =>
        Create(EvenAxis(source.Width, x, gapX, columns, "列"), EvenAxis(source.Height, y, gapY, rows, "行"));

    public static Crop[] BySize(SourceImage source, int x, int y, int width, int height, int gapX, int gapY) =>
        Create(FixedAxis(source.Width, x, gapX, width, "宽"), FixedAxis(source.Height, y, gapY, height, "高"));

    private readonly record struct Axis(int Origin, int Gap, int Count, int Pixels, int? Size)
    {
        public int Start(int index) => Origin + index * Gap + Boundary(index);
        public int Length(int index) => Boundary(index + 1) - Boundary(index);
        private int Boundary(int index) => Size is int size ? index * size : (int)((long)index * Pixels / Count);
    }

    private static Axis EvenAxis(int extent, int origin, int gap, int count, string name)
    {
        CheckOriginAndGap(extent, origin, gap);
        if (count < 1)
            throw new InvalidDataException($"网格{name}数必须大于 0。");
        var available = extent - origin - (long)(count - 1) * gap;
        if (available < count)
            throw new InvalidDataException($"剩余像素无法分成 {count} {name}，请减少{name}数、间距或起点。");
        return new Axis(origin, gap, count, (int)available, null);
    }

    private static Axis FixedAxis(int extent, int origin, int gap, int size, string name)
    {
        CheckOriginAndGap(extent, origin, gap);
        if (size < 1)
            throw new InvalidDataException($"单格{name}度必须大于 0。");
        var available = extent - origin;
        if (size > available)
            throw new InvalidDataException($"单格{name}度超出原图剩余范围。");
        var count = (int)((available + (long)gap) / (size + (long)gap));
        return new Axis(origin, gap, count, available, size);
    }

    private static void CheckOriginAndGap(int extent, int origin, int gap)
    {
        if (origin < 0 || origin >= extent)
            throw new InvalidDataException("网格起点必须位于原图内。");
        if (gap < 0)
            throw new InvalidDataException("网格间距不能为负数。");
    }

    private static Crop[] Create(Axis x, Axis y)
    {
        if ((long)x.Count * y.Count > 65535)
            throw new InvalidDataException("一次最多可切分 65535 个字形。");

        var cuts = new Crop[x.Count * y.Count];
        for (var row = 0; row < y.Count; row++)
        {
            for (var column = 0; column < x.Count; column++)
                cuts[row * x.Count + column] = new Crop(x.Start(column), y.Start(row), x.Length(column), y.Length(row));
        }
        return cuts;
    }
}

internal static class GlyphOperations
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string left, string right);

    public static string[] SortImagePaths(string[] paths) =>
        paths.OrderBy(path => Path.GetFileName(path), Comparer<string>.Create(StrCmpLogicalW))
            .ThenBy(path => path, StringComparer.Ordinal).ToArray();

    public static char? SuggestCharacter(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.Length == 1 && FontProject.IsVisibleCharacter(stem[0]) ? stem[0] : null;
    }

    public static Glyph[] Bind(IReadOnlyList<Glyph> glyphs, string characters)
    {
        if (characters.Length != glyphs.Count)
            throw new InvalidDataException($"本次需输入 {glyphs.Count} 个字符。");
        if (characters.Any(character => !FontProject.IsVisibleCharacter(character)))
            throw new InvalidDataException("请输入 BMP 字符，字串中不能含空格、换行或表情符号。");
        if (characters.Distinct().Count() != characters.Length)
            throw new InvalidDataException("批量绑定的字符中有重复项。");
        return glyphs.Select((glyph, index) => glyph with { Character = characters[index] }).ToArray();
    }

    public static Glyph[] BindPrefix(IReadOnlyList<Glyph> all, IReadOnlyList<Glyph> eligible, string characters)
    {
        if (characters.Length == 0 || characters.Length > eligible.Count)
            throw new InvalidDataException($"请输入 1 到 {eligible.Count} 个字符。");

        var updated = Bind(eligible.Take(characters.Length).ToArray(), characters);
        var updatedIds = updated.Select(glyph => glyph.Id).ToHashSet();
        var occupied = all.Where(glyph => !updatedIds.Contains(glyph.Id)).Select(glyph => glyph.Character).ToHashSet();
        if (updated.FirstOrDefault(glyph => occupied.Contains(glyph.Character)) is { } duplicate)
            throw new InvalidDataException($"字符「{duplicate.Character}」已绑定到另一个字形。");
        return updated;
    }
}
