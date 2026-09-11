using System.Collections.Generic;
using PatChes.Models.Enums;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PatChes.Models.Dto;

public partial class CodeListDto:BaseDto
{
    
    [ObservableProperty] private string? _uniqueId;
    
    [ObservableProperty] private string? _codeListRef;
    
    [ObservableProperty] private string? _name;
    
    [ObservableProperty] private string? _code;
    
    [ObservableProperty] private string? _type;
    
    [ObservableProperty] private string? _terminology;
    
    [ObservableProperty] private int _commentId;
    
    [ObservableProperty] private Comment? _comment;
    
    [ObservableProperty] private string? _commentUniqueId;
    
    [ObservableProperty] private string? _developerNotes;
    
    [ObservableProperty] private List<Term>? _terms;
    
    [ObservableProperty] private bool _isUniqueIdDuplicate;
    
    [ObservableProperty] private bool _isNameDuplicate;
    
    [ObservableProperty] private bool _commentExist;

    [ObservableProperty] private bool _isReferenced;

    partial void OnCommentChanged(Comment? value)
    {
        CommentExist = value!=null;
    }



    
}