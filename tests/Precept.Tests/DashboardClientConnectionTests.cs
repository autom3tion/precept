extern alias client;

using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Precept.Dashboard;
using BrowserPage = client::Precept.Dashboard.Client.Browser.BrowserPage;
using ConnectionState = client::Precept.Dashboard.Client.Connection.ConnectionState;
using DashboardConnection = client::Precept.Dashboard.Client.Connection.DashboardConnection;
using IPageStorage = client::Precept.Dashboard.Client.Browser.IPageStorage;
using PageKey = client::Precept.Dashboard.Client.Connection.PageKey;

namespace Precept.Tests;

/// <summary>
/// The page's socket, driven against a real dashboard. Plain .NET's <c>ClientWebSocket</c> stands in
/// for the browser's, which is what the page's is underneath.
/// </summary>
[TestSuite("Dashboard page connection")]
[TestCategory("unit")]
public class DashboardClientConnectionTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-page").FullName, "dashboard.json");

    [Test("A message the page fails to apply is skipped, and the ones after it still arrive")]
    public async Task FailedMessageIsSkipped()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var connection = Connect(server);
        var kinds = new List<string>();
        var failed = false;
        connection.MessageReceived += message =>
        {
            if (!failed)
            {
                failed = true;
                throw new InvalidOperationException("a bug in the page");
            }

            lock (kinds)
            {
                kinds.Add(message.GetType().Name);
            }
        };
        using var stop = new CancellationTokenSource();

        var run = connection.RunAsync(stop.Token);
        await Eventually.Until(() => Replayed(kinds) || run.IsCompleted, "the replay ends, or the loop does");

        Check.False(run.IsFaulted, "one failed message does not end the page's connection");
        Check.Equal(ConnectionState.Live, connection.State, "the page stays connected");
        await stop.CancelAsync();
    }

    [Test("A page whose close handling fails still reconnects")]
    public async Task FailedCloseStillReconnects()
    {
        var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var connection = Connect(server);
        connection.Closed += () => throw new InvalidOperationException("a bug in the page");
        using var stop = new CancellationTokenSource();

        var run = connection.RunAsync(stop.Token);
        await Eventually.Until(() => connection.State == ConnectionState.Live || run.IsCompleted, "the page connects");
        await server.DisposeAsync();
        await Eventually.Until(() => connection.State == ConnectionState.Reconnecting || run.IsCompleted, "the page notices the dashboard went away");

        Check.False(run.IsFaulted, "a failure while closing does not end the page's connection");
        Check.Equal(ConnectionState.Reconnecting, connection.State, "the page goes on trying");
        await stop.CancelAsync();
    }

    private static bool Replayed(List<string> kinds)
    {
        lock (kinds)
        {
            return kinds.Contains("ReplayedMessage");
        }
    }

    private static DashboardConnection Connect(DashboardServer server)
    {
        var navigation = new TestNavigation(server.Address.PageUrlWithKey);
        var key = new PageKey(navigation, new BrowserPage(new NoScript()), new MemoryStorage());
        key.Take();
        return new DashboardConnection(navigation, key, new HttpClient { BaseAddress = new Uri(server.Address.PageUrl) });
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string uri) => Initialize(new Uri(new Uri(uri), "/").ToString(), uri);

        protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).ToString();
    }

    private sealed class MemoryStorage : IPageStorage
    {
        private readonly Dictionary<string, string> _values = [];

        public string? Read(string name) => _values.GetValueOrDefault(name);

        public void Write(string name, string value) => _values[name] = value;

        public void Remove(string name) => _values.Remove(name);
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
