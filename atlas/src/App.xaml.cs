using System.IO;
using System.Windows;

namespace AtlasEditor;

public partial class App : Application
{
    internal Appearance Appearance { get; private set; } = null!;
    internal AtlasPreferences Preferences { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 2 && e.Args[0] == "--verify")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                Appearance = new Appearance(Resources, Path.Combine(e.Args[1], "appearance", "theme.txt"));
                Preferences = new AtlasPreferences(Path.Combine(e.Args[1], "preferences", "defaults.json"));
                Verification.Run(e.Args[1]);
                var window = new MainWindow(null)
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -16000, Top = 0
                };
                window.Show();
                await window.VerifyWorkflowAsync(e.Args[1]);
                Shutdown(0);
            }
            catch (Exception error)
            {
                if (Directory.Exists(e.Args[1]))
                    File.WriteAllText(Path.Combine(e.Args[1], "verification-error.txt"), error.ToString());
                Shutdown(1);
            }
            return;
        }
        var settingsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AtlasEditor");
        Appearance = new Appearance(Resources, Path.Combine(settingsDirectory, "theme.txt"));
        Preferences = new AtlasPreferences(Path.Combine(settingsDirectory, "defaults.json"));
        MainWindow = new MainWindow(e.Args.FirstOrDefault());
        MainWindow.Show();
    }
}
