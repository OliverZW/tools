using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AtlasEditor;

internal sealed record AtlasDefaults(
    [property: JsonRequired] TrimMode ImportTrim,
    [property: JsonRequired] PackSettings NewAtlas)
{
    public const TrimMode InitialImportTrim = TrimMode.None;
    public static AtlasDefaults Initial { get; } = new(InitialImportTrim, new PackSettings());

    public void Validate()
    {
        if (ImportTrim is not (TrimMode.Auto or TrimMode.None) || NewAtlas is null)
            throw new InvalidDataException("导入裁剪或新建图集的默认值无效。");
        NewAtlas.Validate();
    }
}

internal sealed class AtlasPreferences
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };
    private readonly string _path;
    private readonly string _libraryLayoutPath;

    public AtlasPreferences(string path)
    {
        _path = path;
        _libraryLayoutPath = Path.Combine(Path.GetDirectoryName(path)!, "library-split.txt");
        try
        {
            if (double.TryParse(File.ReadAllText(_libraryLayoutPath), CultureInfo.InvariantCulture, out var ratio) && ratio is > 0 and < 1)
                LibraryFolderRatio = ratio;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        try
        {
            if (JsonSerializer.Deserialize<AtlasDefaults>(File.ReadAllText(_path), JsonOptions) is { } defaults)
            {
                defaults.Validate();
                Current = defaults;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // Use the initial defaults if the preferences cannot be read.
        }
    }

    public AtlasDefaults Current { get; private set; } = AtlasDefaults.Initial;
    public double LibraryFolderRatio { get; private set; } = 1d / 3;

    public void SaveLibraryFolderRatio(double ratio)
    {
        if (ratio is not (> 0 and < 1))
            return;
        LibraryFolderRatio = ratio;
        try { WriteAtomic(_libraryLayoutPath, ratio.ToString("R", CultureInfo.InvariantCulture)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Save(AtlasDefaults defaults)
    {
        defaults.Validate();
        WriteAtomic(_path, JsonSerializer.Serialize(defaults, JsonOptions));
        Current = defaults;
    }

    private static void WriteAtomic(string path, string text)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
