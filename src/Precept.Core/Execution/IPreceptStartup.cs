using Microsoft.Extensions.DependencyInjection;

namespace Precept;

/// <summary>
/// Optional per-project startup hook. Precept looks for a single implementation in the test assembly
/// and uses it to register services and to run assembly-wide setup and teardown.
/// </summary>
/// <remarks>
/// Implementations must have a public parameterless constructor. Anything registered in
/// <see cref="ConfigureServices"/> is resolvable from <see cref="PreceptTestContext.Services"/>.
/// </remarks>
public interface IPreceptStartup
{
    /// <summary>Registers services shared by every test in the assembly.</summary>
    void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
    }

    /// <summary>Runs once before the first test. Throwing here aborts the run.</summary>
    Task BeforeRunAsync(IServiceProvider services) => Task.CompletedTask;

    /// <summary>Runs once after the last test, even if tests failed.</summary>
    Task AfterRunAsync(IServiceProvider services) => Task.CompletedTask;
}
