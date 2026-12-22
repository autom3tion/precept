using System.Diagnostics;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using Precept.TestPlatform;

namespace Precept.Tests;

/// <summary>
/// Covers <c>--precept-variables</c>: what is set, what is left alone, and what the run says about it.
/// The last half starts this suite as a run of its own, because the claim that matters most — a run
/// without the option is unchanged — is about a whole process.
/// </summary>
[TestSuite("Run variables")]
public class RunVariablesTests
{
    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("precept-variables-");

        public string Root => _folder.FullName;

        public string File(string name, string content)
        {
            var path = Path.Combine(Root, name);
            System.IO.File.WriteAllText(path, content);
            return path;
        }

        public void Dispose() => _folder.Delete(recursive: true);
    }

    private static RunVariables Apply(string path, Dictionary<string, string> process) =>
        RunVariables.Apply(path, VariablesFile.Read(path), process.Keys, (name, value) => process[name] = value);

    [Test("A variable already set wins over the file")]
    [TestCategory("unit")]
    public void ProcessWins()
    {
        using var folder = new Folder();
        var process = new Dictionary<string, string> { ["A"] = "shell" };

        var run = Apply(folder.File(".env", "A=file\nB=file"), process);

        Check.Equal("shell", process["A"], "CI and a one-off override stay in charge");
        Check.Equal("file", process["B"], "and the file fills in the rest");
        Check.Equal("B", string.Join(",", run.Applied), "what was taken");
        Check.Equal("A", string.Join(",", run.Skipped), "what was not");
    }

    [Test("An empty variable still counts as set")]
    [TestCategory("unit")]
    public void EmptyIsSet()
    {
        using var folder = new Folder();
        var process = new Dictionary<string, string> { ["A"] = "" };

        Check.Equal("A", string.Join(",", Apply(folder.File(".env", "A=file"), process).Skipped), "someone blanked it on purpose");
    }

    [Test("A setting already set in another case wins over the file")]
    [TestCategory("unit")]
    public void ProcessWinsInAnyCase()
    {
        using var folder = new Folder();
        var process = new Dictionary<string, string> { ["PRECEPT_Web__Headless"] = "true" };

        var run = Apply(folder.File(".env", "PRECEPT_WEB__HEADLESS=false\nPRECEPT_SHOP__REGION=eu\nPRECEPT_Shop__Region=us"), process);

        Check.Equal("PRECEPT_WEB__HEADLESS,PRECEPT_Shop__Region", string.Join(",", run.Skipped), "both names are one setting, and with both set either could win");
        Check.Equal("PRECEPT_SHOP__REGION", string.Join(",", run.Applied), "the file's own second spelling is the same case");
    }

    [Test("The lines name variables and never print a value")]
    [TestCategory("unit")]
    public void DescribesNamesOnly()
    {
        using var folder = new Folder();
        var path = folder.File(".env", "TOKEN=hunter2\nPRECEPT_ENVIRONMENT=stage");

        var lines = Apply(path, new() { ["PRECEPT_ENVIRONMENT"] = "stage" }).Describe("stage");

        Check.Equal(2, lines.Count, "one line for each half");
        Check.Equal($"[Precept] Variables from '{path}': TOKEN.", lines[0].Text, "what was taken");
        Check.Equal("[Precept] Already set, so not taken from the file: PRECEPT_ENVIRONMENT.", lines[1].Text, "what was not");
        Check.False(lines.Any(line => line.IsWarning), "nothing is wrong");
        Check.False(lines.Any(line => line.Text.Contains("hunter2", StringComparison.Ordinal)), "and no value is shown");
    }

    [Test("A run against another environment than the file's is warned about")]
    [TestCategory("unit")]
    public void EnvironmentMismatch()
    {
        using var folder = new Folder();
        var run = Apply(folder.File(".env", "PRECEPT_ENVIRONMENT=stage"), []);

        var warning = run.Describe("test").Single(line => line.IsWarning).Text;

        Check.Contains("'stage'", warning, "whose credentials these are");
        Check.Contains("'test'", warning, "and where they are going");
        Check.False(run.Describe("Stage").Any(line => line.IsWarning), "case is not a different environment");
    }

    [Test("A file with no variables says so")]
    [TestCategory("unit")]
    public void NothingToSet()
    {
        using var folder = new Folder();
        var path = folder.File(".env", "# nothing");

        Check.Equal(
            $"[Precept] '{path}' holds no environment variables.",
            Apply(path, []).Describe("local").Single().Text,
            "silence would look like success");
    }

    [Test("A bad path is refused while the command line is read")]
    [TestCategory("unit")]
    public async Task RefusedEarly()
    {
        using var folder = new Folder();
        var provider = new PreceptCommandLineProvider();
        var option = provider.GetCommandLineOptions().Single(o => o.Name == PreceptCommandLineProvider.VariablesOption);

        foreach (var path in new[] { Path.Combine(folder.Root, "absent"), folder.Root, folder.File(".env", "A=\"x") })
        {
            Check.False((await provider.ValidateOptionArgumentsAsync(option, [path])).IsValid, $"{path} is not usable");
        }

        Check.True((await provider.ValidateOptionArgumentsAsync(option, [folder.File("ok", "A=1")])).IsValid, "a good file is");
    }

    // Whole runs.

    private const string DotEnv = "PRECEPT_ENVIRONMENT=stage\nTOKEN=hunter2\n";

    private const string RunSettings =
        "<RunSettings><RunConfiguration><EnvironmentVariables><PRECEPT_ENVIRONMENT>stage</PRECEPT_ENVIRONMENT>" +
        "<TOKEN>hunter2</TOKEN></EnvironmentVariables></RunConfiguration></RunSettings>";

    private const string ListedTest = "Content decides the format";

    /// <summary>Lists one class of this suite, from a folder holding both kinds of file.</summary>
    private static Task<(int ExitCode, string Output)> ListAsync(params string[] options) => ListAsync(input: "", options);

    private static async Task<(int ExitCode, string Output)> ListAsync(string input, string[] options, string? dashboardFile = null)
    {
        using var folder = new Folder();
        folder.File(".env", DotEnv);
        folder.File("stage.runsettings", RunSettings);

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = folder.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };

        string[] arguments =
        [
            typeof(RunVariablesTests).Assembly.Location,
            "--list-tests", "--precept-filter", "class:*VariablesFileTests*", .. options,
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Remove("PRECEPT_ENVIRONMENT");
        start.Environment.Remove("DOTNET_ENVIRONMENT");
        start.Environment.Remove("TOKEN");
        if (dashboardFile is not null)
        {
            start.Environment[DashboardAddressFile.PathVariable] = dashboardFile;
        }

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return (process.ExitCode, await output + await error);
    }

    [Test("Without the option, files beside the run change nothing")]
    [TestCategory("integration")]
    public async Task OptionIsOptional()
    {
        var (exitCode, output) = await ListAsync();

        Check.Equal(0, exitCode, "the listing succeeds");
        Check.Contains("Environment 'local'", output, "the files were not read");
        Check.Contains(ListedTest, output, "the tests are listed");
        Check.False(output.Contains("Variables from", StringComparison.Ordinal), "and nothing new is printed");
        Check.False(output.Contains("TOKEN", StringComparison.Ordinal), "and nothing new is printed");
    }

    [Test("A file chooses the environment, in either format")]
    [TestCase(".env")]
    [TestCase("stage.runsettings")]
    [TestCategory("integration")]
    public async Task FileChoosesTheEnvironment(string file)
    {
        var (exitCode, output) = await ListAsync("--precept-variables", file);

        Check.Equal(0, exitCode, "the listing succeeds");
        Check.Contains("Environment 'stage'", output, "the variables were set before the environment was chosen");
        Check.Contains("Variables from", output, "the run says where they came from");
        Check.Contains("TOKEN", output, "by name");
        Check.False(output.Contains("hunter2", StringComparison.Ordinal), "and never by value");
    }

    [Test("--precept-environment wins over the file")]
    [TestCategory("integration")]
    public async Task CommandLineWins()
    {
        var (_, output) = await ListAsync("--precept-variables", ".env", "--precept-environment", "test");

        Check.Contains("Environment 'test'", output, "what was typed wins");
        Check.Contains("names environment 'stage'", output, "and the mismatch is pointed out");
    }

    [Test("A file that can be read only once still supplies its variables")]
    [TestCategory("integration")]
    public async Task PipedFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // No /dev/stdin, which is what a decrypting command is piped through.
        }

        var (exitCode, output) = await ListAsync(DotEnv, ["--precept-variables", "/dev/stdin"]);

        Check.Equal(0, exitCode, "the listing succeeds");
        Check.Contains("Environment 'stage'", output, "checking the option must not use the variables up");
    }

    private const string Project = "/src/Acme/Acme.Tests.csproj";

    /// <summary>A dashboard's folder, with variables saved for one project; returns its address file.</summary>
    private static string Dashboard(Folder folder)
    {
        var address = Path.Combine(folder.Root, "dashboard.json");
        var store = new VariableStore(DashboardVariables.PathBeside(address));
        Check.True(store.Save(Project, null, [new VariableEdit("SHARED", "hunter2", true)]) is null, "saved");
        Check.True(store.Save(Project, "stage", [new VariableEdit("TOKEN", "hunter2", true)]) is null, "saved");
        return address;
    }

    [Test("A run takes what the dashboard holds for its project and environment")]
    [TestCategory("integration")]
    public async Task FromTheDashboard()
    {
        using var folder = new Folder();
        var address = Dashboard(folder);

        var (exitCode, output) = await ListAsync("", ["--precept-variables", $"dashboard:{Project}", "--precept-environment", "stage"], address);
        Check.Equal(0, exitCode, "the listing succeeds");
        Check.Contains($"Variables from 'dashboard:{Path.GetFullPath(Project)}': SHARED, TOKEN.", output, "every environment's and stage's");
        Check.False(output.Contains("hunter2", StringComparison.Ordinal), "by name only");

        (_, output) = await ListAsync("", ["--precept-variables", $"dashboard:{Project}"], address);
        Check.Contains("Environment 'local'", output, "nothing in the dashboard picks the environment");
        Check.Contains(": SHARED.", output, "so the default gets what every environment gets");
        Check.False(output.Contains("TOKEN", StringComparison.Ordinal), "and not stage's secret");
    }

    [Test("A run is refused when the dashboard cannot supply the project's variables")]
    [TestCategory("unit")]
    public void DashboardRefusals()
    {
        using var folder = new Folder();
        var address = Dashboard(folder);
        string Why(string project) =>
            DashboardVariables.For(project, name => name == DashboardAddressFile.PathVariable ? address : null).Error ?? "";

        Check.Equal("", Why(Project), "saved for this one");
        Check.Contains("no variables saved for", Why("/src/Other/Other.csproj"), "not for another");
        Check.Contains("needs the test project's .csproj", Why(" "), "no project named");

        var file = DashboardVariables.PathBeside(address);
        File.WriteAllText(file, File.ReadAllText(file).Replace("TOKEN", "LD_PRELOAD", StringComparison.Ordinal));
        Check.Contains("LD_PRELOAD cannot be set here", Why(Project), "a name written in by hand is refused, as the dashboard refuses it");

        File.WriteAllText(file, "{ hunter2");
        Check.Contains("could not be read", Why(Project), "a broken file");
        Check.False(Why(Project).Contains("hunter2", StringComparison.Ordinal), "is not quoted");
        Check.True(File.Exists(file), "nor moved: that is the dashboard's to do");
    }

    [Test("An environment with nothing saved says so")]
    [TestCategory("unit")]
    public void DashboardHasNoneForTheEnvironment()
    {
        var run = RunVariables.Apply("dashboard:/a.csproj", new VariablesFileResult(new Dictionary<string, string>(), false, null), [], (_, _) => { });

        Check.Contains("for 'qa'", run.Describe("qa").Single().Text, "another environment may have some");
    }

    [Test("A missing file stops the run")]
    [TestCategory("integration")]
    public async Task MissingFileStopsTheRun()
    {
        var (exitCode, output) = await ListAsync("--precept-variables", "absent.env");

        Check.False(exitCode == 0, "running without the secrets would fail later and less clearly");
        Check.Contains("absent.env", output, "the reader is told which file");
        Check.False(output.Contains(ListedTest, StringComparison.Ordinal), "and nothing ran");
    }
}
