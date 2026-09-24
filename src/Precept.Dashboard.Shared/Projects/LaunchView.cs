namespace Precept.Dashboard.Projects;

/// <summary>
/// A run the dashboard started, as the page sees it. <see cref="State"/> is "building", "running",
/// "finished", "failed" or "stopped"; <see cref="RunId"/> is set once the run connects. <see cref="Scope"/>
/// names what was asked to run ("All tests", a suite, a test), so a page that did not click Run can still say.
/// </summary>
public sealed record LaunchView(string Id, string ProjectId, string State, string? RunId, int? ExitCode, string? Reason, DateTimeOffset StartedAt, string Scope);
