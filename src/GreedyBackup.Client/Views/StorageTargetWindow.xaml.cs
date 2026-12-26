using System.Windows;
using GreedyBackup.Client.ViewModels;

namespace GreedyBackup.Client.Views;

public partial class StorageTargetWindow : Window
{
    private readonly StorageTargetViewModel _vm;

    public StorageTargetWindow(StorageTargetViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.RequestClose += result => DialogResult = result;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => _vm.Password = PasswordBox.Password;
}
