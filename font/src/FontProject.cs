using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;

namespace ArtFont;

internal readonly record struct Crop(int X, int Y, int Width, int Height)
{
    public bool Fits(int width, int height) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
        (long)X + Width <= width && (long)Y + Height <= height;

    public Int32Rect ToPixels() => new(X, Y, Width, Height);
    public Rect ToRect() => new(X, Y, Width, Height);
}

internal sealed record ImageEntry(Guid Id, string Name);

internal sealed record GlyphSourceMetrics(int XOffset, int TopFromBaseline, int Advance);

internal sealed record Glyph(Guid Id, Guid? ImageId, Crop Bounds, char? Character,
    int XOffset = 0, int? YOffset = null, int? Advance = null, FontEffects? Effects = null, bool UseCustomEffects = false,
    GlyphSourceMetrics? SourceMetrics = null)
{
    public bool IsSpace => ImageId is null;
}

internal sealed record FontOutput(bool Custom = false, string? Directory = null, string? Prefix = null);

internal sealed record FontSettings(string Name = "ArtFont", int? Size = null, int? LineHeight = null, int? Baseline = null,
    FontEffects? Effects = null, FontOutput? Output = null, FontMetrics? SourceMetrics = null);

internal sealed record FontState(Guid Id, FontSettings Settings, Glyph[] Glyphs);

internal sealed class FontFace(Guid id)
{
    public Guid Id { get; } = id;
    public FontSettings Settings { get; set; } = new();
    public List<Glyph> Glyphs { get; } = [];

    public FontState Snapshot() => new(Id, Settings, Glyphs.ToArray());

    public static FontFace Restore(FontState state)
    {
        var face = new FontFace(state.Id) { Settings = state.Settings };
        face.Glyphs.AddRange(state.Glyphs);
        return face;
    }
}

internal sealed class FontProject
{
    public string? ExportDirectory { get; set; }
    public List<SourceImage> Images { get; } = [];
    public List<FontFace> Fonts { get; } = [];

    public static bool IsVisibleCharacter(char character) =>
        !char.IsSurrogate(character) && !char.IsControl(character) &&
        !char.IsWhiteSpace(character) && char.GetUnicodeCategory(character) != System.Globalization.UnicodeCategory.Format;

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 80 && !name.Any(c => c == '"' || char.IsControl(c));

    public static bool IsValidSettings(FontSettings? settings) =>
        settings is not null && IsValidName(settings.Name) &&
        settings.Size is null or >= 1 and <= 16384 &&
        settings.LineHeight is null or >= 1 and <= 16384 &&
        settings.Baseline is null or >= 0 and <= 16384 &&
        FontEffects.IsValid(settings.Effects) &&
        (settings.SourceMetrics is not { } source || source is { Size: >= 1 and <= 16384, LineHeight: >= 1 and <= 16384, Baseline: >= 0 } &&
            source.Baseline <= source.LineHeight);
}

internal static class ProjectStore
{
    public const int MaxImageBytes = 100 * 1024 * 1024;
    private const int Version = 3;
    private const int PerEffectVersion = 2;
    private const int MaxManifestBytes = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Manifest(int Version, ImageEntry[] Images, FontState[] Fonts, string? ExportDirectory);

