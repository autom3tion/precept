extern alias client;

using Precept.Dashboard;
using IPageStorage = client::Precept.Dashboard.Client.Browser.IPageStorage;
using PageMessages = client::Precept.Dashboard.Client.Wire.PageMessages;
using PageTab = client::Precept.Dashboard.Client.Navigation.PageTab;
using Preferences = client::Precept.Dashboard.Client.Browser.Preferences;
using Route = client::Precept.Dashboard.Client.Navigation.Route;
using RunMessage = client::Precept.Dashboard.Client.Wire.RunMessage;
using ToastAction = client::Precept.Dashboard.Client.Feedback.ToastAction;
using ToastKind = client::Precept.Dashboard.Client.Feedback.ToastKind;
using Toasts = client::Precept.Dashboard.Client.Feedback.Toasts;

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

    [Test("Preferences read the JavaScript page's values, and fall back on anything unreadable")]
    public void PreferencesDefaults()
    {
        var storage = new MemoryStorage();
        var preferences = new Preferences(storage);

        Check.Equal(Preferences.DefaultEditor, preferences.Editor, "the default editor when nothing is stored");
        Check.Equal<int?>(null, preferences.DetailWidth, "no width when nothing is stored");

        storage.Values["precept-dashboard-editor"] = "rider";
        storage.Values["precept-dashboard-panel"] = "512";
        storage.Values["precept-dashboard-sort"] = "az";
        Check.Equal("rider", preferences.Editor, "a choice made on the JavaScript page");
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
