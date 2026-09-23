using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Connections;

namespace Precept.Dashboard;

internal static class DashboardCommand
{
    private const string Help = """
        Usage: precept-dashboard [options]

        Serves a live view of local Precept runs on http://127.0.0.1. Runs find it on their own.

        Options:
          --port <n>      Listen on this port instead of a free one.
          --no-browser    Do not open the page in a browser.
          --version       Print the version and exit.
          -h, --help      Print this help and exit.
        """;

    // open: opens a file in the browser. The tests pass their own, to see what would be opened.
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        string? addressFile,
        CancellationToken cancellationToken,
        Action<string>? open = null)
    {
        open ??= OpenBrowser;
        var port = 0;
        var openBrowser = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--version":
                    await output.WriteLineAsync(DashboardServer.Version);
                    return 0;

                case "-h" or "--help":
                    await output.WriteLineAsync(Help);
                    return 0;

                case "--no-browser":
                    openBrowser = false;
                    break;

                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var requested) && requested is >= 0 and <= 65535:
                    port = requested;
                    i++;
                    break;

                default:
                    await output.WriteLineAsync($"Unknown or incomplete argument '{args[i]}'.{Environment.NewLine}{Environment.NewLine}{Help}");
                    return 2;
            }
        }

        var file = addressFile ?? DashboardAddressFile.ResolvePath();

        // The pid alone is not proof: a crashed dashboard's pid can belong to anything by now. A
        // dashboard that answers on its port is.
        if (DashboardAddressFile.TryRead(file) is { } running && await AnswersAsync(running, cancellationToken))
        {
            await output.WriteLineAsync($"A Precept dashboard is already running at {running.PageUrlWithKey}");
            if (openBrowser)
            {
                // Written again rather than trusted to be there: it is the running dashboard's, and
                // may be from before a crash. Same address, so rewriting it changes nothing for it.
                var openFile = BrowserOpenFile.PathBeside(file);
                try
                {
                    BrowserOpenFile.Write(openFile, running);
                    open(openFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Nothing to open without it; the link is printed above.
                }
            }

            return 0;
        }

        DashboardServer server;
        try
        {
            server = await DashboardServer.StartAsync(port, file, cancellationToken);
        }
        catch (Exception ex) when (IsAddressInUse(ex))
        {
            await output.WriteLineAsync(port != 0
                ? $"Port {port} is already in use. Leave out --port to use a free one."
                : $"The dashboard could not listen on a loopback port: {ex.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                $"The dashboard could not write {file}: {ex.Message}{Environment.NewLine}" +
                $"Set {DashboardAddressFile.PathVariable} to a file you can write, in this shell and in the one that runs the tests.");
            return 1;
        }

        await using (server)
        {
            await output.WriteLineAsync($"Precept dashboard {DashboardServer.Version} is running at {server.Address.PageUrlWithKey}");
            await output.WriteLineAsync("Local Precept runs will find it on their own. Press Ctrl+C to stop.");

            if (openBrowser)
            {
                open(server.OpenFile);
            }

            try
            {
                await server.WaitForShutdownAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }

        return 0;
    }

    // Kestrel wraps a taken port as IOException -> AddressInUseException -> SocketException, not a
    // bare SocketException, so the check has to walk the chain rather than look at InnerException.
    private static bool IsAddressInUse(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is AddressInUseException)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> AnswersAsync(DashboardAddress address, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        try
        {
            // No key is sent here, so a running dashboard answers 401, not 200 - which still proves
            // something is listening on the port and answering as a dashboard would.
            using var response = await http.GetAsync($"{address.PageUrl}api/sessions", cancellationToken);
            return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Unauthorized;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    // A file, never the keyed link: whatever opens the browser, and the browser it starts, keeps
    // what it was given in its arguments, where every account on the machine can read it.
    private static void OpenBrowser(string file)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // A machine with no browser to open. The address is printed above.
        }
    }
}
