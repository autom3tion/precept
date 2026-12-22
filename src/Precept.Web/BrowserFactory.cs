namespace Precept.Web;

/// <summary>
/// Owns the expensive, run-wide Playwright objects. Launching a browser costs hundreds of
/// milliseconds, so one browser is shared by the whole run while each test still gets its own
/// isolated context.
/// </summary>
public sealed class BrowserFactory : IAsyncDisposable
{
    /// <summary>The folder beside the test app that kept storage states are written to.</summary>
    public const string StorageStateFolderName = "PreceptStorageStates";

    private const string DefaultStateFile = "default.json";
    private const string NamedStatePrefix = "session-";

    private readonly PreceptWebSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _storageStates = new(StringComparer.Ordinal);
    private readonly string? _stateFolder;

    private IPlaywright? _playwright;
    private IBrowser? _browser;

    /// <summary>
    /// A factory with nothing known about where it runs, so <see cref="PreceptStorageStateKeeping.Auto"/>
    /// keeps nothing on disk. <c>AddPreceptWeb</c> builds the factory with that answer.
    /// </summary>
    public BrowserFactory(PreceptWebSettings settings)
        : this(settings, isContinuousIntegration: null, AppContext.BaseDirectory)
    {
    }

    /// <param name="settings">The web settings.</param>
    /// <param name="isContinuousIntegration">Whether the run is on a build agent; null when nobody said.</param>
    /// <param name="appFolder">The folder the kept states' own folder goes in: the test app's.</param>
    internal BrowserFactory(PreceptWebSettings settings, bool? isContinuousIntegration, string appFolder)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        var keep = settings.KeepStorageStates switch
        {
            PreceptStorageStateKeeping.Always => true,
            PreceptStorageStateKeeping.Auto => isContinuousIntegration == false,
            _ => false,
        };

