namespace Precept.Tests;

/// <summary>
/// Drives <see cref="PreceptTestFramework"/> the way the platform does and writes down everything it
/// says, in order: to the message bus, to the output device, to the reporters and to the project's
/// startup. The order is behaviour that nothing else here would notice changing.
/// </summary>
/// <remarks>
/// Alone, because <see cref="BasicFixture"/> writes to the shared <see cref="Journal"/>. A reporter
/// is called on a queue of its own, so its events are compared as a sequence of their own and never
/// against the platform's.
/// </remarks>
[TestSuite("Framework run")]
[TestCategory("unit")]
[NonParallelizable]
public class FrameworkRunTests
{
    private const string Complete = "complete";

    [Test("Requests after failed discovery complete without repeating the failure")]
    public async Task FailedDiscoveryCompletesRequests()
    {
        var session = new Session(assembly: new UnloadableAssembly());
        var result = await session.TryOpenAsync();
        Check.False(result.IsSuccess, "discovery must fail the session");
        await session.ListAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence([Complete, Complete], session.Log, "both requests complete without starting a run");
    }

    private sealed class UnloadableAssembly : Assembly
    {
        public override AssemblyName GetName() => new("Unloadable");

        public override Type[] GetTypes() => throw new TypeLoadException("Missing dependency");
    }

    [Test("A run's events come in order")]
    public async Task EventsComeInOrder()
    {
        var session = new Session();
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(["Passes InProgress", "Passes Passed", "Fails InProgress", "Fails Failed"], session.Bus, "each test starts and finishes before the next");
        Sequence(["starting 2", "test Passes", "test Fails", "finished 1/1"], session.Reports, "a reporter sees the whole run");

        session.InOrder("before-run", "bus Passes InProgress", "the project's setup comes before any test");
        session.InOrder("bus Fails Failed", Complete, "the request completes after its last result");
        session.InOrder(Complete, "after-run", "the project's teardown waits for the session to close");
        session.InOrder("after-run", "report finished 1/1", "and runs before the reporters are finished");
    }

    [Test("Everything is published in the framework's own name")]
    public async Task TheFrameworkIsTheProducer()
    {
        var session = new Session(failSetup: true);
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        // The platform takes nodes and output only from the extension it registered.
        Check.True(session.Producers.Count > 4, "the bus and the output device were both used");
        Check.True(session.Producers.All(producer => ReferenceEquals(producer, session.Framework)), "no helper speaks for itself");
    }

    [Test("A setup that failed is published for every test, and none of them runs")]
    public async Task FailedSetupFailsEveryTest()
    {
        var ran = Journal.Read().Count(entry => entry == "passes");
        var session = new Session(failSetup: true);
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(["Passes Failed", "Fails Failed"], session.Bus, "each is failed, and none was ever in progress");
        Sequence(["starting 2", "test Passes", "test Fails", "finished 0/2"], session.Reports, "the reporters hear of every one");
        Check.Contains("seeding failed", session.Log.Single(entry => entry.StartsWith("error ", StringComparison.Ordinal)), "the cause is on the console");
        Check.Equal(ran, Journal.Read().Count(entry => entry == "passes"), "no body ran");
        Check.True(session.Log.Contains("after-run"), "whatever the setup managed to start is still torn down");
    }

    [Test("An ignored test is skipped, not failed, when the project's setup fails")]
    public async Task FailedSetupLeavesIgnoredTestsSkipped()
    {
        var session = new Session(failSetup: true, filter: "class:*BasicFixture and (name:Passes or name:Marked*)");
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(["Passes Failed", "Marked ignore Skipped"], session.Bus, "it was never going to need the setup");
    }

    [Test("An ignored test is skipped, not failed, when its class's setup fails")]
    public async Task FailedSuiteSetupLeavesIgnoredTestsSkipped()
    {
        var session = new Session(filter: "class:*PartlyIgnoredFixture");
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(
            ["Needs the environment InProgress", "Needs the environment Failed", "Ignored beside it InProgress", "Ignored beside it Skipped"],
            session.Bus,
            "only the test that needed the setup fails with it");
    }

