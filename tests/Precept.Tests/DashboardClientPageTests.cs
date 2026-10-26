extern alias client;

using Precept.Dashboard;
using Precept.Dashboard.Projects;
using ArtifactIcons = client::Precept.Dashboard.Client.Attachments.ArtifactIcons;
using ArtifactInfo = client::Precept.Dashboard.Client.Attachments.ArtifactInfo;
using ArtifactKind = client::Precept.Dashboard.Client.Attachments.ArtifactKind;
using ClientArtifact = client::Precept.Dashboard.DashboardArtifact;
using IPageStorage = client::Precept.Dashboard.Client.Browser.IPageStorage;
using PageMessages = client::Precept.Dashboard.Client.Wire.PageMessages;
using PageTab = client::Precept.Dashboard.Client.Navigation.PageTab;
using ProjectsState = client::Precept.Dashboard.Client.State.ProjectsState;
using Preferences = client::Precept.Dashboard.Client.Browser.Preferences;
using Route = client::Precept.Dashboard.Client.Navigation.Route;
using RunMessage = client::Precept.Dashboard.Client.Wire.RunMessage;
using ToastAction = client::Precept.Dashboard.Client.Feedback.ToastAction;
using ToastKind = client::Precept.Dashboard.Client.Feedback.ToastKind;
using Toasts = client::Precept.Dashboard.Client.Feedback.Toasts;
using ViewMove = client::Precept.Dashboard.Client.Shell.ViewMove;
using ViewMoves = client::Precept.Dashboard.Client.Shell.ViewMoves;

namespace Precept.Tests;

/// <summary>The Blazor page's own services, none of which needs a browser to be tested.</summary>
[TestSuite("Dashboard page services")]
[TestCategory("unit")]
public class DashboardClientPageTests
{
    [Test("The page knows every kind of message the server sends")]
    public void EveryKindKnown()
    {
        foreach (var (name, json) in DashboardUiMessagesTests.Samples())
        {
            var message = PageMessages.Read(json);
            Check.True(message is not null && message.GetType() != typeof(UiMessage), $"{name} reads as its own record");
        }

        Check.True(PageMessages.Read(UiMessages.Message("r1", "{\"type\":\"dropped\",\"count\":1}"u8.ToArray())) is RunMessage { Session: "r1" }, "a run's message reads as a run message");
    }

    [Test("A kind from a newer dashboard reads as the base record, and unreadable JSON as nothing")]
    public void UnknownKind()
    {
        Check.Equal(typeof(UiMessage), PageMessages.Read("{\"kind\":\"somethingNew\",\"x\":1}"u8)!.GetType(), "an unknown kind is ignored, not an error");
        Check.True(PageMessages.Read("not json"u8) is null, "garbage is skipped");
    }

    [Test("A change of tab slides in from the side the tab is on")]
    public void TabChangeSlides()
    {
        Check.Equal(ViewMove.FromRight, ViewMoves.Between(Route.LiveList, Route.Projects), "Projects is to the right of Runs");
        Check.Equal(ViewMove.FromLeft, ViewMoves.Between(Route.Projects, Route.LiveList), "and Runs to the left of Projects");
        Check.Equal(ViewMove.FromLeft, ViewMoves.Between(Route.Project("a"), Route.LiveList), "from inside a project too: the tab changed");
        Check.Equal(ViewMove.FromRight, ViewMoves.Between(Route.Parse("#/live/grid"), Route.Project("a")), "and straight into a project from Runs");
    }

