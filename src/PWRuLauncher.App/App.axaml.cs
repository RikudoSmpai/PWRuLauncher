using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace PWRuLauncher
{
    public partial class App : Application
    {
        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var window = new MainWindow();
                desktop.MainWindow = window;
                desktop.Exit += (_, e) => { if (window.Drawn) Program.Worked(); Program.Quit(e.ApplicationExitCode); };
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
