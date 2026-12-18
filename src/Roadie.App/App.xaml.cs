using System.Windows;
using System.Windows.Threading;
using Roadie.App.Services;
using Roadie.App.ViewModels;
using Roadie.App.Views;
using Roadie.Core;
using Serilog;

namespace Roadie.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private AppServices? _services;
    private WatchFolderService? _watch;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ROADIE_DATA_DIR: pasta de dados alternativa (cópia portátil, testes); o padrão é %LOCALAPPDATA%\Roadie.
        var dataDir = Environment.GetEnvironmentVariable("ROADIE_DATA_DIR");
        var paths = new AppPaths(string.IsNullOrWhiteSpace(dataDir) ? null : Path.GetFullPath(dataDir));

        // Uma instância por pasta de dados (o banco e o staging não suportam dois processos).
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(paths.Root.ToUpperInvariant())))[..16];
        _singleInstance = new Mutex(true, @"Local\Roadie.App." + key, out bool first);
        if (!first)
        {
            MessageBox.Show("O Roadie já está aberto.", "Roadie", MessageBoxButton.OK, MessageBoxImage.Information);
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        try
        {
            paths.EnsureCreated();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Não foi possível criar a pasta de dados em {paths.Root}:\n{ex.Message}", "Roadie", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(Environment.GetEnvironmentVariable("ROADIE_LOG_DEBUG") == "1"
                ? Serilog.Events.LogEventLevel.Debug : Serilog.Events.LogEventLevel.Information)
            .WriteTo.File(Path.Combine(paths.Logs, "roadie-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
        Log.Information("Roadie {Version} iniciando", AppServices.Version);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Tarefa com erro não observado");
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Fatal(args.ExceptionObject as Exception, "Erro fatal");

        try
        {
            _services = AppServices.Create(paths);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Falha ao abrir o banco de dados");
            MessageBox.Show("Não foi possível abrir os dados do Roadie:\n" + ex.Message, "Roadie", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        ApplyTheme(_services.Settings.Current.Theme);

        string? firstRunMessage = null;
        var settings = _services.Settings.Current;
        if (!settings.FirstRunCompleted || string.IsNullOrWhiteSpace(settings.LibraryRoot))
        {
            var wizardVm = new FirstRunViewModel(_services);
            var wizard = new FirstRunWindow(wizardVm);
            if (wizard.ShowDialog() != true)
            {
                Shutdown();
                return;
            }
            firstRunMessage = wizardVm.ResultMessage;
        }

        _watch = new WatchFolderService();
        var notices = new NotificationCenter();
        var main = new MainViewModel(_services, notices, new DownloadRegistry(), _watch);
        var window = new MainWindow(main);
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
        if (firstRunMessage is not null) notices.Show(firstRunMessage, NoticeKind.Info);

        // "Abrir com" / arquivo solto no ícone: Roadie.exe <arquivo ou pasta>... importa.
        var toImport = e.Args.Where(a => File.Exists(a) || Directory.Exists(a)).ToList();
        if (toImport.Count > 0) main.Installs.Import(toImport);
    }

    /// <summary>Tema Fluent do WPF: Escuro (padrão), Claro ou igual ao Windows.</summary>
    public static void ApplyTheme(string? theme)
    {
        Current.ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "System" => ThemeMode.System,
            _ => ThemeMode.Dark,
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Erro não tratado na interface");
        MessageBox.Show("Ocorreu um erro inesperado:\n" + e.Exception.Message + "\n\nOs detalhes foram gravados no log.", "Roadie",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watch?.Dispose();
        if (_services is { } services)
        {
            // Fora da thread da interface: o Kestrel e os jobs param sem depender do Dispatcher.
            try
            {
                Task.Run(() => services.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Falha ao encerrar os serviços");
            }
        }
        Log.Information("Roadie encerrado");
        Log.CloseAndFlush();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
