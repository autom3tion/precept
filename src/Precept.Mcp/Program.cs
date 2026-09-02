using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Precept.Mcp.Schema;

// Before the host, because neither of these is a server run at all. Both write documentation for
// precept.json out of the settings classes every module here already brings, and exit: the JSON
// schema an editor completes the file from, and the reference block on the settings page that shows
// every key at its default. eng/schema.sh writes both, and CI checks the committed copies still
// match. No MCP client ever passes either flag.
if (Argument("--emit-schema") is { } schema)
{
    Write(schema, SettingsSchema.Generate());
    return 0;
}

if (Argument("--emit-settings") is { } page)
{
    // Spliced into the page rather than written over it: the prose around the block is authored in
    // markdown like every other page, and only the settings themselves are generated.
    Write(page, SettingsReference.Splice(File.ReadAllText(page)));
    return 0;
}

string? Argument(string name)
{
    var index = Array.IndexOf(args, name);

    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= args.Length)
    {
        Console.Error.WriteLine($"{name} needs a path.");
        Environment.Exit(1);
    }

    return Path.GetFullPath(args[index + 1]);
}

static void Write(string destination, string content)
{
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.WriteAllText(destination, content);
}

var builder = Host.CreateApplicationBuilder(args);

// Under the stdio transport, stdout *is* the JSON-RPC channel: one stray Console.WriteLine and the
// client sees a malformed frame rather than a response. Everything diagnostic goes to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();

return 0;