    [Test("A selection with no tests starts nothing")]
    public async Task EmptySelectionStartsNothing()
    {
        var session = new Session(filter: "class:*NoSuchFixture");
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Check.False(session.Log.Contains("before-run") || session.Log.Contains("after-run"), "neither run hook is called");
        Check.Equal(0, session.Reports.Count, "no reporter is brought up");
        Check.True(session.Log.Contains(Complete), "and the request completes");
    }

    [Test("A failed [AfterSuite] fails the session and leaves the verdicts alone")]
    public async Task FailedSuiteTeardownFailsTheSession()
    {
        var session = new Session(filter: "class:*BrokenSuiteTeardownFixture");
        await session.OpenAsync();
        await session.RunAsync();
        var closed = await session.TryCloseAsync();

        Sequence(["Body InProgress", "Body Passed"], session.Bus, "the test did pass");
        Check.False(closed.IsSuccess, "the run did not");
        Check.Contains(nameof(BrokenSuiteTeardownFixture), closed.ErrorMessage ?? "", "the message names the class");
        Check.Contains("the environment was not cleaned up", closed.ErrorMessage ?? "", "and says what went wrong");
        Check.True(session.Log.Contains("after-run"), "the project's own teardown still ran");
    }

    [Test("A test asked for by id and not found fails the session")]
    public async Task UnknownIdFailsTheSession()
    {
        var known = $"{typeof(BasicFixture).FullName}.{nameof(BasicFixture.Passes)}";
        var session = new Session(selectedIds: new HashSet<string>(StringComparer.Ordinal) { known, "Gone.Test" });
        await session.OpenAsync();

        // `dotnet test` shows what a run wrote to the error stream, and not why its session failed.
        var error = Console.Error;
        using var written = new StringWriter();
        CloseTestSessionResult closed;
        Console.SetError(written);
        try
        {
            await session.RunAsync();
            closed = await session.TryCloseAsync();
        }
        finally
        {
            Console.SetError(error);
        }

        Check.Contains("Gone.Test", written.ToString(), "the reason is on the error stream too");
        Sequence(["Passes InProgress", "Passes Passed"], session.Bus, "what was found still runs");
        Check.False(closed.IsSuccess, "but the run is not a success");
        Check.Contains("Gone.Test", closed.ErrorMessage ?? "", "and the message names the missing one");
        Check.False(closed.ErrorMessage!.Contains(known, StringComparison.Ordinal), "and only that one");
    }

    [Test("An id that the filter leaves out is not reported as missing")]
    public async Task FilteredIdIsNotMissing()
    {
        var name = typeof(BasicFixture).FullName;
        var session = new Session(
            filter: "name:Passes",
            selectedIds: new HashSet<string>(StringComparer.Ordinal) { $"{name}.{nameof(BasicFixture.Passes)}", $"{name}.{nameof(BasicFixture.Fails)}" });
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(["Passes InProgress", "Passes Passed"], session.Bus, "a test must match both");
    }

    [Test("An exclusive class waits for a body that a timeout abandoned")]
    public async Task ExclusiveClassWaitsForAbandonedBodies()
    {
        Journal.Clear();
        var session = new Session(filter: "class:*AbandonedBeforeExclusiveFixture or class:*.ExclusiveFixture");
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(
            ["abandoned-end", "exclusive-before-suite", "exclusive-first-end", "exclusive-second"],
            Journal.Read(),
            "nothing ran beside the class, and its tests did not overlap");
    }

    [Test("Listing tests starts nothing")]
    public async Task DiscoveryStartsNothing()
    {
        using var folder = new RecordFolder();
        var session = new Session(dashboard: PreceptDashboardMode.Always, recordDirectory: folder.Path);
        await session.OpenAsync();
        await session.ListAsync();
        await session.CloseAsync();

        Sequence(["Passes Discovered", "Fails Discovered"], session.Bus, "both tests are listed");
        Check.Equal(0, session.Reports.Count, "no reporter is brought up");
        Check.False(session.Log.Contains("before-run") || session.Log.Contains("after-run"), "neither run hook is called");
        Check.False(Directory.Exists(Path.Combine(folder.Path, RunRecord.FolderName)), "and no record is written");
    }

