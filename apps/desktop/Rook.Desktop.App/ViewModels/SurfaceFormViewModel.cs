using System.Globalization;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One typed field of a provider-owned surface form. Values are plain strings at the
/// request boundary; the control type only shapes validation and input. Raw values never appear
/// in local refusal messages, logs or preferences.</summary>
public sealed class SurfaceFormFieldViewModel : ObservableObject
{
    private readonly IReadOnlyList<string> _choices;
    private string _text;
    private bool _boolValue;
    private string? _selectedChoice;

    /// <summary>Creates a field projection from a provider setting description.</summary>
    public SurfaceFormFieldViewModel(SettingField field, bool formEditable)
    {
        ArgumentNullException.ThrowIfNull(field);
        Name = field.Name ?? string.Empty;
        Label = string.IsNullOrWhiteSpace(field.Label) ? Name : field.Label;
        Type = field.Type ?? string.Empty;
        IsReadOnly = field.ReadOnly || !formEditable;
        IsText = Type is "string" or "int";
        IsBool = Type == "bool";
        IsEnum = Type == "enum";
        _choices = field.Choices?.ToArray() ?? [];
        _text = field.Default ?? string.Empty;
        _boolValue = string.Equals(field.Default, "true", StringComparison.Ordinal);
        if (IsEnum && !string.IsNullOrEmpty(field.Default)
            && _choices.Contains(field.Default, StringComparer.Ordinal))
        {
            _selectedChoice = field.Default;
        }
    }

    /// <summary>Canonical field name sent in the form request.</summary>
    public string Name { get; }

    /// <summary>Human-facing field label.</summary>
    public string Label { get; }

    /// <summary>Declared wire type: string, int, bool or enum.</summary>
    public string Type { get; }

    /// <summary>Whether the provider or read-only form forbids editing this field.</summary>
    public bool IsReadOnly { get; }

    /// <summary>Whether the field accepts input.</summary>
    public bool IsEditable => !IsReadOnly;

    /// <summary>Whether this field is rendered as a single-line text/number input.</summary>
    public bool IsText { get; }

    /// <summary>Whether this field is rendered as a checkbox.</summary>
    public bool IsBool { get; }

    /// <summary>Whether this field is rendered as a closed choice list.</summary>
    public bool IsEnum { get; }

    /// <summary>Closed allowed values for an enum field.</summary>
    public IReadOnlyList<string> Choices => _choices;

    /// <summary>Single-line text for string or numeric inputs.</summary>
    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value ?? string.Empty);
    }

    /// <summary>Checked state for a boolean field.</summary>
    public bool BoolValue
    {
        get => _boolValue;
        set => SetProperty(ref _boolValue, value);
    }

    /// <summary>Selected value for an enum field, or null before a choice is made.</summary>
    public string? SelectedChoice
    {
        get => _selectedChoice;
        set => SetProperty(ref _selectedChoice, value);
    }

    /// <summary>Validates this field into its canonical request value. Only called for editable
    /// fields; the refusal reason never echoes the submitted value.</summary>
    public bool TryGetValue(out string value, out string reason)
    {
        switch (Type)
        {
            case "string":
                if (string.IsNullOrWhiteSpace(Text) || Text.Length > 512
                    || Text.Any(character => char.IsControl(character)))
                {
                    value = string.Empty;
                    reason = "must be a non-empty single-line value of at most 512 characters.";
                    return false;
                }
                value = Text;
                reason = string.Empty;
                return true;
            case "int":
                if (Text.Length == 0 || Text.Length > 512
                    || !int.TryParse(Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = string.Empty;
                    reason = "must be a whole number.";
                    return false;
                }
                value = parsed.ToString(CultureInfo.InvariantCulture);
                reason = string.Empty;
                return true;
            case "bool":
                value = BoolValue ? "true" : "false";
                reason = string.Empty;
                return true;
            case "enum":
                if (SelectedChoice is null || !_choices.Contains(SelectedChoice, StringComparer.Ordinal))
                {
                    value = string.Empty;
                    reason = "requires a choice.";
                    return false;
                }
                value = SelectedChoice;
                reason = string.Empty;
                return true;
            default:
                value = string.Empty;
                reason = "has an unsupported type.";
                return false;
        }
    }
}

/// <summary>Dedicated host form projection for one live surface item. It resolves typed fields,
/// validates editable values and raises an explicit review request; plan confirmation, consent,
/// provider submission and refresh stay in the shell and Core action infrastructure.</summary>
public sealed class SurfaceFormViewModel : ObservableObject
{
    private readonly string _revision;
    private readonly IReadOnlyList<SurfaceFormFieldViewModel> _fields;
    private ErrorViewModel? _error;
    private bool _isBusy;

