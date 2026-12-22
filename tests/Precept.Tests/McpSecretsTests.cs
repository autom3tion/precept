using System.Diagnostics;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using Precept.Mcp.Projects;
using Precept.Mcp.Tools;
using Precept.Tooling.Projects;

namespace Precept.Tests;

/// <summary>
/// Covers <c>precept_explain_secrets</c>: which file it recommends for which environment, and when it
/// declines to choose. A wrong recommendation sends one environment's credentials to another, so the
/// refusals matter as much as the answers, and every answer is checked for the absence of the value.
/// </summary>
[TestSuite("MCP secrets")]
[TestCategory("unit")]
public class McpSecretsTests
{
    private const string Command = "dotnet run --project";
    private const string Ask = "Ask the user";
    private const string Secret = "TOKEN=hunter2\n";

    private static string RunSettings(string name = "TOKEN", string value = "hunter2") =>
        $"<RunSettings><RunConfiguration><EnvironmentVariables><{name}>{value}</{name}></EnvironmentVariables></RunConfiguration></RunSettings>";

    private static async Task<string> AnswerAsync(
        McpProject project,
        string? environment = null,
        Func<string, string?>? machine = null,
        GitState git = GitState.Unknown)
    {
        var answer = SecretsTools.Render(await project.LoadAsync(), environment, machine ?? McpProject.Machine(), _ => git);

        Check.False(answer.Contains("hunter2", StringComparison.Ordinal), "no answer ever carries a value");
        return answer;
    }

    private static void Recommends(McpProject project, string path, string answer, string environment)
    {
        var expected = $"{Command} \"{project.ProjectFile}\" -- --precept-variables \"{path}\" --precept-environment {environment}\n";

        Check.Contains(expected, answer.ReplaceLineEndings("\n"), "the exact command to run");
    }

    private static void DeclinesToChoose(string answer)
    {
        Check.False(answer.Contains(Command, StringComparison.Ordinal), "there is no command to run by mistake");
        Check.Contains(Ask, answer, "the choice is the user's");
    }

    private static string Above(McpProject project, string name) => Path.Combine(project.RepositoryRoot, name);

    [Test("The file for the asked environment is recommended")]
    public async Task AskedEnvironment()
    {
        using var project = new McpProject().Above("App.slnx")
            .Above("stage.runsettings", RunSettings())
            .Above(".env.qa", Secret);

        var answer = await AnswerAsync(project, "stage");

        Recommends(project, Above(project, "stage.runsettings"), answer, "stage");
        Check.Contains("TOKEN", answer, "what it supplies, by name");
        Check.Contains("Do not open the file", answer, "and how to treat it");
    }

    [Test("A name matches whatever its case")]
    public async Task CaseOfTheName()
    {
        using var project = new McpProject().File("Stage.runsettings", RunSettings());

        Recommends(project, Path.Combine(project.Root, "Stage.runsettings"), await AnswerAsync(project, "stage"), "stage");
    }

    [Test("PRECEPT_ENVIRONMENT inside a file outranks its name")]
    public async Task DeclaredEnvironment()
    {
        using var project = new McpProject().File("local.runsettings", RunSettings("PRECEPT_ENVIRONMENT", "stage"));

        Recommends(project, Path.Combine(project.Root, "local.runsettings"), await AnswerAsync(project, "stage"), "stage");
        DeclinesToChoose(await AnswerAsync(project, "local"));
    }

    [Test("A file naming another environment is never recommended")]
    public async Task OtherEnvironment()
    {
        using var project = new McpProject().File("stage.runsettings", RunSettings()).File("precept.stage.json", "{}");

        DeclinesToChoose(await AnswerAsync(project, "test"));
    }

    [Test("Two files for one environment are the user's choice")]
    public async Task TwoMatches()
    {
        using var project = new McpProject().File("stage.runsettings", RunSettings()).File(".env.stage", Secret);

        var answer = await AnswerAsync(project, "stage");

        DeclinesToChoose(answer);
        Check.Contains("stage.runsettings", answer, "both are listed");
        Check.Contains(".env.stage", answer, "both are listed");
    }

