namespace Precept.Dashboard;

// A class rather than top-level statements: the test project references this assembly and
// Precept.Mcp, and two global Program types would be ambiguous there.
internal static class Program
{
    public static Task<int> Main(string[] args) => DashboardCommand.RunAsync(args, Console.Out, addressFile: null, CancellationToken.None);
}
