using Microsoft.AspNetCore.Components;
using Precept.Dashboard.Client.State;

namespace Precept.Dashboard.Client.Components;

/// <summary>
/// A component that shows live state: it redraws on every <see cref="RenderSchedule.Tick"/>. Blazor
/// redraws a child only when its parameters change, and a component that reads state from a service
/// has none, so without this it would draw once and never again.
/// </summary>
public abstract class LiveComponent : ComponentBase, IDisposable
{
    [Inject]
    private RenderSchedule Schedule { get; set; } = null!;

    protected override void OnInitialized() => Schedule.Tick += Redraw;

    public void Dispose()
    {
        Schedule.Tick -= Redraw;
        GC.SuppressFinalize(this);
    }

    private void Redraw() => _ = InvokeAsync(StateHasChanged);
}
