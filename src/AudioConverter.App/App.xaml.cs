using System.Reflection;
using System.Windows;
using AudioConverter.Core.Conversion;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Media;
using AudioConverter.Core.Presentation;
using AudioConverter.Core.Processes;

namespace AudioConverter.App;

public partial class App : Application
{
    private IAppLog _log = NullLog.Instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = AppPaths.ForCurrentUser();
        _log = new FileLog(paths.LogFile);
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        _log.Info($"Audio Converter {version} starting from '{AppContext.BaseDirectory}'.");

        DispatcherUnhandledException += (_, args) =>
        {
            _log.Error("Unhandled exception on the UI thread.", args.Exception);
            MessageBox.Show(
                $"Audio Converter ran into an unexpected problem and recovered. Details were written to the log:\n{_log.LogFilePath}",
                "Audio Converter",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _log.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };

        var tools = FfmpegTools.FromApplicationDirectory();
        var runner = new ProcessRunner();
        var viewModel = new MainViewModel(
            new MediaInspector(tools, runner, _log),
            new ConversionEngine(tools, runner, _log),
            new FfmpegCapabilityProvider(tools, runner, _log),
            new ShellService(),
            new JsonSettingsStore(paths.SettingsFile, _log),
            _log);

        var window = new MainWindow(viewModel, e.Args.FirstOrDefault());
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _log.Info("Audio Converter exiting.");
        base.OnExit(e);
    }
}
