using System.Collections.Concurrent;

namespace Precept;

/// <summary>
/// Ambient state for the test currently executing on this async flow. Modules use it to record
/// artifacts and diagnostic messages, and to discover which test they are running under.
/// </summary>
/// <remarks>
/// The context is stored in an <see cref="AsyncLocal{T}"/>, so it flows into every <c>await</c>
/// the test makes but stays isolated between tests running in parallel.
/// </remarks>
public sealed class PreceptTestContext
{
    private static readonly AsyncLocal<PreceptTestContext?> CurrentContext = new();

    private readonly ConcurrentQueue<PreceptArtifact> _artifacts = new();
    private readonly ConcurrentQueue<string> _messages = new();
    private readonly ConcurrentDictionary<string, object?> _properties = new(StringComparer.Ordinal);
    private readonly ConcurrentStack<object> _disposables = new();

    internal PreceptTestContext(
        string testId,
        string displayName,
        string className,
        string methodName,
        IReadOnlyList<string> categories,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        TestId = testId;
        DisplayName = displayName;
        ClassName = className;
        MethodName = methodName;
        Categories = categories;
        Services = services;
        CancellationToken = cancellationToken;
    }

    /// <summary>
    /// The context for the test running on this async flow, or <see langword="null"/> outside a test
    /// (for example in an assembly-level hook).
    /// </summary>
    public static PreceptTestContext? Current => CurrentContext.Value;

    /// <summary>Stable unique identifier for the test, matching the id used in reports.</summary>
    public string TestId { get; }

    /// <summary>Human readable test name, including the example row for data-driven tests.</summary>
    public string DisplayName { get; }

    /// <summary>Full name of the class declaring the test.</summary>
    public string ClassName { get; }

    /// <summary>Name of the test method.</summary>
    public string MethodName { get; }

    /// <summary>Categories (Gherkin tags) that apply to this test, from both the class and the method.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>Services registered for the run: configuration, module clients, and user registrations.</summary>
    public IServiceProvider Services { get; }

    /// <summary>Signals that the run is shutting down and the test should abandon its work.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>
    /// The 1-based attempt number. Greater than 1 only when <see cref="PreceptRetryAttribute"/> caused a rerun.
    /// </summary>
    public int Attempt { get; internal set; } = 1;

    /// <summary>
    /// The outcome recorded so far. Inside <c>[PreceptAfterScenario]</c> hooks this already reflects how the
    /// test body ended, which is what lets modules capture artifacts only on failure.
    /// </summary>
    public PreceptOutcome Outcome { get; internal set; } = PreceptOutcome.Passed;

    /// <summary>The exception that ended the test, if any.</summary>
    public Exception? Failure { get; internal set; }

    /// <summary>Directory for files this test produces. Created on first access.</summary>
    public string ArtifactDirectory
    {
        get
        {
            var root = Services.GetService(typeof(PreceptRunPaths)) is PreceptRunPaths paths
                ? paths.ArtifactRoot
                : Path.Combine(Environment.CurrentDirectory, "PreceptArtifacts");

            var directory = Path.Combine(root, Sanitize(TestId));
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    /// <summary>Files captured during the test — screenshots, traces, request logs, query results.</summary>
    public IReadOnlyCollection<PreceptArtifact> Artifacts => _artifacts.ToArray();

    /// <summary>Diagnostic lines recorded during the test, surfaced in the test report on failure.</summary>
    public IReadOnlyCollection<string> Messages => _messages.ToArray();

    /// <summary>Writes a diagnostic line into the test's log.</summary>
    public void Log(string message) => _messages.Enqueue(message);

    /// <summary>Records an already-written file as an artifact of this test.</summary>
    public void AddArtifact(string path, string? description = null) =>
        _artifacts.Enqueue(new PreceptArtifact(path, description ?? Path.GetFileName(path)));

    /// <summary>Writes <paramref name="content"/> into the artifact directory and records it.</summary>
    public async Task<string> AttachAsync(string fileName, ReadOnlyMemory<byte> content, string? description = null)
    {
        var path = Path.Combine(ArtifactDirectory, Sanitize(fileName));
        await File.WriteAllBytesAsync(path, content.ToArray(), CancellationToken).ConfigureAwait(false);
        AddArtifact(path, description);
        return path;
    }

    /// <summary>Writes <paramref name="content"/> into the artifact directory as UTF-8 text and records it.</summary>
    public async Task<string> AttachTextAsync(string fileName, string content, string? description = null)
    {
        var path = Path.Combine(ArtifactDirectory, Sanitize(fileName));
        await File.WriteAllTextAsync(path, content, CancellationToken).ConfigureAwait(false);
        AddArtifact(path, description);
        return path;
    }

    /// <summary>
    /// Ties a resource's lifetime to this test. Registered resources are disposed after the
    /// <c>[PreceptAfterScenario]</c> hook has run, in reverse order of registration, so a hook can
    /// still take a screenshot from a browser page that is about to be closed.
    /// </summary>
    /// <param name="resource">An <see cref="IDisposable"/> or <see cref="IAsyncDisposable"/>.</param>
    public void RegisterForDisposal(object resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (resource is not (IDisposable or IAsyncDisposable))
        {
            throw new ArgumentException(
                $"'{resource.GetType().FullName}' is neither IDisposable nor IAsyncDisposable.", nameof(resource));
        }

        _disposables.Push(resource);
    }

    /// <summary>Disposes everything registered with <see cref="RegisterForDisposal"/>.</summary>
    internal async Task DisposeResourcesAsync()
    {
        while (_disposables.TryPop(out var resource))
        {
            try
            {
                switch (resource)
                {
                    case IAsyncDisposable asyncDisposable:
                        await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                        break;
                    case IDisposable disposable:
                        disposable.Dispose();
                        break;
                }
            }
            catch (Exception ex)
            {
                // A cleanup failure must not overwrite the test's real verdict.
                Log($"Disposing '{resource.GetType().Name}' failed: {ex.Message}");
            }
        }
    }

    /// <summary>Stores an arbitrary value for the duration of the test.</summary>
    public void Set(string key, object? value) => _properties[key] = value;

    /// <summary>Reads a value previously stored with <see cref="Set"/>.</summary>
    public T? Get<T>(string key) => _properties.TryGetValue(key, out var value) && value is T typed ? typed : default;

    internal static IDisposable Enter(PreceptTestContext context)
    {
        CurrentContext.Value = context;
        return new Scope();
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        Span<char> buffer = stackalloc char[value.Length];
        for (var i = 0; i < value.Length; i++)
        {
            buffer[i] = Array.IndexOf(invalid, value[i]) >= 0 ? '_' : value[i];
        }

        var sanitized = new string(buffer);
        return sanitized.Length > 120 ? sanitized[..120] : sanitized;
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => CurrentContext.Value = null;
    }
}

/// <summary>A file produced by a test.</summary>
/// <param name="Path">Absolute path to the file.</param>
/// <param name="Description">Short label shown in reports.</param>
public sealed record PreceptArtifact(string Path, string Description);

/// <summary>Well-known directories for a run.</summary>
public sealed class PreceptRunPaths
{
    public PreceptRunPaths(string artifactRoot) => ArtifactRoot = artifactRoot;

    /// <summary>Root directory under which each test gets its own artifact folder.</summary>
    public string ArtifactRoot { get; }
}
