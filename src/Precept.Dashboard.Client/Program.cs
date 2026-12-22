using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Precept.Dashboard.Client;
using Precept.Dashboard.Client.Attachments;
using Precept.Dashboard.Client.Browser;
using Precept.Dashboard.Client.Catalog;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Feedback;
using Precept.Dashboard.Client.Navigation;
using Precept.Dashboard.Client.State;
using Precept.Dashboard.Client.Theme;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#root");

// One page, one of each: in WebAssembly a singleton lives exactly as long as the tab.
builder.Services.AddSingleton(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddMudServices();
builder.Services.AddSingleton<BrowserPage>();
builder.Services.AddSingleton<IPageStorage>(services => services.GetRequiredService<BrowserPage>());
builder.Services.AddSingleton<Preferences>();
builder.Services.AddSingleton<HashRouter>();
builder.Services.AddSingleton(_ => new Toasts());
builder.Services.AddSingleton<PageKey>();
builder.Services.AddSingleton<ArtifactFiles>();
builder.Services.AddSingleton<VariablesUpload>();
builder.Services.AddSingleton<SharedStrings>();
builder.Services.AddSingleton<DashboardConnection>();
builder.Services.AddSingleton<ICommandChannel>(services => services.GetRequiredService<DashboardConnection>());
builder.Services.AddSingleton(_ => new RunsState());
builder.Services.AddSingleton<RunHistory>();
builder.Services.AddSingleton(_ => new ProjectsState());
builder.Services.AddSingleton<ProjectRuns>();
builder.Services.AddSingleton(services => new ProjectPage(
    services.GetRequiredService<ProjectsState>(),
    services.GetRequiredService<ProjectRuns>(),
    services.GetRequiredService<ICommandChannel>(),
    services.GetRequiredService<Toasts>(),
    services.GetRequiredService<HashRouter>(),
    services.GetRequiredService<LiveSelection>(),
    services.GetRequiredService<RenderSchedule>()));
builder.Services.AddSingleton(services => new TestDetail(
    services.GetRequiredService<ICommandChannel>(),
    services.GetRequiredService<ProjectRuns>(),
    services.GetRequiredService<RenderSchedule>()));
builder.Services.AddSingleton<FolderCatalog>();
builder.Services.AddSingleton<LiveSelection>();
builder.Services.AddSingleton<WatchPlanner>();
builder.Services.AddSingleton<GridWall>();
builder.Services.AddSingleton<FrameDisplay>();
builder.Services.AddSingleton<RenderSchedule>();
builder.Services.AddSingleton<ThemeMode>();
builder.Services.AddSingleton<PageController>();

var host = builder.Build();
var services = host.Services;

await services.GetRequiredService<BrowserPage>().InitializeAsync();
services.GetRequiredService<ThemeMode>().Start();

// The key is taken out of the address before anything else is requested.
services.GetRequiredService<PageKey>().Take();
services.GetRequiredService<HashRouter>().Start();
services.GetRequiredService<PageController>().Start();
_ = services.GetRequiredService<DashboardConnection>().RunAsync(CancellationToken.None);

await host.RunAsync();
