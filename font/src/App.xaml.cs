using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ArtFont;

public partial class App : Application
{
    internal Appearance Appearance { get; private set; } = null!;
    internal string LibraryLayoutPath { get; private set; } = "";

    internal void InitializeAppearance(string settingsPath)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/ArtFont;component/src/themes/Controls.xaml", UriKind.Relative)
        });
        Appearance = new Appearance(Resources, settingsPath);
        LibraryLayoutPath = Path.Combine(Path.GetDirectoryName(settingsPath)!, "library-split.txt");
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--verify", var output])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                Directory.CreateDirectory(output);
                InitializeAppearance(Path.Combine(output, "appearance", "theme.txt"));
                var verificationEditor = new MainWindow
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -16000, Top = 0
                };
                MainWindow = verificationEditor;
                verificationEditor.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!MainWindow.IsLoaded || MainWindow.ActualWidth <= 0 || MainWindow.Icon is null)
                    throw new InvalidOperationException("The published editor window did not load.");
                if (verificationEditor.FindName("FontsList") is not ListBox { Items.Count: 0 })
                    throw new InvalidOperationException("A new project must open without a font.");
                var pixels = new byte[4 * 4 * 4];
                pixels[3] = pixels[^1] = 255;
                var bitmap = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 16);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var png = new MemoryStream();
                encoder.Save(png);
                var project = new FontProject();
                var source = SourceImage.Read(new ImageEntry(Guid.NewGuid(), "verify.png"), png.ToArray());
                project.Images.Add(source);
                var first = new FontFace(Guid.NewGuid()) { Settings = new FontSettings(Effects: new FontEffects(Bold: new BoldEffect(true))) };
                first.Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, new Crop(0, 0, 1, 1), 'A'));
                var second = new FontFace(Guid.NewGuid()) { Settings = new FontSettings("Second") };
                second.Glyphs.Add(new Glyph(Guid.NewGuid(), source.Entry.Id, new Crop(3, 3, 1, 1), 'A'));
                project.Fonts.AddRange([first, second]);
                verificationEditor.SwitchDocument(project, null);
                if (verificationEditor.FindName("FontsList") is not ListBox { Items.Count: 2 })
                    throw new InvalidOperationException("The published editor did not list both fonts.");
                if (verificationEditor.FindName("SingleButton") is not RadioButton { IsChecked: true } ||
                    verificationEditor.FindName("GenerateGlyphs") is not Button { IsEnabled: true })
                    throw new InvalidOperationException("The source did not open with a valid single-glyph preview.");
                await verificationEditor.EnterGridAsync();
                if (verificationEditor.FindName("GridButton") is not RadioButton { IsChecked: true } ||
                    verificationEditor.FindName("GridCols") is not TextBox { Text: "2" } ||
                    verificationEditor.FindName("GridRows") is not TextBox { Text: "2" })
                    throw new InvalidOperationException("Grid slicing did not estimate the expected rows and columns.");
                await verificationEditor.DetectSmartAsync();
                if (verificationEditor.FindName("SmartButton") is not RadioButton { IsChecked: true } ||
                    verificationEditor.FindName("SmartSlices") is not ListBox { Items.Count: 2 } || verificationEditor.OwnedWindows.Count != 0)
                    throw new InvalidOperationException("Inline slicing did not display the detected regions.");
                foreach (var catalog in BuiltinTypeface.All)
                {
                    var characters = catalog.Name.StartsWith("Noto", StringComparison.Ordinal) ? "中Ag " : "AZ09";
                    if (!catalog.ReadLicense().Contains("Open Font License", StringComparison.OrdinalIgnoreCase) || catalog.Load().Copyrights.Count == 0)
                        throw new InvalidOperationException($"The built-in {catalog.Name} license or copyright is missing.");
                    var generated = await BuiltinFontGenerator.GenerateAsync(catalog, BuiltinFontGenerator.DefaultSize, characters);
                    project.Fonts.Add(generated.Font);
                    project.Images.Add(generated.Image);
                    if (generated.Font.Glyphs.Count != characters.Length)
                        throw new InvalidOperationException($"The built-in {catalog.Name} did not generate the expected glyphs.");
                }
                var fonts = project.Fonts.Select(font => font.Snapshot()).ToArray();
                var images = project.Images.ToDictionary(image => image.Entry.Id);
                var plan = await Task.Run(() => FontExports.Prepare(fonts, images, Path.Combine(output, "fonts"), null));
                var exported = await Task.Run(() => FontExports.Write(plan.Jobs));
                if (exported.Completed.Length != BuiltinTypeface.All.Count + 2 || exported.Failed.Length > 0)
                    throw new InvalidOperationException("The published editor failed to export the editor and built-in font samples.");
                File.WriteAllText(Path.Combine(output, "artfont-verification-passed.txt"), "Published ArtFont editor, inline cutting, built-in fonts and Cocos exports verified.");
                Shutdown(0);
            }
            catch (Exception error)
            {
                if (Directory.Exists(output))
                    File.WriteAllText(Path.Combine(output, "verification-error.txt"), error.ToString());
                Shutdown(1);
            }
            return;
        }

        var settings = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        InitializeAppearance(Path.Combine(settings, "ArtFont", "theme.txt"));
        MainWindow = new MainWindow();
        if (e.Args is [var path] && MainWindow is MainWindow editor)
            editor.Loaded += (_, _) => editor.OpenProjectPath(path);
        MainWindow.Show();
    }
}
