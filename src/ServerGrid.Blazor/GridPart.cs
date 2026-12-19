using Microsoft.AspNetCore.Components;

namespace ServerGrid.Blazor;

/// <summary>
/// Base of the toolbar parts: finds the grid (its <see cref="Grid"/> parameter, or the grid it sits in) and re-renders
/// whenever the grid does. Inside the grid too: Blazor does not re-render a child whose parameters are unchanged.
/// </summary>
public abstract class GridPart : ComponentBase, IDisposable
{
    private IServerGrid? _subscribed;

    /// <summary>
    /// The grid, when the part is placed outside it: the <see cref="GridHandle"/> the page gave the grid
    /// (<c>Handle="_trades"</c> on the grid, <c>Grid="_trades"</c> here).
    /// </summary>
    [Parameter] public IServerGrid? Grid { get; set; }

    [CascadingParameter] private IServerGrid? Enclosing { get; set; }

    /// <summary>Attributes for the part's element (<c>class</c>, <c>id</c>, <c>title</c>...). A class is added to its own.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? Attributes { get; set; }

    /// <summary>The grid this part works on, or null before the page's reference to it is set.</summary>
    protected IServerGrid? Target => Grid ?? Enclosing;

    /// <summary>The element's attributes, without a class (see <see cref="CssClass"/>).</summary>
    protected IEnumerable<KeyValuePair<string, object>> OtherAttributes =>
        Attributes?.Where(a => a.Key != "class") ?? [];

    /// <summary>The part's own class followed by the page's.</summary>
    protected string CssClass(string own) =>
        Attributes?.TryGetValue("class", out var extra) == true ? $"{own} {extra}" : own;

    protected override void OnParametersSet()
    {
        var follow = Target;
        if (ReferenceEquals(follow, _subscribed)) return;
        if (_subscribed is not null) _subscribed.Changed -= OnGridChanged;
        _subscribed = follow;
        if (follow is not null) follow.Changed += OnGridChanged;
    }

    private void OnGridChanged() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        if (_subscribed is not null) _subscribed.Changed -= OnGridChanged;
        GC.SuppressFinalize(this);
    }
}
