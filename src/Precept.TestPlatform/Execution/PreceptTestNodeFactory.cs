namespace Precept.TestPlatform.Execution;

/// <summary>
/// Turns a test, and what came of it, into the node the platform publishes: its identity, its place
/// in the source, its verdict, the files and the log it left, and what a TRX report wants of each.
/// </summary>
internal sealed class PreceptTestNodeFactory(PreceptTrxReportCapability? trxReport)
{
    /// <summary>Whether this run is writing a TRX report and nodes should carry its properties.</summary>
    private bool WritesTrx => trxReport?.IsEnabled is true;

    /// <summary>The node of a test that exists.</summary>
    public TestNode Discovered(PreceptTestCase test)
    {
        var node = Create(test);
        node.Properties.Add(DiscoveredTestNodeStateProperty.CachedInstance);

        return node;
    }

    /// <summary>The node of a test that has started.</summary>
    public TestNode InProgress(PreceptTestCase test)
    {
        var node = Create(test);
        node.Properties.Add(InProgressTestNodeStateProperty.CachedInstance);

        return node;
    }

    /// <summary>The node of a test that is over, carrying its verdict.</summary>
    public TestNode Finished(PreceptTestCase test, PreceptTestResult result)
    {
        var node = Create(test);

        node.Properties.Add(new TimingProperty(new TimingInfo(result.StartTime, result.EndTime, result.Duration)));

        if (result.Attempts > 1)
        {
            node.Properties.Add(new TestMetadataProperty("precept.attempts", result.Attempts.ToString()));
        }

        AddArtifacts(node, result);

        // What the test logged, as the platform's own notion of a test's output. Without this the
        // lines only ever surfaced through the failure explanation, so a passing test's log — which
        // for a Gherkin scenario is the list of steps it ran — was reported nowhere at all. The
        // platform's --show-stdout decides whether it is printed; an IDE shows it per test either way.
        if (result.Messages.Count > 0)
        {
            node.Properties.Add(new StandardOutputProperty(
                string.Join(System.Environment.NewLine, result.Messages)));
        }

        if (WritesTrx)
        {
            AddTrxResultProperties(node, result);
        }

        node.Properties.Add(result.Outcome switch
        {
            PreceptOutcome.Passed => PassedTestNodeStateProperty.CachedInstance,
            PreceptOutcome.Skipped => new SkippedTestNodeStateProperty(result.SkipReason ?? "Skipped."),
            PreceptOutcome.Inconclusive => new SkippedTestNodeStateProperty(
                result.Failure?.Message ?? "Inconclusive."),
            _ => new FailedTestNodeStateProperty(
                result.Failure ?? new PreceptAssertionException("Test failed without an exception."),
                BuildFailureExplanation(result)),
        });

        return node;
    }

    /// <summary>
    /// Adds what a TRX report wants from a finished test: the exception behind a failure, split into
    /// the message and stack trace the report keeps in separate elements, and the lines the test
    /// logged along the way.
    /// </summary>
    /// <remarks>
    /// Without these the report has only the generic node state to work from, which flattens an
    /// exception into one string and drops the Precept log entirely.
    /// </remarks>
    internal static void AddTrxResultProperties(TestNode node, PreceptTestResult result)
    {
        if (result.Failure is { } failure)
        {
            node.Properties.Add(new TrxExceptionProperty(failure.Message, failure.StackTrace));
        }

        if (result.Messages.Count > 0)
        {
            // Standard output rather than the failure message: a passing test's log is worth keeping
            // too, and the report shows it under the result either way.
            node.Properties.Add(new TrxMessagesProperty(
                [new StandardOutputTrxMessage(string.Join(System.Environment.NewLine, result.Messages))]));
        }
    }

    /// <summary>
    /// Records the files a test produced — screenshots, traces, request logs — on its result node.
    /// </summary>
    /// <remarks>
    /// <see cref="FileArtifactProperty"/> is what report writers pick up: the TRX report copies each
    /// file next to the .trx and lists it as a <c>&lt;ResultFile&gt;</c> of this test, which is what
    /// Azure DevOps' <c>PublishTestResults</c> task uploads as an attachment of the test result.
    /// The metadata entry is kept as well, so anything reading the property bag directly — a custom
    /// reporter, the server mode protocol — still sees the paths.
    /// </remarks>
    internal static void AddArtifacts(TestNode node, PreceptTestResult result)
    {
        foreach (var artifact in result.Artifacts)
        {
            node.Properties.Add(new TestMetadataProperty("precept.artifact", artifact.Path));

            // A recorded file that no longer exists (a module wrote it to a directory that its own
            // cleanup then removed) would make the TRX writer log a copy failure into the report;
            // dropping it here keeps the report about the test rather than about the plumbing.
            if (!File.Exists(artifact.Path))
            {
                continue;
            }

            node.Properties.Add(new FileArtifactProperty(
                new FileInfo(artifact.Path),
                artifact.Description,
                $"Captured by '{node.DisplayName}'."));
        }
    }

    private static string BuildFailureExplanation(PreceptTestResult result)
    {
        var message = result.Failure?.Message ?? "Test failed.";
        if (result.Messages.Count == 0)
        {
            return message;
        }

        return message + System.Environment.NewLine + System.Environment.NewLine +
               "Precept log:" + System.Environment.NewLine +
               string.Join(System.Environment.NewLine, result.Messages);
    }

    private TestNode Create(PreceptTestCase test)
    {
        var node = new TestNode
        {
            Uid = new TestNodeUid(test.Uid),
            DisplayName = test.DisplayName,
        };

        // The TRX report expects these on every node it sees, discovered ones included: the class
        // name becomes the <UnitTest className> the result is filed under, and the categories become
        // its <TestCategory> entries.
        if (WritesTrx)
        {
            node.Properties.Add(new TrxFullyQualifiedTypeNameProperty(
                test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name));

            if (test.Categories.Count > 0)
            {
                node.Properties.Add(new TrxCategoriesProperty([.. test.Categories]));
            }
        }

        node.Properties.Add(new TestMethodIdentifierProperty(
            assemblyFullName: test.DeclaringClass.Type.Assembly.FullName ?? string.Empty,
            @namespace: test.DeclaringClass.Type.Namespace ?? string.Empty,
            typeName: test.DeclaringClass.Type.Name,
            methodName: test.Method.Name,
            methodArity: test.Method.IsGenericMethod ? test.Method.GetGenericArguments().Length : 0,
            parameterTypeFullNames: [.. test.Method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name)],
            returnTypeFullName: test.Method.ReturnType.FullName ?? test.Method.ReturnType.Name));

        if (!string.IsNullOrEmpty(test.SourceFile))
        {
            var position = new LinePosition(test.SourceLine, 0);
            node.Properties.Add(new TestFileLocationProperty(test.SourceFile, new LinePositionSpan(position, position)));
        }

        foreach (var category in test.Categories)
        {
            node.Properties.Add(new TestMetadataProperty("Category", category));
        }

        return node;
    }
}