        _stateFolder = keep ? Path.Combine(appFolder, StorageStateFolderName) : null;
    }

    /// <summary>The settings this factory was built with.</summary>
    public PreceptWebSettings Settings => _settings;

    /// <summary>Launches the browser on first use and reuses it afterwards.</summary>
    public async Task<IBrowser> GetBrowserAsync()
    {
        if (_browser is not null)
        {
            return _browser;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_browser is not null)
            {
                return _browser;
            }

            _playwright = await Playwright.CreateAsync().ConfigureAwait(false);

            var (engine, channel) = _settings.ResolveEngine();

            var options = new BrowserTypeLaunchOptions
            {
                Headless = _settings.Headless,
                Timeout = _settings.TimeoutMilliseconds > 0 ? _settings.TimeoutMilliseconds : 30_000,
                SlowMo = _settings.SlowMoMilliseconds > 0 ? _settings.SlowMoMilliseconds : null,
                Channel = channel,
                Proxy = _settings.ResolveProxy(),

                // Left null rather than empty when nothing was configured: Playwright only appends
                // to its own default switches when Args is set, and null is the shape that says
                // "nothing to add" without depending on how it treats an empty sequence.
                Args = _settings.ParseArgs() is { Count: > 0 } args ? args : null,
            };

            // Qualified: unqualified "Assertions" now resolves to Precept's own namespace. This
            // only matters for tests that call Playwright's Expect() directly — the assertions in
            // WebAssertions pass their timeout explicitly.
            Microsoft.Playwright.Assertions.SetDefaultExpectTimeout(_settings.AssertionTimeoutMilliseconds > 0
                ? _settings.AssertionTimeoutMilliseconds
                : 5_000);

            var browserType = SelectBrowserType(_playwright, engine);

            SeedStorageState();

            // A browser somewhere else is connected to rather than launched, so nothing is installed
            // here. How it is launched is still the suite's to say, to a server that asks.
            if (!string.IsNullOrWhiteSpace(_settings.WsEndpoint))
            {
                _browser = await browserType.ConnectAsync(
                    _settings.WsEndpoint.Trim(),
                    new BrowserTypeConnectOptions
                    {
                        Timeout = options.Timeout,
                        SlowMo = options.SlowMo,
                        LaunchOptions = RemoteLaunchOptions(options),
                    }).ConfigureAwait(false);

                return _browser;
            }

            if (!string.IsNullOrWhiteSpace(_settings.CdpEndpoint))
            {
                _browser = await _playwright.Chromium.ConnectOverCDPAsync(
                    _settings.CdpEndpoint.Trim(),
                    new BrowserTypeConnectOverCDPOptions
                    {
                        Timeout = options.Timeout,
                        SlowMo = options.SlowMo,
                    }).ConfigureAwait(false);

                return _browser;
            }

            if (_settings.InstallBrowsers is PreceptBrowserInstall.Always)
            {
                await InstallAsync(_settings.InstallTarget()).ConfigureAwait(false);
            }

            _browser = await LaunchAsync(browserType, options).ConfigureAwait(false);

            return _browser;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The launch settings as a server that launches a browser for each connection takes them. One
    /// that shares a running browser ignores them, and any server drops what it does not allow.
    /// </summary>
    /// <remarks>
    /// Without <c>SlowMo</c>: the connection already carries it, and a second one would slow every
    /// action twice.
    /// </remarks>
    internal static ConnectLaunchOptions RemoteLaunchOptions(BrowserTypeLaunchOptions options) => new()
    {
        Headless = options.Headless,
        Channel = options.Channel,
        Proxy = options.Proxy,
        Args = options.Args,
    };

    /// <summary>
    /// Fresh context options carrying the configured <see cref="PreceptWebSettings.Device"/>'s
    /// emulation profile, or empty options when no device is named. Pair it with
    /// <see cref="PreceptWebSettings.ApplyTo"/> to open a context of your own the way the run's own
    /// contexts are opened.
    /// </summary>
    /// <remarks>
    /// A copy, never the registry's own instance: Playwright hands out one options object per device
    /// for the life of the process, and a context that filled in a base URL on it would be
    /// configuring every later context in the run.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The device is not one Playwright knows, or the browser has not been launched yet — the
    /// registry belongs to the driver, which <see cref="GetBrowserAsync"/> starts.
    /// </exception>
    public BrowserNewContextOptions NewContextOptions()
    {
        if (string.IsNullOrWhiteSpace(_settings.Device))
        {
            return new BrowserNewContextOptions();
        }

        var playwright = _playwright
            ?? throw new InvalidOperationException("The browser has not been launched, so Playwright's device registry is not available yet.");

        var name = _settings.Device.Trim();

        // Playwright's names are exact — "iPhone 15", "Desktop Safari" — and a settings file is
        // typed by hand, so a case that does not match is a typo worth surviving rather than a
        // different device.
        if (!playwright.Devices.TryGetValue(name, out var device))
        {
            device = playwright.Devices.FirstOrDefault(
                candidate => string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        }

        if (device is null)
        {
            throw new InvalidOperationException(
                $"'Web:Device' in {PreceptSettings.BaseFileName} is not a device Playwright knows: " +
                $"'{_settings.Device}'. The names are Playwright's own — 'iPhone 15', 'Pixel 7', " +
                "'iPad Mini landscape', 'Desktop Safari'.");
        }

        return new BrowserNewContextOptions(device);
    }

    /// <summary>
    /// Opens a browser session that belongs to no test — for a run-level hook, which has no test to
    /// belong to. The caller owns it and must dispose it.
    /// </summary>
    /// <param name="name">
    /// The identity to sign in as, and the name a state saved from this session is filed under.
    /// Omitted, it is the run's default identity, which every unnamed session then starts from.
    /// </param>
    /// <remarks>
    /// Nothing about the session is recorded: no trace, no video, no screenshot on failure. Those
    /// are attached to a test, and this one has none — what it leaves behind is the storage state,
    /// which is the reason to open it.
    /// </remarks>
    /// <example>
    /// <code>
    /// public async Task BeforeRunAsync(IServiceProvider services)
    /// {
    ///     await using var session = await services.GetRequiredService&lt;BrowserFactory&gt;().NewSessionAsync();
    ///     // sign in, then:
    ///     await session.SaveStorageStateAsync();
    /// }
    /// </code>
    /// </example>
    public Task<BrowserSession> NewSessionAsync(string? name = null) =>
        BrowserSession.CreateAsync(this, test: null, name?.Trim() ?? string.Empty);

    /// <summary>The state new sessions under <paramref name="name"/> start from, if one was saved.</summary>
    internal string? StorageStateFor(string name) =>
        _storageStates.TryGetValue(name, out var state) ? state : null;

    /// <summary>
    /// Files a signed-in state under an identity, for every later session of that name — and, where
    /// <see cref="PreceptWebSettings.KeepStorageStates"/> says so, for the next run's too.
    /// </summary>
    internal void SaveStorageState(string name, string state)
    {
        _storageStates[name] = state;

        if (_stateFolder is not null)
        {
            Keep(name, state);
        }
    }

    /// <summary>
    /// Writes the state to its file. Through a temporary file and a rename, so a second run reading
    /// the folder at the same moment sees the old state or the new one and never half of either;
    /// owner-only, because it is the user's credential. A disk that refuses costs the next run a
    /// sign-in, not this test its result.
    /// </summary>
    private void Keep(string name, string state)
    {
        var folder = _stateFolder!;
        var temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(state);
            }

            File.Move(temporary, Path.Combine(folder, StateFileName(name)), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            PreceptTestContext.Current?.Log($"The storage state could not be kept in {folder}: {ex.Message} The next run signs in again.");
        }
    }

    /// <summary>
    /// The file a session's state is kept in. Named sessions carry a prefix the default session's
    /// file cannot have, so a session called "default" has a file of its own; anything a file name
    /// cannot hold is escaped, because a name may come out of a Gherkin table.
    /// </summary>
    internal static string StateFileName(string name)
    {
        if (name.Length == 0)
        {
            return DefaultStateFile;
        }

        var escaped = new System.Text.StringBuilder(NamedStatePrefix);
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(name))
        {
            if (b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9') or (byte)'-')
            {
                escaped.Append((char)b);
            }
            else
            {
                escaped.Append('_').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return escaped.Append(".json").ToString();
    }

    /// <summary>The session a kept file belongs to, or null for a file this factory did not write.</summary>
    internal static string? SessionNameOf(string fileName)
    {
        if (fileName == DefaultStateFile)
        {
            return string.Empty;
        }

        if (!fileName.StartsWith(NamedStatePrefix, StringComparison.Ordinal) || !fileName.EndsWith(".json", StringComparison.Ordinal))
        {
            return null;
        }

        var body = fileName[NamedStatePrefix.Length..^".json".Length];
        var bytes = new List<byte>(body.Length);
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] != '_')
            {
                bytes.Add((byte)body[i]);
            }
            else if (i + 2 < body.Length && byte.TryParse(body.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                return null;
            }
        }

        return bytes.Count == 0 ? null : System.Text.Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>
    /// Every state an earlier run kept, filed under the session it was saved for. A file that is not
    /// a state is deleted, so the session starts signed out once rather than failing on it each run.
    /// </summary>
    private void LoadKeptStates()
    {
        if (_stateFolder is null || !Directory.Exists(_stateFolder))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(_stateFolder, "*.json"))
        {
            if (SessionNameOf(Path.GetFileName(path)) is not { } name)
            {
                continue;
            }

            try
            {
                var state = File.ReadAllText(path);
                using (System.Text.Json.JsonDocument.Parse(state))
                {
                }

                _storageStates[name] = state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                TryDelete(path);
                PreceptTestContext.Current?.Log($"A kept storage state could not be read and was deleted: {path} ({ex.Message})");
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Loads the states an earlier run kept (see <see cref="PreceptWebSettings.KeepStorageStates"/>),
    /// then the configured storage state file into the default identity, before the first context
    /// is opened.
    /// </summary>
    /// <remarks>
    /// Read once, at launch, rather than per context: it is a file on disk that nothing in the run
    /// changes, and re-reading it per test would only add a way for a run to disagree with itself
    /// halfway through.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The file is not there. Seeding silently from nothing would leave every test signed out, and
    /// every failure worded as though the application had rejected the credentials.
    /// </exception>
    internal void SeedStorageState()
    {
        // The kept states first, so a file the settings name explicitly wins for the default session.
        LoadKeptStates();

        if (string.IsNullOrWhiteSpace(_settings.StorageState))
        {
            return;
        }

        var path = _settings.StorageState.Trim();

        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"'Web:StorageState' in {PreceptSettings.BaseFileName} names a file that does not exist: '{path}'. " +
                "It is resolved against the working directory, which is normally the test project's output.");
        }

        _storageStates[string.Empty] = File.ReadAllText(path);
    }

    /// <summary>
    /// Launches, and where the browser turns out not to be installed, installs it and launches
    /// again.
    /// </summary>
    /// <remarks>
    /// Off the failure rather than by checking first: there is no cheap way to ask Playwright
    /// whether a browser is present, and every run on a machine that has one would pay for the
    /// asking. The failure it recovers from happens once per run at most, under the same lock.
    /// </remarks>
    private async Task<IBrowser> LaunchAsync(IBrowserType browserType, BrowserTypeLaunchOptions options)
    {
        try
        {
            return await browserType.LaunchAsync(options).ConfigureAwait(false);
        }
        catch (PlaywrightException ex)
            when (_settings.InstallBrowsers is PreceptBrowserInstall.Auto && IsMissingBrowser(ex))
        {
            await InstallAsync(_settings.InstallTarget()).ConfigureAwait(false);
            return await browserType.LaunchAsync(options).ConfigureAwait(false);
        }
    }

    /// <remarks>
    /// <para>
    /// Playwright words a missing engine two ways — the executable it looked for, and the command it
    /// would like you to run — and a run only ever gets here off a launch that already failed, so
    /// matching loosely costs a wasted install at worst while matching tightly costs the feature.
    /// </para>
    /// <para>
    /// A missing <em>channel</em> — "Chromium distribution 'msedge' is not found at …" — is
    /// deliberately not matched. Installing an engine populates Playwright's own cache; installing a
    /// channel runs the vendor's installer against the machine, which is more than an unattended
    /// recovery from a failed launch should do on its own. Asking for it in so many words —
    /// <see cref="PreceptBrowserInstall.Always"/> — still installs the channel.
    /// </para>
    /// </remarks>
    private static bool IsMissingBrowser(PlaywrightException exception) =>
        exception.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("run the following command to download", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs <c>playwright install</c> for one browser, through the driver in the package.</summary>
    /// <remarks>
    /// <see cref="Program.RunWithResult"/> rather than <see cref="Program.Run"/>: the driver's output
    /// is captured instead of inherited, which is what lets a failed install be reported as an
    /// exception carrying what the driver said. Under <c>dotnet test</c> nobody is watching the
    /// console anyway. It blocks for as long as the download takes, so it goes on the thread pool
    /// rather than holding the caller's thread for a minute.
    /// </remarks>
    private static async Task InstallAsync(string target)
    {
        PreceptTestContext.Current?.Log(
            $"Playwright's {target} is not installed; downloading it. Set 'Web:InstallBrowsers' to 'Never' to fail instead.");

        // Instantiated rather than called statically: Playwright's only static entry point is
        // Main, which inherits this process's stdio and hands back nothing but an exit code.
        var result = await Task.Run(() => new Program().RunWithResult(["install", target])).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            var output = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;

            throw new InvalidOperationException(
                $"Installing Playwright's {target} failed with exit code {result.ExitCode}. " +
                $"Run it by hand to see why: 'pwsh <output>/playwright.ps1 install {target}'." +
                Environment.NewLine + output);
        }

        PreceptTestContext.Current?.Log($"Playwright's {target} is installed.");
    }

    private static IBrowserType SelectBrowserType(IPlaywright playwright, string engine) => engine switch
    {
        "firefox" => playwright.Firefox,
        "webkit" => playwright.Webkit,
        _ => playwright.Chromium,
    };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.CloseAsync().ConfigureAwait(false);
            _browser = null;
        }

        _playwright?.Dispose();
        _playwright = null;
        _gate.Dispose();
    }
}
