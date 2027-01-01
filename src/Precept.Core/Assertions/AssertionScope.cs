namespace Precept.Assertions;

/// <summary>
/// Collects assertion failures instead of letting the first one end the test. Opened by
/// <see cref="Assert.MultipleAsync"/>.
/// </summary>
/// <remarks>
/// The scope lives in an <see cref="AsyncLocal{T}"/>, so it follows the awaits of the block that
/// opened it and stays invisible to tests running in parallel.
/// </remarks>
internal sealed class AssertionScope : IDisposable
{
    private static readonly AsyncLocal<AssertionScope?> ActiveScope = new();

    private readonly AssertionScope? _parent;
    private readonly List<PreceptAssertionException> _failures = [];

    private AssertionScope(AssertionScope? parent) => _parent = parent;

    internal static AssertionScope? Current => ActiveScope.Value;

    internal IReadOnlyList<PreceptAssertionException> Failures
    {
        get
        {
            lock (_failures)
            {
                return _failures.ToArray();
            }
        }
    }

    internal static AssertionScope Begin()
    {
        var scope = new AssertionScope(ActiveScope.Value);
        ActiveScope.Value = scope;
        return scope;
    }

    /// <summary>
    /// Makes assertions throw again inside an <see cref="Assert.MultipleAsync"/> block, for a caller
    /// that has to see each failure. Call it from an <c>async</c> method of its own: the runtime
    /// undoes the change when that method returns, which is what ends it.
    /// </summary>
    internal static void Suspend() => ActiveScope.Value = null;

    /// <summary>
    /// Locked because a block is free to run its assertions concurrently — asserting over several
    /// pages or responses with <c>Task.WhenAll</c> is a reasonable thing to write.
    /// </summary>
    internal void Record(PreceptAssertionException failure)
    {
        lock (_failures)
        {
            _failures.Add(failure);
        }
    }

    /// <summary>Everything collected, as the single failure the test is reported with.</summary>
    internal PreceptAssertionException ToException()
    {
        var failures = Failures;

        if (failures.Count == 1)
        {
            return failures[0];
        }

        var message = new StringBuilder()
            .Append(failures.Count)
            .Append(" assertions failed:");

        for (var i = 0; i < failures.Count; i++)
        {
            message.Append(Environment.NewLine)
                .Append(Environment.NewLine)
                .Append(i + 1)
                .Append(") ")
                .Append(Indent(failures[i].Message));
        }

        return new PreceptAssertionException(message.ToString(), failures[0]);
    }

    public void Dispose() => ActiveScope.Value = _parent;

    /// <summary>
    /// Keeps the continuation lines of a multi-line message under their number. Both line endings
    /// are split on: a detail line can come from a library that writes its own, as Playwright does.
    /// </summary>
    private static string Indent(string message) =>
        string.Join(Environment.NewLine + "   ", message.Split(["\r\n", "\n"], StringSplitOptions.None));
}
