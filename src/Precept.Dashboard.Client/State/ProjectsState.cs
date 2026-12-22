using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.State;

/// <summary>
/// The dashboard's catalog as the page has been told it: projects, folders, each project's tests and
/// build output, and each project's latest launch. Built from messages only, and thrown away with
/// the connection: the dashboard replays all of it on the next one.
/// </summary>
internal sealed class ProjectsState(Func<DateTimeOffset>? clock = null)
{
    /// <summary>The dashboard keeps this many lines of a build's output, and so does the page.</summary>
    public const int MaxOutputLines = 5000;

    // Trimmed only once this much more has piled up: every trim redraws the whole output, which on
    // every batch would cost the reader's selection and scroll for as long as a long build writes.
    private const int OutputSlack = 500;

    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, ProjectView> _projects = [];
    private readonly Dictionary<string, TestListing> _listings = [];
    private readonly HashSet<string> _busy = [];
    private readonly HashSet<string> _answered = [];
    private readonly Dictionary<string, DateTimeOffset> _busySince = [];
    private readonly Dictionary<string, List<string>> _output = [];
    private readonly Dictionary<string, int> _outputGeneration = [];
    private readonly Dictionary<string, LaunchView> _launches = [];
    private readonly Dictionary<string, string> _refused = [];
    private readonly List<string> _problems = [];
    private readonly HashSet<string> _seen = [];
    private readonly Dictionary<string, DateTimeOffset> _arrived = [];
    private readonly Dictionary<string, IReadOnlyList<VariableSetView>> _variables = [];

    // Run id -> the project and scope it was launched with. Remembered per run from every launch
    // message: the dashboard keeps only each project's latest launch, so a suite run straight after
    // another would otherwise take the first one's link with it.
    private readonly Dictionary<string, RunOrigin> _launchedFrom = [];

    public event Action? Changed;

    /// <summary>A launch changed: the project, the launch before it (null for the first), and the launch now.</summary>
    public event Action<string, LaunchView?, LaunchView>? LaunchChanged;

    /// <summary>A run request was refused: the project, and why.</summary>
    public event Action<string, string>? Refused;

    /// <summary>
    /// A project's variable sets arrived: someone saved one, or the page connected again. With the
    /// project, the save it answers, if it answers one.
    /// </summary>
    public event Action<string, string?>? VariablesSaved;

    /// <summary>The connection dropped: an answer that has not come will not.</summary>
    public event Action? Dropped;

    /// <summary>A set this page asked to save was refused: the project, the set's environment, and why.</summary>
    public event Action<string, string?, string>? VariablesRefused;

    /// <summary>The answer to this page's request for a project's settings.</summary>
    public event Action<ProjectSettingsMessage>? SettingsArrived;

    /// <summary>A listing arrived: the project, and whether this page saw it being built rather than replayed.</summary>
    public event Action<string, TestListing?, bool>? Listed;

    /// <summary>True once the replay after connecting has ended; a project missing before then is only not back yet.</summary>
    public bool Replayed { get; private set; }

    public IReadOnlyCollection<ProjectView> Projects => _projects.Values;

    public IReadOnlyList<FolderView> Folders { get; private set; } = [];

    /// <summary>What the dashboard wants the reader to know about the folders, such as a folder it could not read.</summary>
    public string? Note { get; private set; }

    /// <summary>The folder <c>~</c> stands for on the dashboard's machine, for display only.</summary>
    public string? Home { get; private set; }

    /// <summary>Why the catalog could not be loaded or saved; the same text is kept once.</summary>
    public IReadOnlyList<string> Problems => _problems;

    public ProjectView? Project(string? id) => id is not null && _projects.GetValueOrDefault(id) is { } project ? project : null;

    public TestListing? Listing(string id) => _listings.GetValueOrDefault(id);

    /// <summary>Being built and listed now. The listing it had, if any, stays until the new one replaces it.</summary>
    public bool IsListing(string id) => _busy.Contains(id);

