using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VitraPdf.App.Views;

public sealed partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    public event EventHandler? OpenRequested;

    private void OnOpen(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);
}
