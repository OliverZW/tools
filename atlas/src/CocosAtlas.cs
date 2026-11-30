using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace AtlasEditor;

public sealed record CocosImport(string TexturePath, Sprite[] Sprites);

public static partial class CocosAtlas
{
    public static void ValidateNames(IEnumerable<Sprite> sprites)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sprite in sprites)
        {
            if (string.IsNullOrWhiteSpace(sprite.Name) || sprite.Name != sprite.Name.Trim() ||
                sprite.Name.Any(char.IsControl) || string.IsNullOrWhiteSpace(FrameKey(sprite.Name)))
                throw new InvalidDataException($"「{sprite.Name}」的精灵名称无效。");
            XmlConvert.VerifyXmlChars(sprite.Name);
            if (!names.Add(FrameKey(sprite.Name)))
                throw new InvalidDataException($"「{sprite.Name}」与其他精灵同名，请重命名后再导出。");
        }
    }

    internal static string FrameKey(string name) =>
        name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    public static string PageStem(string name, int page) => $"{name}_{page:000}";
    public static void ValidatePrefix(string name) => FileNames.Validate(name, 245);

    public static void Export(string directory, AtlasProject project, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        project.Settings.Validate();
        ValidatePrefix(project.Name);
        ValidateNames(project.Sprites);
        var issues = Packing.Validate(project);
        if (issues.Length > 0)
            throw new InvalidDataException(string.Join("\n", issues.Select(issue => issue.Message).Distinct().Take(8)));
        var pages = Packing.GetPages(project);
        if (pages.Length == 0)
            throw new InvalidDataException("请先导入精灵。");
        var filenames = pages.SelectMany(page =>
        {
            var stem = PageStem(project.Name, page.Number);
            return new[] { stem + ".png", stem + ".plist" };
        }).ToArray();

        FileBatch.Write(directory, filenames, (stage, _) =>
        {
            for (var i = 0; i < pages.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var page = pages[i];
                var stem = PageStem(project.Name, page.Number);
                progress?.Report(new WorkProgress(i, pages.Length, $"正在导出第 {page.Number} 页"));
                var png = Path.Combine(stage, stem + ".png");
                using (var stream = File.Create(png))
                    Pixels.WritePng(Render(page, project.Settings.Extrude, token), stream);
                var plist = Path.Combine(stage, stem + ".plist");
                BuildPlist(page, stem + ".png").Save(plist);
                var check = Read(plist, token);
                if (check.Sprites.Length != page.Sprites.Length)
                    throw new InvalidDataException($"第 {page.Number} 页导出校验失败。");
            }
        }, token);
    }

    public static BitmapSource Render(AtlasPage page, int extrude, CancellationToken token)
    {
        var atlas = new byte[checked(page.Width * page.Height * 4)];
        foreach (var sprite in page.Sprites)
        {
            token.ThrowIfCancellationRequested();
            var position = sprite.Position!;
            var frame = sprite.Footprint(position);
            var bounds = sprite.Bounds;
            var image = sprite.Asset.ReadPixels(bounds);
            for (var y = -extrude; y < frame.H + extrude; y++)
            {
                token.ThrowIfCancellationRequested();
                var cy = Math.Clamp(y, 0, frame.H - 1);
                for (var x = -extrude; x < frame.W + extrude; x++)
                {
                    var cx = Math.Clamp(x, 0, frame.W - 1);
                    // Rotate clockwise in texture coordinates (Y increases downward).
                    var ox = position.Rotated ? cy : cx;
                    var oy = position.Rotated ? bounds.H - 1 - cx : cy;
                    var source = 4 * (oy * bounds.W + ox);
                    var target = 4 * ((frame.Y + y) * page.Width + frame.X + x);
                    image.AsSpan(source, 4).CopyTo(atlas.AsSpan(target, 4));
                }
            }
        }
        return Pixels.Bitmap(page.Width, page.Height, atlas);
    }

    private static XDocument BuildPlist(AtlasPage page, string pngName) =>
        new(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"),
                Dict(
                    ("frames", Dict(page.Sprites.OrderBy(sprite => sprite.Name, StringComparer.Ordinal)
                        .Select(sprite => (sprite.Name, Frame(sprite))).ToArray())),
                    ("metadata", Dict(
                        ("format", new XElement("integer", 3)),
                        ("realTextureFileName", Str(pngName)),
                        ("size", Str(Pair(page.Width, page.Height))),
                        ("textureFileName", Str(pngName)))))));

    private static XElement Frame(Sprite sprite)
    {
        var p = sprite.Position!;
        var b = sprite.Bounds;
        var offsetX = (2 * b.X + b.W - sprite.Width) / 2m;
        var offsetY = (sprite.Height - (2 * b.Y + b.H)) / 2m;
        // Cocos format 3 keeps the logical, unrotated width and height in textureRect.
        var rect = "{" + Pair(p.X, p.Y) + "," + Pair(b.W, b.H) + "}";
        return Dict(
            ("aliases", new XElement("array")),
            ("spriteOffset", Str(Pair(offsetX, offsetY))),
            ("spriteSize", Str(Pair(b.W, b.H))),
            ("spriteSourceSize", Str(Pair(sprite.Width, sprite.Height))),
            ("textureRect", Str(rect)),
            ("textureRotated", new XElement(p.Rotated ? "true" : "false")));
    }

    private static string Pair(decimal x, decimal y) => FormattableString.Invariant($"{{{x:0.##},{y:0.##}}}");
    private static XElement Str(string value) => new("string", value);
    private static XElement Dict(params (string Key, XElement Value)[] items) =>
        new("dict", items.Select(item => new[] { new XElement("key", item.Key), item.Value }));

    public static CocosImport Read(string plistPath, CancellationToken token)
    {
        using var xml = XmlReader.Create(plistPath, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 32_000_000
        });
        var root = XDocument.Load(xml).Root;
        if (root?.Name != "plist")
            throw new InvalidDataException("文件不是 XML PLIST。");
        var dict = ReadDict(root.Element("dict"));
        var metadata = ReadDict(dict.GetValueOrDefault("metadata"));
        if (metadata.GetValueOrDefault("format")?.Value != "3")
            throw new InvalidDataException("仅支持 Cocos2d-x 格式 3 的 PLIST。");
        var name = metadata.GetValueOrDefault("realTextureFileName")?.Value ??
            metadata.GetValueOrDefault("textureFileName")?.Value ?? Path.GetFileNameWithoutExtension(plistPath) + ".png";
        FileNames.Validate(name);
        var texturePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(plistPath) ?? "", name));
        if (!Path.GetExtension(texturePath).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PLIST 必须引用同目录的 PNG。");
        var texture = Pixels.Load(texturePath);
        var frames = ReadDict(dict.GetValueOrDefault("frames"));
        var sprites = new List<Sprite>(frames.Count);
        foreach (var (frameName, definition) in frames)
        {
            token.ThrowIfCancellationRequested();
            var sprite = ReadFrame(frameName, definition, texture, token);
            sprites.Add(sprite);
            if (ReadDict(definition).GetValueOrDefault("aliases") is { Name.LocalName: "array" } aliases)
                foreach (var alias in aliases.Elements("string"))
                    sprites.Add(sprite with { Id = Guid.NewGuid(), Name = alias.Value });
        }
        return new CocosImport(texturePath, sprites.ToArray());
    }

    private static Sprite ReadFrame(string name, XElement definition, BitmapSource texture, CancellationToken token)
    {
        var frame = ReadDict(definition);
        var sourceSize = Numbers(frame, "spriteSourceSize", 2);
        var offset = Numbers(frame, "spriteOffset", 2);
        var rect = Numbers(frame, "textureRect", 4);
        var size = Numbers(frame, "spriteSize", 2);
        var rotated = frame.GetValueOrDefault("textureRotated")?.Name.LocalName == "true";
        int w = Integer(size[0]), h = Integer(size[1]), sw = Integer(sourceSize[0]), sh = Integer(sourceSize[1]);
        Pixels.CheckSize(sw, sh);
        var packed = new Area(Integer(rect[0]), Integer(rect[1]), rotated ? h : w, rotated ? w : h);
        bool logicalSize = rect[2] == w && rect[3] == h;
        bool physicalSize = rect[2] == packed.W && rect[3] == packed.H;
        if ((!logicalSize && !physicalSize) || !packed.Fits(texture.PixelWidth, texture.PixelHeight))
            throw new InvalidDataException($"「{name}」的纹理矩形无效。");
        var x = checked((int)Math.Round((sw - w) / 2m + offset[0], MidpointRounding.AwayFromZero));
        var y = checked((int)Math.Round((sh - h) / 2m - offset[1], MidpointRounding.AwayFromZero));
        var trim = new Area(x, y, w, h);
        if (!trim.Fits(sw, sh))
            throw new InvalidDataException($"「{name}」的裁剪偏移超出原图。");
        var pagePixels = Pixels.Read(texture, packed);
        var source = new byte[checked(sw * sh * 4)];
        for (var row = 0; row < h; row++)
        {
            token.ThrowIfCancellationRequested();
            if (!rotated)
            {
                Buffer.BlockCopy(pagePixels, row * w * 4, source, ((y + row) * sw + x) * 4, w * 4);
                continue;
            }
            for (var col = 0; col < w; col++)
            {
                var from = (col * packed.W + (h - 1 - row)) * 4;
                var to = ((y + row) * sw + x + col) * 4;
                pagePixels.AsSpan(from, 4).CopyTo(source.AsSpan(to, 4));
            }
        }
        return Pixels.Create(name, Pixels.Bitmap(sw, sh, source), token) with
        {
            Trim = trim == new Area(0, 0, sw, sh) ? TrimMode.None : TrimMode.Manual,
            Manual = trim
        };
    }

    private static Dictionary<string, XElement> ReadDict(XElement? dict)
    {
        if (dict?.Name != "dict")
            throw new InvalidDataException("PLIST 字典缺失。");
        var fields = dict.Elements().ToArray();
        var values = new Dictionary<string, XElement>(StringComparer.Ordinal);
        if (fields.Length % 2 != 0)
            throw new InvalidDataException("PLIST 字典的键和值未配对。");
        for (var i = 0; i < fields.Length; i += 2)
            if (fields[i].Name != "key" || !values.TryAdd(fields[i].Value, fields[i + 1]))
                throw new InvalidDataException("PLIST 字典键无效或重复。");
        return values;
    }

    private static decimal[] Numbers(Dictionary<string, XElement> fields, string name, int count)
    {
        var input = fields.GetValueOrDefault(name)?.Value ?? "";
        var matches = Number().Matches(input);
        if (matches.Count != count || Number().Replace(input, "").Any(ch => !char.IsWhiteSpace(ch) && ch is not ('{' or '}' or ',')))
            throw new InvalidDataException($"PLIST 的 {name} 字段无效。");
        return matches.Select(match => decimal.Parse(match.Value, CultureInfo.InvariantCulture)).ToArray();
    }

    private static int Integer(decimal value) =>
        value != decimal.Truncate(value) ? throw new InvalidDataException("纹理尺寸和坐标必须为整数。") : checked((int)value);

    [GeneratedRegex(@"-?\d+(?:\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
