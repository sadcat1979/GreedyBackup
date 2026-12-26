using System.Windows;
using GreedyBackup.Client.ViewModels;

namespace GreedyBackup.Client.Views;

public partial class RestoreWindow : Window
{
    private readonly RestoreViewModel _vm;

    public RestoreWindow(RestoreViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += async (_, _) => await _vm.LoadAsync();
        Closing += (_, _) => _vm.StopPolling();
    }
}
