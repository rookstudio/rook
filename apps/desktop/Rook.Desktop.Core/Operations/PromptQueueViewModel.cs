using Re.Product.Api;
using Rook.Desktop.Core.Common;

namespace Rook.Desktop.Core.Operations;

/// <summary>One prompt waiting for a person, tagged with the operation that asked it. The prompt
/// text is already redacted by the host; secret answers are never stored in this record.</summary>
public sealed record PendingPrompt(
    string OperationId,
    string OperationTitle,
    OperationPrompt Prompt,
    long Sequence);

/// <summary>Global shell-level queue of answerable prompts across all tracked operations. It is
/// intentionally independent of the current route so navigation never hides or duplicates a
/// prompt.</summary>
public sealed class PromptQueueViewModel : ObservableObject
{
    private readonly object _gate = new();
    private readonly List<PendingPrompt> _items = [];

    /// <summary>Raised after the queue changes.</summary>
    public event Action? Changed;

    /// <summary>Pending prompts in arrival order.</summary>
    public IReadOnlyList<PendingPrompt> Items
    {
        get { lock (_gate) return _items.ToArray(); }
    }

    /// <summary>The oldest pending prompt, or null when none are waiting.</summary>
    public PendingPrompt? Current
    {
        get { lock (_gate) return _items.Count > 0 ? _items[0] : null; }
    }

    /// <summary>Number of pending prompts.</summary>
    public int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    /// <summary>Whether at least one prompt is waiting for an answer.</summary>
    public bool HasPending
    {
        get { lock (_gate) return _items.Count > 0; }
    }

    /// <summary>Adds a prompt unless the same operation/prompt id is already queued.</summary>
    public bool Enqueue(PendingPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var added = false;
        lock (_gate)
        {
            if (_items.Any(existing =>
                string.Equals(existing.OperationId, prompt.OperationId, StringComparison.Ordinal)
                && string.Equals(existing.Prompt.PromptId, prompt.Prompt.PromptId, StringComparison.Ordinal)))
            {
                return false;
            }
            _items.Add(prompt);
            added = true;
        }
        if (added)
            RaiseChanged();
        return added;
    }

    /// <summary>Replaces the queued prompt with the same operation/prompt id in place, preserving
    /// queue priority. Returns true when the queued title or descriptor changed.</summary>
    public bool Update(PendingPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var changed = false;
        lock (_gate)
        {
            var index = _items.FindIndex(item =>
                string.Equals(item.OperationId, prompt.OperationId, StringComparison.Ordinal)
                && string.Equals(
                    item.Prompt.PromptId,
                    prompt.Prompt.PromptId,
                    StringComparison.Ordinal));
            if (index < 0)
                return false;
            if (_items[index] != prompt)
            {
                _items[index] = prompt;
                changed = true;
            }
        }
        if (changed)
            RaiseChanged();
        return changed;
    }

    /// <summary>Removes one prompt after it was answered, rejected as stale or the operation ended.</summary>
    public bool Remove(string operationId, string promptId)
    {
        var removed = false;
        lock (_gate)
        {
            var index = _items.FindIndex(item =>
                string.Equals(item.OperationId, operationId, StringComparison.Ordinal)
                && string.Equals(item.Prompt.PromptId, promptId, StringComparison.Ordinal));
            if (index >= 0)
            {
                _items.RemoveAt(index);
                removed = true;
            }
        }
        if (removed)
            RaiseChanged();
        return removed;
    }

    /// <summary>Removes every prompt belonging to one operation, for example on terminal state.</summary>
    public int RemoveOperation(string operationId)
    {
        int removed;
        lock (_gate)
        {
            removed = _items.RemoveAll(item =>
                string.Equals(item.OperationId, operationId, StringComparison.Ordinal));
        }
        if (removed > 0)
            RaiseChanged();
        return removed;
    }

    /// <summary>Clears every queued prompt.</summary>
    public void Clear()
    {
        bool changed;
        lock (_gate)
        {
            changed = _items.Count > 0;
            _items.Clear();
        }
        if (changed)
            RaiseChanged();
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }
}