    [Test("The record names the pipe the run opened, and ends with the run's counts")]
    public async Task TheRecordNamesThePipe()
    {
        using var folder = new RecordFolder();
        var session = new Session(dashboard: PreceptDashboardMode.Always, recordDirectory: folder.Path);
        await session.OpenAsync();
        await session.RunAsync();
        var record = Directory.GetDirectories(Path.Combine(folder.Path, RunRecord.FolderName)).Single();
        Check.Equal(RunRecordState.Running, RunRecord.TryReadHeader(record)!.State, "AfterRunAsync can still fail the run, so it is not over yet");

        await session.CloseAsync();
        var header = RunRecord.TryReadHeader(record)!;
        var results = RunRecord.ReadResults(record);

        Check.True(header.Pipe?.StartsWith("precept-", StringComparison.Ordinal) is true, $"the pipe was open before the record was written: '{header.Pipe}'");
        Check.Equal(RunRecordState.Finished, header.State, "the record is finished with the run");
        Check.Equal("1/1", $"{header.Passed}/{header.Failed}", "with its counts");
        Check.True(header.Failure is null, "a failed test is not a failure of the run itself");
        Sequence(["Passes", "Fails"], [.. results.Select(result => result.DisplayName)], "and every result");
    }

    [Test("The record says what failed the run outside its tests")]
    public async Task TheRecordNamesARunFailure()
    {
        async Task<RunRecordHeader> RunAsync(bool failTeardown, string filter)
        {
            using var folder = new RecordFolder();
            var session = new Session(dashboard: PreceptDashboardMode.Always, recordDirectory: folder.Path, filter: filter, failTeardown: failTeardown);
            await session.OpenAsync();
            await session.RunAsync();
            Check.False((await session.TryCloseAsync()).IsSuccess, "the session fails");
            return RunRecord.TryReadHeader(Directory.GetDirectories(Path.Combine(folder.Path, RunRecord.FolderName)).Single())!;
        }

        var suite = await RunAsync(failTeardown: false, "class:*BrokenSuiteTeardownFixture");
        Check.Equal("Finished 1/0", $"{suite.State} {suite.Passed}/{suite.Failed}", "the test passed");
        Check.Contains("the environment was not cleaned up", suite.Failure ?? "", "an [AfterSuite] that threw");

        var run = await RunAsync(failTeardown: true, "class:*BasicFixture and name:Passes");
        Check.Equal("Finished 1/0", $"{run.State} {run.Passed}/{run.Failed}", "the test passed here too");
        Check.Contains("cleaning up failed", run.Failure ?? "", "an AfterRunAsync that threw, which comes after every test");
    }

    [Test("A cancelled run finishes its record without waiting for the session to close")]
    public async Task ACancelledRunFinishesItsRecord()
    {
        using var folder = new RecordFolder();
        var session = new Session(dashboard: PreceptDashboardMode.Always, recordDirectory: folder.Path);
        await session.OpenAsync();
        await session.RunAsync(new CancellationToken(canceled: true));

        var header = RunRecord.TryReadHeader(Directory.GetDirectories(Path.Combine(folder.Path, RunRecord.FolderName)).Single())!;
        Check.Equal(RunRecordState.Finished, header.State, "after Ctrl+C the platform closes no session, and the run did not crash");
    }

    [Test("Two runs in one session each finish their record")]
    public async Task EveryRunFinishesItsRecord()
    {
        using var folder = new RecordFolder();
        var session = new Session(dashboard: PreceptDashboardMode.Always, recordDirectory: folder.Path);
        await session.OpenAsync();
        await session.RunAsync();
        await session.RunAsync();
        await session.CloseAsync();

        var states = Directory.GetDirectories(Path.Combine(folder.Path, RunRecord.FolderName)).Select(record => RunRecord.TryReadHeader(record)!.State);
        Sequence(["Finished", "Finished"], [.. states.Select(state => state.ToString())], "the first run is not left open by the second");
    }

