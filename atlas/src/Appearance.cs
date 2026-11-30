using System.IO;
using System.Windows;

namespace AtlasEditor;

internal enum Theme
{
    Dark,
    Light
}

internal sealed class Appearance
{
    private readonly ResourceDictionary _resources;
    private readonly string _settingsPath;
    private ResourceDictionary? _palette;

    public Appearance(ResourceDictionary resources, string settingsPath)
    {
        _resources = resources;
        _settingsPath = settingsPath;
        Reload();
    }

    public Theme Current { get; private set; }
    public event Action? Changed;

    private void Reload()
    {
        var theme = Theme.Dark;
        try
        {
            if (File.ReadAllText(_settingsPath).Trim() == "light")
                theme = Theme.Light;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A missing or inaccessible preference uses the default theme.
        }
        Apply(theme);
    }

    public bool Select(Theme theme)
    {
        Apply(theme);
        var temporary = $"{_settingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            File.WriteAllText(temporary, theme == Theme.Light ? "light" : "dark");
            File.Move(temporary, _settingsPath, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private void Apply(Theme theme)
    {
        if (_palette is not null && Current == theme)
            return;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"/AtlasEditor;component/src/themes/{theme}.xaml", UriKind.Relative)
        };
        var dictionaries = _resources.MergedDictionaries;
        if (_palette is null)
            dictionaries.Add(palette);
        else
            dictionaries[dictionaries.IndexOf(_palette)] = palette;
        _palette = palette;
        Current = theme;
        Changed?.Invoke();
    }

    public static void RedrawOnChange(FrameworkElement surface)
    {
        var appearance = ((App)Application.Current).Appearance;
        surface.Loaded += (_, _) =>
        {
            appearance.Changed += surface.InvalidateVisual;
            surface.InvalidateVisual();
        };
        surface.Unloaded += (_, _) => appearance.Changed -= surface.InvalidateVisual;
    }
}
