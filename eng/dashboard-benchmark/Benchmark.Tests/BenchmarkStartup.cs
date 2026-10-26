using Microsoft.Extensions.DependencyInjection;
using Precept.Web;

namespace Precept.DashboardBenchmark;

public sealed class BenchmarkStartup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings) => services.AddPreceptWeb();
}
