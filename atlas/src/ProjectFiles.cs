using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AtlasEditor;

public static class ProjectFiles
{
    private sealed record Entry(Guid Id, string Name, TrimMode Trim, Area Manual, Placement? Position);
    private sealed record Manifest(int Version, string Name, PackSettings Settings, Entry[] Sprites,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AtlasExportOptions? Export = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExportDirectory = null);
    private sealed record FolderEntry(Guid Id, string Name, PackSettings Settings, Entry[] Sprites,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AtlasExportOptions? Export = null);
    private sealed record LibraryManifest(int Version, FolderEntry[] Folders,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExportDirectory = null);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void Save(string path, AtlasProject project, CancellationToken token) =>
        SaveLibrary(path, AtlasLibrary.FromAtlas(project), token);

    internal static void SaveLibrary(string path, AtlasLibrary library, CancellationToken token)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var folders = library.Folders.Select(folder => new FolderEntry(folder.Id, folder.Atlas.Name,
                    folder.Atlas.Settings, folder.Atlas.Sprites.Select(sprite =>
                        new Entry(sprite.Id, sprite.Name, sprite.Trim, sprite.Manual, sprite.Position)).ToArray(), folder.Atlas.Export)).ToArray();
                using (var stream = zip.CreateEntry("project.json", CompressionLevel.Optimal).Open())
                {
                    if (folders.Length == 1)
                        JsonSerializer.Serialize(stream, new Manifest(1, folders[0].Name, folders[0].Settings, folders[0].Sprites,
                            folders[0].Export, library.ExportDirectory), JsonOptions);
                    else
                        JsonSerializer.Serialize(stream, new LibraryManifest(2, folders, library.ExportDirectory), JsonOptions);
                }
                foreach (var sprite in library.Folders.SelectMany(folder => folder.Atlas.Sprites))
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = zip.CreateEntry(ImagePath(sprite.Id), CompressionLevel.NoCompression).Open();
                    sprite.Asset.WritePng(stream, token);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public static AtlasProject Open(string path, CancellationToken token)
    {
        var folders = OpenLibrary(path, token).Folders;
        if (folders.Length != 1)
            throw new InvalidDataException("此操作需要包含一个图集文件夹的工程。");
        return folders[0].Atlas;
    }

    internal static AtlasLibrary OpenLibrary(string path, CancellationToken token, AtlasLibrary? previous = null)
    {
        using var zip = ZipFile.OpenRead(path);
        var manifestEntry = zip.GetEntry("project.json") ?? throw new InvalidDataException("工程缺少 project.json。");
        using var manifestStream = manifestEntry.Open();
        using var json = JsonDocument.Parse(manifestStream);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(nameof(Manifest.Version), out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number))
            throw new InvalidDataException("工程版本不受支持或内容不完整。");
        var ids = new HashSet<Guid>();
        var previousAssets = previous?.Folders.SelectMany(folder => folder.Atlas.Sprites)
            .ToDictionary(sprite => sprite.Id, sprite => sprite.Asset) ?? [];
        if (number == 1 && root.Deserialize<Manifest>() is { } legacy)
            return AtlasLibrary.FromAtlas(ReadAtlas(zip, legacy.Name, legacy.Settings, legacy.Sprites, legacy.Export, ids, previousAssets, token))
                with { ExportDirectory = legacy.ExportDirectory };
        if (number != 2 || root.Deserialize<LibraryManifest>() is not { Folders: { } entries } manifest)
            throw new InvalidDataException("工程版本不受支持或内容不完整。");

