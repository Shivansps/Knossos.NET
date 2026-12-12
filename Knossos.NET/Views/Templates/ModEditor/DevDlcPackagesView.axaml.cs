using Avalonia.Controls;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.ModEditor;

namespace Knossos.NET.Views.Templates.ModEditor;

public partial class DevDlcPackagesView : UserControl
{
    public DevDlcPackagesView()
    {
        InitializeComponent();
    }

    private void OnCompatibleTargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is DevDlcPackagesViewModel model && sender is ComboBox picker)
            model.TargetToAdd = picker.SelectedItem as DevDlcPackagesViewModel.TargetChoice;
    }

    private void OnTestTargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is DevDlcPackagesViewModel model &&
            sender is ComboBox { SelectedItem: DevDlcPackagesViewModel.TargetChoice target })
            model.ChooseTestTarget(target);
    }
}
