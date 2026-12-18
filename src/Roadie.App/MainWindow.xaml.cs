using System.ComponentModel;
using System.Windows;
using Roadie.App.Services;
using Roadie.App.ViewModels;

namespace Roadie.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _started;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        vm.MinimizeRequested += () => WindowState = WindowState.Minimized;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_started) return;
        _started = true;
        try
        {
            await _vm.StartAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha na inicialização");
            _vm.Notices.Show("Falha na inicialização: " + ex.Message, NoticeKind.Error);
        }
    }

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Arrastar arquivos ou pastas para a janela importa (seção 7.4).</summary>
    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) _vm.Installs.Import(paths);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var active = _vm.Installs.ActiveCount;
        if (active > 0 && !Ui.Confirm(
                $"{active} instalação(ões) em andamento. Fechar mesmo assim?\n\nConversões são retomadas na próxima abertura; downloads interrompidos precisam ser baixados de novo.",
                "Fechar o Roadie"))
            e.Cancel = true;
        base.OnClosing(e);
    }
}
