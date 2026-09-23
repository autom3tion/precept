using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Run origin")]
[TestCategory("unit")]
public class RunOriginTests
{
    [Test("The project path the build recorded is used when its file exists")]
    public void BuildPropertyWins()
    {
        var dir = Directory.CreateTempSubdirectory("precept-origin");
        var project = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project />");

        var path = RunOrigin.ProjectPath(name => name == RunOrigin.ProjectPathProperty ? project : null, "/nowhere");

        Check.Equal(project, path, "the recorded path");
    }

    [Test("Without the property, the run finds its project above its output folder")]
    public void WalkUpFindsProject()
    {
        var dir = Directory.CreateTempSubdirectory("precept-origin");
        var project = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project />");
        var output = Directory.CreateDirectory(Path.Combine(dir.FullName, "bin", "Debug", "net10.0")).FullName;

        Check.Equal(project, RunOrigin.ProjectPath(_ => null, output), "found by walking up");
    }

    [Test("A folder with two project files is not guessed at")]
    public void AmbiguousFolderIsSkipped()
    {
        var dir = Directory.CreateTempSubdirectory("precept-origin");
        File.WriteAllText(Path.Combine(dir.FullName, "A.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(dir.FullName, "B.csproj"), "<Project />");
        var output = Directory.CreateDirectory(Path.Combine(dir.FullName, "bin")).FullName;

        Check.Equal("", RunOrigin.ProjectPath(_ => null, output), "no answer is better than a wrong one");
    }

    [Test("The launch id comes from the dashboard's variable")]
    public void LaunchIdFromVariable()
    {
        Check.Equal("abc", RunOrigin.LaunchId(name => name == RunOrigin.LaunchVariable ? " abc " : null), "trimmed");
        Check.Equal("", RunOrigin.LaunchId(_ => null), "empty when not launched by a dashboard");
    }
}
