using System;
using PatChes.Models.Enums;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PatChes.Models.Dto;

public partial class TermDto:BaseDto
{
    
    [ObservableProperty]
    private string? _name;
    
    [ObservableProperty]
    private int _commentId;
    
    [ObservableProperty]
    private Comment? _comment;

    [ObservableProperty]
    private string? _commentUniqueId;
    
    [ObservableProperty]
    private int _codeListId;
    
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCodeList), nameof(HasCodeListTerminology))]
    private CodeList? _codeList;

    public bool HasCodeList => CodeList is { Id: > 0 };
    public bool HasCodeListTerminology => !string.IsNullOrWhiteSpace(CodeList?.Terminology);
    
    [ObservableProperty]
    private string? _codeListUniqueId;
    
    [ObservableProperty]
    private float _order;
    
    [ObservableProperty]
    private string? _code;
    
    [ObservableProperty]
    private string? _decodedValue;
    
    
    [ObservableProperty] 
    private bool _isNameDuplicate;
    
    [ObservableProperty] 
    private bool _decodedValueConsistent = true;

    [ObservableProperty] private string _uuid;

    public TermDto()
    {
        Uuid = Guid.NewGuid().ToString();
    }


}