    [Test("With no environment asked for, a single file is recommended")]
    public async Task SingleFile()
    {
        using var stage = new McpProject().File("stage.runsettings", RunSettings()).File("precept.stage.json", "{}");
        Recommends(stage, Path.Combine(stage.Root, "stage.runsettings"), await AnswerAsync(stage), "stage");

        using var plain = new McpProject().File(".env", Secret);
        Recommends(plain, Path.Combine(plain.Root, ".env"), await AnswerAsync(plain), "local");
        Recommends(plain, Path.Combine(plain.Root, ".env"), await AnswerAsync(plain, "base"), "local");
    }

    [Test("A file for no environment in particular says where its secrets will go")]
    public async Task BaseConfigurationTarget()
    {
        using var project = new McpProject().File(".env", Secret).File("precept.json", """{ "Environment": "stage" }""");

        var answer = await AnswerAsync(project);
        Recommends(project, Path.Combine(project.Root, ".env"), answer, "stage");
        Check.Contains("runs against 'stage'", answer, "precept.json decides that, and nothing else would say so");

        var asked = await AnswerAsync(project, "base");
        DeclinesToChoose(asked);
        Check.Contains("'stage'", asked, "no overlay was asked for, and that is not what a run would do");
    }

    [Test("A file name that is no environment is not taken for one")]
    public async Task UnknownName()
    {
        using var project = new McpProject().File("secrets.runsettings", RunSettings());

        var answer = await AnswerAsync(project);

        DeclinesToChoose(answer);
        Check.Contains("environment not known", answer, "nothing says which one it is for");
        DeclinesToChoose(await AnswerAsync(project, "stage"));
    }

    [Test("Once the user has chosen, the answer says how to use the choice")]
    public async Task AfterTheChoice()
    {
        const string how = "--precept-variables \"<the file>\" --precept-environment";

        using var both = new McpProject().File("stage.runsettings", RunSettings()).File(".env.stage", Secret);
        Check.Contains($"{how} stage", await AnswerAsync(both, "stage"), "asking again would only repeat the question");

        using var unknown = new McpProject().File("secrets.runsettings", RunSettings());
        Check.Contains($"{how} <the environment>", await AnswerAsync(unknown), "the user names the environment");

        both.Restored("0.15.2");
        Check.False((await AnswerAsync(both, "stage")).Contains(how, StringComparison.Ordinal), "an older runner has no such option");

        both.Restored("0.16.0-rc.1");
        Check.False((await AnswerAsync(both, "stage")).Contains(how, StringComparison.Ordinal), "nor has the candidate cut before it was added");

        both.Restored("0.16.0-rc.2");
        Check.Contains(how, await AnswerAsync(both, "stage"), "the next one has");
    }

