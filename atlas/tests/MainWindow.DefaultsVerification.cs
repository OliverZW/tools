using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

namespace AtlasEditor;

public partial class MainWindow
{
    private async Task VerifyDefaultsAsync(string directory, string workflow)
    {
        var settingsPath = Path.Combine(directory, "preferences", "defaults.json");
        var oldLibrary = _library;
        var oldPath = _path!;
        var custom = new AtlasDefaults(TrimMode.Auto, new PackSettings(777, 555, 4, 3, 2,
            PowerOfTwo: false, Square: true, Multiple: false, Rotate: false));
        Verify(_preferences.Current == AtlasDefaults.Initial && new AtlasPreferences(settingsPath).Current == AtlasDefaults.Initial,
            "missing preferences use the initial defaults");

        await UseDefaultsDialogAsync(async dialog =>
        {
            Verify(dialog.ImportTrimBox.SelectedIndex == 1 && dialog.MaxWidthBox.Text == "2048" && dialog.PotBox.IsChecked == false &&
                dialog.SquareBox.IsChecked == false && dialog.RotateBox.IsChecked == true && dialog.PotBox.IsEnabled &&
                dialog.SquareBox.IsEnabled,
                "the first defaults dialog uses the initial crop and atlas options");
            await CapturePreviewAsync(dialog, Path.Combine(workflow, "defaults-dark.png"));
            dialog.MaxWidthBox.Text = "3";
            dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(dialog.SaveError.Visibility == Visibility.Visible && dialog.SaveError.Text.Contains("8192") &&
                _preferences.Current == AtlasDefaults.Initial && !File.Exists(settingsPath),
                "invalid settings leave the dialog open and preserve the defaults");
            await CapturePreviewAsync(dialog, Path.Combine(workflow, "defaults-dark-invalid-125.png"), 120);

            dialog.ImportTrimBox.SelectedIndex = 0;
            dialog.MaxWidthBox.Text = "777";
            dialog.MaxHeightBox.Text = "555";
            dialog.GapBox.Text = "4";
            dialog.MarginBox.Text = "3";
            dialog.ExtrudeBox.Text = "2";
            dialog.PotBox.IsChecked = false;
            dialog.SquareBox.IsChecked = true;
            dialog.PagesBox.IsChecked = false;
            dialog.RotateBox.IsChecked = false;
            dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });

        Verify(_preferences.Current == custom && new AtlasPreferences(settingsPath).Current == custom && _library == oldLibrary && !Dirty,
            "saved settings reload from disk without changing the open project");
        var startup = new MainWindow(null);
        try { Verify(startup.ActiveFolder is null && !startup.Dirty, "saved defaults do not create an atlas at startup"); }
        finally { startup._allowClose = true; startup.Close(); }
        New_Click(this, new RoutedEventArgs());
        Verify(ActiveFolder is null && !Dirty, "a new project starts without an atlas");

        const int width = 364, height = 262;
        var bounds = new Area(59, 52, 90, 73);
        var originals = Path.Combine(workflow, "padded-sources");
        Directory.CreateDirectory(originals);
        string[] paths = [Path.Combine(originals, "first.png"), Path.Combine(originals, "second.png")];
        for (var index = 0; index < paths.Length; index++)
            WritePaddedSprite(paths[index], width, height, bounds, (byte)(100 + index));

        await ImportAsync([paths[0]]);
        Verify(_project is { Name: "atlas" } && _project.Settings == custom.NewAtlas &&
            _project.Sprites.Single() is { Trim: TrimMode.Auto } cropped && cropped.Bounds == bounds,
            "first file import creates an atlas using both saved preferences");
        CreateFolder("folder_import");
        Verify(_project.Settings == custom.NewAtlas, "new atlas folders inherit the complete default settings");
        await ImportAsync([originals]);
        Verify(_project.Sprites.Length == 2 && _project.Sprites.All(sprite => sprite.Trim == TrimMode.Auto),
            "directory import uses the selected default trim for each image");
        var withTrimmedSprites = _library;

        var appearance = ((App)Application.Current).Appearance;
        Verify(appearance.Select(Theme.Light), "light theme can be used in the defaults dialog");
        try
        {
            await UseDefaultsDialogAsync(async dialog =>
            {
                Verify(((SolidColorBrush)dialog.Background).Color == Color.FromRgb(241, 242, 248) &&
                    dialog.ImportTrimBox.SelectedIndex == 0 && dialog.SquareBox.IsChecked == true && dialog.RotateBox.IsChecked == false &&
                    dialog.PotBox.IsEnabled && dialog.SquareBox.IsEnabled,
                    "the themed defaults dialog reopens with saved options");
                await CapturePreviewAsync(dialog, Path.Combine(workflow, "defaults-light.png"));
                await CapturePreviewAsync(dialog, Path.Combine(workflow, "defaults-light-125.png"), 120);
                dialog.RestoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Verify(_preferences.Current == custom && dialog.ImportTrimBox.SelectedIndex == 1 && dialog.MaxWidthBox.Text == "2048" &&
                    dialog.PagesBox.IsChecked == true && dialog.PotBox.IsChecked == false && dialog.SquareBox.IsChecked == false &&
                    dialog.RotateBox.IsChecked == true,
                    "restoring defaults updates the draft before saving");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
        }
        finally { appearance.Select(Theme.Dark); }
        Verify(_preferences.Current == AtlasDefaults.Initial && new AtlasPreferences(settingsPath).Current == AtlasDefaults.Initial &&
            _library == withTrimmedSprites, "restored defaults persist and leave previously imported images and folders intact");
        var invalid = Path.Combine(directory, "preferences", "invalid.json");
        File.WriteAllText(invalid, """{"ImportTrim":0,"NewAtlas":{"MaxWidth":3}}""");
        Verify(new AtlasPreferences(invalid).Current == AtlasDefaults.Initial, "unusable config values fall back to the initial defaults");
        File.WriteAllText(invalid, "invalid JSON");
        Verify(new AtlasPreferences(invalid).Current == AtlasDefaults.Initial, "malformed config falls back to the initial defaults");
        File.WriteAllText(invalid, """{"ImportTrim":1,"NewAtlas":{"MaxWidth":777,"MaxHeight":555,"PowerOfTwo":true,"Square":true,"Compact":true}}""");
        var legacy = new AtlasPreferences(invalid).Current.NewAtlas;
        Verify(legacy.PowerOfTwo && legacy.Square && legacy.WidthLimit == 512 && legacy.HeightLimit == 512,
            "legacy defaults retain both stored shape options and floor non-power-of-two limits");

        CreateFolder("compact");
        Verify(_project.Settings.Rotate && RotateBox.IsChecked == true, "a new atlas allows rotation by default");
        await DropFilesAsync(paths, _activeFolderId);
        Verify(_project.Sprites.Length == 2 && _project.Sprites.All(sprite => sprite.Trim == TrimMode.None &&
            sprite.Bounds == new Area(0, 0, width, height)), "drop keeps the full transparent border after restoring defaults");
        await WaitForPreviewAsync();
        await VerifyCompactSettingAsync(workflow, bounds);

        var padded = Path.Combine(workflow, "padded.atlasproj");
        Verify(await SaveAsync(false, padded), "save the trim verification project");
        var reloaded = ProjectFiles.OpenLibrary(padded, default);
        Verify(reloaded.Folders.Single(folder => folder.Atlas.Name == "compact").Atlas.Settings.PowerOfTwo &&
            reloaded.Folders.Single(folder => folder.Atlas.Name == "folder_import").Atlas.Settings == custom.NewAtlas,
            "each folder remembers its dimension options in the project");
        await OpenPathAsync(oldPath);
        Verify(_library.Folders.Length == oldLibrary.Folders.Length &&
            _library.Folders.Zip(oldLibrary.Folders).All(pair => pair.First.Atlas.Settings == pair.Second.Atlas.Settings &&
            pair.First.Atlas.Sprites.Select(sprite => sprite.Trim).SequenceEqual(pair.Second.Atlas.Sprites.Select(sprite => sprite.Trim))),
            "reopened projects use their saved settings and trim modes");
    }

    private async Task VerifyCompactSettingAsync(string workflow, Area bounds)
    {
        var preview = DisplayedPages.Single();
        var edge = _project.Settings.Margin + _project.Settings.Extrude;
        var rects = preview.Sprites.Select(sprite => sprite.Footprint(sprite.Position!)).ToArray();
        Verify(preview.Sprites.All(sprite => sprite.Bounds == bounds) &&
            preview.Width == rects.Max(rect => rect.Right) + edge && preview.Height == rects.Max(rect => rect.Bottom) + edge,
            "the default compact preview uses the cropped bounds plus the configured page edge");
        var compact = Path.Combine(workflow, "compact-export");
        SetExportDirectoryForVerification(compact);
        await ExportAsync(_activeFolderId);
        var png = Path.Combine(compact, "compact_001.png");
        var texture = Pixels.Load(png);
        Verify(texture.PixelWidth == preview.Width && texture.PixelHeight == preview.Height && _pages.Single().Width == preview.Width &&
            _pages.Single().Height == preview.Height, "the single Cocos export matches the compact preview pixel dimensions");
        var frames = SourceFiles.Import([compact], null, default, imageTrim: TrimMode.None).Sprites;
        Verify(frames.Length == _project.Sprites.Length && frames.All(frame => frame.Trim == TrimMode.Manual && frame.Bounds == bounds &&
            Pixels.Read(frame.Image).SequenceEqual(Pixels.Read(_project.Sprites.Single(source => source.Name == frame.Name).Image))),
            "compact export preserves the original frame size, offset and image content");
        Verify(_project.Sprites.All(sprite => sprite.Trim == TrimMode.None), "packing preserves the selected import crop modes");
        var roundedWidth = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)preview.Width);
        var roundedHeight = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)preview.Height);
        var squareSize = Math.Max(preview.Width, preview.Height);
        var roundedSquare = Math.Max(roundedWidth, roundedHeight);
        foreach (var (pot, square, width, height) in new[]
                 { (false, false, preview.Width, preview.Height), (true, false, roundedWidth, roundedHeight),
                   (false, true, squareSize, squareSize), (true, true, roundedSquare, roundedSquare) })
        {
            PotBox.IsChecked = pot;
            SquareBox.IsChecked = square;
            var page = DisplayedPages.Single();
            Verify(PotBox.IsEnabled && SquareBox.IsEnabled && page.Width == width && page.Height == height &&
                page.Sprites.All(sprite => sprite.Bounds == bounds), "dimension controls update the already compact layout immediately");
            var destination = Path.Combine(workflow, $"shape-{pot}-{square}");
            SetExportDirectoryForVerification(destination);
            await ExportAsync(_activeFolderId);
            var image = Pixels.Load(Path.Combine(destination, "compact_001.png"));
            var metadata = XDocument.Load(Path.Combine(destination, "compact_001.plist")).Descendants("key")
                .Single(key => key.Value == "size").ElementsAfterSelf().First().Value;
            Verify(image.PixelWidth == width && image.PixelHeight == height && metadata == $"{{{width},{height}}}",
                "all combinations export the preview dimensions in PNG and PLIST");
        }

        var locked = _project.Sprites[0] with { Position = new Placement(1, 3, 3, Locked: true) };
        var manual = _project.Sprites[1] with { Trim = TrimMode.Manual, Manual = new Area(55, 48, 104, 82), Position = null };
        var packed = Packing.Pack(_project with { Sprites = [locked, manual] }, null, default);
        var packedFrames = Packing.GetPages(packed).SelectMany(page => page.Sprites).ToArray();
        Verify(packed.Sprites[0].Position is { Locked: false } && packedFrames[0].Bounds == bounds &&
            packedFrames[1].Bounds == manual.Manual && Packing.Validate(packed).Length == 0,
            "automatic packing clears legacy locks and respects manually selected crop bounds");
    }

    private async Task UseDefaultsDialogAsync(Func<DefaultsWindow, Task> verify)
    {
        var interact = Dispatcher.InvokeAsync(async () =>
        {
            var dialog = OwnedWindows.OfType<DefaultsWindow>().Single();
            try { await verify(dialog); }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        ((MenuItem)SettingsMenu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await interact.Task.Unwrap();
    }

    private static void WritePaddedSprite(string path, int width, int height, Area bounds, byte color)
    {
        var pixels = new byte[width * height * 4];
        for (var y = bounds.Y; y < bounds.Bottom; y++)
        {
            for (var x = bounds.X; x < bounds.Right; x++)
            {
                var offset = 4 * (y * width + x);
                pixels[offset] = color;
                pixels[offset + 3] = x == bounds.X ? (byte)1 : (byte)255;
            }
        }
        using var file = File.Create(path);
        Pixels.WritePng(Pixels.Bitmap(width, height, pixels), file);
    }
}
