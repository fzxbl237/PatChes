using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using PatChes.Controls.DataGrid;
using PatChes.Models.Enums;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PatChes.Models.Dto;

public partial class BaseDto:ObservableObject,INotifyDataErrorInfo
{
    [ObservableProperty] private int _id;
    [ObservableProperty] private bool _isSelected;
    
    public CdiscDataType CdiscDataType { get; set; }
    
    public int ProjectId { get; set; }
    
    public Dictionary<string, List<DataGridValidationResult>> Errors = new();
    
    //public Dictionary<string, List<string>> ErrorDictionary { get; set; } = new();
    
    public IEnumerable GetErrors(string? propertyName)
    {
        if (propertyName is { } && Errors.TryGetValue(propertyName, out var errorList))
        {
            return errorList;
        }

        return Array.Empty<object>();
    }

    public void RemoveError(string propertyName)
    {
        if (Errors.Remove(propertyName))
        {
            HasErrors = Errors.Count > 0;
            OnErrorsChanged(propertyName);
            return;
        }
        HasErrors = Errors.Count > 0;
    }
    
    public void ClearErrors()
    {
        var propertyNames = new List<string>(Errors.Keys);
        Errors.Clear();
        //ErrorDictionary.Clear();
        HasErrors = false;
        foreach (var propertyName in propertyNames)
        {
            OnErrorsChanged(propertyName);
        }
    }
    
    public void SetError(string propertyName, DataGridValidationResult? error)
    {
        if (error == null)
        {
            RemoveError(propertyName);
            return;
        }

        if (Errors.TryGetValue(propertyName, out var errorList))
        {
            errorList.Clear();
            errorList.Add(error);
        }
        else
        {
            Errors.Add(propertyName, [error]);
        }

        HasErrors = Errors.Count > 0;
        OnErrorsChanged(propertyName);
    }

    public void SetErrors(string propertyName, IReadOnlyList<DataGridValidationResult>? errors)
    {
        if (errors is null || errors.Count == 0)
        {
            RemoveError(propertyName);
            return;
        }

        if (Errors.TryGetValue(propertyName, out var errorList))
        {
            errorList.Clear();
            errorList.AddRange(errors);
        }
        else
        {
            Errors.Add(propertyName, [.. errors]);
        }

        HasErrors = Errors.Count > 0;
        OnErrorsChanged(propertyName);
    }
    
    public void SetErrorDictionary(Dictionary<string, List<DataGridValidationResult>> errorDictionary)
    {
        var updatedErrors = errorDictionary ?? new Dictionary<string, List<DataGridValidationResult>>();
        var changedProperties = Errors.Keys.Concat(updatedErrors.Keys).Distinct().ToList();

        Errors = updatedErrors;
        HasErrors = Errors.Count > 0;

        foreach (var propertyName in changedProperties)
        {
            OnErrorsChanged(propertyName);
        }
    }
    
    private void OnErrorsChanged(string propertyName)
    {
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
    }
    
    [ObservableProperty]
    private bool _hasErrors ;

    private bool _hasChanged;
    private bool _hasValidationDirty;

    internal int DirtyVersion { get; private set; }
    internal int ValidationDirtyVersion { get; private set; }

    public bool HasChanged
    {
        get => _hasChanged;
        set
        {
            if (value)
                DirtyVersion++;
            SetProperty(ref _hasChanged, value);
        }
    }

    internal bool HasValidationDirty
    {
        get => _hasValidationDirty;
        set
        {
            if (value)
                ValidationDirtyVersion++;
            _hasValidationDirty = value;
        }
    }
    
    //public bool HasErrors => _errors.Count > 0;
    
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
}
