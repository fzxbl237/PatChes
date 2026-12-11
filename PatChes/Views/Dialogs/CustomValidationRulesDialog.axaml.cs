using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class CustomValidationRulesDialog : UserControl
{
    public CustomValidationRulesDialog()
    {
        InitializeComponent();
    }

    private void OnRuleCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<CheckBox>() is not null)
            return;

        if (sender is Control { DataContext: CustomRuleListItem item } &&
            DataContext is CustomValidationRulesViewModel vm)
        {
            vm.SelectedRule = item;
        }
    }
}
