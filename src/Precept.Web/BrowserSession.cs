using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// One test's browser session: its own context, cookies, storage and page. Disposing it captures
/// whatever diagnostics the settings ask for, then tears the context down.
/// </summary>
/// <remarks>
/// <para>
/// Obtain one with <see cref="Browser.StartAsync"/> rather than constructing it; that keeps a
/// single session per name per test and registers it for automatic cleanup.
/// </para>
/// <para>
/// A test may hold more than one, each under a <see cref="Name"/> of its own — two signed-in users
/// in one scenario, an administrator alongside a customer. They share a browser and nothing else:
/// separate contexts, separate cookies, separate storage. Page objects are pointed at whichever of
/// them the scenario is currently acting as, by assigning <see cref="IPageContext.Page"/>.
/// </para>
/// </remarks>
public sealed class BrowserSession : IAsyncDisposable
{
    private const string ContextKeyPrefix = "precept.web.session";
    private const string NamesKey = "precept.web.sessions";

    private readonly BrowserFactory _factory;
    private readonly PreceptWebSettings _settings;
    private readonly PreceptTestContext? _test;
    private readonly IBrowserContext _context;
    private readonly string? _tracePath;
    private readonly string? _harPath;
    private readonly IDisposable? _liveView;

    private readonly ConcurrentQueue<string> _consoleErrors = new();
    private readonly ConcurrentQueue<string> _pageErrors = new();
    private readonly ConcurrentQueue<Task> _downloads = new();

    // Every tab the context ever opened, closed ones included. Only for the videos: Playwright writes
    // one per page, and IBrowserContext.Pages has forgotten a closed tab by teardown, so its video
    // would be neither attached nor deleted.
    private readonly ConcurrentQueue<IPage> _pages = new();

    private bool _disposed;

    private BrowserSession(
        BrowserFactory factory,
        PreceptTestContext? test,
        string name,
        IBrowserContext context,
        IPage page,
        string? tracePath,
        string? harPath,
        IDisposable? liveView)
    {
        _factory = factory;
        _settings = factory.Settings;
        _test = test;
        _context = context;
        _tracePath = tracePath;
        _harPath = harPath;
        _liveView = liveView;
        Name = name;
        Page = page;
        _pages.Enqueue(page);
    }

    /// <summary>
    /// What this session is called, and empty for the test's default session. It is also the
    /// identity a saved storage state is filed under, so a session named <c>admin</c> starts from
    /// the state an earlier <see cref="SaveStorageStateAsync(string?)"/> saved under that name.
    /// </summary>
    public string Name { get; }

    /// <summary>The page this test drives.</summary>
    public IPage Page { get; }

    /// <summary>The isolated browser context backing <see cref="Page"/>.</summary>
    public IBrowserContext Context => _context;

    /// <summary>The names of the sessions this test has started, for a message that has to explain why.</summary>
    internal static IReadOnlyList<string> Names() =>
        PreceptTestContext.Current?.Get<List<string>>(NamesKey) is { } names ? [.. names] : [];

    /// <summary>
    /// Console errors the page has written so far, oldest first. Uncaught exceptions are in
    /// <see cref="PageErrors"/> rather than here, even though a browser prints both in red.
    /// </summary>
    public IReadOnlyList<string> ConsoleErrors => [.. _consoleErrors];

    /// <summary>Exceptions the page threw and nothing caught, oldest first.</summary>
    public IReadOnlyList<string> PageErrors => [.. _pageErrors];

