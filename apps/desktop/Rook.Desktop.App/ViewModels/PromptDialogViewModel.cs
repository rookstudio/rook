using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One selectable option of a Select prompt.</summary>
public sealed record PromptOptionItem(string Value, string Label);

/// <summary>One scope in a host-provided package access prompt.</summary>
public sealed record ModulePermissionGroup(string Label, string Detail);

/// <summary>Shell-level prompt dialog adapter. It holds only transient UI input state; secret
/// inputs are never copied into logs, preferences or error text and are cleared after submit. All
/// prompt validation, queue reconciliation and answer redaction stay in Core.</summary>
public sealed class PromptDialogViewModel : ObservableObject
{
    private readonly Func<string, string, PromptAnswer, Task> _answerAsync;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private bool _isOpen;
    private bool _isSubmitting;
    private string _operationId = string.Empty;
    private string _operationTitle = string.Empty;
    private string _promptId = string.Empty;
    private PromptKind _kind = PromptKind.Confirm;
    private string _kindToken = string.Empty;
    private string _label = string.Empty;
    private IReadOnlyList<string> _lines = [];
    private IReadOnlyList<PromptOptionItem> _options = [];
    private bool _requiresAnswer;
    private bool _confirmValue;
    private int _selectedIndex = -1;
    private string _promptText = string.Empty;
    private string _secretInput = string.Empty;
    private ErrorViewModel? _error;
    private bool _isConfirm;
    private bool _isSelect;
    private bool _isText;
    private bool _isSecret;
    private bool _canSubmit;
    private string? _currentKey;
    private OperationPrompt? _currentPrompt;

    /// <summary>Creates the prompt dialog adapter.</summary>
    public PromptDialogViewModel(
        Func<string, string, PromptAnswer, Task> answerAsync,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(answerAsync);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _answerAsync = answerAsync;
        _errorFactory = errorFactory;
        SubmitCommand = new AsyncRelayCommand(SubmitAsync, () => CanSubmit);
        AcceptCommand = new AsyncRelayCommand(() => ConfirmAsync(true));
        DeclineCommand = new AsyncRelayCommand(() => ConfirmAsync(false));
    }