    public static void Save(FontProject project, string path)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".artfont-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var manifest = new Manifest(Version, project.Images.Select(image => image.Entry).ToArray(),
                    project.Fonts.Select(font => font.Snapshot()).ToArray(), project.ExportDirectory);
                using (var stream = archive.CreateEntry("project.json").Open())
                    JsonSerializer.Serialize(stream, manifest, Json);

                foreach (var image in project.Images)
                {
                    using var stream = archive.CreateEntry(ImagePath(image.Entry.Id), CompressionLevel.NoCompression).Open();
                    image.WriteOriginal(stream);
                }
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static FontProject Open(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var stream = ReadEntry(archive, "project.json", MaxManifestBytes);
        var manifest = JsonSerializer.Deserialize<Manifest>(stream, Json)
            ?? throw new InvalidDataException("找不到工程数据。");
        if (manifest.Version is not (Version or PerEffectVersion))
            throw new InvalidDataException($"无法打开版本 {manifest.Version} 的工程。");
        if (manifest.Images is null || manifest.Fonts is null)
            throw new InvalidDataException("工程设置无效。");

        var project = new FontProject { ExportDirectory = manifest.ExportDirectory };
        var images = new Dictionary<Guid, SourceImage>();
        foreach (var entry in manifest.Images)
        {
            if (entry is null || entry.Id == Guid.Empty || string.IsNullOrWhiteSpace(entry.Name) || images.ContainsKey(entry.Id))
                throw new InvalidDataException("工程包含无效或重复的图片记录。");
            var imageEntry = FindEntry(archive, ImagePath(entry.Id), MaxImageBytes);
            using var imageStream = imageEntry.Open();
            var image = SourceImage.Read(entry, imageStream, imageEntry.Length);
            images.Add(entry.Id, image);
            project.Images.Add(image);
        }

        var fontIds = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var glyphIds = new HashSet<Guid>();
        foreach (var font in manifest.Fonts)
        {
            if (font is null || font.Id == Guid.Empty || !fontIds.Add(font.Id) ||
                !FontProject.IsValidSettings(font.Settings) || !names.Add(font.Settings.Name.Trim()) || font.Glyphs is null)
                throw new InvalidDataException("工程包含无效或重复的字体记录。");
            ValidateGlyphs(font.Glyphs, images, glyphIds);
            project.Fonts.Add(FontFace.Restore(manifest.Version == PerEffectVersion ? MigrateEffects(font) : font));
        }
        return project;
    }

    private static FontState MigrateEffects(FontState font)
    {
        var inherited = font.Settings.Effects ?? FontEffects.Empty;
        return font with
        {
            Glyphs = font.Glyphs.Select(glyph => !glyph.IsSpace && glyph.Effects is { } overrides && overrides != FontEffects.Empty
                ? glyph with { Effects = FontEffects.Defaults.Resolve(inherited.Resolve(overrides)), UseCustomEffects = true }
                : glyph with { Effects = null, UseCustomEffects = false }).ToArray()
        };
    }

    private static void ValidateGlyphs(Glyph[] glyphs, Dictionary<Guid, SourceImage> images, HashSet<Guid> ids)
    {
        var hasSpace = false;
        foreach (var glyph in glyphs)
        {
            if (glyph is null || glyph.Id == Guid.Empty || !ids.Add(glyph.Id) ||
                glyph.XOffset is < -32768 or > 32767 || glyph.YOffset is < -32768 or > 32767 ||
                glyph.Advance is < 0 or > 32767 || !FontEffects.IsValid(glyph.Effects) ||
                glyph.UseCustomEffects && glyph.Effects is null ||
                glyph.SourceMetrics is { } source && (source.XOffset is < -32768 or > 32767 ||
                    source.TopFromBaseline is < -32768 or > 32767 || source.Advance is < 0 or > 32767))
                throw new InvalidDataException("工程包含无效的字形数据。");

            if (glyph.ImageId is Guid imageId)
            {
                if (!images.TryGetValue(imageId, out var image) || !glyph.Bounds.Fits(image.Width, image.Height) ||
                    glyph.Character is char character && !FontProject.IsVisibleCharacter(character))
                    throw new InvalidDataException("工程中的字形引用或裁切区域无效。");
            }
            else
            {
                if (hasSpace || glyph.Character != ' ' || glyph.Bounds != default)
                    throw new InvalidDataException("工程中的空格字形无效。");
                hasSpace = true;
            }
        }
    }

    private static string ImagePath(Guid id) => $"images/{id:N}";

    private static MemoryStream ReadEntry(ZipArchive archive, string name, int limit)
    {
        var entry = FindEntry(archive, name, limit);
        using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException("工程文件长度与记录不符。");
        return new MemoryStream(bytes, writable: false);
    }

    private static ZipArchiveEntry FindEntry(ZipArchive archive, string name, int limit)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException("工程中缺少所需文件。");
        if (entry.Length > limit)
            throw new InvalidDataException("工程中的文件超过大小限制。");
        return entry;
    }
}