    internal static async Task<BrowserSession> CreateAsync(BrowserFactory factory, PreceptTestContext? test, string name)
    {
        var browser = await factory.GetBrowserAsync().ConfigureAwait(false);
        var settings = factory.Settings;

        // The device's emulation profile first, then the settings over the top of it — a viewport,
        // a locale, credentials the environment needs. Both end up in one options object because
        // Playwright takes the context's whole description at once.
        var options = factory.NewContextOptions();
        settings.ApplyTo(options);

        string? harPath = null;

        // Recordings need somewhere to be written, which a session outside a test has not got. One
        // is only ever started deliberately — from a run-level hook — and its interest is the state
        // it leaves behind rather than a report of how it went.
        if (test is not null)
        {
            if (settings.Video is not PreceptCapture.Never)
            {
                options.RecordVideoDir = name.Length == 0
                    ? Path.Combine(test.ArtifactDirectory, "video")
                    : Path.Combine(test.ArtifactDirectory, "video", name);
                options.RecordVideoFps = settings.VideoFps;
            }

            if (settings.Har is not PreceptCapture.Never)
            {
                harPath = test.ArtifactPath(Decorate("network.har", name));
                options.RecordHarPath = harPath;
            }
        }

        var context = await browser.NewContextAsync(options).ConfigureAwait(false);

        // Whatever this identity was last signed in as — applied to the context, never put in its
        // options, and before tracing starts. Playwright writes a context's options into the trace,
        // so a state given as NewContextOptions.StorageState put every cookie and token of the
        // signed-in user into each trace.zip, which goes wherever the report goes.
        if (factory.StorageStateFor(name) is { } storageState)
        {
            await ApplyStorageStateAsync(context, storageState).ConfigureAwait(false);
        }

        context.SetDefaultTimeout(settings.TimeoutMilliseconds);
        context.SetDefaultNavigationTimeout(settings.ResolveNavigationTimeout());

        string? tracePath = null;
        if (settings.Trace is not PreceptCapture.Never && test is not null)
        {
            tracePath = test.ArtifactPath(Decorate("trace.zip", name));
            await context.Tracing.StartAsync(new TracingStartOptions
            {
                Screenshots = true,
                Snapshots = true,
                AriaSnapshots = settings.TraceAriaSnapshots,
                ScreenSnapshots = settings.TraceScreenSnapshots,
                Sources = false,
                Title = test.DisplayName,
            }).ConfigureAwait(false);
        }

        var page = await context.NewPageAsync().ConfigureAwait(false);

        var session = new BrowserSession(factory, test, name, context, page, tracePath, harPath, Offer(test, name, browser, context, page));
        session.Watch();
        return session;
    }

    /// <summary>
    /// Offers the page to the dashboard, if the runner has a live view. Free while nobody watches: the
    /// runner records the source and starts nothing. Only Chromium for now — the other engines need a
    /// screenshot loop, which arrives in a later release.
    /// </summary>
    private static IDisposable? Offer(PreceptTestContext? test, string name, IBrowser browser, IBrowserContext context, IPage page)
    {
        if (test is null || browser.BrowserType.Name != "chromium" || test.Services.GetService(typeof(IPreceptLiveView)) is not IPreceptLiveView liveView)
        {
            return null;
        }

        try
        {
            return liveView.Attach(test, name, "chromium", new ChromiumFrameSource(context, page));
        }
        catch (Exception)
        {
            // Watching is a convenience; it must never cost a test its browser.
            return null;
        }
    }

    /// <summary>
    /// Hands a state to the context. Playwright takes it only from a file, so it is written to one
    /// only this account can read, under a name nothing else will guess, and deleted as soon as it
    /// has been read.
    /// </summary>
    private static async Task ApplyStorageStateAsync(IBrowserContext context, string state)
    {
        var path = Path.Combine(Path.GetTempPath(), $"precept-state-{Guid.NewGuid():N}.json");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var stream = new FileStream(path, options))
            await using (var writer = new StreamWriter(stream))
            {
                await writer.WriteAsync(state).ConfigureAwait(false);
            }

            await context.SetStorageStateAsync(path).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The session this test has already started, or <see langword="null"/> if it has not started
    /// one. Reading it never launches a browser, which is what lets a page object resolve the page
    /// synchronously — see <see cref="PageContext"/>.
    /// </summary>
    internal static BrowserSession? Current(string name = "") =>
        PreceptTestContext.Current?.Get<BrowserSession>(ContextKey(name));

    /// <summary>
    /// Returns the named session for the current test, creating it on first use. Every call under
    /// one name within one test hands back the same session.
    /// </summary>
    internal static async Task<BrowserSession> CurrentAsync(string name = "")
    {
        var test = PreceptTestContext.Current
            ?? throw new InvalidOperationException(
                "No test is running. Precept.Web can only be used from inside a test, step or scenario hook — " +
                "outside one, BrowserFactory.NewSessionAsync() opens a session of its own.");

        var key = ContextKey(name);

        if (test.Get<BrowserSession>(key) is { } existing)
        {
            return existing;
        }

        var factory = test.Services.GetService(typeof(BrowserFactory)) as BrowserFactory
            ?? throw new InvalidOperationException(
                "Precept.Web is not registered. Call services.AddPreceptWeb() from your IPreceptStartup.");

        var session = await CreateAsync(factory, test, name).ConfigureAwait(false);

        test.Set(key, session);
        test.RegisterForDisposal(session);

        if (name.Length > 0)
        {
            // Only the named ones are tracked, and only so that "no session has been started" can
            // tell a test that has started two of them what it did instead.
            var names = test.Get<List<string>>(NamesKey);
            if (names is null)
            {
                names = [];
                test.Set(NamesKey, names);
            }

            lock (names)
            {
                names.Add(name);
            }
        }

        // Registered even where nothing is configured to fail on, so that a project turning the
        // setting on in an overlay does not also have to have registered something in advance.
        test.RegisterVerification(session.VerifyNoErrorsAsync);

        return session;
    }