    /// <summary>Whether a prompt is currently open.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (SetProperty(ref _isOpen, value))
                OnPropertyChanged(nameof(HasPrompt));
        }
    }

    /// <summary>Whether a prompt is currently open.</summary>
    public bool HasPrompt => IsOpen;

    /// <summary>Whether a submit request is in flight.</summary>
    public bool IsSubmitting
    {
        get => _isSubmitting;
        private set
        {
            if (SetProperty(ref _isSubmitting, value))
                UpdateCanSubmit();
        }
    }

    /// <summary>Operation id that owns the prompt.</summary>
    public string OperationId
    {
        get => _operationId;
        private set => SetProperty(ref _operationId, value);
    }

    /// <summary>Operation title.</summary>
    public string OperationTitle
    {
        get => _operationTitle;
        private set => SetProperty(ref _operationTitle, value);
    }

    /// <summary>Prompt id.</summary>
    public string PromptId
    {
        get => _promptId;
        private set => SetProperty(ref _promptId, value);
    }

    /// <summary>Prompt kind.</summary>
    public PromptKind Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    /// <summary>Lowercase prompt kind token.</summary>
    public string KindToken
    {
        get => _kindToken;
        private set => SetProperty(ref _kindToken, value);
    }

    /// <summary>Prompt label.</summary>
    public string Label
    {
        get => _label;
        private set => SetProperty(ref _label, value);
    }

    /// <summary>Informational lines.</summary>
    public IReadOnlyList<string> Lines
    {
        get => _lines;
        private set => SetProperty(ref _lines, value);
    }

    /// <summary>Select options.</summary>
    public IReadOnlyList<PromptOptionItem> Options
    {
        get => _options;
        private set => SetProperty(ref _options, value);
    }

    /// <summary>Whether informational lines are present.</summary>
    public bool HasLines => !IsModuleAccess && Lines.Count > 0;
    public bool IsModuleAccess => _currentPrompt?.IsModuleAccess == true && IsConfirm;
    public string AllowLabel => IsModuleAccess ? "Allow" : "Yes";
    public string DeclineLabel => IsModuleAccess ? "Not now" : "No";
    public IReadOnlyList<ModulePermissionGroup> PermissionGroups { get; private set; } = [];

    /// <summary>Whether the prompt requires an answer.</summary>
    public bool RequiresAnswer
    {
        get => _requiresAnswer;
        private set => SetProperty(ref _requiresAnswer, value);
    }

    /// <summary>Whether this is a confirm prompt.</summary>
    public bool IsConfirm
    {
        get => _isConfirm;
        private set => SetProperty(ref _isConfirm, value);
    }

    /// <summary>Whether this is a select prompt.</summary>
    public bool IsSelect
    {
        get => _isSelect;
        private set => SetProperty(ref _isSelect, value);
    }

    /// <summary>Whether this is a text prompt.</summary>
    public bool IsText
    {
        get => _isText;
        private set => SetProperty(ref _isText, value);
    }

    /// <summary>Whether this is a secret prompt.</summary>
    public bool IsSecret
    {
        get => _isSecret;
        private set => SetProperty(ref _isSecret, value);
    }

    /// <summary>Value for a Confirm prompt.</summary>
    public bool ConfirmValue
    {
        get => _confirmValue;
        set => SetProperty(ref _confirmValue, value);
    }

    /// <summary>Selected option index for a Select prompt.</summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (SetProperty(ref _selectedIndex, value))
                UpdateCanSubmit();
        }
    }

    /// <summary>Text input for a Text prompt.</summary>
    public string PromptText
    {
        get => _promptText;
        set => SetProperty(ref _promptText, value ?? string.Empty);
    }

    /// <summary>Secret input for a Secret prompt. Never populated from DefaultText; cleared after
    /// every submit or prompt change.</summary>
    public string SecretInput
    {
        get => _secretInput;
        set => SetProperty(ref _secretInput, value ?? string.Empty);
    }

    /// <summary>Last presented prompt error, redacted by Core.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>Whether an error is present.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether the prompt can be submitted now.</summary>
    public bool CanSubmit
    {
        get => _canSubmit;
        private set
        {
            if (SetProperty(ref _canSubmit, value))
                SubmitCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Submit command.</summary>
    public AsyncRelayCommand SubmitCommand { get; }
    /// <summary>Submit an explicit positive response to the current confirmation.</summary>
    public AsyncRelayCommand AcceptCommand { get; }
    /// <summary>Submit an explicit negative response without cancelling the host operation.</summary>
    public AsyncRelayCommand DeclineCommand { get; }

    private Task ConfirmAsync(bool value)
    {
        if (!IsConfirm || !CanSubmit) return Task.CompletedTask;
        ConfirmValue = value;
        return SubmitAsync();
    }

    /// <summary>Updates the dialog projection from the global prompt queue. Must be called on the
    /// UI thread. Informational Show/OpenUrl prompts never enter the dialog.</summary>
    public void Update(PendingPrompt? pending)
    {
        if (pending is null
            || pending.Prompt.Kind is PromptKind.Show or PromptKind.OpenUrl
            || !pending.Prompt.RequiresAnswer)
        {
            Hide();
            return;
        }
        var key = pending.OperationId + "\u001f" + pending.Prompt.PromptId;
        if (string.Equals(key, _currentKey, StringComparison.Ordinal) && IsOpen)
        {
            OperationTitle = pending.OperationTitle;
            if (Equals(_currentPrompt, pending.Prompt))
                return;
        }
        _currentKey = key;
        _currentPrompt = pending.Prompt;
        OperationId = pending.OperationId;
        OperationTitle = pending.OperationTitle;
        PromptId = pending.Prompt.PromptId;
        Kind = pending.Prompt.Kind;
        KindToken = pending.Prompt.Kind.ToString().ToLowerInvariant();
        Label = pending.Prompt.Label;
        Lines = pending.Prompt.Lines?.ToArray() ?? [];
        Options = pending.Prompt.Options?.Select(option => new PromptOptionItem(option.Value, option.Label)).ToArray() ?? [];
        RequiresAnswer = pending.Prompt.RequiresAnswer;
        IsConfirm = Kind == PromptKind.Confirm;
        PermissionGroups = IsModuleAccess ? Lines.Select(line =>
        {
            var split = line.IndexOf('\n');
            return split < 0 ? new ModulePermissionGroup("Access", line)
                : new ModulePermissionGroup(line[..split], line[(split + 1)..]);
        }).ToArray() : [];
        IsSelect = Kind == PromptKind.Select;
        IsText = Kind == PromptKind.Text;
        IsSecret = Kind == PromptKind.Secret;
        ConfirmValue = Kind == PromptKind.Confirm && pending.Prompt.DefaultConfirmed;
        SelectedIndex = Kind == PromptKind.Select && Options.Count > 0
            ? Math.Clamp(pending.Prompt.DefaultIndex ?? 0, 0, Options.Count - 1)
            : -1;
        PromptText = Kind == PromptKind.Text ? pending.Prompt.DefaultText ?? string.Empty : string.Empty;
        SecretInput = string.Empty;
        Error = null;
        _isSubmitting = false;
        OnPropertyChanged(nameof(IsSubmitting));
        IsOpen = true;
        UpdateCanSubmit();
        OnAllPropertiesChanged();
    }

    /// <summary>Submits the typed answer through Core and clears any secret input in all paths.
    /// Invalid answers keep the prompt open with a presented error; stale/not-found/terminal
    /// refusals let Core remove the prompt and the queue projection close the dialog.</summary>
    public async Task SubmitAsync()
    {
        if (!CanSubmit || !IsOpen)
            return;
        var operationId = OperationId;
        var promptId = PromptId;
        var kind = Kind;
        var keyBefore = _currentKey;
        if (kind == PromptKind.Secret)
        {
            string? secret = SecretInput;
            SecretInput = string.Empty;
            IsSubmitting = true;
            try
            {
                await _answerAsync(
                    operationId,
                    promptId,
                    new PromptAnswer(promptId, Text: secret)).ConfigureAwait(true);
            }
            catch (ApiException exception)
            {
                ShowError(ErrorPresenter.Present(exception), keyBefore);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                ShowError(ErrorPresenter.Present(exception), keyBefore);
            }
            finally
            {
                secret = null;
                if (IsOpen && string.Equals(_currentKey, keyBefore, StringComparison.Ordinal))
                {
                    SecretInput = string.Empty;
                    IsSubmitting = false;
                }
            }
            return;
        }
        PromptAnswer answer = kind switch
        {
            PromptKind.Confirm => new PromptAnswer(promptId, Confirmed: ConfirmValue),
            PromptKind.Select => new PromptAnswer(promptId, SelectedIndex: SelectedIndex),
            PromptKind.Text => new PromptAnswer(promptId, Text: PromptText),
            _ => new PromptAnswer(promptId),
        };
        IsSubmitting = true;
        try
        {
            await _answerAsync(operationId, promptId, answer).ConfigureAwait(true);
        }
        catch (ApiException exception)
        {
            ShowError(ErrorPresenter.Present(exception), keyBefore);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ShowError(ErrorPresenter.Present(exception), keyBefore);
        }
        finally
        {
            if (string.Equals(_currentKey, keyBefore, StringComparison.Ordinal))
                IsSubmitting = false;
        }
    }

    /// <summary>Clears transient input state and closes the dialog.</summary>
    public void Clear()
    {
        Hide();
    }

    private void Hide()
    {
        _currentKey = null;
        _currentPrompt = null;
        OperationId = string.Empty;
        OperationTitle = string.Empty;
        PromptId = string.Empty;
        Kind = PromptKind.Confirm;
        KindToken = string.Empty;
        Label = string.Empty;
        Lines = [];
        PermissionGroups = [];
        Options = [];
        RequiresAnswer = false;
        IsConfirm = false;
        IsSelect = false;
        IsText = false;
        IsSecret = false;
        ConfirmValue = false;
        SelectedIndex = -1;
        PromptText = string.Empty;
        SecretInput = string.Empty;
        Error = null;
        _isSubmitting = false;
        OnPropertyChanged(nameof(IsSubmitting));
        IsOpen = false;
        UpdateCanSubmit();
        OnAllPropertiesChanged();
    }

    private void ShowError(PresentedError presented, string? expectedKey)
    {
        if (!IsOpen || !string.Equals(_currentKey, expectedKey, StringComparison.Ordinal))
            return;
        Error = _errorFactory(presented);
    }

    private void UpdateCanSubmit()
    {
        CanSubmit = IsOpen
            && !IsSubmitting
            && RequiresAnswer
            && Kind is PromptKind.Confirm or PromptKind.Select or PromptKind.Text or PromptKind.Secret
            && (Kind != PromptKind.Select || Options.Count > 0);
    }
}
