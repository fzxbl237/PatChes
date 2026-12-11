using System;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using AtomUI.Controls;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public static class MergeTermGridFields
{
    public static DataGridFieldId Order { get; } = new("order");
    public static DataGridFieldId Name { get; } = new("name");
    public static DataGridFieldId Code { get; } = new("code");
    public static DataGridFieldId DecodedValue { get; } = new("decodedValue");
}

public partial class MergeCodeListsViewModel : DialogViewModelBase
{
    
    [ObservableProperty]
    private string? _uniqueId;

    [ObservableProperty]
    private string? _name;

    [ObservableProperty]
    private string? _code;

    [ObservableProperty]
    private AvaloniaList<Term> _terms = [];

    [ObservableProperty]
    private IDataGridSource? _dataGridSource;

    [ObservableProperty]
    private DataGridQuery _query = DataGridQuery.Empty;

    private static readonly DataGridLocalSourceDescriptor<Term> DataGridSourceDescriptor =
        DataGridLocalSourceDescriptor.For<Term>(static term => DataGridRowKey.FromInt64(term.Id))
            .Field(MergeTermGridFields.Order, static term => (double)term.Order)
            .Field(MergeTermGridFields.Name, static term => term.Name ?? string.Empty, StringComparer.Ordinal)
            .Field(MergeTermGridFields.Code, static term => term.Code ?? string.Empty, StringComparer.Ordinal)
            .Field(MergeTermGridFields.DecodedValue, static term => term.DecodedValue ?? string.Empty, StringComparer.Ordinal);

    private CodeListDto? _retainedCodeList;

    public MergeCodeListsViewModel()
    {
        DataGridSource = DataGridLocalSource.Create(Terms, DataGridSourceDescriptor);
    }

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.MergeCodeListsTitle));
        if (!parameters.TryGetValue<List<CodeListDto>>("CodeLists", out var codeLists) || codeLists.Count == 0)
            return;

        _retainedCodeList = codeLists[0];
        UniqueId = _retainedCodeList.UniqueId;
        Name = _retainedCodeList.Name;
        Code = _retainedCodeList.Code;

        Terms.Clear();
        Terms.AddRange(codeLists
            .SelectMany(o => o.Terms ?? [])
            .GroupBy(o => (o.Name, o.Code, o.DecodedValue))
            .Select((group, index) =>
            {
                var term = group.First();
                term.Order = index + 1;
                return term;
            }));
    }

    [RelayCommand]
    private void Confirm()
    {
        if (_retainedCodeList == null)
            return;

        var mergedCodeList = new CodeListDto
        {
            Id = _retainedCodeList.Id,
            UniqueId = UniqueId,
            Name = Name,
            Code = _retainedCodeList.Code,
            Type = _retainedCodeList.Type,
            Terminology = _retainedCodeList.Terminology,
            CommentId = _retainedCodeList.CommentId,
            Comment = _retainedCodeList.Comment,
            CommentUniqueId = _retainedCodeList.CommentUniqueId,
            DeveloperNotes = _retainedCodeList.DeveloperNotes,
            Terms = Terms.ToList(),
            CdiscDataType = _retainedCodeList.CdiscDataType,
            ProjectId = _retainedCodeList.ProjectId
        };

        Close( new DialogHostResult
        {
            Result = DialogButtonResult.OK,
            Parameters = new DialogParameters { { "MergedCodeList", mergedCodeList } }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close( new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
