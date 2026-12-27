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
    }

    private void OnArchivePasswordChanged(object sender, RoutedEventArgs e) => _vm.NewPassword = ArchivePasswordBox.Password;
}