    /// <summary>The dashboard has answered this project's listing since this connection opened, listed or not.</summary>
    public bool Answered(string id) => _answered.Contains(id);

    /// <summary>When the running listing started, for the first-open screen's clock.</summary>
    public DateTimeOffset? ListingSince(string id) => _busySince.TryGetValue(id, out var at) ? at : null;

    public IReadOnlyList<string> Output(string id) => _output.TryGetValue(id, out var lines) ? lines : [];

    /// <summary>Bumped when a project's output is replaced or trimmed rather than added to: the whole of it is drawn again.</summary>
    public int OutputGeneration(string id) => _outputGeneration.GetValueOrDefault(id);

    public LaunchView? Launch(string id) => _launches.GetValueOrDefault(id);

    public string? RefusedReason(string id) => _refused.GetValueOrDefault(id);

    /// <summary>The project a run was launched from, if the dashboard launched it and still lists the project.</summary>
    public RunOrigin? OriginOf(string runId) =>
        _launchedFrom.TryGetValue(runId, out var origin) && _projects.ContainsKey(origin.ProjectId) ? origin : null;

    /// <summary>The environments of the project with this file, so a run's chip takes the colour its project gives it.</summary>
    public IReadOnlyList<string>? EnvironmentsOf(string? projectPath) =>
        projectPath is null ? null : Projects.FirstOrDefault(project => project.Path == projectPath)?.Facts?.Environments;

    /// <summary>When a project that arrived after the replay did: new to the reader, its card fades in.</summary>
    public DateTimeOffset? ArrivedAt(string id) => _arrived.TryGetValue(id, out var at) ? at : null;

    public static bool IsActive(LaunchView? launch) => launch?.IsActive == true;

    /// <summary>One of a project's sets: null for the one every environment gets.</summary>
    public IReadOnlyList<VariableView> Variables(string id, string? environment) =>
        _variables.GetValueOrDefault(id)?.FirstOrDefault(set => set.Environment == environment)?.Variables ?? [];

    /// <summary>
    /// What a run on <paramref name="environment"/> is handed, as the dashboard merges it: the
    /// every-environment set, with the environment's own on top, names compared without case.
    /// </summary>
    public IReadOnlyList<VariableView> EffectiveVariables(string id, string environment)
    {
        var merged = new Dictionary<string, VariableView>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in Variables(id, null).Concat(Variables(id, environment)))
        {
            merged[variable.Name] = variable;
        }