    [Test("A run with no output device publishes the same results")]
    public async Task NoOutputDevice()
    {
        var session = new Session(withOutput: false);
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        Sequence(["Passes InProgress", "Passes Passed", "Fails InProgress", "Fails Failed"], session.Bus, "the results do not depend on it");
    }

    [Test("The run says where it runs and who it reports to")]
    public async Task TheRunIntroducesItself()
    {
        var session = new Session();
        await session.OpenAsync();
        await session.RunAsync();
        await session.CloseAsync();

        var lines = session.Log.Where(entry => entry.StartsWith("line ", StringComparison.Ordinal)).ToArray();
        Check.Equal(2, lines.Length, string.Join(" | ", lines));
        Check.Contains("Environment 'local'. Up to 1 classes in parallel.", lines[0], "when the session opens");
        Check.Contains("Reporting to Recorder (run ", lines[1], "when the run starts");
    }

    [Test("Two runs in one session each finish their reporters")]
    public async Task EveryRunFinishesItsReporters()
    {
        var session = new Session();
        await session.OpenAsync();
        await session.RunAsync();
        await session.RunAsync();
        await session.CloseAsync();

        string[] run = ["starting 2", "test Passes", "test Fails", "finished 1/1"];
        Sequence([.. run, .. run], session.Reports, "the first run is not left open by the second");

        // The id each start and each finish carried, in turn.
        Check.Equal(1, session.RunIds.Take(2).Distinct().Count(), "the first run starts and finishes under one id");
        Check.Equal(1, session.RunIds.Skip(2).Distinct().Count(), "and so does the second");
        Check.Equal(2, session.RunIds.Distinct().Count(), "which is another one");
    }

    private static void Sequence(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string because) =>
        Check.Equal(string.Join(", ", expected), string.Join(", ", actual), because);

    /// <summary>One session of the platform's, over two tests of <see cref="BasicFixture"/>.</summary>
    private sealed class Session
    {
        private readonly List<string> _log = [];
        private readonly List<object> _producers = [];
        private readonly SessionUid _uid = new("session");

        public Session(
            bool failSetup = false,
            PreceptDashboardMode dashboard = PreceptDashboardMode.Never,
            string? recordDirectory = null,
            bool withOutput = true,
            Assembly? assembly = null,
            string filter = "class:*BasicFixture and (name:Passes or name:Fails)",
            IReadOnlySet<string>? selectedIds = null,
            bool failTeardown = false)
        {
            var settings = new PreceptSettings
            {
                ArtifactDirectory = Path.Combine(Path.GetTempPath(), "precept-tests"),
                Dashboard = dashboard,
                IsContinuousIntegration = false,
                MaxParallelism = 1,
            };

            var services = new ServiceCollection()
                .AddSingleton(settings)
                .AddSingleton(new PreceptRunPaths(settings.ArtifactDirectory))
                .AddSingleton<IPreceptReporter>(new Recorder(this))
                .BuildServiceProvider();

            Framework = new PreceptTestFramework(
                assembly ?? typeof(BasicFixture).Assembly,
                settings,
                services,
                new RecordingStartup { FailBeforeRun = failSetup, FailAfterRun = failTeardown, Write = Add },
                TestFilterExpression.Parse(filter),
                listJsonPath: null,
                selectedIds: selectedIds,
                trxReport: null,
                output: withOutput ? new Output(this) : null,
                recordDirectory: recordDirectory);
        }

        public PreceptTestFramework Framework { get; }

        public IReadOnlyList<string> Log
        {
            get
            {
                lock (_log)
                {
                    return [.. _log];
                }
            }
        }

        public IReadOnlyList<object> Producers => _producers;

        /// <summary>The run id of every start and finish a reporter was told of.</summary>
        public List<string> RunIds { get; } = [];

