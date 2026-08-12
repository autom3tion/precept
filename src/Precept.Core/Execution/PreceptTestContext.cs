using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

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
    private const int MaxDirectoryNameLength = 48;

    private static readonly AsyncLocal<PreceptTestContext?> CurrentContext = new();

    private readonly ConcurrentQueue<PreceptArtifact> _artifacts = new();
    private readonly ConcurrentQueue<string> _messages = new();
    private readonly ConcurrentDictionary<string, object?> _properties = new(StringComparer.Ordinal);
    private readonly ConcurrentStack<object> _disposables = new();

    private string? _directoryName;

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
    /// The 1-based attempt number. Greater than 1 only when <see cref="RetryAttribute"/> caused a rerun.
    /// </summary>
    public int Attempt { get; internal set; } = 1;

    /// <summary>
    /// The outcome recorded so far. Inside <c>[AfterTest]</c> hooks this already reflects how the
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

            var directory = Path.Combine(root, _directoryName ??= BuildDirectoryName());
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

    /// <summary>
    /// Builds the path a file of this test should be written to: <paramref name="fileName"/>,
    /// stripped of anything the file system would not accept, inside <see cref="ArtifactDirectory"/>.
    /// </summary>
    public string ArtifactPath(string fileName) => Path.Combine(ArtifactDirectory, Sanitize(fileName));

    /// <summary>Records an already-written file as an artifact of this test.</summary>
    public void AddArtifact(string path, string? description = null) =>
        _artifacts.Enqueue(new PreceptArtifact(path, description ?? Path.GetFileName(path)));

    /// <summary>Writes <paramref name="content"/> into the artifact directory and records it.</summary>
    public async Task<string> AttachAsync(string fileName, ReadOnlyMemory<byte> content, string? description = null)
    {
        var path = ArtifactPath(fileName);
        await File.WriteAllBytesAsync(path, content.ToArray(), CancellationToken).ConfigureAwait(false);
        AddArtifact(path, description);
        return path;
    }

    /// <summary>Writes <paramref name="content"/> into the artifact directory as UTF-8 text and records it.</summary>
    public async Task<string> AttachTextAsync(string fileName, string content, string? description = null)
    {
        var path = ArtifactPath(fileName);
        await File.WriteAllTextAsync(path, content, CancellationToken).ConfigureAwait(false);
        AddArtifact(path, description);
        return path;
    }

    /// <summary>
    /// Ties a resource's lifetime to this test. Registered resources are disposed after the
    /// <c>[AfterTest]</c> hook has run, in reverse order of registration, so a hook can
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

    /// <summary>
    /// Names the test's artifact directory. Kept short on purpose: Windows caps a full path at 260
    /// characters, and a test id carrying a namespace, a class name, a method name and an example
    /// row spends well over a hundred of them on its own. Overshooting is not obvious when it
    /// happens — the artifact is still written, because .NET does not enforce the limit, but the TRX
    /// writer's copy of it fails with "attachment not found" and the file never reaches the report.
    /// </summary>
    /// <remarks>
    /// Ids too long to keep whole are cut and given a hash of the id they came from. Truncation
    /// alone would merge two tests that differ only past the cut — two rows of one example table
    /// routinely do — and they would then overwrite each other's screenshots and traces.
    /// </remarks>
    private string BuildDirectoryName()
    {
        // An id short enough to keep whole is already unique, so it needs nothing added to it.
        var whole = Sanitize(TestId, MaxDirectoryNameLength);
        if (whole.Length < MaxDirectoryNameLength)
        {
            return whole;
        }

        // Otherwise lead with the part a human scanning the directory listing recognises — the
        // class and method, without the namespace they are buried under.
        var typeName = ClassName[(ClassName.LastIndexOf('.') + 1)..];
        var hash = ShortHash(TestId);
        var label = Sanitize($"{typeName}.{MethodName}", MaxDirectoryNameLength - hash.Length - 1);

        return string.Concat(label, "_", hash);
    }

    /// <summary>The first four bytes of the id's SHA-256, so a rerun lands in the same directory.</summary>
    private static string ShortHash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 4));

    private static string Sanitize(string value, int maxLength = 120)
    {
        var invalid = Path.GetInvalidFileNameChars();
        Span<char> buffer = value.Length <= 512 ? stackalloc char[value.Length] : new char[value.Length];
        for (var i = 0; i < value.Length; i++)
        {
            buffer[i] = Array.IndexOf(invalid, value[i]) >= 0 ? '_' : value[i];
        }

        return Trim(buffer.Length > maxLength ? buffer[..maxLength] : buffer);
    }

    /// <summary>
    /// Drops trailing dots and spaces. Windows strips them from a path it is given, so a name
    /// ending in one is written to disk under a name that no longer matches the path recorded for
    /// it — and any reader that bypasses that normalisation, as the TRX writer does for long paths,
    /// looks for a file that is not there.
    /// </summary>
    private static string Trim(ReadOnlySpan<char> value) => value.TrimEnd([' ', '.']).ToString();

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
