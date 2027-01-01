namespace Precept.Tests;

/// <summary>
/// A <c>Web:WsEndpoint</c> server that launches a browser per connection takes the suite's launch
/// settings. These run Playwright's own server, because which of them arrive is decided there.
/// </summary>
[TestSuite("Web remote browser")]
[TestCategory("unit")]
public class WebRemoteBrowserTests
{
    [Test("The browser a remote server launches goes through the configured proxy")]
    public async Task ProxyReachesTheServer()
    {
        using var proxy = new AnsweringProxy("through the proxy");
        using var server = await PlaywrightServer.StartAsync();

        await using var factory = new BrowserFactory(new PreceptWebSettings
        {
            WsEndpoint = server.Endpoint,
            Proxy = new PreceptWebProxySettings { Server = proxy.Address },
        });

        IBrowser browser;
        try
        {
            browser = await factory.GetBrowserAsync();
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            throw new PreceptIgnoreException("Chromium is not installed on this machine. `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` installs it.");
        }

        var page = await browser.NewPageAsync();

        // .invalid never resolves, so only the proxy can have answered.
        await page.GotoAsync("http://precept.invalid/");
        Check.Equal("through the proxy", await page.InnerTextAsync("body"), "who answered");
    }

    [Test("What describes the browser is sent, and SlowMo is left to the connection")]
    public void OptionsAreMapped()
    {
        var options = BrowserFactory.RemoteLaunchOptions(new BrowserTypeLaunchOptions
        {
            Headless = false,
            Channel = "msedge",
            Args = ["--lang=de-DE"],
            Proxy = new Proxy { Server = "http://proxy.internal:8080" },
            SlowMo = 250,
        });

        Check.Equal(false, options.Headless, "headless");
        Check.Equal("msedge", options.Channel, "the channel");
        Check.Equal("--lang=de-DE", options.Args!.Single(), "the switches");
        Check.Equal("http://proxy.internal:8080", options.Proxy!.Server, "the proxy");
        Check.Equal(null, options.SlowMo, "sent as well, every action would be slowed twice");
    }

    /// <summary>Answers every request with one page, which is all a proxy has to do here.</summary>
    private sealed class AnsweringProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly byte[] _response;

        public AnsweringProxy(string body)
        {
            _response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
            _listener.Start();
            _ = AcceptAsync();
        }

        public string Address => $"http://{_listener.LocalEndpoint}";

        public void Dispose() => _listener.Dispose();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = AnswerAsync(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    _ = await stream.ReadAsync(new byte[8192]);
                    await stream.WriteAsync(_response);
                }
                catch (IOException)
                {
                    // A connection the browser opened ahead of time and dropped.
                }
            }
        }
    }

    /// <summary><c>playwright run-server</c>, from the driver beside the test app.</summary>
    private sealed class PlaywrightServer : IDisposable
    {
        private readonly Process _process;

        private PlaywrightServer(Process process, string endpoint)
        {
            _process = process;
            Endpoint = endpoint;
        }

        public string Endpoint { get; }

        public static async Task<PlaywrightServer> StartAsync()
        {
            var driver = Path.Combine(AppContext.BaseDirectory, ".playwright");
            var node = Directory.GetFiles(Path.Combine(driver, "node"), OperatingSystem.IsWindows() ? "node.exe" : "node", SearchOption.AllDirectories).First();
            var process = Process.Start(new ProcessStartInfo(
                node,
                [Path.Combine(driver, "package", "cli.js"), "run-server", "--host", "127.0.0.1", "--port", "0"])
            {
                // The server exits when its input closes, and on CI the input this suite has is closed.
                // A pipe of its own stays open until the process is disposed.
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            })!;

            try
            {
                var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                return new PlaywrightServer(process, Regex.Match(line ?? "", @"ws://\S+").Value);
            }
            catch
            {
                process.Kill(entireProcessTree: true);
                process.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _process.Kill(entireProcessTree: true);
            _process.Dispose();
        }
    }
}
