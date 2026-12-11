using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Linq;
using AsyncNavigation.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PatChes.Controls.TableView;
using PatChes.Models;
using PatChes.ViewModels;
using FilterColumn = PatChes.Controls.TableView.TableViewColumn;
using RecordTable = PatChes.Controls.TableView.TableView;
using TableViewColumn = Avalonia.Controls.TableViewColumn;

namespace PatChes.Views;

public partial class XptValidationView : UserControl, IView
{
    public static IDataTemplate RecordTableTemplate { get; } =
        new FuncDataTemplate<IReadOnlyList<XptValidationCell>>(BuildRecordTable);

    private static readonly IDataTemplate RelatedRecordHeaderTemplate =
        new FuncDataTemplate<string>((title, _) => new TableViewHeader(title, highlighted: true));

    private readonly FilterColumn _explanationColumn;
    private XptValidationViewModel? _subscribedViewModel;
    private Window? _detailWindow;

    public XptValidationView()
    {
        InitializeComponent();

        IssuesTable.ResetFiltersOnSourceChange = true;
        AddSummaryColumn(UiTextKey.XptValidationSource, 118, row => row.Key.Source);
        AddSummaryColumn(UiTextKey.XptValidationSourceKind, 92, row => row.SourceKind);
        AddSummaryColumn(UiTextKey.XptValidationRule, 86, row => row.Key.RuleId);
        AddSummaryColumn(UiTextKey.XptValidationMessage, 300, row => row.Key.Message, "SummaryMessageTemplate");
        AddSummaryColumn(UiTextKey.XptValidationSeverity, 104, row => row.Key.Severity.ToString(), "SummarySeverityTemplate");
        AddSummaryColumn(UiTextKey.XptValidationSummaryFound, 96, row => row.Found.ToString("N0", CultureInfo.CurrentCulture), "SummaryFoundTemplate");
        _explanationColumn = AddSummaryColumn(UiTextKey.XptValidationExplanation, 220, row => row.SavedExplanation, "SummaryExplanationTemplate");

        FindingsTable.FreezeLastColumn = true;
        FindingsTable.ResetFiltersOnSourceChange = true;
        AddFindingColumn(UiTextKey.XptValidationSource, 132, finding => finding.Source);
        AddFindingColumn(UiTextKey.XptValidationSourceKind, 85, finding => finding.SourceKind);
        AddFindingColumn(UiTextKey.XptValidationRule, 92, finding => finding.RuleId);
        FindingsTable.Columns.Add(FilterColumn.Create<XptValidationFinding>(UiTextKey.XptValidationSeverity, 104,
            finding => finding.Severity.ToString(), (IDataTemplate)Resources["SeverityTemplate"]!));
        AddFindingColumn(UiTextKey.XptValidationMessage, 260, finding => finding.DisplayMessage);
        AddFindingColumn(UiTextKey.XptValidationRecordNumber, 148, finding => finding.PhysicalRecordNumber?.ToString());
        AddFindingColumn(UiTextKey.XptValidationRelatedVariables, 152,
            finding => finding.PhysicalRecordNumber is not null ? finding.VariableNames : null);
        AddFindingColumn(UiTextKey.XptValidationValues, 220, finding => finding.ContextValues);
        FindingsTable.Columns.Add(new TableViewColumn
        {
            Width = new GridLength(120),
            Header = UiTextKey.Actions,
            CellTemplate = (IDataTemplate)Resources["ViewDetailTemplate"]!
        });
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
            SubscribeToExplanationSaves(DataContext as XptValidationViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SubscribeToExplanationSaves(DataContext as XptValidationViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SubscribeToExplanationSaves(null);
        _detailWindow?.Close();
        base.OnDetachedFromVisualTree(e);
    }

    private void SubscribeToExplanationSaves(XptValidationViewModel? viewModel)
    {
        if (ReferenceEquals(_subscribedViewModel, viewModel))
            return;
        if (_subscribedViewModel is not null)
            _subscribedViewModel.ExplanationSaved -= RefreshExplanationFilter;
        _subscribedViewModel = viewModel;
        if (viewModel is not null)
            viewModel.ExplanationSaved += RefreshExplanationFilter;
    }

    private void RefreshExplanationFilter() => IssuesTable.RefreshFilterValues(_explanationColumn);

    private void OpenDetail(object? sender, RoutedEventArgs e)
    {
        if (_detailWindow is not null || sender is not Control { DataContext: XptValidationFinding finding } ||
            DataContext is not XptValidationViewModel vm || TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner ||
            !vm.TryOpenDetails(finding))
            return;

        var dialog = new Window
        {
            Title = UiText.Get(UiTextKey.XptValidationDetails),
            Background = ThemeBrushes.Surface,
            Width = Math.Clamp(owner.ClientSize.Width - 100, 320, 920),
            Height = Math.Clamp(owner.ClientSize.Height - 100, 220, 560),
            MinWidth = 320,
            MinHeight = 220,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = vm,
            ContentTemplate = (IDataTemplate)Resources["FindingDetailsTemplate"]!
        };
        _detailWindow = dialog;
        vm.PropertyChanged += CloseOnContextChange;
        dialog.Closed += (_, _) => ReleaseDetails();
        try
        {
            _ = dialog.ShowDialog(owner);
        }
        catch (InvalidOperationException)
        {
            ReleaseDetails();
            dialog.Close();
        }

        void CloseOnContextChange(object? model, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(XptValidationViewModel.DetailFinding) && vm.DetailFinding is null)
                dialog.Close();
        }

        void ReleaseDetails()
        {
            if (!ReferenceEquals(_detailWindow, dialog))
                return;
            vm.PropertyChanged -= CloseOnContextChange;
            _detailWindow = null;
            dialog.Content = null;
            vm.CloseDetails();
        }
    }

    private void CloseDetail(object? sender, RoutedEventArgs e) => _detailWindow?.Close();

    private FilterColumn AddSummaryColumn(UiTextKey label, double width, Func<XptValidationSummaryRow, string?> value,
        string? template = null)
    {
        var column = FilterColumn.Create(label, width, value, template is null ? null : (IDataTemplate)Resources[template]!);
        IssuesTable.Columns.Add(column);
        return column;
    }

    private void AddFindingColumn(UiTextKey title, double width, Func<XptValidationFinding, string?> cellText) =>
        FindingsTable.Columns.Add(FilterColumn.Create(title, width, cellText));

    private static Control? BuildRecordTable(IReadOnlyList<XptValidationCell>? cells, INameScope _)
    {
        if (cells is not { Count: > 0 })
            return null;

        var table = new RecordTable { SourceItems = new[] { cells } };
        // The preview has just one row; let the normal row fill show through when selected.
        var relatedCellTheme = new ControlTheme
        {
            TargetType = typeof(TableViewCell),
            BasedOn = RecordTable.DefaultCellTheme,
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, table.GetObservable(RecordTable.SelectedIndexProperty)
                    .Select<int, IBrush>(index => index < 0 ? ThemeBrushes.InfoFill : Brushes.Transparent).ToBinding())
            }
        };
        for (var index = 0; index < cells.Count; index++)
        {
            var columnIndex = index;
            var isRelated = cells[index].IsRelated;
            table.Columns.Add(new TableViewColumn
            {
                Width = new GridLength(180),
                Header = cells[index].Variable,
                HeaderTemplate = isRelated ? RelatedRecordHeaderTemplate : null,
                CellTheme = isRelated ? relatedCellTheme : null,
                CellTemplate = new FuncDataTemplate<IReadOnlyList<XptValidationCell>>((row, _) => new SelectableTextBlock
                {
                    Text = row?[columnIndex].Value,
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = isRelated ? FontWeight.SemiBold : FontWeight.Normal,
                })
            });
        }
        return table;
    }
}
