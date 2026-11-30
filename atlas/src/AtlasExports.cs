using System.IO;
using System.Xml;

namespace AtlasEditor;

internal static class AtlasExports
{
    internal const string FileNameVariable = "{publish_file_name}";
    internal const string DirectoryHelp = "支持绝对路径、相对于已保存工程的路径，以及变量 " + FileNameVariable + "。";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    internal sealed record Job(AtlasFolder Folder, AtlasProject Layout, string Directory, string Prefix,
        string[] Targets, int ExistingTargets, bool AutoPacked);
    internal sealed record Issue(string Name, string Message);
    internal sealed record Plan(Job[] Jobs, Issue[] Skipped);
    internal sealed record Result(Job[] Completed, Issue[] Failed, bool Canceled, int StalePages = 0);

    internal static string? OptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static Plan Prepare(AtlasLibrary library, string? projectPath, Guid? target, CancellationToken token)
    {
        var candidates = new List<Job>();
        var skipped = new List<Issue>();
        foreach (var folder in library.Folders)
        {
            token.ThrowIfCancellationRequested();
            var atlas = folder.Atlas;
            if (atlas.Sprites.Length == 0 || target is { } id && folder.Id != id)
                continue;
            try
            {
                var custom = atlas.Export is { Custom: true } options ? options : null;
                var prefix = OptionalText(custom?.Prefix) ?? atlas.Name;
                CocosAtlas.ValidatePrefix(prefix);
                var directory = ResolveDirectory(OptionalText(custom?.Directory) ?? OptionalText(library.ExportDirectory), prefix, projectPath);
                CocosAtlas.ValidateNames(atlas.Sprites);
                atlas.Settings.Validate();
                var unplaced = atlas.Sprites.Count(sprite => sprite.Position is null);
                if (unplaced > 0 && unplaced < atlas.Sprites.Length)
                    throw new InvalidDataException("部分精灵尚未排版，请先自动打包（F5）。");
                var autoPacked = unplaced > 0;
                var layout = autoPacked ? Packing.Pack(atlas, null, token) : atlas;
                var issues = Packing.Validate(layout);
                if (issues.Length > 0)
                    throw new InvalidDataException("请先自动打包（F5）并修正布局问题。\n" +
                        string.Join("\n", issues.Select(issue => issue.Message).Distinct().Take(4)));
                var targets = Packing.GetPages(layout).SelectMany(page =>
                {
                    var stem = Path.Combine(directory, CocosAtlas.PageStem(prefix, page.Number));
                    return new[] { stem + ".png", stem + ".plist" };
                }).ToArray();
                if (targets.FirstOrDefault(System.IO.Directory.Exists) is { } folderTarget)
                    throw new InvalidDataException($"输出文件路径已被目录占用：{folderTarget}");
                candidates.Add(new Job(folder, layout, directory, prefix, targets, targets.Count(File.Exists), autoPacked));
            }
            catch (Exception error) when (IsExportError(error))
            {
                skipped.Add(new Issue(atlas.Name, error.Message));
            }
        }

        var sharedTargets = candidates.SelectMany(job => job.Targets).GroupBy(path => path, PathComparer)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(PathComparer);
        var jobs = new List<Job>();
        var directoryPaths = candidates.SelectMany(job => DirectoryChain(job.Directory)).ToHashSet(PathComparer);
        foreach (var job in candidates)
        {
            if (job.Targets.FirstOrDefault(path => sharedTargets.Contains(path) || directoryPaths.Contains(path)) is { } conflict)
                skipped.Add(new Issue(job.Folder.Atlas.Name, $"导出路径与其他图集冲突：{conflict}"));
            else
                jobs.Add(job);
        }
        return new Plan(jobs.ToArray(), skipped.ToArray());
    }

    private static string ResolveDirectory(string? template, string prefix, string? projectPath)
    {
        if (template is null)
            throw new InvalidDataException("请先在「设置 → 导出设置」填写默认目录，或在图集属性里填写自定义目录。");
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
        foreach (var path in DirectoryChain(directory))
        {
            if (File.Exists(path))
                throw new InvalidDataException($"导出目录已被文件占用：{path}");
            if (!Directory.Exists(path) && Path.GetFileName(path) is { Length: > 0 } segment)
                FileNames.Validate(segment);
        }
        return directory;
    }

    private static IEnumerable<string> DirectoryChain(string directory)
    {
        for (string? path = directory; path is not null; path = Path.GetDirectoryName(path))
            yield return path;
    }

    internal static Result Write(Job[] jobs, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        var completed = new List<Job>();
        var failed = new List<Issue>();
        var stalePages = 0;
        for (var i = 0; i < jobs.Length && !token.IsCancellationRequested; i++)
        {
            var job = jobs[i];
            var name = job.Folder.Atlas.Name;
            progress?.Report(new WorkProgress(i, jobs.Length, $"正在导出「{name}」"));
            try
            {
                CocosAtlas.Export(job.Directory, job.Layout with { Name = job.Prefix }, null, token);
                completed.Add(job);
                stalePages += CountStalePages(job);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error) when (IsExportError(error))
            {
                failed.Add(new Issue(name, error.Message));
            }
        }
        return new Result(completed.ToArray(), failed.ToArray(), token.IsCancellationRequested, stalePages);
    }

    private static int CountStalePages(Job job)
    {
        var targets = job.Targets.ToHashSet(PathComparer);
        try
        {
            return Directory.EnumerateFiles(job.Directory, "*.plist").Count(path =>
                Path.GetFileNameWithoutExtension(path) is { } stem && stem.Length == job.Prefix.Length + 4 &&
                stem.StartsWith(job.Prefix + "_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(stem[^3..], out _) && !targets.Contains(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static bool IsExportError(Exception error) =>
        error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException or XmlException;
}
