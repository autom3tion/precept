namespace Precept.Dashboard.Client.Feedback;

public enum ToastKind
{
    Info,
    Success,
    Error,
}

/// <summary>
/// A button on a toast. The toast closes after a click unless <see cref="OnClick"/> returns false,
/// which says the result is still on the way: the toast stays open, and the caller closes it once the
/// result arrives.
/// </summary>
public sealed record ToastAction(string Label, Func<bool> OnClick);

/// <summary>One short message in the corner of the page.</summary>
public sealed class Toast
{
    internal Toast(string text, ToastKind kind, ToastAction? action, Action? onClose)
    {
        Text = text;
        Kind = kind;
        Action = action;
        OnClose = onClose;
    }

    public string Text { get; }

    public ToastKind Kind { get; }

    public ToastAction? Action { get; }

    /// <summary>Its action's result is on the way: the button shows a spinner and takes no more clicks.</summary>
    public bool Busy { get; set; }

    /// <summary>On its way out: drawn fading for a moment before it is removed.</summary>
    public bool Leaving { get; internal set; }

    internal Action? OnClose { get; }

    internal bool Kept { get; set; }
}

/// <summary>
/// The page's toasts. Errors stay until closed; anything else goes after a few seconds. Errors and the
/// rest are announced by two different live regions (see <c>ToastHost</c>), so an error interrupts a
/// screen reader and a confirmation waits its turn.
/// </summary>
internal sealed class Toasts(Func<TimeSpan, Task>? wait = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

    // As long as the leaving animation in app.css.
    public static readonly TimeSpan LeavingTime = TimeSpan.FromMilliseconds(160);

    private readonly Func<TimeSpan, Task> _wait = wait ?? (delay => Task.Delay(delay));
    private readonly List<Toast> _items = [];

    public event Action? Changed;

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<Toast> Items => _items;

    /// <summary>
    /// Shows a toast. A sticky one stays until closed; errors are sticky unless told otherwise.
    /// <c>onClose</c> is told every way the toast goes, ✕ included, so a caller waiting on one knows
    /// the reader let it go.
    /// </summary>
    public Toast Show(string text, ToastKind kind = ToastKind.Info, ToastAction? action = null, bool? sticky = null, Action? onClose = null)
    {
        var toast = new Toast(text, kind, action, onClose);
        _items.Add(toast);
        Changed?.Invoke();
        if (!(sticky ?? kind == ToastKind.Error))
        {
            _ = CloseLaterAsync(toast);
        }

        return toast;
    }

    /// <summary>Stops a toast from going by itself: its result is still on the way.</summary>
    public static void Keep(Toast toast) => toast.Kept = true;

    public void Click(Toast toast)
    {
        if (toast.Action?.OnClick() != false)
        {
            _ = CloseAsync(toast);
        }
    }

    public Task CloseAsync(Toast toast)
    {
        if (toast.Leaving || !_items.Contains(toast))
        {
            return Task.CompletedTask;
        }

        toast.Leaving = true;
        Changed?.Invoke();
        toast.OnClose?.Invoke();
        return RemoveAfterLeavingAsync(toast);
    }

    /// <summary>What was open answered a dashboard that is gone; its buttons would send to one that no longer knows this page.</summary>
    public void Clear()
    {
        _items.Clear();
        Changed?.Invoke();
    }

    private async Task CloseLaterAsync(Toast toast)
    {
        await _wait(Lifetime);
        if (!toast.Kept)
        {
            await CloseAsync(toast);
        }
    }

    private async Task RemoveAfterLeavingAsync(Toast toast)
    {
        await _wait(LeavingTime);
        if (_items.Remove(toast))
        {
            Changed?.Invoke();
        }
    }
}