    /// <summary>Takes a screenshot and attaches it to the current test.</summary>
    /// <param name="fileName">
    /// What to call it. A named session's screenshots carry the name, so two users in one scenario
    /// do not overwrite each other's.
    /// </param>
    public async Task<string> CaptureScreenshotAsync(string fileName = "screenshot.png")
    {
        if (_test is null)
        {
            throw new InvalidOperationException(
                "This session belongs to no test, so a screenshot has nowhere to be attached. Take one with Page.ScreenshotAsync.");
        }

        // Callers name screenshots after the step or the scenario that took them, which is how a
        // colon or a quote ends up in a file name. AttachAsync already sanitizes; this went
        // straight to Playwright, which wrote the file under whatever name the platform made of it.
        var path = _test.ArtifactPath(Decorate(fileName, Name));
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true }).ConfigureAwait(false);
        _test.AddArtifact(path, "Screenshot");
        return path;
    }

    /// <summary>
    /// Saves this session's cookies and local storage as the identity behind <see cref="Name"/>, so
    /// that every session started under that name from now on begins signed in.
    /// </summary>
    /// <param name="path">
    /// Also write the state to this file, for a later run — or another suite — to start from through
    /// <see cref="PreceptWebSettings.StorageState"/>. Omitted, the state lives only in this run.
    /// </param>
    /// <returns>The state, as the JSON Playwright writes.</returns>
    /// <remarks>
    /// Normally called once from <see cref="IPreceptStartup.BeforeRunAsync"/>, against a session
    /// from <see cref="BrowserFactory.NewSessionAsync"/>: sign in there and the whole run is signed
    /// in, at the cost of one sign-in rather than one per test.
    /// <para>
    /// The state is never attached to the test as an artifact, whatever else the module attaches. It
    /// is a session cookie or a bearer token in a file — the credential itself, not a record of one —
    /// and an artifact goes wherever the report goes.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// public async Task BeforeRunAsync(IServiceProvider services)
    /// {
    ///     var factory = services.GetRequiredService&lt;BrowserFactory&gt;();
    ///     await using var session = await factory.NewSessionAsync();
    ///
    ///     await session.Page.GotoAsync("/sign-in");
    ///     await session.Page.GetByLabel("Email").FillAsync("qa@example.com");
    ///     await session.Page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
    ///     await session.SaveStorageStateAsync();
    /// }
    /// </code>
    /// </example>
    public Task<string> SaveStorageStateAsync(string? path = null) =>
        SaveStorageStateAsync(path is null ? null : new BrowserContextStorageStateOptions { Path = path });

    /// <summary>
    /// Saves this session's state as the identity behind <see cref="Name"/>, with anything
    /// Playwright's own <c>StorageStateAsync</c> accepts — IndexedDB, or the origin private file
    /// system an application keeps its signed-in state in.
    /// </summary>
    /// <param name="options">Passed to Playwright as they are, <c>Path</c> included.</param>
    /// <returns>The state, as the JSON Playwright writes.</returns>
    /// <example>
    /// <code>
    /// await session.SaveStorageStateAsync(new BrowserContextStorageStateOptions { IndexedDB = true, Opfs = true });
    /// </code>
    /// </example>
    public async Task<string> SaveStorageStateAsync(BrowserContextStorageStateOptions? options)
    {
        var state = await _context.StorageStateAsync(options).ConfigureAwait(false);

        _factory.SaveStorageState(Name, state);
        _test?.Log(Name.Length == 0
            ? "Saved the storage state; sessions started from here on begin signed in."
            : $"Saved the storage state for '{Name}'.");

        return state;
    }

    /// <summary>
    /// Fails the test when the page logged what the settings said not to tolerate. Registered as a
    /// verification, so it runs after the test's last line and can fail a test that passed.
    /// </summary>
    internal Task VerifyNoErrorsAsync()
    {
        if (_settings.FailOnPageErrors && !_pageErrors.IsEmpty)
        {
            throw new PreceptWebErrorException("threw", "exception", "nothing caught", _pageErrors);
        }

        if (_settings.FailOnConsoleErrors && !_consoleErrors.IsEmpty)
        {
            throw new PreceptWebErrorException("logged", "error", "to the browser console", _consoleErrors);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Subscribes to what the page says about itself. On the context rather than the page, so a
    /// popup or a second tab is watched on the same terms as the tab the session opened.
    /// </summary>
    private void Watch()
    {
        _context.Page += (_, page) => _pages.Enqueue(page);

        _context.Console += (_, message) =>
        {
            var isError = string.Equals(message.Type, "error", StringComparison.Ordinal);

            if (isError)
            {
                // Collected whatever ConsoleLogging says: the verdict and the session's own
                // ConsoleErrors are what the errors are for, and the log is only one of their readers.
                _consoleErrors.Enqueue(message.Text);
            }

            if (_settings.ConsoleLogging == PreceptConsoleLogging.All ||
                (isError && _settings.ConsoleLogging == PreceptConsoleLogging.Errors))
            {
                _test?.Log($"[console:{message.Type}] {message.Text}");
            }
        };

        _context.WebError += (_, error) =>
        {
            _pageErrors.Enqueue(error.Error);
            _test?.Log($"[page error] {error.Error}");
        };

        if (_settings.SaveDownloads && _test is not null)
        {
            // Started here and awaited at disposal: the handler cannot be asynchronous, and the file
            // Playwright is holding is deleted with the context, so the copy has to finish before
            // the context closes.
            _context.Download += (_, download) => _downloads.Enqueue(SaveDownloadAsync(download));
        }
    }

    private async Task SaveDownloadAsync(IDownload download)
    {
        try
        {
            var path = _test!.ArtifactPath(Decorate(download.SuggestedFilename, Name));
            await download.SaveAsAsync(path).ConfigureAwait(false);
            _test.AddArtifact(path, "Download");
        }
        catch (Exception ex)
        {
            _test?.Log($"Saving the download '{download.SuggestedFilename}' failed: {ex.Message}");
        }
    }

    /// <summary>Whether a recording made under <paramref name="mode"/> is kept by a test that ended this way.</summary>
    internal static bool Keeps(PreceptCapture mode, bool failed) =>
        mode is PreceptCapture.Always || (mode is PreceptCapture.OnFailure && failed);

    /// <summary>
    /// What the teardown screenshot is called. The name says what the file is evidence of, which is
    /// what a report is read by: a failure.png is the state something broke in, a screenshot.png is
    /// a record of what was exercised.
    /// </summary>
    internal static string ScreenshotFileName(bool failed) =>
        failed ? "failure.png" : "screenshot.png";

    /// <summary>
    /// Screenshots every tab the context has open. <see cref="Page"/> is only the tab the session
    /// started with, and a test that moved on to a popup failed in the popup: capturing that one
    /// alone showed the tab the test had left, and nothing at all once it had been closed.
    /// </summary>
    private async Task CaptureTabsAsync(PreceptTestContext test, bool failed)
    {
        var open = _context.Pages;

        if (open.Count == 0)
        {
            test.Log("Every tab had been closed by teardown, so there was nothing to screenshot.");
            return;
        }

        for (var index = 0; index < open.Count; index++)
        {
            var tab = index + 1;

            // Each on its own: one tab that crashed or hangs must not cost the others theirs.
            try
            {
                var path = test.ArtifactPath(Decorate(TabFileName(ScreenshotFileName(failed), tab), Name));
                await open[index].ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true }).ConfigureAwait(false);
                test.AddArtifact(path, TabDescription("Screenshot", tab));
            }
            catch (Exception ex)
            {
                test.Log($"Capturing the teardown screenshot of tab {tab} failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// What a tab's file is called. The first keeps the plain name, so a test with one tab — most of
    /// them — leaves the files it always did; the rest are numbered in the order they were opened.
    /// </summary>
    internal static string TabFileName(string fileName, int tab) =>
        tab == 1 ? fileName : $"{Path.GetFileNameWithoutExtension(fileName)}-tab-{tab}{Path.GetExtension(fileName)}";

    private static string TabDescription(string kind, int tab) => tab == 1 ? kind : $"{kind} (tab {tab})";

    /// <summary>Names a file after the session that produced it, so two sessions do not collide.</summary>
    internal static string Decorate(string fileName, string name) =>
        name.Length == 0
            ? fileName
            : $"{Path.GetFileNameWithoutExtension(fileName)}-{name}{Path.GetExtension(fileName)}";

    private static string ContextKey(string name) =>
        name.Length == 0 ? ContextKeyPrefix : $"{ContextKeyPrefix}:{name}";

    /// <summary>How long teardown waits on work the page started, as the settings' own timeout.</summary>
    private TimeSpan Timeout => TimeSpan.FromMilliseconds(
        _settings.TimeoutMilliseconds > 0 ? _settings.TimeoutMilliseconds : 30_000);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var failed = _test?.Outcome is PreceptOutcome.Failed;

        // First, before diagnostics: the stream stops in the background, so capturing the failure screenshot
        // and closing the context never wait on the dashboard.
        try
        {
            _liveView?.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            // A session outside a test - one opened from BeforeRunAsync to sign in - has no test
            // to attach a screenshot to, the way no recording was started for it.
            if (_test is not null && Keeps(_settings.Screenshot, failed))
            {
                await CaptureTabsAsync(_test, failed).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _test?.Log($"Capturing the teardown screenshot failed: {ex.Message}");
        }

        try
        {
            var downloads = new List<Task>();

            while (_downloads.TryDequeue(out var download))
            {
                downloads.Add(download);
            }

            // Bounded, and by the timeout everything else in the module waits on rather than a knob
            // of its own: a download the server never finishes sending would otherwise hold the test
            // open for as long as it stayed unfinished, and this runs at teardown where nothing is
            // left to time the test out.
            if (downloads.Count > 0)
            {
                await Task.WhenAll(downloads).WaitAsync(Timeout).ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            // The copy is abandoned rather than cancelled — the context closes a moment later and
            // takes Playwright's own copy with it, which is what the attempt then fails on.
            _test?.Log(
                $"A download had not finished after {Timeout.TotalSeconds:0.##}s and is missing from the artifacts.");
        }
        catch (Exception ex)
        {
            _test?.Log($"Waiting for a download to finish failed: {ex.Message}");
        }

        try
        {
            if (_tracePath is not null)
            {
                // Stopping with a path writes the trace; without one it is discarded, which is how
                // an OnFailure run of a green suite costs disk for nothing.
                var keep = Keeps(_settings.Trace, failed);

                await _context.Tracing.StopAsync(new TracingStopOptions
                {
                    Path = keep ? _tracePath : null,
                }).ConfigureAwait(false);

                if (keep)
                {
                    _test?.AddArtifact(_tracePath, "Playwright trace");
                }
            }
        }
        catch (Exception ex)
        {
            _test?.Log($"Stopping the Playwright trace failed: {ex.Message}");
        }

        // Every tab records a video of its own, popups included, so every one is kept or deleted:
        // handling only the first left a failure's popup unreported and a passing test's on disk.
        var videos = _settings.Video is not PreceptCapture.Never && _test is not null
            ? _pages.Distinct()
                .Select((page, index) => (page.Video, Tab: index + 1))
                .Where(entry => entry.Video is not null)
                .ToList()
            : [];

        await _context.CloseAsync().ConfigureAwait(false);

        foreach (var (video, tab) in videos)
        {
            try
            {
                // The video file only exists once the context has closed. Playwright writes it
                // whatever happened, so an unwanted recording is deleted rather than never made.
                if (Keeps(_settings.Video, failed))
                {
                    _test?.AddArtifact(await video!.PathAsync().ConfigureAwait(false), TabDescription("Video", tab));
                }
                else
                {
                    await video!.DeleteAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _test?.Log($"Handling the video of tab {tab} failed: {ex.Message}");
            }
        }

        try
        {
            if (_harPath is not null)
            {
                // Playwright writes the HAR as the context closes whatever happened, so an
                // unwanted copy is deleted rather than never written.
                if (Keeps(_settings.Har, failed))
                {
                    _test?.AddArtifact(_harPath, "Network log (HAR)");
                }
                else
                {
                    File.Delete(_harPath);
                }
            }
        }
        catch (Exception ex)
        {
            _test?.Log($"Handling the network log failed: {ex.Message}");
        }
    }
}
