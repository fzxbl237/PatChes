using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Controls;
using PatChes.Models.Enums;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PatChes.Models.Dto;

public partial class DatasetDto:BaseDto
{
    
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGenerateSupp))]
    private string? _name;

    public bool CanGenerateSupp => !string.IsNullOrWhiteSpace(Name) && Name.Length == 2 && Name.All(char.IsLetter);
    
    [ObservableProperty] private string? _label;
    
    [ObservableProperty] private string? _class;  
    
    [ObservableProperty] private string? _subClass;
    
    [ObservableProperty] private string? _structure;
    
    [ObservableProperty] private string? _keyVariables;

    [ObservableProperty] private string? _standard;
    
    [ObservableProperty] private string? _hasNoData;
    
    [ObservableProperty] private string? _repeating;
    
    [ObservableProperty] private string? _referenceData;
    
    [ObservableProperty] private int _commentId;
    
    [ObservableProperty] private Comment? _comment;
    
    [ObservableProperty] private string? _commentUniqueId;
    
    [ObservableProperty] private string? _developerNotes;
    
    [ObservableProperty] private bool _isDuplicate;

    

    public Language Language { get; set; }
    
    public bool IsTemplate {get;set;}
    
    
}