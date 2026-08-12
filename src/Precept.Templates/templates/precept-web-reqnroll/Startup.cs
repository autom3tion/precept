using Microsoft.Extensions.DependencyInjection;
using Precept;
using Precept.Web;

namespace Precept.Web.Reqnroll.Tests;

public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptWeb();
    }
}
