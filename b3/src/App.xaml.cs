using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace BehaviorTreeEditor;

public partial class App : Application
{
    internal Appearance Appearance { get; private set; } = null!;

    internal void InitializeAppearance(string settingsPath)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BehaviorTreeEditor;component/src/themes/Controls.xaml", UriKind.Relative)
        });
        Appearance = new Appearance(Resources, settingsPath);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--verify", var output, var example])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                Directory.CreateDirectory(output);
                InitializeAppearance(Path.Combine(output, "appearance", "theme.txt"));
                var expectedTrees = ProjectFormat.Decode(File.ReadAllText(example)).Trees.Count;
                var window = new MainWindow(example)
                {
                    Left = -16000, Top = 0, ShowActivated = false, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual
                };
                MainWindow = window;
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!window.IsLoaded || window.ActualWidth <= 0 || window.TreeList.Items.Count != expectedTrees)
                    throw new InvalidOperationException("The published editor did not load the sample project.");
                File.WriteAllText(Path.Combine(output, "verification-passed.txt"), "Published editor loaded the sample project.");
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
        InitializeAppearance(Path.Combine(settings, "BehaviorTreeEditor", "theme.txt"));
        MainWindow = new MainWindow(e.Args.FirstOrDefault());
        MainWindow.Show();
    }
}