        var folderIds = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<AtlasFolder>(entries.Length);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry is null || entry.Id == Guid.Empty || !folderIds.Add(entry.Id) || !names.Add(entry.Name))
                throw new InvalidDataException("工程中的图集文件夹记录无效。");
            folders.Add(new AtlasFolder(entry.Id, ReadAtlas(zip, entry.Name, entry.Settings, entry.Sprites, entry.Export, ids, previousAssets, token)));
        }
        return new AtlasLibrary(folders.ToArray(), manifest.ExportDirectory);
    }

    private static AtlasProject ReadAtlas(ZipArchive zip, string name, PackSettings settings, Entry[] entries, AtlasExportOptions? export,
        HashSet<Guid> ids, IReadOnlyDictionary<Guid, SpriteImage> previousAssets, CancellationToken token)
    {
        if (name is null || settings is null || entries is null)
            throw new InvalidDataException("图集内容不完整。");
        settings.Validate();
        var sprites = new List<Sprite>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry is null || entry.Id == Guid.Empty || !ids.Add(entry.Id) || !Enum.IsDefined(entry.Trim) ||
                string.IsNullOrWhiteSpace(entry.Name) ||
                entry.Position is { Page: < 1 or > Packing.MaxPages })
                throw new InvalidDataException("工程中的精灵记录无效。");
            var imageEntry = zip.GetEntry(ImagePath(entry.Id)) ??
                throw new InvalidDataException($"工程内缺少「{entry.Name}」的原图。");
            if (imageEntry.Length > SpriteImage.MaxProjectPngBytes)
                throw new InvalidDataException($"「{entry.Name}」的 PNG 数据过大。");
            var image = ReadImage(imageEntry, previousAssets.GetValueOrDefault(entry.Id), token);
            if (entry.Trim == TrimMode.Manual && !entry.Manual.Fits(image.Width, image.Height))
                throw new InvalidDataException($"「{entry.Name}」的手动裁剪范围无效。");
            sprites.Add(Pixels.Create(entry.Name, image) with
            {
                Id = entry.Id, Trim = entry.Trim, Manual = entry.Manual, Position = entry.Position
            });
        }
        return new AtlasProject(name, settings, sprites.ToArray(), export);
    }

    private static SpriteImage ReadImage(ZipArchiveEntry entry, SpriteImage? previous, CancellationToken token)
    {
        if (previous is not null)
        {
            using var candidate = entry.Open();
            if (previous.MatchesPng(candidate, entry.Length, token))
                return previous;
        }
        using var source = entry.Open();
        return SpriteImage.FromProject(source, token);
    }

    private static string ImagePath(Guid id) => $"images/{id:N}.png";
}

public static class SourceFiles
{
    public static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";
    public static bool IsPlist(string path) => Path.GetExtension(path).Equals(".plist", StringComparison.OrdinalIgnoreCase);

    public static ImportResult Import(IEnumerable<string> paths, IProgress<WorkProgress>? progress, CancellationToken token,
        IReadOnlyList<Sprite>? existingSprites = null, TrimMode imageTrim = AtlasDefaults.InitialImportTrim)
    {
        if (imageTrim is not (TrimMode.Auto or TrimMode.None))
            throw new ArgumentOutOfRangeException(nameof(imageTrim));

        var failures = new List<string>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(path, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (IsImage(file) || IsPlist(file))
                        files.Add(Path.GetFullPath(file));
                }
            }
            else if (IsImage(path) || IsPlist(path))
                files.Add(Path.GetFullPath(path));
            else
                failures.Add($"{Path.GetFileName(path)}：格式不受支持。");
        }

        var sprites = new List<Sprite>();
        var skippedDuplicates = 0;
        var frameNamesByImage = new Dictionary<(int Width, int Height, string Hash), HashSet<string>>();
        foreach (var sprite in existingSprites ?? [])
            IndexImage(sprite, preserveFrameName: true);

        bool IndexImage(Sprite sprite, bool preserveFrameName)
        {
            token.ThrowIfCancellationRequested();
            var image = (sprite.Width, sprite.Height, sprite.Asset.Hash);
            if (!frameNamesByImage.TryGetValue(image, out var names))
            {
                names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                frameNamesByImage.Add(image, names);
            }
            return (preserveFrameName || names.Count == 0) && names.Add(CocosAtlas.FrameKey(sprite.Name));
        }

        void AddSprite(Sprite sprite, bool preserveFrameName)
        {
            if (IndexImage(sprite, preserveFrameName))
                sprites.Add(sprite);
            else
                skippedDuplicates++;
        }

        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = files.OrderByDescending(IsPlist).ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        for (var index = 0; index < ordered.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var path = ordered[index];
            if (claimed.Contains(path))
                continue;
            progress?.Report(new WorkProgress(index, ordered.Length, $"正在读取 {Path.GetFileName(path)}"));
            try
            {
                if (IsPlist(path))
                {
                    var atlas = CocosAtlas.Read(path, token);
                    foreach (var sprite in atlas.Sprites)
                        AddSprite(sprite, preserveFrameName: true);
                    claimed.Add(atlas.TexturePath);
                }
                else
                    AddSprite(Pixels.Create(Path.GetFileNameWithoutExtension(path), SpriteImage.FromFile(path, token)) with { Trim = imageTrim },
                        preserveFrameName: false);
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                failures.Add($"{Path.GetFileName(path)}：{error.Message}");
            }
        }
        return new ImportResult(sprites.ToArray(), failures.ToArray(), skippedDuplicates);
    }

    public static void Extract(string directory, IReadOnlyList<Sprite> sprites,
        IProgress<WorkProgress>? progress, CancellationToken token)
    {
        var output = sprites.Select(sprite =>
        {
            var name = sprite.Name.Replace('/', '_').Replace('\\', '_');
            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];
            FileNames.Validate(name, 251);
            return (Name: name + ".png", Sprite: sprite);
        }).ToArray();
        if (output.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != output.Length)
            throw new InvalidDataException("部分精灵的拆图文件名重复，请先重命名。");
        FileBatch.Write(directory, output.Select(item => item.Name).ToArray(), (stage, _) =>
        {
            for (var index = 0; index < output.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var (name, sprite) = output[index];
                progress?.Report(new WorkProgress(index, output.Length, $"正在拆出 {name}"));
                using var file = File.Create(Path.Combine(stage, name));
                sprite.Asset.WritePng(file, token);
            }
        }, token);
    }
}