    /// <summary>Creates a form projection for one resolved surface item.</summary>
    public SurfaceFormViewModel(
        string surfaceId,
        string itemId,
        string title,
        string? subtitle,
        SurfaceForm? form)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surfaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        SurfaceId = surfaceId;
        ItemId = itemId;
        IsEditable = SurfaceFormRouting.IsEditable(form);
        _revision = form?.Revision ?? string.Empty;
        var fields = new List<SurfaceFormFieldViewModel>();
        if (form?.Fields is not null)
        {
            foreach (var field in form.Fields)
            {
                if (field is null)
                    continue;
                var projected = new SurfaceFormFieldViewModel(field, IsEditable);
                projected.PropertyChanged += OnFieldChanged;
                fields.Add(projected);
            }
        }
        _fields = fields;
        Title = string.IsNullOrWhiteSpace(title) ? itemId : title;
        Description = !string.IsNullOrWhiteSpace(subtitle)
            ? subtitle
            : IsEditable
                ? "Review the values below, then review the changes before applying."
                : "These details are read-only.";
        ReviewCommand = new RelayCommand(Review, () => CanReview);
        CancelCommand = new RelayCommand(Cancel);
    }

    /// <summary>Raised when validated canonical values are ready for host planning and review.</summary>
    public event Action<SurfaceFormRequest>? ReviewRequested;

    /// <summary>Raised when the person dismisses the form without applying.</summary>
    public event Action? Cancelled;

    /// <summary>Qualified owning surface id.</summary>
    public string SurfaceId { get; }

    /// <summary>Unique item id inside the live surface snapshot.</summary>
    public string ItemId { get; }

    /// <summary>Item title shown at the top of the form.</summary>
    public string Title { get; }

    /// <summary>Muted explanatory line shown under the title.</summary>
    public string Description { get; }

    /// <summary>Typed fields in provider order.</summary>
    public IReadOnlyList<SurfaceFormFieldViewModel> Fields => _fields;

    /// <summary>Whether any fields are present.</summary>
    public bool HasFields => _fields.Count > 0;

    /// <summary>Whether the form has a submit verb and editable revision.</summary>
    public bool IsEditable { get; }

    /// <summary>Whether the form only displays details.</summary>
    public bool IsReadOnly => !IsEditable;

    /// <summary>Label for the secondary dismiss button.</summary>
    public string CancelLabel => IsEditable ? "Cancel" : "Close";

    /// <summary>Whether a plan or submission is currently in flight for this form.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
                return;
            OnPropertyChanged(nameof(InputsEnabled));
            OnPropertyChanged(nameof(CanReview));
            ReviewCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether field inputs are interactive now.</summary>
    public bool InputsEnabled => !IsBusy;

    /// <summary>Whether the review command can start.</summary>
    public bool CanReview => IsEditable && !IsBusy;

    /// <summary>Presented local validation or action error, or null.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>Whether an error is currently shown.</summary>
    public bool HasError => Error is not null;

    /// <summary>Validates fields and starts host review when the form is editable.</summary>
    public RelayCommand ReviewCommand { get; }

    /// <summary>Dismisses the form or details without applying.</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>Marks the form busy or interactive while its reviewed operation is running.</summary>
    public void SetBusy(bool busy) => IsBusy = busy;

    /// <summary>Shows a typed local refusal or action error.</summary>
    public void SetError(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = ErrorViewModel.From(ErrorPresenter.Present(error));
    }

    /// <summary>Shows a presented local refusal or action error.</summary>
    public void SetError(PresentedError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = ErrorViewModel.From(error);
    }

    /// <summary>Clears any displayed error.</summary>
    public void ClearError() => Error = null;

    private void Review()
    {
        if (!CanReview)
            return;
        ClearError();
        if (string.IsNullOrWhiteSpace(_revision))
        {
            SetError(new ApiError(
                ApiErrorCodes.PlanNotApplicable,
                "The form is missing a revision; refresh before submitting."));
            return;
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in _fields)
        {
            if (field.IsReadOnly)
                continue;
            if (!field.TryGetValue(out var value, out var reason))
            {
                SetError(new ApiError(
                    ApiErrorCodes.ArgumentInvalid,
                    $"{field.Label} {reason}"));
                return;
            }
            values[field.Name] = value;
        }
        ReviewRequested?.Invoke(new SurfaceFormRequest(SurfaceId, ItemId, _revision, values));
    }

    private void Cancel() => Cancelled?.Invoke();

    private void OnFieldChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (HasError)
            ClearError();
    }
}