    [Test("Opening a project moves inward, and going back moves outward")]
    public void ProjectOpensInward()
    {
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.Projects, Route.Project("a")), "list to project");
        Check.Equal(ViewMove.Out, ViewMoves.Between(Route.Project("a"), Route.Projects), "project to list, which is also what Back does");
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.Project("a"), Route.Project("b")), "one project to another is still arriving somewhere");
    }

    [Test("A change that stays on the same view does not move")]
    public void SameViewDoesNotMove()
    {
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.LiveList, Route.LiveList), "nothing changed");
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.LiveList, Route.Parse("#/live/grid")), "list and grid are two layouts of one view");
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.Project("a"), Route.Project("a")), "the same project");
    }

    [Test("Every move but none has a class, and none has none")]
    public void MovesHaveClasses()
    {
        Check.True(ViewMoves.CssClass(ViewMove.None) is null, "no class, so no animation");
        Check.Equal("from-right", ViewMoves.CssClass(ViewMove.FromRight), "from the right");
        Check.Equal("from-left", ViewMoves.CssClass(ViewMove.FromLeft), "from the left");
        Check.Equal("in", ViewMoves.CssClass(ViewMove.In), "inward");
        Check.Equal("out", ViewMoves.CssClass(ViewMove.Out), "outward");
    }

    [Test("Every route reads back from the fragment it writes")]
    public void RoutesRoundTrip()
    {
        foreach (var fragment in new[] { "#/live", "#/live/grid", "#/projects", "#/projects/C%3A%2Fshop%2FShop.Tests.csproj" })
        {
            Check.Equal(fragment, Route.Parse(fragment).ToFragment(), fragment);
        }

        Check.Equal("C:/shop/Shop.Tests.csproj", Route.Parse("#/projects/C%3A%2Fshop%2FShop.Tests.csproj").ProjectId, "a project id is unescaped");
    }

    [Test("An address the page does not know opens Live runs, and the old Grid link still works")]
    public void RouteFallbacks()
    {
        Check.Equal(Route.LiveList, Route.Parse(""), "no hash");
        Check.Equal(Route.LiveList, Route.Parse("#/nowhere"), "an unknown hash");
        Check.Equal("#/live/grid", Route.Parse("#/grid").ToFragment(), "the Grid's old tab");
        Check.Equal(PageTab.Projects, Route.Parse("#/projects/%E0%A4%A").Tab, "a broken escape still lands on Projects");
    }

    [Test("A run has an address of its own, whatever its id holds")]
    public void RunRoute()
    {
        Check.Equal("#/live/run/abc", Route.Run("abc").ToFragment(), "a plain id");
        Check.Equal("abc", Route.Parse("#/live/run/abc").RunId, "read back");
        Check.Equal(PageTab.Live, Route.Parse("#/live/run/abc").Tab, "on the Runs tab");

        var odd = Route.Run("a/b c%d");
        Check.Equal("a/b c%d", Route.Parse(odd.ToFragment()).RunId, "an id that needs escaping survives the round trip");

        Check.Equal(Route.LiveList, Route.Parse("#/live/run/"), "no id is the list");
        Check.Equal(PageTab.Live, Route.Parse("#/live/run/%E0%A4%A").Tab, "a broken escape stays on Runs, not an exception");
        Check.True(Route.Parse("#/live/grid").RunId is null, "the grid is not a run");
    }

    [Test("Opening a run moves inward and leaving it moves outward")]
    public void RunMoves()
    {
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.LiveList, Route.Run("a")), "list to run");
        Check.Equal(ViewMove.Out, ViewMoves.Between(Route.Run("a"), Route.LiveList), "run to list");
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.Run("a"), Route.Run("b")), "one run to another");
        Check.Equal(ViewMove.None, ViewMoves.Between(Route.Run("a"), Route.Run("a")), "the same run");
        Check.Equal(ViewMove.Out, ViewMoves.Between(Route.Run("a"), Route.Parse("#/live/grid")), "a run to the grid leaves the run");
        Check.Equal(ViewMove.In, ViewMoves.Between(Route.Parse("#/live/grid"), Route.Run("a")), "and the grid's 'Open in results' arrives in one");
        Check.Equal(ViewMove.FromRight, ViewMoves.Between(Route.Run("a"), Route.Project("p")), "a change of tab still wins");
    }

    [Test("Preferences read the values an earlier page stored, and fall back on anything unreadable")]
    public void PreferencesDefaults()
    {
        var storage = new MemoryStorage();
        var preferences = new Preferences(storage);

        Check.Equal(Preferences.DefaultEditor, preferences.Editor, "the default editor when nothing is stored");
        Check.Equal<int?>(null, preferences.DetailWidth, "no width when nothing is stored");

        storage.Values["precept-dashboard-editor"] = "rider";
        storage.Values["precept-dashboard-panel"] = "512";
        storage.Values["precept-dashboard-sort"] = "az";
        Check.Equal("rider", preferences.Editor, "a choice made on an earlier page");
        Check.Equal<int?>(512, preferences.DetailWidth, "a width saved there");
        Check.True(preferences.SortAlphabetically, "and its sort");

        storage.Values["precept-dashboard-editor"] = "notepad";
        storage.Values["precept-dashboard-panel"] = "wide";
        Check.Equal(Preferences.DefaultEditor, preferences.Editor, "an editor this page does not know");
        Check.Equal<int?>(null, preferences.DetailWidth, "a width that is not a number");

        preferences.DetailWidth = null;
        Check.False(storage.Values.ContainsKey("precept-dashboard-panel"), "clearing a width removes it");
    }

    [Test("A toast goes by itself after a while, and an error stays")]
    public async Task ToastLifetime()
    {
        var clock = new ManualWait();
        var toasts = new Toasts(clock.Wait);

        toasts.Show("Copied", ToastKind.Success);
        toasts.Show("It broke", ToastKind.Error);
        Check.Equal(2, toasts.Items.Count, "both shown");

        await clock.ElapseAsync();
        await clock.ElapseAsync();

        Check.Equal("It broke", toasts.Items.Single().Text, "only the error is left");
    }

    [Test("A toast's action that is still waiting keeps the toast open, and closing tells the caller")]
    public async Task ToastWaitingAction()
    {
        var clock = new ManualWait();
        var toasts = new Toasts(clock.Wait);
        var closed = 0;
        var toast = toasts.Show("Run refused", ToastKind.Error, new ToastAction("Retry", () => false), onClose: () => closed++);

        toasts.Click(toast);
        Check.False(toast.Leaving, "an action whose result is on its way keeps the toast");

        var closing = toasts.CloseAsync(toast);
        Check.True(toast.Leaving, "closing starts it leaving");
        await clock.ElapseAsync();
        await closing;

        Check.Equal(0, toasts.Items.Count, "then it is gone");
        Check.Equal(1, closed, "and the caller heard once");
    }

    [Test("Every picture an artifact asks for exists, and each kind has its own")]
    public void ArtifactIconsExist()
    {
        var names = new[] { "trace", "video", "image", "network", "text", "file", "copy", "check", "external" };
        var icons = names.Select(ArtifactIcons.Of).ToList();

        Check.True(icons.All(icon => icon.Length > 0), "none is blank");
        Check.Equal(names.Length, icons.Distinct().Count(), "no two share a picture");
        Check.Equal(ArtifactIcons.Of("file"), ArtifactIcons.Of("something-new"), "a name the page does not know is drawn as a plain file, not as nothing");
    }

    [Test("An artifact is shown by what it is: a trace, an image, a video, text, or a path")]
    public void ArtifactKinds()
    {
        Check.Equal(ArtifactKind.Trace, Info("out/trace.zip").Kind, "Precept.Web's trace by its name");
        Check.Equal(ArtifactKind.Trace, Info("out/session.zip", "Playwright trace").Kind, "or by its description");
        Check.Equal(ArtifactKind.Other, Info("out/logs.zip").Kind, "any other zip is only a path");
        Check.Equal(ArtifactKind.Image, Info(@"C:\out\Screen.PNG").Kind, "an image, whatever the case of its extension");
        Check.Equal(ArtifactKind.Video, Info("out/video.webm").Kind, "a video");
        Check.Equal(ArtifactKind.Text, Info("out/network.har").Kind, "a HAR opens as text");
        Check.Equal("network", Info("out/network.har").Icon, "with its own picture");
        Check.Equal("Screen.PNG", Info(@"C:\out\Screen.PNG").FileName, "a Windows path's file name");
    }

    [Test("A retried test's artifact says which attempt wrote it")]
    public void ArtifactAttempt()
    {
        var info = Info("out/attempt-2/screenshot.png", "[Attempt 2 of 3] Failure screenshot");

        Check.Equal("Failure screenshot", info.Name, "the name without the prefix");
        Check.Equal("Attempt 2 of 3", info.Attempt, "the attempt on its own");
        Check.Equal("screenshot.png", Info("out/screenshot.png").Name, "no description: the file name");
    }

    [Test("A run links to the project it was launched from while the project is listed")]
    public void RunOrigin()
    {
        var projects = new ProjectsState();
        var project = new ProjectView("p1", "C:/shop/Shop.Tests.csproj", ProjectSource.Folder, ProjectState.Ready, null, null, null, null);
        var launch = new LaunchView("l1", "p1", LaunchState.Running, "r1", null, null, DateTimeOffset.Now, "Cart");

        projects.Apply(new LaunchMessage("p1", launch));
        Check.True(projects.OriginOf("r1") is null, "no link to a project the page does not list");

        projects.Apply(new ProjectMessage(project));
        Check.Equal("Cart", projects.OriginOf("r1")?.Scope, "the scope it was launched with");

        projects.Apply(new LaunchMessage("p1", launch with { Scope = "All tests" }));
        Check.Equal("Cart", projects.OriginOf("r1")?.Scope, "the first word on a run stands");

        projects.ForgetRunsOtherThan(["r2"]);
        Check.True(projects.OriginOf("r1") is null, "a run the dashboard no longer holds is forgotten");
    }

    private static ArtifactInfo Info(string path, string description = "") =>
        ArtifactInfo.From(new ClientArtifact { Path = path, Description = description });

    private sealed class MemoryStorage : IPageStorage
    {
        public Dictionary<string, string> Values { get; } = [];

        public string? Read(string name) => Values.GetValueOrDefault(name);

        public void Write(string name, string value) => Values[name] = value;

        public void Remove(string name) => Values.Remove(name);
    }

    // Stands in for Task.Delay: every wait finishes when the test says time has passed.
    private sealed class ManualWait
    {
        private readonly List<TaskCompletionSource> _waiting = [];

        public Task Wait(TimeSpan delay)
        {
            var wait = new TaskCompletionSource();
            _waiting.Add(wait);
            return wait.Task;
        }

        // Ends every wait started so far, and lets what follows them run.
        public async Task ElapseAsync()
        {
            var due = _waiting.ToList();
            _waiting.Clear();
            foreach (var wait in due)
            {
                wait.SetResult();
            }

            await Task.Yield();
        }
    }
}
