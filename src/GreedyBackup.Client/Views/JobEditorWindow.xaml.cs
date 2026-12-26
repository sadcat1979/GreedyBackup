using System.Windows;
using GreedyBackup.Client.ViewModels;

namespace GreedyBackup.Client.Views;

public partial class JobEditorWindow : Window
{
    private readonly JobEditorViewModel _vm;

    public JobEditorWindow(JobEditorViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.RequestClose += result => DialogResult = result;
        vm.ShowTargetDialog = OpenTargetDialog;
    }

    private bool OpenTargetDialog(StorageTargetViewModel vm)
    {
        var window = new StorageTargetWindow(vm) { Owner = this };
        return window.ShowDialog() == true;
    }

    private void OnArchivePasswordChanged(object sender, RoutedEventArgs e) => _vm.NewPassword = ArchivePasswordBox.Password;
}