    [Test("A named pipe is listed and never opened")]
    [Timeout(20_000)]
    public async Task NamedPipe()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // No named pipes in folders.
        }

        using var project = new McpProject().File("precept.json", "{}");
        var pipe = Path.Combine(project.Root, ".env");
        using (var mkfifo = Process.Start("mkfifo", [pipe]))
        {
            await mkfifo.WaitForExitAsync();
        }

        File.CreateSymbolicLink(Path.Combine(project.Root, ".env.stage"), pipe);

        // On another thread: opening one blocks until something writes to it, which nothing here does.
        try
        {
            var answer = await Task.Run(() => AnswerAsync(project, "stage")).WaitAsync(TimeSpan.FromSeconds(10));
            Check.Contains(pipe, answer, "it may well be where the secrets are");
            Check.Contains("was not opened", answer, "and the user is told why its names are not here");
            DeclinesToChoose(answer);
        }
        finally
        {
            // Lets go of a reader stuck on it, or the run could never exit.
            for (var i = 0; i < 4; i++)
            {
                using (new FileStream(pipe, FileMode.Open, FileAccess.ReadWrite))
                {
                }

                await Task.Delay(50);
            }
        }
    }

    [Test("The reason for not choosing is the true one")]
    public async Task WhyNotChosen()
    {
        using var project = new McpProject().File("stage.runsettings", "<broken").File(".env.stage", Secret);
        Check.Contains("one of the files for 'stage' cannot be read", await AnswerAsync(project, "stage"), "the other may be out of date");

        using var broken = new McpProject().File("stage.runsettings", "<broken");
        Check.Contains("to fix it", await AnswerAsync(broken, "stage"), "there is nothing to choose between");

        using var several = new McpProject().File("stage.runsettings", RunSettings()).File(".env.stage", Secret);
        Check.Contains("2 files are for 'stage'", await AnswerAsync(several, "stage"), "both would work");

        Check.Contains("No file found is for 'qa'", await AnswerAsync(several, "qa"), "none would");
    }

    [Test("Several files and no environment asked for is a question")]
    public async Task SeveralFiles()
    {
        using var project = new McpProject().File(".env", Secret).File(".env.local", Secret);

        DeclinesToChoose(await AnswerAsync(project));
    }

    /// <summary>Saves variables in a dashboard of the test's own, and gives the machine that finds it.</summary>
    private static Func<string, string?> Dashboard(McpProject project, params (string? Environment, string[] Names)[] sets)
    {
        var address = Path.Combine(project.RepositoryRoot, "home", "dashboard.json");
        var store = new VariableStore(DashboardVariables.PathBeside(address));
        foreach (var (environment, names) in sets)
        {
            Check.True(store.Save(project.ProjectFile, environment, [.. names.Select(name => new VariableEdit(name, "hunter2", true))]) is null, "saved");
        }

        return McpProject.Machine((DashboardAddressFile.PathVariable, address));
    }

    private static string Saved(McpProject project) => $"dashboard:{project.ProjectFile}";

    [Test("What the dashboard holds is recommended first")]
    public async Task DashboardFirst()
    {
        using var project = new McpProject().File("stage.runsettings", RunSettings()).File(".env.qa", Secret);
        var machine = Dashboard(project, (null, ["SHARED"]), ("stage", ["TOKEN"]));

        var answer = await AnswerAsync(project, "Stage", machine);
        Recommends(project, Saved(project), answer, "stage");
        Check.Contains("Variables: SHARED, TOKEN", answer, "every environment's and stage's, by name");

        DeclinesToChoose(await AnswerAsync(project, null, machine));
    }

    [Test("A file holding what the dashboard lacks makes it the user's choice")]
    public async Task DashboardIsIncomplete()
    {
        using var project = new McpProject().File("stage.runsettings", RunSettings());
        var answer = await AnswerAsync(project, "stage", Dashboard(project, ("stage", ["OVERRIDE"])));

        DeclinesToChoose(answer);
        Check.Contains("does not hold TOKEN", answer, "an override saved there is not the suite's secrets");
        Check.Contains(Saved(project), answer, "and how to choose it anyway");
    }

    [Test("The environment a file declares is not something the dashboard lacks")]
    public async Task DashboardPicksNoEnvironment()
    {
        using var project = new McpProject().File("stage.runsettings", RunSettings("PRECEPT_ENVIRONMENT", "stage"));

        Recommends(project, Saved(project), await AnswerAsync(project, "stage", Dashboard(project, ("stage", ["TOKEN"]))), "stage");
    }

    [Test("Variables for every environment serve the one asked for, or the one a run goes to")]
    public async Task DashboardForEveryEnvironment()
    {
        using var project = new McpProject().File("precept.json", """{ "Environment": "stage" }""");
        var machine = Dashboard(project, (null, ["TOKEN"]));

        Recommends(project, Saved(project), await AnswerAsync(project, "qa", machine), "qa");

        var answer = await AnswerAsync(project, null, machine);
        Recommends(project, Saved(project), answer, "stage");
        Check.Contains("runs against 'stage'", answer, "nobody named it");
    }

    [Test("The dashboard's variables for another environment are not offered for this one")]
    public async Task DashboardOtherEnvironment()
    {
        using var project = new McpProject();
        var answer = await AnswerAsync(project, "qa", Dashboard(project, ("stage", ["TOKEN"])));

        DeclinesToChoose(answer);
        Check.Contains("for 'qa'", answer, "nothing is");
    }

    [Test("A dashboard that holds nothing for the project is not a source, and a broken one is reported")]
    public async Task DashboardHasNothing()
    {
        using var project = new McpProject().File(".env.qa", Secret);
        using var other = new McpProject();
        var machine = Dashboard(other, ("qa", ["TOKEN"]));

        var answer = await AnswerAsync(project, "qa", machine);
        Recommends(project, Path.Combine(project.Root, ".env.qa"), answer, "qa");
        Check.False(answer.Contains("dashboard:", StringComparison.Ordinal), "nothing to say about it");

        File.WriteAllText(DashboardVariables.PathBeside(machine(DashboardAddressFile.PathVariable)!), "{ hunter2");
        var broken = await AnswerAsync(project, "qa", machine);
        Check.Contains("could not be read", broken, "it may hold what the run needs");
        Recommends(project, Path.Combine(project.Root, ".env.qa"), broken, "qa");
    }

    [Test("No file means no known source")]
    public async Task NoSource()
    {
        using var project = new McpProject();

        var answer = await AnswerAsync(project, "stage");

        Check.Contains("No known source of secrets", answer, "said plainly");
        Check.Contains(project.Root, answer, "where it looked");
        Check.Contains("VS Code", answer, "one way forward");
        Check.Contains("precept-dashboard", answer, "another");
        Check.Contains(".runsettings", answer, "and the other");
        Check.False(answer.Contains(Command, StringComparison.Ordinal), "nothing to run with");
    }

    [Test("Folders above are searched only up to the root")]
    public async Task SearchStopsAtTheRoot()
    {
        using var project = new McpProject().Above("stage.runsettings", RunSettings());
        Check.Contains("No known source", await AnswerAsync(project, "stage"), "nothing says the folder above belongs to this project");

        project.InRepository();
        Recommends(project, Above(project, "stage.runsettings"), await AnswerAsync(project, "stage"), "stage");
    }

    [Test("Templates are skipped")]
    public async Task Templates()
    {
        using var project = new McpProject()
            .File(".env.example", Secret).File(".env.sample", Secret).File(".env.template", Secret)
            .File("stage.runsettings.example", RunSettings());

        Check.Contains("No known source", await AnswerAsync(project), "a template holds placeholders");
    }

    [Test("One malformed file does not hide the others")]
    public async Task MalformedFile()
    {
        using var project = new McpProject().File("stage.runsettings", "<hunter2").File(".env.qa", Secret);

        Recommends(project, Path.Combine(project.Root, ".env.qa"), await AnswerAsync(project, "qa"), "qa");

        var broken = await AnswerAsync(project, "stage");
        DeclinesToChoose(broken);
        Check.Contains("not valid XML", broken, "the reason is there to act on");
    }

    [Test("Variables the project reads and nothing supplies are listed")]
    public async Task MissingVariables()
    {
        using var project = new McpProject()
            .File(".env", Secret)
            .File("Steps.cs", """var a = Environment.GetEnvironmentVariable("MISSING_ONE"); var b = Environment.GetEnvironmentVariable("TOKEN");""")
            .File("testdata.json", """{ "a": "{{env:MISSING_TWO}}", "b": "{{env:OPTIONAL|x}}", "c": "{{env:ON_MACHINE}}" }""")
            .File(Path.Combine("bin", "testdata.json"), """{ "a": "{{env:IN_OUTPUT}}" }""");

        var answer = await AnswerAsync(project, machine: McpProject.Machine(("ON_MACHINE", "x")));

        Check.Contains("MISSING_ONE", answer, "read in code");
        Check.Contains("MISSING_TWO", answer, "read in test data");
        Check.Contains("may be incomplete", answer, "names held in constants are not seen");
        Check.False(answer.Contains("OPTIONAL", StringComparison.Ordinal), "it has a fallback");
        Check.False(answer.Contains("ON_MACHINE", StringComparison.Ordinal), "the process has it");
        Check.False(answer.Contains("IN_OUTPUT", StringComparison.Ordinal), "build output is not the project");
    }

    [Test("Variables this process already has are marked")]
    public async Task AlreadySet()
    {
        using var project = new McpProject().File(".env", Secret + "OTHER=hunter2");

        var answer = await AnswerAsync(project, machine: McpProject.Machine(("TOKEN", "x")));

        Check.Contains("TOKEN (already set)", answer, "the run would keep that value and not the file's");
        Check.False(answer.Contains("OTHER (already set)", StringComparison.Ordinal), "only where it is true");
    }

    [Test("A file git would publish is warned about")]
    public async Task GitWarnings()
    {
        using var project = new McpProject().File(".env", Secret);

        Check.Contains("is committed to git", await AnswerAsync(project, git: GitState.Tracked), "already published");
        Check.Contains("not ignored by git", await AnswerAsync(project, git: GitState.NotIgnored), "one 'git add' away");
        foreach (var quiet in new[] { GitState.Ignored, GitState.Unknown })
        {
            Check.False((await AnswerAsync(project, git: quiet)).Contains(" git", StringComparison.Ordinal), "nothing to say");
        }
    }

    [Test("An older project is told what it needs")]
    public async Task OlderProject()
    {
        using var project = new McpProject().File(".env", Secret);

        var old = await AnswerAsync(project.Restored("0.15.2"));
        Check.Contains(SecretsTools.MinimumRunner, old, "the version to upgrade to");
        Check.False(old.Contains(Command, StringComparison.Ordinal), "the option would be refused");

        Recommends(project, Path.Combine(project.Root, ".env"), await AnswerAsync(project.Restored(SecretsTools.MinimumRunner)), "local");
        Recommends(project, Path.Combine(project.Root, ".env"), await AnswerAsync(project.Restored("1.2.0")), "local");
    }

    [Test("A name a shell would act on never reaches the command")]
    public async Task ShellCharacters()
    {
        using var declared = new McpProject().File(".env", "PRECEPT_ENVIRONMENT='stage; touch x'");
        Check.False((await AnswerAsync(declared)).Contains(Command, StringComparison.Ordinal), "the file is not trusted to write a command");

        foreach (var name in new[] { "$(touch x)", "a” ; touch x ; “b" })
        {
            using var named = new McpProject().File($"{name}.runsettings", RunSettings("PRECEPT_ENVIRONMENT", "stage"));
            Check.False((await AnswerAsync(named)).Contains(Command, StringComparison.Ordinal), "and neither is its name; PowerShell ends a string at a curly quote");
        }

        using var spaced = new McpProject().File("my secrets.runsettings", RunSettings("PRECEPT_ENVIRONMENT", "stage"));
        Recommends(spaced, Path.Combine(spaced.Root, "my secrets.runsettings"), await AnswerAsync(spaced), "stage");
    }

    [Test("Git says whether a file is ignored, loose or tracked")]
    [TestCategory("integration")]
    public async Task RealGit()
    {
        using var project = new McpProject().File(".gitignore", "ignored.env").File("ignored.env").File("loose.env").File("tracked.env");
        Task<GitState> State(string name) => GitTracking.StateAsync(Path.Combine(project.Root, name), CancellationToken.None);

        Check.Equal(GitState.Unknown, await State("loose.env"), "there is no repository yet");

        Git("init", "-q");
        Git("add", "tracked.env");

        Check.Equal(GitState.Ignored, await State("ignored.env"), "listed in .gitignore");
        Check.Equal(GitState.NotIgnored, await State("loose.env"), "not listed");
        Check.Equal(GitState.Tracked, await State("tracked.env"), "added");

        void Git(params string[] arguments)
        {
            using var process = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = project.Root })!;
            process.WaitForExit();
            Check.Equal(0, process.ExitCode, "git is needed for this test");
        }
    }
}
