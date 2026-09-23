using System.Reflection;
using System.Text.Json;

namespace Precept.TestPlatform.Discovery;

internal sealed record ListedTest(string Id, string Name, string Suite, string ClassName, IReadOnlyList<string> Tags, string? File, int? Line, int MaxAttempts);

internal sealed record TestListingFile(string PreceptVersion, IReadOnlyList<ListedTest> Tests);

/// <summary>
/// The discovered tests as a file, for tools that show a suite without running it — the dashboard's
/// project view. Written from the same discovery a run makes, so what it lists is what would run.
/// </summary>
internal static class PreceptTestListing
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static ListedTest From(PreceptTestCase test) => new(
        test.Uid,
        test.DisplayName,
        test.DeclaringClass.SuiteName,
        test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
        [.. test.Categories],
        test.SourceFile,
        test.SourceLine,
        test.MaxAttempts);

    /// <summary>No file selects everything; a file's ids are an AND with any command-line filter.</summary>
    public static bool Selected(PreceptTestCase test, IReadOnlySet<string>? ids) => ids is null || ids.Contains(test.Uid);

    public static void Write(string path, IEnumerable<PreceptTestCase> tests)
    {
        var version = typeof(PreceptSettings).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        var file = new TestListingFile(plus < 0 ? version : version[..plus], [.. tests.Select(From)]);

        // Owner-only, like every file the dashboard hands a run: test names and source paths are
        // nobody else's business. Deleted first because a create mode applies only to a new file.
        File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(path, options);
        JsonSerializer.Serialize(stream, file, Json);
    }

    public static IReadOnlyList<ListedTest> Read(string path) =>
        JsonSerializer.Deserialize<TestListingFile>(File.ReadAllText(path), Json)?.Tests ?? [];
}
