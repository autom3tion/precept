using Microsoft.Extensions.DependencyInjection;
using Microsoft.Testing.Extensions.TrxReport.Abstractions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Precept.TestPlatform;
using Precept.TestPlatform.Execution;

namespace Precept.Tests;

/// <summary>
/// Covers what a finished test puts on its result node, which is what report writers — the TRX
/// report above all — turn into their own output.
/// </summary>
[TestSuite("Reporting")]
[TestCategory("unit")]
public class ReportingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Test("A captured file becomes a file artifact on the result node")]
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

    [Test("Every captured file is reported, not just the first")]
    public void AllArtifactsAreReported()
    {
        var node = NodeFor(
            new PreceptArtifact(WriteTempFile("page.html"), "Page source"),
            new PreceptArtifact(WriteTempFile("requests.log"), "Request log"));

        Check.Equal(2, node.Properties.OfType<FileArtifactProperty>().Length, "both files reach the report");
    }

    [Test("A file that no longer exists is left out of the report")]
    public void MissingArtifactsAreSkipped()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"precept-gone-{Guid.NewGuid():N}.png");
        var node = NodeFor(new PreceptArtifact(missing, "Screenshot"));

        // The TRX writer would otherwise record a copy failure as a warning in the report itself.
        Check.Equal(0, node.Properties.OfType<FileArtifactProperty>().Length, "an unreadable path is not reported");
        Check.Equal(1, node.Properties.OfType<TestMetadataProperty>().Length, "the path is still visible as metadata");
    }

    [Test("A failure reaches the TRX report as a message and a stack trace of its own")]
    public void FailuresCarryTrxExceptionDetail()
    {
        var node = new TestNode { Uid = new TestNodeUid("test-uid"), DisplayName = "a test" };
        var failure = Check.Throws<PreceptAssertionException>(
            () => throw new PreceptAssertionException("Expected 3, got 4."), "the fixture throws");

        PreceptTestFramework.AddTrxResultProperties(node, ResultOf(failure, "a line the test logged"));

        // The report keeps these in separate elements; the generic node state flattens them into one
        // string, which is what the TRX had to fall back on before Precept declared the capability.
        var exception = node.Properties.OfType<TrxExceptionProperty>().Single();
        Check.Equal("Expected 3, got 4.", exception.Message, "the message reaches <ErrorInfo><Message>");
        Check.True(exception.StackTrace is { Length: > 0 }, "the stack trace reaches <ErrorInfo><StackTrace>");
    }

    [Test("What a test logged reaches the TRX report as its output")]
    public void MessagesBecomeTrxOutput()
    {
        var node = new TestNode { Uid = new TestNodeUid("test-uid"), DisplayName = "a test" };

        PreceptTestFramework.AddTrxResultProperties(node, ResultOf(failure: null, "first line", "second line"));

        var messages = node.Properties.OfType<TrxMessagesProperty>().Single().Messages;
        Check.Contains("first line", messages.Single().Message!, "the log survives into the report");
        Check.Contains("second line", messages.Single().Message!, "every line does, not just the first");
    }

    private static PreceptTestResult ResultOf(Exception? failure, params string[] messages) => new()
    {
        Outcome = failure is null ? PreceptOutcome.Passed : PreceptOutcome.Failed,
        Failure = failure,
        StartTime = Now,
        EndTime = Now,
        Duration = TimeSpan.Zero,
        Messages = messages,
    };

    [Test("An artifact directory stays short enough to survive Windows' path limit")]
    public void ArtifactDirectoryStaysShort()
    {
        // A scenario outline's id: namespace, feature class, scenario, and the example row that
        // tells this test apart from its siblings. Naming a directory after the whole of it costs
        // enough of the 260 characters Windows allows that the TRX writer's copy of the artifact
        // fails with "attachment not found" while the file itself sits happily on disk.
        var directory = Path.GetFileName(ContextFor(
            "Acme.Regression.Tests.Features.CheckoutFeature.PayingWithAStoredCard" +
            "(card=visa-4242, currency=EUR, expectation=the order is confirmed)").ArtifactDirectory);

        Check.True(directory.Length <= 48, $"the directory name is short: '{directory}' is {directory.Length} characters");
        Check.True(directory.Contains("CheckoutFeature", StringComparison.Ordinal), "it still names the test it belongs to");
    }

    [Test("Two example rows that differ late still get their own directory")]
    public void LongIdsThatShareAPrefixDoNotCollide()
    {
        const string Prefix = "Acme.Regression.Tests.Features.CheckoutFeature.PayingWithAStoredCard(card=visa-4242, currency=EUR, expectation=";

        var first = ContextFor(Prefix + "the order is confirmed)").ArtifactDirectory;
        var second = ContextFor(Prefix + "the payment is declined)").ArtifactDirectory;

        // Truncating alone would put both rows in one directory, where the second failure would
        // overwrite the first one's screenshot and trace.
        Check.True(first != second, $"the rows are kept apart: both landed in '{Path.GetFileName(first)}'");
    }

    [Test("A file name that is not a legal file name is made into one")]
    public void ArtifactFileNamesAreSanitized()
    {
        var path = ContextFor("Acme.Tests.CheckoutTests.Pays").ArtifactPath("step 3: card \"declined\".png");

        Check.Equal(
            -1,
            Path.GetFileName(path).AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()),
            "nothing the file system rejects survives into the name");
    }

    private static PreceptTestContext ContextFor(string testId) =>
        new(testId,
            "a test",
            testId[..testId.LastIndexOf('.')],
            "Pays",
            [],
            new ServiceCollection()
                .AddSingleton(new PreceptRunPaths(Path.Combine(Path.GetTempPath(), "precept-tests")))
                .BuildServiceProvider(),
            CancellationToken.None);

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
