using System.IO;

namespace ArtFont;

internal static class FontExports
{
    internal const string FileNameVariable = "{publish_file_name}";
    internal const string DirectoryHelp = "支持绝对路径、相对于已保存工程的路径，以及变量 " + FileNameVariable + "。";
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal sealed record Job(BitmapFontExporter.Prepared Font, string Directory, string FontPath, string[] Targets, HashSet<string> Existing);
    internal sealed record Issue(Guid Id, string Name, string Message, Guid? GlyphId = null);
    internal sealed record Plan(Job[] Jobs, Issue[] Skipped);
    internal sealed record Result(Job[] Completed, Issue[] Failed);

    internal static string? OptionalText(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    internal static Plan Prepare(IReadOnlyList<FontState> fonts, IReadOnlyDictionary<Guid, SourceImage> images,
        string? directory, string? projectPath, Guid? target = null)
    {
        var candidates = new List<Job>();
        var skipped = new List<Issue>();
        foreach (var state in fonts)
        {
            if (target is not null && state.Id != target)
                continue;
            try
            {
                if (!state.Glyphs.Any(glyph => !glyph.IsSpace))
                    throw new FontExportException("请至少添加一个有图片的字形。");
                var custom = state.Settings.Output is { Custom: true } output ? output : null;
                var prefix = OptionalText(custom?.Prefix) ?? DefaultPrefix(state.Settings.Name);
                ValidateFileName(prefix, 245);
                var destination = ResolveDirectory(OptionalText(custom?.Directory) ?? OptionalText(directory), prefix, projectPath);
                var fnt = Path.Combine(destination, prefix + ".fnt");
                if (!BitmapFontExporter.IsCompatibleFileName(fnt))
                    throw new FontExportException(BitmapFontExporter.InvalidFileName);
                string[] outputs = [fnt, Path.Combine(destination, prefix + ".png")];
                if (outputs.FirstOrDefault(Directory.Exists) is { } occupied)
                    throw new InvalidDataException($"输出文件路径已被目录占用。{occupied}");
                var prepared = BitmapFontExporter.Prepare(FontFace.Restore(state), images);
                candidates.Add(new Job(prepared, destination, fnt, outputs, outputs.Where(File.Exists).ToHashSet(Paths)));
            }
            catch (Exception error) when (IsExportError(error))
            {
                skipped.Add(new Issue(state.Id, state.Settings.Name, error.Message, (error as FontExportException)?.GlyphId));
            }
        }

        var targets = candidates.SelectMany(job => job.Targets).GroupBy(path => path, Paths)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(Paths);
        var directories = candidates.SelectMany(job => DirectoryChain(job.Directory)).ToHashSet(Paths);
        var jobs = new List<Job>();
        foreach (var job in candidates)
        {
            var font = job.Font.Font;
            if (job.Targets.FirstOrDefault(path => targets.Contains(path) || directories.Contains(path)) is { } conflict)
                skipped.Add(new Issue(font.Id, font.Settings.Name, $"导出路径与其他字体冲突。{conflict}"));
            else
                jobs.Add(job);
        }
        return new Plan(jobs.ToArray(), skipped.ToArray());
    }

    internal static Result Write(Job[] jobs, IProgress<string>? progress = null)
    {
        var completed = new List<Job>();
        var failed = new List<Issue>();
        foreach (var job in jobs)
        {
            var font = job.Font.Font;
            progress?.Report($"正在导出「{font.Settings.Name}」…");
            try
            {
                Directory.CreateDirectory(job.Directory);
                BitmapFontExporter.Export(job.Font, job.FontPath, overwrite: job.Existing.Count > 0, job.Existing);
                completed.Add(job);
            }
            catch (Exception error) when (IsExportError(error))
            {
                failed.Add(new Issue(font.Id, font.Settings.Name, error.Message));
            }
        }
        return new Result(completed.ToArray(), failed.ToArray());
    }

    internal static bool IsExportError(Exception error) =>
        error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException or
            InvalidOperationException or FontExportException;

    private static string ResolveDirectory(string? template, string prefix, string? projectPath)
    {
        if (template is null)
            throw new InvalidDataException("请先在「设置 → 导出设置」填写默认目录，或在字体属性填写自定义目录。");
        if (template.Replace(FileNameVariable, "", StringComparison.Ordinal).IndexOfAny(['{', '}']) >= 0)
            throw new InvalidDataException($"目录仅支持变量 {FileNameVariable}。");
        var expanded = template.Replace(FileNameVariable, prefix, StringComparison.Ordinal);
        if (!Path.IsPathFullyQualified(expanded))
        {
            if (Path.IsPathRooted(expanded))
                throw new InvalidDataException("请填写完整的绝对路径或工程相对路径。");
            if (projectPath is null)
                throw new InvalidDataException("导出目录使用相对路径，请先保存工程。");
            expanded = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, expanded);
        }
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
        foreach (var segment in DirectoryChain(directory))
        {
            if (File.Exists(segment))
                throw new InvalidDataException($"导出目录已被文件占用。{segment}");
            if (!Directory.Exists(segment) && Path.GetFileName(segment) is { Length: > 0 } name)
                ValidateFileName(name);
        }
        return directory;
    }

    private static IEnumerable<string> DirectoryChain(string directory)
    {
        for (string? path = directory; path is not null; path = Path.GetDirectoryName(path))
            yield return path;
    }

    private static string DefaultPrefix(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var prefix = new string(name.Trim().Select(character =>
            char.IsWhiteSpace(character) || character == '=' || invalid.Contains(character) ? '_' : character).ToArray()).TrimEnd('.');
        return string.IsNullOrEmpty(prefix) ? "ArtFont" : prefix;
    }

    private static void ValidateFileName(string name, int maxLength = 255)
    {
        var stem = name.Split('.')[0].ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "123456789¹²³".Contains(stem[3]);
        if (string.IsNullOrWhiteSpace(name) || name.Length > maxLength || name != name.Trim() ||
            name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || reserved)
            throw new InvalidDataException($"「{name}」不是有效的 Windows 文件名。");
    }
}
