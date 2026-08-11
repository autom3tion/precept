using Microsoft.Testing.Platform.Extensions.Messages;
using Precept.TestPlatform;
using Precept.TestPlatform.Execution;

namespace Precept.Tests;

/// <summary>
/// Covers what a finished test puts on its result node, which is what report writers — the TRX
/// report above all — turn into their own output.
/// </summary>
[PreceptFeature("Reporting")]
[PreceptCategory("unit")]
public class ReportingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [PreceptScenario("A captured file becomes a file artifact on the result node")]
    public void ArtifactsBecomeFileArtifacts()
    {
        var screenshot = WriteTempFile("screenshot.png");
        var node = NodeFor(new PreceptArtifact(screenshot, "Screenshot"));

        var artifact = node.Properties.OfType<FileArtifactProperty>().Single();

        // The TRX report copies FileInfo next to the .trx and lists it as a <ResultFile> of this
        // test, which is what Azure DevOps' PublishTestResults task uploads as an attachment.
        Check.Equal(screenshot, artifact.FileInfo.FullName, "the captured file is the one reported");
        Check.Equal("Screenshot", artifact.DisplayName, "the artifact's description names it in the report");
    }

    [PreceptScenario("Every captured file is reported, not just the first")]
    public void AllArtifactsAreReported()
    {
        var node = NodeFor(
            new PreceptArtifact(WriteTempFile("page.html"), "Page source"),
            new PreceptArtifact(WriteTempFile("requests.log"), "Request log"));

        Check.Equal(2, node.Properties.OfType<FileArtifactProperty>().Length, "both files reach the report");
    }

    [PreceptScenario("A file that no longer exists is left out of the report")]
    public void MissingArtifactsAreSkipped()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"precept-gone-{Guid.NewGuid():N}.png");
        var node = NodeFor(new PreceptArtifact(missing, "Screenshot"));

        // The TRX writer would otherwise record a copy failure as a warning in the report itself.
        Check.Equal(0, node.Properties.OfType<FileArtifactProperty>().Length, "an unreadable path is not reported");
        Check.Equal(1, node.Properties.OfType<TestMetadataProperty>().Length, "the path is still visible as metadata");
    }

    private static TestNode NodeFor(params PreceptArtifact[] artifacts)
    {
        var node = new TestNode { Uid = new TestNodeUid("test-uid"), DisplayName = "a test" };

        PreceptTestFramework.AddArtifacts(node, new PreceptTestResult
        {
            Outcome = PreceptOutcome.Failed,
            StartTime = Now,
            EndTime = Now,
            Duration = TimeSpan.Zero,
            Artifacts = artifacts,
        });

        return node;
    }

    private static string WriteTempFile(string fileName)
    {
        var directory = Path.Combine(Path.GetTempPath(), "precept-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, "captured");
        return path;
    }
}
