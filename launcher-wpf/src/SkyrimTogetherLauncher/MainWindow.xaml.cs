using System.Windows;
using SkyrimTogetherLauncher.ViewModels;

namespace SkyrimTogetherLauncher;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }
}
