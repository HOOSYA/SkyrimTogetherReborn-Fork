using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SkyrimTogetherLauncher.Services.Fomod;

namespace SkyrimTogetherLauncher;

/// <summary>
/// Walks the user through a FOMOD package's install steps. Only constructed when the package
/// has at least one real choice (see <see cref="FomodPackage.HasAnyRealChoice"/>) - steps and
/// groups that don't need a decision are skipped while navigating but still contribute their
/// default selection to the final result.
/// </summary>
public partial class FomodInstallWindow : Window
{
    private readonly FomodPackage _package;
    private readonly Dictionary<FomodGroup, HashSet<FomodPlugin>> _selections = new();
    private int _currentStepIndex;

    public List<FomodPlugin> SelectedPlugins { get; private set; } = new();

    public FomodInstallWindow(FomodPackage package)
    {
        InitializeComponent();
        _package = package;
        ModuleNameText.Text = string.IsNullOrWhiteSpace(package.ModuleName) ? "Установка мода" : package.ModuleName;

        foreach (var step in package.InstallSteps)
        {
            foreach (var group in step.Groups)
                _selections[group] = new HashSet<FomodPlugin>(FomodSelectionDefaults.GetDefaultSelection(group));
        }

        SkipNonChoiceStepsForward();
        RenderCurrentStep();
    }

    private void SkipNonChoiceStepsForward()
    {
        while (_currentStepIndex < _package.InstallSteps.Count && !_package.InstallSteps[_currentStepIndex].HasRealChoice)
            _currentStepIndex++;
    }

    private bool HasPreviousChoiceStep() =>
        Enumerable.Range(0, _currentStepIndex).Any(i => _package.InstallSteps[i].HasRealChoice);

    private bool IsLastChoiceStep() =>
        !Enumerable.Range(_currentStepIndex + 1, Math.Max(0, _package.InstallSteps.Count - _currentStepIndex - 1))
            .Any(i => _package.InstallSteps[i].HasRealChoice);

    private void RenderCurrentStep()
    {
        var step = _package.InstallSteps[_currentStepIndex];
        StepNameText.Text = step.Name;
        StepPanel.Children.Clear();
        DescriptionText.Text = string.Empty;

        var textBrush = (Brush)FindResource("TextBrush");
        var mutedTextStyle = (Style)FindResource("MutedText");

        foreach (var group in step.Groups)
        {
            if (!group.HasRealChoice)
                continue; // still applied via its seeded default, just nothing to ask about

            StepPanel.Children.Add(new TextBlock
            {
                Text = group.Name,
                Style = mutedTextStyle,
                Margin = new Thickness(0, 10, 0, 4),
            });

            var singleChoice = group.SelectionMode is FomodGroupSelectionMode.SelectExactlyOne or FomodGroupSelectionMode.SelectAtMostOne;
            var currentSelection = _selections[group];
            var radioGroupName = "fomod_group_" + _currentStepIndex + "_" + StepPanel.Children.Count;

            foreach (var plugin in group.Plugins.Where(p => p.Type != FomodPluginType.NotUsable))
            {
                ToggleButton control = singleChoice ? new RadioButton { GroupName = radioGroupName } : new CheckBox();
                control.Content = plugin.Name;
                control.Foreground = textBrush;
                control.Margin = new Thickness(4, 2, 0, 2);
                control.IsChecked = currentSelection.Contains(plugin);
                control.IsEnabled = plugin.Type != FomodPluginType.Required;

                control.Checked += (_, _) => OnPluginToggled(group, plugin, isChecked: true, singleChoice);
                control.Unchecked += (_, _) => OnPluginToggled(group, plugin, isChecked: false, singleChoice);
                control.GotFocus += (_, _) => DescriptionText.Text = plugin.Description;
                control.MouseEnter += (_, _) => DescriptionText.Text = plugin.Description;

                StepPanel.Children.Add(control);
            }
        }

        BackButton.IsEnabled = HasPreviousChoiceStep();
        NextButton.Content = IsLastChoiceStep() ? "Установить" : "Далее";
    }

    private void OnPluginToggled(FomodGroup group, FomodPlugin plugin, bool isChecked, bool singleChoice)
    {
        var set = _selections[group];
        if (isChecked)
        {
            if (singleChoice)
                set.Clear();
            set.Add(plugin);
        }
        else
        {
            set.Remove(plugin);
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (IsLastChoiceStep())
        {
            FinishInstall();
            return;
        }

        _currentStepIndex++;
        SkipNonChoiceStepsForward();
        RenderCurrentStep();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        _currentStepIndex--;
        while (_currentStepIndex > 0 && !_package.InstallSteps[_currentStepIndex].HasRealChoice)
            _currentStepIndex--;
        RenderCurrentStep();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void FinishInstall()
    {
        SelectedPlugins = _selections.Values.SelectMany(s => s).Distinct().ToList();
        DialogResult = true;
        Close();
    }
}
