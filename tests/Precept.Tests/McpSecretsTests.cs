using System.Diagnostics;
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

    private static void Recommends(McpProject project, string path, string answer, string? environment)
    {
        var expected = $"{Command} \"{project.ProjectFile}\" -- --precept-variables \"{path}\"" +
                       (environment is null ? "\n" : $" --precept-environment {environment}\n");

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
        Recommends(plain, Path.Combine(plain.Root, ".env"), await AnswerAsync(plain), null);
        Recommends(plain, Path.Combine(plain.Root, ".env"), await AnswerAsync(plain, "base"), null);
    }

    [Test("A file name that is no environment is not taken for one")]
    public async Task UnknownName()
    {
        using var project = new McpProject().File("secrets.runsettings", RunSettings());

        var answer = await AnswerAsync(project);

        Recommends(project, Path.Combine(project.Root, "secrets.runsettings"), answer, null);
        Check.Contains("environment not known", answer, "nothing says which one it is for");
        DeclinesToChoose(await AnswerAsync(project, "stage"));
    }

    [Test("Several files and no environment asked for is a question")]
    public async Task SeveralFiles()
    {
        using var project = new McpProject().File(".env", Secret).File(".env.local", Secret);

        DeclinesToChoose(await AnswerAsync(project));
    }

    [Test("No file means no known source")]
    public async Task NoSource()
    {
        using var project = new McpProject();

        var answer = await AnswerAsync(project, "stage");

        Check.Contains("No known source of secrets", answer, "said plainly");
        Check.Contains(project.Root, answer, "where it looked");
        Check.Contains("VS Code", answer, "one way forward");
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

        Recommends(project, Path.Combine(project.Root, ".env"), await AnswerAsync(project.Restored(SecretsTools.MinimumRunner)), null);
        Recommends(project, Path.Combine(project.Root, ".env"), await AnswerAsync(project.Restored("1.2.0")), null);
    }

    [Test("A name a shell would act on never reaches the command")]
    public async Task ShellCharacters()
    {
        using var declared = new McpProject().File(".env", "PRECEPT_ENVIRONMENT='stage; touch x'");
        Check.False((await AnswerAsync(declared)).Contains(Command, StringComparison.Ordinal), "the file is not trusted to write a command");

        using var named = new McpProject().File("$(touch x).runsettings", RunSettings());
        Check.False((await AnswerAsync(named)).Contains(Command, StringComparison.Ordinal), "and neither is its name");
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
