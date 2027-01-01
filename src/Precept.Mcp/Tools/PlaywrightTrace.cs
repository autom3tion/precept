using System.Runtime.InteropServices;

namespace Precept.Mcp.Tools;

/// <summary>
/// The commands that read a test's Playwright trace as text. They run the Playwright the build copied
/// beside the test app, which is the one that recorded the trace. The server runs none of them.
/// </summary>
internal static partial class PlaywrightTrace
{
    /// <summary>The oldest Playwright seen to have the command. 1.58 does not.</summary>
    private static readonly Version FirstWithTraceCommand = new(1, 61);

    /// <summary>What Playwright calls the folder with this machine's Node.js.</summary>
    internal static string NodeFolder { get; } =
        OperatingSystem.IsWindows()
            // Every Windows gets the x64 one.
            ? "win32_x64"
            : (OperatingSystem.IsMacOS() ? "darwin" : "linux") +
              (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "-arm64" : "-x64");

    internal static string NodeFile { get; } = OperatingSystem.IsWindows() ? "node.exe" : "node";

    /// <summary>Adds the commands for the traces a test left, or nothing when they could not work.</summary>
    /// <param name="text">The answer.</param>
    /// <param name="app">The folder of the test app the run came from.</param>
    /// <param name="artifacts">The files the test left.</param>
    public static void Render(StringBuilder text, string app, IReadOnlyList<DashboardArtifact>? artifacts)
    {
        var traces = (artifacts ?? []).Where(IsTrace).Select(a => a.Path).Where(File.Exists).ToArray();

        if (traces.Length == 0 || Playwright(app) is not { } playwright)
        {
            return;
        }

        var opens = traces.Select(Argument).OfType<string>().Select(trace => $"  {playwright} trace open {trace}").ToArray();
        if (opens.Length == 0)
        {
            return;
        }

        text.AppendLine();
        text.AppendLine(
            "The trace shows what the browser did, and the page as it was at each action. To read it as text, run " +
            "these from one folder outside source control, because they write a .playwright-cli folder there:");

        // One is open at a time, and a test with several sessions or attempts has several.
        foreach (var open in opens)
        {
            text.AppendLine(open);
        }

        text.AppendLine($"  {playwright} trace actions");
        text.AppendLine($"  {playwright} trace snapshot <action number> --phase after");
        text.AppendLine($"  {playwright} trace requests --failed");
        text.AppendLine($"  {playwright} trace console --errors-only");
        text.AppendLine($"  {playwright} trace close");

        if (playwright.StartsWith('\''))
        {
            // It would otherwise print the quoted path as a string.
            text.AppendLine("In PowerShell, put & before each line, because the program's path is quoted.");
        }

        if (opens.Length > 1)
        {
            text.AppendLine("Only one trace is open at a time: the one opened last is the one the other commands read.");
        }

        text.AppendLine(
            "A trace can hold cookies, tokens and typed passwords. Read only what the failure needs, and do not repeat them.");
    }

    // The dashboard's rule, so that a trace a suite attached itself is found here as well.
    private static bool IsTrace(DashboardArtifact artifact) =>
        artifact.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
        (Path.GetFileName(artifact.Path).Contains("trace", StringComparison.OrdinalIgnoreCase) ||
         artifact.Description.EndsWith("Playwright trace", StringComparison.Ordinal));

    /// <summary>
    /// How to start the app's Playwright. Through its Node.js and not playwright.ps1, which needs a
    /// PowerShell that most Macs and Linux machines do not have.
    /// </summary>
    private static string? Playwright(string app)
    {
        var driver = Path.Combine(app, ".playwright");
        var node = Path.Combine(driver, "node", NodeFolder, NodeFile);
        var cli = Path.Combine(driver, "package", "cli.js");

        return File.Exists(node) && File.Exists(cli) && HasTraceCommand(Path.Combine(driver, "package", "package.json")) &&
               Argument(node) is { } program && Argument(cli) is { } script
            ? $"{program} {script}"
            : null;
    }

    private static bool HasTraceCommand(string package)
    {
        try
        {
            var version = (string?)JsonNode.Parse(File.ReadAllText(package))?["version"];

            // A prerelease, 1.66.0-beta-1, counts as its release.
            return Version.TryParse(version?.Split('-')[0], out var parsed) && parsed >= FirstWithTraceCommand;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>A path as bash and PowerShell both read it, or null when no quoting suits both.</summary>
    private static string? Argument(string path)
    {
        var portable = OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

        return PlainPath().IsMatch(portable) ? portable
            : portable.Any(c => c is '\'' || char.IsControl(c)) ? null
            : $"'{portable}'";
    }

    [GeneratedRegex(@"\A[\w./:+\-]+\z")]
    private static partial Regex PlainPath();
}