        return [.. merged.Values.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public void Apply(UiMessage message)
    {
        switch (message)
        {
            case ProjectMessage m:
                _projects[m.Project.Id] = m.Project;
                if (_seen.Add(m.Project.Id) && Replayed)
                {
                    _arrived[m.Project.Id] = _now();
                }

                break;
            case ProjectRemovedMessage m:
                _projects.Remove(m.Id);
                _variables.Remove(m.Id);
                _seen.Remove(m.Id);
                _arrived.Remove(m.Id);
                break;
            case FoldersMessage m:
                Folders = m.Folders;
                Note = m.Note;
                Home = m.Home;
                break;
            case CatalogProblemMessage m:
                // The load and the save can each report one; the same text twice says nothing new.
                if (!_problems.Contains(m.Message))
                {
                    _problems.Add(m.Message);
                }

                break;
            case TestsMessage m:
                OnTests(m);
                break;
            case OutputMessage m:
                OnOutput(m);
                break;
            case LaunchMessage m:
                OnLaunch(m);
                break;
            case LaunchRefusedMessage m:
                _refused[m.Id] = m.Reason;
                Refused?.Invoke(m.Id, m.Reason);
                break;
            case RemovedMessage m:
                _launchedFrom.Remove(m.Id);
                break;
            case VariablesMessage m:
                _variables[m.Id] = m.Sets;
                VariablesSaved?.Invoke(m.Id, m.RequestId);
                break;
            case VariablesRefusedMessage m:
                VariablesRefused?.Invoke(m.Id, m.Environment, m.Reason);
                break;
            case ProjectSettingsMessage m:
                SettingsArrived?.Invoke(m);
                break;
            case ReplayedMessage:
                Replayed = true;
                break;
            default:
                return;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The page asked for a project's tests: its clock starts now rather than at the dashboard's busy
    /// reply, so the first-open screen does not read "Not listed yet" in between.
    /// </summary>
    public void AskedToList(string id)
    {
        if (!_listings.ContainsKey(id) && !_busy.Contains(id))
        {
            _busySince.TryAdd(id, _now());
        }
    }

    /// <summary>
    /// Forgets the launches of runs the dashboard no longer holds. Called at the end of a replay: the
    /// catalog is replayed before the runs, so that is the first moment a missing run means a gone one.
    /// </summary>
    public void ForgetRunsOtherThan(IEnumerable<string> knownRuns)
    {
        var known = knownRuns.ToHashSet();
        foreach (var runId in _launchedFrom.Keys.Where(id => !known.Contains(id)).ToList())
        {
            _launchedFrom.Remove(runId);
        }
    }

    /// <summary>A card whose fade-in is over is not new any more.</summary>
    public void Settle(string id) => _arrived.Remove(id);

    public void Clear()
    {
        _projects.Clear();
        _listings.Clear();
        _busy.Clear();
        _answered.Clear();
        _busySince.Clear();
        _output.Clear();
        _launches.Clear();
        _refused.Clear();
        _problems.Clear();
        _launchedFrom.Clear();
        _arrived.Clear();
        _variables.Clear();
        foreach (var id in _outputGeneration.Keys.ToList())
        {
            _outputGeneration[id]++;
        }

        Folders = [];
        Note = null;
        Home = null;
        Replayed = false;
        Dropped?.Invoke();
        Changed?.Invoke();
    }

    private void OnTests(TestsMessage m)
    {
        var fromBuild = _busy.Contains(m.Id);
        if (m.Busy)
        {
            // Kept if the page started the clock when it asked, so the busy reply does not set it back to 0:00.
            if (!fromBuild)
            {
                _busySince.TryAdd(m.Id, _now());
            }

            _busy.Add(m.Id);
            return;
        }

        _answered.Add(m.Id);
        _busySince.Remove(m.Id);
        _busy.Remove(m.Id);
        if (m.Listing is { } listing)
        {
            _listings[m.Id] = listing;
        }
        else
        {
            _listings.Remove(m.Id);
        }

        Listed?.Invoke(m.Id, m.Listing, fromBuild);
    }

    private void OnOutput(OutputMessage m)
    {
        if (m.Reset || !_output.TryGetValue(m.Id, out var lines))
        {
            lines = [];
            _output[m.Id] = lines;
            _outputGeneration[m.Id] = _outputGeneration.GetValueOrDefault(m.Id) + 1;
        }

        lines.AddRange(m.Lines);
        if (lines.Count >= MaxOutputLines + OutputSlack)
        {
            lines.RemoveRange(0, lines.Count - MaxOutputLines);
            _outputGeneration[m.Id] = _outputGeneration.GetValueOrDefault(m.Id) + 1;
        }
    }

    private void OnLaunch(LaunchMessage m)
    {
        var previous = _launches.GetValueOrDefault(m.Id);
        _launches[m.Id] = m.Launch;
        if (previous?.Id != m.Launch.Id)
        {
            // A new launch: the previous one's refusal gives way to it.
            _refused.Remove(m.Id);
        }

        if (m.Launch.RunId is { } runId)
        {
            // The first word on a run is the right one: a relaunch of the project is a new run id.
            _launchedFrom.TryAdd(runId, new RunOrigin(m.Id, string.IsNullOrEmpty(m.Launch.Scope) ? "Tests" : m.Launch.Scope));
        }

        LaunchChanged?.Invoke(m.Id, previous, m.Launch);
    }
}

/// <summary>Where a run came from: the project page it was launched on, and what it was asked to run.</summary>
public sealed record RunOrigin(string ProjectId, string Scope);
