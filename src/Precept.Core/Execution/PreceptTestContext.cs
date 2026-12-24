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
    private readonly ConcurrentQueue<Func<Task>> _verifications = new();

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

            // A rerun writes beside the first attempt, not over it. Every module names its files the
            // same way each time — failure.png, trace.zip — and the failed attempt's are the ones a
            // flaky test exists to show. Only a rerun pays for the extra level, so a test that
            // passes first time keeps the layout it always had.
            if (Attempt > 1)
            {
                directory = Path.Combine(directory, $"attempt-{Attempt}");
            }

            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    /// <summary>Files captured during the test — screenshots, traces, request logs, query results.</summary>
    public IReadOnlyCollection<PreceptArtifact> Artifacts => _artifacts.ToArray();

    /// <summary>Diagnostic lines recorded during the test, surfaced in the test report on failure.</summary>
    public IReadOnlyCollection<string> Messages => _messages.ToArray();

    /// <summary>
    /// How many lines have been logged, without copying them. The dashboard feed reads a running
    /// test's log twice a second and copies it only when this has moved.
    /// </summary>
    internal int MessageCount => _messages.Count;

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

    /// <summary>
    /// Registers a check that runs after the test body and its <c>[AfterTest]</c> hook, and whose
    /// failure fails a test that would otherwise have passed.
    /// </summary>
    /// <param name="verification">
    /// The check. Throwing is how it fails the test; the exception becomes the test's failure, in
    /// the same shape an assertion inside the test would have produced.
    /// </param>
    /// <remarks>
    /// <para>
    /// For a verdict a module reaches on the test's behalf rather than one the test asked for: a
    /// console error the page logged while nobody was looking, a request that failed after the last
    /// assertion passed. The test cannot check those itself, because the moment they matter is after
    /// the last line it wrote.
    /// </para>
    /// <para>
    /// Registered checks run in the order they were registered, before anything given to
    /// <see cref="RegisterForDisposal"/> is disposed — so a check still has the page, the connection
    /// or the client it is checking — and the outcome is settled before they are, so a failure here
    /// still gets the module's failure diagnostics captured on the way out. A test that already
    /// failed keeps its own failure and the check's is logged instead: the first thing to go wrong is
    /// the one worth reporting, and a console error is usually a symptom of it.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// PreceptTestContext.Current?.RegisterVerification(() =&gt; session.VerifyNoErrorsAsync());
    /// </code>
    /// </example>
    public void RegisterVerification(Func<Task> verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        _verifications.Enqueue(verification);
    }

    /// <summary>
    /// Runs everything registered with <see cref="RegisterVerification"/> and returns the first
    /// failure, or <see langword="null"/> when they all passed.
    /// </summary>
    /// <remarks>
    /// Every check runs even after one has failed, because they belong to different modules and one
    /// module's verdict is not a reason to leave another's page unexamined. The later failures are
    /// logged rather than returned, since a test has one failure.
    /// </remarks>
    /// <param name="within">Runs each check under the caller's limit; without one a check is waited for.</param>
    internal async Task<Exception?> VerifyAsync(Func<Func<Task>, Task>? within = null)
    {
        Exception? failure = null;

        while (_verifications.TryDequeue(out var verification))
        {
            try
            {
                await (within is null ? verification() : within(verification)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (failure is null)
                {
                    failure = ex;
                }
                else
                {
                    Log($"A further verification failed: {ex.Message}");
                }
            }
        }

        return failure;
    }

    /// <summary>Disposes everything registered with <see cref="RegisterForDisposal"/>.</summary>
    /// <param name="within">Runs each disposal under the caller's limit; without one a disposal is waited for.</param>
    internal async Task DisposeResourcesAsync(Func<object, Func<Task>, Task>? within = null)
    {
        while (_disposables.TryPop(out var resource))
        {
            try
            {
                await (within is null ? DisposeAsync(resource) : within(resource, () => DisposeAsync(resource))).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A cleanup failure must not overwrite the test's real verdict.
                Log($"Disposing '{resource.GetType().Name}' failed: {ex.Message}");
            }
        }

        static async Task DisposeAsync(object resource)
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
    }

    /// <summary>
    /// Removes the test's artifact directory if it ended the test with no file in it, so a run's
    /// artifact root holds only the directories that have something to show.
    /// </summary>
    /// <remarks>
    /// The directory is created the moment a module asks for a path inside it, and a module that
    /// records on failure has to ask before the test runs — Playwright takes the paths for its
    /// video, network log and trace when the browser context is opened. A passing test therefore
    /// leaves the directory behind with nothing in it, and a pipeline publishing the root ships an
    /// empty folder per test. Emptiness is judged by files, not entries: Playwright creates the
    /// video directory itself, so a discarded recording leaves an empty subdirectory rather than
    /// nothing. A directory that was never asked for is not looked for, and a failure to remove one
    /// — a file still open on Windows — is not worth a test's verdict.
    /// </remarks>
    internal void DiscardEmptyArtifactDirectory()
    {
        if (_directoryName is null)
        {
            return;
        }

        var directory = ArtifactDirectory;

        try
        {
            if (!Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any())
            {
                Directory.Delete(directory, recursive: true);

                // A rerun's directory sits under the test's own, which the rerun created on the way
                // in; if nothing else left a file there either, it goes too. Never on the first
                // attempt, whose parent is the run's root.
                var parent = Path.GetDirectoryName(directory)!;
                if (Attempt > 1 &&
                    Directory.Exists(parent) &&
                    !Directory.EnumerateFiles(parent, "*", SearchOption.AllDirectories).Any())
                {
                    Directory.Delete(parent, recursive: true);
                }
            }
        }
        catch (IOException ex)
        {
            Log($"Removing the empty artifact directory '{directory}' failed: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Log($"Removing the empty artifact directory '{directory}' failed: {ex.Message}");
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
    /// Every name ends in a hash of the id it came from. Without one, two tests that differ only in
    /// what the name cannot hold would overwrite each other's screenshots and traces: rows cut to the
    /// same length, <c>a/b</c> and <c>a_b</c> once the separator is replaced, or <c>x</c> and <c>X</c>
    /// on a file system that ignores case, as those of macOS and Windows do.
    /// </remarks>
    private string BuildDirectoryName()
    {
        var hash = ShortHash(TestId);
        var room = MaxDirectoryNameLength - hash.Length - 1;

        // An id too long to keep whole gives way to the part a human scanning the directory listing
        // recognises — the class and method, without the namespace they are buried under.
        var typeName = ClassName[(ClassName.LastIndexOf('.') + 1)..];
        var label = Sanitize(TestId.Length <= room ? TestId : $"{typeName}.{MethodName}", room);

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
public sealed class PreceptRunPaths(string artifactRoot)
{
    /// <summary>Root directory under which each test gets its own artifact folder.</summary>
    public string ArtifactRoot { get; } = artifactRoot;
}
