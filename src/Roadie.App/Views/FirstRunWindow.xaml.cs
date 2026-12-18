using System.Windows;
using System.Windows.Controls;
using Roadie.App.ViewModels;
using Roadie.Core.Settings;

namespace Roadie.App.Views;

public partial class FirstRunWindow : Window
{
    private readonly FirstRunViewModel _vm;

    public FirstRunWindow(FirstRunViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        // Em uma janela modal, definir DialogResult já a fecha.
        vm.Completed += () => DialogResult = true;
    }

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: InstallMode mode }) _vm.InstallMode = mode;
    }

    private void OnModeLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: InstallMode mode } radio) radio.IsChecked = mode == _vm.InstallMode;
    }
}