        public IReadOnlyList<string> Bus => Of("bus ");

        public IReadOnlyList<string> Reports => Of("report ");

        public Task<CreateTestSessionResult> TryOpenAsync() =>
            Framework.CreateTestSessionAsync(Make<CreateTestSessionContext>(_uid, CancellationToken.None));

        public async Task OpenAsync()
        {
            var result = await TryOpenAsync();
            Check.True(result.IsSuccess, $"the session opens: {result.ErrorMessage}");
        }

        public Task RunAsync(CancellationToken cancellationToken = default) =>
            ExecuteAsync(new RunTestExecutionRequest(Make<TestSessionContext>(_uid)), cancellationToken);

        public Task ListAsync() => ExecuteAsync(new DiscoverTestExecutionRequest(Make<TestSessionContext>(_uid)));

        public Task<CloseTestSessionResult> TryCloseAsync() =>
            Framework.CloseTestSessionAsync(Make<CloseTestSessionContext>(_uid, CancellationToken.None));

        public async Task CloseAsync()
        {
            var result = await TryCloseAsync();
            Check.True(result.IsSuccess, $"the session closes: {result.ErrorMessage}");
        }

        public void InOrder(string first, string second, string because)
        {
            var log = Log.ToList();
            var (before, after) = (log.IndexOf(first), log.IndexOf(second));
            Check.True(before >= 0 && after > before, $"{because}: {string.Join(" | ", log)}");
        }

        private Task ExecuteAsync(TestExecutionRequest request, CancellationToken cancellationToken = default) =>
            Framework.ExecuteRequestAsync(new ExecuteRequestContext(request, new MessageBus(this), new Notifier(this), cancellationToken));

        private IReadOnlyList<string> Of(string prefix) =>
            [.. Log.Where(entry => entry.StartsWith(prefix, StringComparison.Ordinal)).Select(entry => entry[prefix.Length..])];

        private void Add(string entry)
        {
            lock (_log)
            {
                _log.Add(entry);
            }
        }

        // The platform's session types have no public constructor: only a host is meant to make one.
        private static T Make<T>(params object[] arguments) => (T)Activator.CreateInstance(
            typeof(T), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, binder: null, arguments, culture: null)!;

        private sealed class MessageBus(Session session) : IMessageBus
        {
            public Task PublishAsync(IDataProducer dataProducer, IData data)
            {
                var node = ((TestNodeUpdateMessage)data).TestNode;
                var state = node.Properties.OfType<TestNodeStateProperty>().Single().GetType().Name.Replace("TestNodeStateProperty", "", StringComparison.Ordinal);
                session._producers.Add(dataProducer);
                session.Add($"bus {node.DisplayName} {state}");
                return Task.CompletedTask;
            }
        }

        private sealed class Output(Session session) : IOutputDevice
        {
            public Task DisplayAsync(IOutputDeviceDataProducer producer, IOutputDeviceData data, CancellationToken cancellationToken)
            {
                session._producers.Add(producer);
                session.Add(data switch
                {
                    ErrorMessageOutputDeviceData error => $"error {error.Message}",
                    WarningMessageOutputDeviceData warning => $"warning {warning.Message}",
                    TextOutputDeviceData text => $"line {text.Text}",
                    _ => $"other {data}",
                });
                return Task.CompletedTask;
            }
        }

        private sealed class Notifier(Session session) : IExecuteRequestCompletionNotifier
        {
            public void Complete() => session.Add(FrameworkRunTests.Complete);
        }

        private sealed class Recorder(Session session) : IPreceptReporter
        {
            public Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
            {
                session.RunIds.Add(run.RunId);
                return Say($"starting {run.TestCount}");
            }

            public Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken) => Say($"test {test.DisplayName}");

            public Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken)
            {
                session.RunIds.Add(run.RunId);
                return Say($"finished {run.Passed}/{run.Failed}");
            }

            private Task Say(string what)
            {
                session.Add($"report {what}");
                return Task.CompletedTask;
            }
        }
    }

    private sealed class RecordFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("precept-framework-run").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
