using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Precept.Mcp.Schema;

// Before the host, because this is not a server run at all: it writes the JSON schema for
// precept.json out of the settings classes every module here already brings, and exits. The
// repository generates docs/site/precept.schema.json with it (eng/schema.sh) and CI checks the
// committed file still matches. No MCP client ever passes this.
if (Array.IndexOf(args, "--emit-schema") is var flag and >= 0)
{
    if (flag + 1 >= args.Length)
    {
        Console.Error.WriteLine("--emit-schema needs a path to write to.");
        return 1;
    }

    var destination = Path.GetFullPath(args[flag + 1]);
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.WriteAllText(destination, SettingsSchema.Generate());

    return 0;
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
