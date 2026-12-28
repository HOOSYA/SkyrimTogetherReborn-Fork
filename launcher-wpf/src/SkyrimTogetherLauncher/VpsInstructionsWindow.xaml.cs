using System.Windows;
using SkyrimTogetherLauncher.Services;

namespace SkyrimTogetherLauncher;

public partial class VpsInstructionsWindow : Window
{
    private readonly string _script;

    public VpsInstructionsWindow(string homeIp, int port)
    {
        InitializeComponent();
        _script = VpsSetupGuide.BuildScript(homeIp, port);
        ScriptText.Text = _script;
        InstructionsText.Text = VpsSetupGuide.Instructions;
    }

    private void OnCopyScriptClick(object sender, RoutedEventArgs e) =>
        Clipboard.SetText(_script);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
