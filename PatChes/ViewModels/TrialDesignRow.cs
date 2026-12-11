using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Controls.DataGrid;
using PatChes.Services;

namespace PatChes.ViewModels;

public partial class TrialDesignRow : ObservableObject, INotifyDataErrorInfo
{
    private readonly TrialDesignCatalog _catalog;
    private readonly Dictionary<string, string> _values;
    private Dictionary<string, List<DataGridValidationResult>> _errors = new(StringComparer.Ordinal);
    private bool _refreshing;
    private bool? _preferList;
    private bool _hasErrors;
    private bool _hasWarnings;

    public bool HasErrors
    {
        get => _hasErrors;
        private set => SetProperty(ref _hasErrors, value);
    }

    public bool HasWarnings
    {
        get => _hasWarnings;
        private set => SetProperty(ref _hasWarnings, value);
    }

    public bool HasIssues => HasErrors || HasWarnings;
    public IReadOnlyDictionary<string, List<DataGridValidationResult>> Errors => _errors;
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public IEnumerable GetErrors(string? propertyName)
    {
        if (propertyName is { } && _errors.TryGetValue(propertyName, out var errorList))
            return errorList;

        return Array.Empty<object>();
    }

    public void SetErrorDictionary(Dictionary<string, List<DataGridValidationResult>>? errorDictionary, bool notify = true)
    {
        var updatedErrors = errorDictionary ?? new Dictionary<string, List<DataGridValidationResult>>(StringComparer.Ordinal);
        List<string>? changedProperties = null;
        if (notify)
        {
            changedProperties = new List<string>();
            foreach (var key in _errors.Keys)
            {
                if (!updatedErrors.TryGetValue(key, out var next) || !ValidationListsEqual(_errors[key], next))
                    changedProperties.Add(key);
            }

            foreach (var key in updatedErrors.Keys)
            {
                if (!_errors.ContainsKey(key))
                    changedProperties.Add(key);
            }
        }

        var hasError = false;
        var hasWarning = false;
        foreach (var list in updatedErrors.Values)
        {
            foreach (var item in list)
            {
                if (item.Severity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid)
                    hasError = true;
                else if (item.Severity is DataGridValidationSeverity.Warning or DataGridValidationSeverity.Info)
                    hasWarning = true;
            }
        }

        if (!notify)
        {
            _errors = updatedErrors;
            _hasErrors = hasError;
            _hasWarnings = hasWarning;
            return;
        }

        var hadIssues = HasIssues;
        _errors = updatedErrors;
        HasErrors = hasError;
        HasWarnings = hasWarning;
        if (hadIssues != HasIssues)
            OnPropertyChanged(nameof(HasIssues));

        foreach (var propertyName in changedProperties!)
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
    }

    public void ClearErrors() => SetErrorDictionary(null);

