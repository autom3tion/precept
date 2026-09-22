namespace Precept.Dashboard;

internal static class DashboardCommand
{
    public static Task<int> RunAsync(string[] args, TextWriter output, string? addressFile, CancellationToken cancellationToken) =>
        Task.FromResult(0);
}