public static class FileNames
{
    public static void Validate(string value, int maxLength = 255)
    {
        var stem = value.Split('.')[0].ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]);
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength || value != value.Trim() ||
            value.EndsWith('.') || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || reserved)
            throw new InvalidDataException($"「{value}」不是有效的 Windows 文件名。");
    }
}

public static class FileBatch
{
    public static void Write(string directory, string[] files, Action<string, CancellationToken> generate, CancellationToken token,
        IReadOnlySet<string>? confirmedOverwrites = null, bool stageInOutputDirectory = false)
    {
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var location = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())));
        using var gate = new Mutex(false, @"Local\AtlasEditor.Output." + location);
        Directory.CreateDirectory(directory);
        // Keep the stage on the same volume as the files being replaced.
        var stageRoot = stageInOutputDirectory ? directory : Directory.GetParent(directory)?.FullName ?? directory;
        var stage = Path.Combine(stageRoot, $".atlas-{Guid.NewGuid():N}");
        var backup = Path.Combine(stage, "backup");
        var replaced = new List<(string Name, bool Existed)>();
        Directory.CreateDirectory(backup);
        var keepStage = false;
        var locked = false;
        try
        {
            generate(stage, token);
            try
            {
                while (!locked)
                {
                    token.ThrowIfCancellationRequested();
                    locked = gate.WaitOne(100);
                }
            }
            catch (AbandonedMutexException)
            {
                locked = true;
            }
            foreach (var name in files)
            {
                token.ThrowIfCancellationRequested();
                var source = Path.Combine(stage, name);
                var target = Path.Combine(directory, name);
                var existed = File.Exists(target);
                if (existed)
                {
                    if (confirmedOverwrites is not null && !confirmedOverwrites.Contains(name))
                        throw new IOException($"「{name}」已存在。请重新导出并确认是否覆盖。");
                    File.Replace(source, target, Path.Combine(backup, name));
                }
                else
                    File.Move(source, target);
                replaced.Add((name, existed));
            }
            token.ThrowIfCancellationRequested();
        }
        catch (Exception exception)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var (name, existed) in replaced.AsEnumerable().Reverse())
            {
                try
                {
                    var target = Path.Combine(directory, name);
                    if (existed)
                        File.Move(Path.Combine(backup, name), target, true);
                    else
                        File.Delete(target);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    rollbackErrors.Add(error);
                }
            }
            if (rollbackErrors.Count > 0)
            {
                keepStage = true;
                throw new IOException($"部分文件需要手动恢复。备份目录为 {backup}。",
                    new AggregateException(rollbackErrors.Prepend(exception)));
            }
            throw;
        }
        finally
        {
            if (locked)
                gate.ReleaseMutex();
            if (!keepStage)
            {
                try { Directory.Delete(stage, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