    private static bool ValidationListsEqual(
        IReadOnlyList<DataGridValidationResult> left,
        IReadOnlyList<DataGridValidationResult> right)
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].Severity != right[i].Severity || !string.Equals(left[i].Message, right[i].Message, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public TrialDesignRow(TrialDesignCatalog catalog, IReadOnlyDictionary<string, string> values, bool isOptionalPreset = false)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _values = new(values, StringComparer.OrdinalIgnoreCase);
        IsRequired = _catalog.IsRequired(ParmCode);
        IsOptionalPreset = isOptionalPreset && !IsRequired;
        RefreshOptions(notify: false);
    }

    internal event Action? DataChanged;
    internal event Action<TrialDesignRow>? OrderKeyChanged;
    internal Func<TrialDesignRow, long>? AllocateSequence { get; set; }
    public bool IsRequired { get; }
    internal bool IsOptionalPreset { get; }
    public bool IsUnfilledOptionalPreset
    {
        get
        {
            if (!IsOptionalPreset)
                return false;

            var hasDefault = _catalog.TryGetDefaultTerminology(ParmCode, out var defaultRef, out var defaultVer);
            foreach (var cell in _values)
            {
                if (cell.Key is "STUDYID" or "DOMAIN" or "TSSEQ" or "TSPARMCD" or "TSPARM" ||
                    string.IsNullOrWhiteSpace(cell.Value))
                {
                    continue;
                }

                if (hasDefault &&
                    ((string.Equals(cell.Key, "TSVCDREF", StringComparison.OrdinalIgnoreCase) &&
                      TrialDesignCatalog.IgnoreCase.Equals(cell.Value.Trim(), defaultRef)) ||
                     (string.Equals(cell.Key, "TSVCDVER", StringComparison.OrdinalIgnoreCase) &&
                      TrialDesignCatalog.IgnoreCase.Equals(cell.Value.Trim(), defaultVer))))
                {
                    continue;
                }

                return false;
            }

            return true;
        }
    }
    public IReadOnlyList<string> ParameterCodes => IsRequired ? _catalog.ParameterCodes : _catalog.OptionalParameterCodes;
    public bool IsParameterCodeExtensible => _catalog.IsParameterCodeExtensible;
    internal string? ParameterNameFor(string code) => _catalog.ParameterName(code);
    public IReadOnlyList<TrialDesignTerm> ValueOptions { get; private set; } = [];
    public bool HasAsyncValueOptions { get; private set; }
    public bool HasValueOptions => ValueOptions.Count > 0 || HasAsyncValueOptions;
    public bool IsValueExtensible { get; private set; }
    internal System.Threading.Tasks.Task<TrialDesignTerm[]> SearchAsyncValueOptionsAsync(string? query, System.Threading.CancellationToken cancellationToken, bool prioritizeCode = false) =>
        _catalog.SearchAsyncValueOptionsAsync(_values, query, prioritizeCode, cancellationToken);
    internal TrialDesignValueKind ValueKind => _catalog.ValueKind(ParmCode);
    public bool IsDurationValue => ValueKind == TrialDesignValueKind.Duration;
    public bool IsDateValue => ValueKind == TrialDesignValueKind.Date;
    public IReadOnlyList<string> VersionOptions { get; private set; } = [];
    public bool HasVersionOptions => VersionOptions.Count > 0;
    public bool UseValueList => HasValueOptions && (_preferList ?? (ValNF.Length == 0 && (Val.Length == 0 || SelectedValue != null)));

    public string StudyId { get => Get("STUDYID"); set => Edit("STUDYID", value); }
    public string Seq { get => Get("TSSEQ"); set => Edit("TSSEQ", value); }
    public string GroupId { get => Get("TSGRPID"); set => Edit("TSGRPID", value); }
    public string Parm { get => Get("TSPARM"); set => Edit("TSPARM", value); }
    public string Val { get => Get("TSVAL"); set => Edit("TSVAL", value); }
    public string Val1 { get => Get("TSVAL1"); set => Edit("TSVAL1", value); }
    public string Val2 { get => Get("TSVAL2"); set => Edit("TSVAL2", value); }
    public string ValNF { get => Get("TSVALNF"); set => Edit("TSVALNF", value); }
    public string ValCode { get => Get("TSVALCD"); set => Edit("TSVALCD", value); }
    public string Ref { get => Get("TSVCDREF"); set => Edit("TSVCDREF", value); }
    public string Version { get => Get("TSVCDVER"); set => Edit("TSVCDVER", value); }

    public string ParmCode
    {
        get => Get("TSPARMCD");
        set
        {
            var previousCode = ParmCode.TrimEnd(' ');
            var previousUsedDefaultTerminology = string.IsNullOrWhiteSpace(Val) &&
                string.IsNullOrWhiteSpace(ValNF) &&
                string.IsNullOrWhiteSpace(ValCode) &&
                IsBlankOrDefaultTerminology(previousCode);
            if (IsRequired || _catalog.IsRequired(value ?? "") || !Set("TSPARMCD", value, nameof(ParmCode))) return;
            if (previousCode != ParmCode.TrimEnd(' ') && AllocateSequence is { } allocate)
                Set("TSSEQ", allocate(this).ToString(CultureInfo.InvariantCulture), nameof(Seq));
            if (_catalog.ParameterName(ParmCode) is { } name && name.Length > 0)
                Set("TSPARM", name, nameof(Parm));
            if (previousUsedDefaultTerminology)
            {
                if (_catalog.TryGetDefaultTerminology(ParmCode, out var defaultRef, out var defaultVer))
                {
                    Set("TSVCDREF", defaultRef, nameof(Ref));
                    Set("TSVCDVER", defaultVer, nameof(Version));
                }
                else
                {
                    Set("TSVCDREF", "", nameof(Ref));
                    Set("TSVCDVER", "", nameof(Version));
                }
            }
            _preferList = null;
            RefreshOptions();
            OnPropertyChanged(nameof(IsDurationValue));
            OnPropertyChanged(nameof(IsDateValue));
            OnPropertyChanged(nameof(SelectedParameterCode));
            OrderKeyChanged?.Invoke(this);
            DataChanged?.Invoke();
        }
    }

    internal bool ApplyDefaultTerminologyIfBlank()
    {
        if (!string.IsNullOrWhiteSpace(Val) ||
            !string.IsNullOrWhiteSpace(ValNF) ||
            !string.IsNullOrWhiteSpace(ValCode))
        {
            return false;
        }

        if (!_catalog.TryGetDefaultTerminology(ParmCode, out var defaultRef, out var defaultVer))
            return false;

        var refText = Ref.Trim();
        var verText = Version.Trim();
        var changed = false;

        if (refText.Length == 0 && defaultRef.Length > 0)
            changed |= Set("TSVCDREF", defaultRef, nameof(Ref));

        if (verText.Length == 0 && defaultVer.Length > 0 &&
            (refText.Length == 0 || TrialDesignCatalog.MatchesReference(refText, defaultRef)))
        {
            changed |= Set("TSVCDVER", defaultVer, nameof(Version));
        }

        if (changed)
            RefreshOptions(notify: false);

        return changed;
    }

    private bool IsBlankOrDefaultTerminology(string code)
    {
        var refText = Ref.Trim();
        var verText = Version.Trim();
        if (refText.Length == 0 && verText.Length == 0)
            return true;

        if (!_catalog.TryGetDefaultTerminology(code, out var defaultRef, out var defaultVer))
            return false;

        var refMatches = refText.Length == 0 || TrialDesignCatalog.IgnoreCase.Equals(refText, defaultRef);
        var verMatches = verText.Length == 0 || TrialDesignCatalog.IgnoreCase.Equals(verText, defaultVer);
        return refMatches && verMatches;
    }

    public string? SelectedParameterCode
    {
        get => ParameterCodes.FirstOrDefault(code => TrialDesignCatalog.IgnoreCase.Equals(code, ParmCode));
        set { if (!_refreshing && value != null) ParmCode = value; }
    }

    public string? SelectedVersion
    {
        get => VersionOptions.FirstOrDefault(version => TrialDesignCatalog.IgnoreCase.Equals(version, Version));
        set { if (!_refreshing && value != null) Version = value; }
    }

    public TrialDesignTerm? SelectedValue
    {
        get => ValueOptions.FirstOrDefault(term => term.Value == Val && TrialDesignCatalog.IgnoreCase.Equals(term.Code, ValCode) &&
            TrialDesignCatalog.MatchesReference(Ref, term.Reference) &&
            (TrialDesignCatalog.IgnoreCase.Equals(term.Version, Version) ||
             (Version.Length == 0 && ValCode.Length > 0 && Ref.Length > 0)));
        set
        {
            if (_refreshing || value == null || (!HasAsyncValueOptions && !ValueOptions.Contains(value))) return;
            ApplySelectedTerm(value);
        }
    }

    internal void ApplySelectedTerm(TrialDesignTerm value)
    {
        var matchesCurrent = value.Value == Val &&
            TrialDesignCatalog.IgnoreCase.Equals(value.Code, ValCode) &&
            TrialDesignCatalog.IgnoreCase.Equals(value.Reference, Ref) &&
            TrialDesignCatalog.IgnoreCase.Equals(value.Version, Version);
        if (matchesCurrent) return;
        var changed = Set("TSVAL", value.Value, nameof(Val));
        changed |= Set("TSVALCD", value.Code, nameof(ValCode));
        changed |= Set("TSVCDREF", value.Reference, nameof(Ref));
        changed |= Set("TSVCDVER", value.Version, nameof(Version));
        changed |= Set("TSVALNF", "", nameof(ValNF));
        if (!changed) return;
        _preferList = null;
        RefreshOptions();
        DataChanged?.Invoke();
    }

    [RelayCommand]
    private void ToggleValueEditor()
    {
        if (!HasValueOptions) return;
        _preferList = !UseValueList;
        OnPropertyChanged(nameof(UseValueList));
    }

    public IReadOnlyDictionary<string, string> Snapshot() => new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);

    private void RefreshOptions(bool notify = true)
    {
        _refreshing = true;
        try
        {
            var options = _catalog.Options(_values);
            var hasAsyncOptions = _catalog.HasAsyncValueOptions(_values);
            var hadValueOptions = HasValueOptions;
            var optionsChanged = !ValueOptions.SequenceEqual(options);
            if (optionsChanged)
            {
                ValueOptions = options;
                if (notify)
                    OnPropertyChanged(nameof(ValueOptions));
            }
            if (HasAsyncValueOptions != hasAsyncOptions)
            {
                HasAsyncValueOptions = hasAsyncOptions;
                if (notify)
                    OnPropertyChanged(nameof(HasAsyncValueOptions));
            }
            if (notify && (optionsChanged || hadValueOptions != HasValueOptions))
                OnPropertyChanged(nameof(HasValueOptions));
            var extensible = _catalog.IsValueExtensible(_values);
            if (IsValueExtensible != extensible)
            {
                IsValueExtensible = extensible;
                if (notify)
                    OnPropertyChanged(nameof(IsValueExtensible));
            }
            var versionOptions = _catalog.VersionOptions(_values);
            if (!VersionOptions.SequenceEqual(versionOptions))
            {
                VersionOptions = versionOptions;
                if (notify)
                {
                    OnPropertyChanged(nameof(VersionOptions));
                    OnPropertyChanged(nameof(HasVersionOptions));
                }
            }
            if (notify)
            {
                OnPropertyChanged(nameof(SelectedValue));
                OnPropertyChanged(nameof(SelectedVersion));
                OnPropertyChanged(nameof(UseValueList));
            }
        }
        finally { _refreshing = false; }
    }

    private string Get(string key) => TrialDesignCatalog.Cell(_values, key);

    private bool Set(string key, string? value, string property)
    {
        value ??= "";
        if (Get(key) == value) return false;
        _values[key] = value;
        OnPropertyChanged(property);
        return true;
    }

    internal bool SetSequenceSilently(long sequence) =>
        Set("TSSEQ", sequence.ToString(CultureInfo.InvariantCulture), nameof(Seq));

    private void Edit(string key, string? value, [CallerMemberName] string property = "")
    {
        if (!Set(key, value, property)) return;
        RefreshOptions();
        if (key == "TSSEQ")
            OrderKeyChanged?.Invoke(this);
        DataChanged?.Invoke();
    }
}
