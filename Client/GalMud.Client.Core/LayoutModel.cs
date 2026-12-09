namespace GalMud.Client.Core;

/// <summary>How a layout window shows its content.</summary>
public enum WindowKind
{
    /// <summary>A block of text.</summary>
    Text,
    /// <summary>A list of lines.</summary>
    List,
    /// <summary>A top-down plot of points around the ship (<see cref="PlotData"/>).</summary>
    Plot,
}

/// <summary>
/// A view: one bridge station's tab (product.md, LCI). The set of views is fixed; a layout fills them and
/// declares the feeds each one uses. Options is the client's own tab and is not a view.
/// </summary>
public sealed class LayoutView
{
    public LayoutView(string id, string title)
    {
        Id = id;
        Title = title;
    }

    public string Id { get; }
    public string Title { get; }
    public IReadOnlyList<string> Feeds { get; internal set; } = Array.Empty<string>();
}

/// <summary>One point on a plot, in km on the grid plane relative to the ship; <see cref="Style"/> picks its look.</summary>
public sealed record PlotPoint(double X, double Y, string Label, string Style);

/// <summary>What a plot window shows: points within <see cref="RangeKm"/> of the ship at the centre.</summary>
public sealed record PlotData(double RangeKm, IReadOnlyList<PlotPoint> Points);

/// <summary>A display window declared by a layout script. Its content is set by the script's handlers.</summary>
public sealed class LayoutWindow
{
    public LayoutWindow(string id, string title, WindowKind kind, string view = LayoutHost.DefaultView)
    {
        Id = id;
        Title = title;
        Kind = kind;
        View = view;
    }

    public string Id { get; }
    public string Title { get; }
    public WindowKind Kind { get; }
    /// <summary>The view the window belongs to.</summary>
    public string View { get; }
    /// <summary>A plot window's content; null until the layout sets it.</summary>
    public PlotData? Plot { get; private set; }
    public string Text { get; private set; } = "";
    public IReadOnlyList<string> Items { get; private set; } = Array.Empty<string>();

    /// <summary>Raised after the text or items change, on the thread that changed them.</summary>
    public event Action<LayoutWindow>? Changed;

    internal void SetText(string text)
    {
        Text = text;
        Changed?.Invoke(this);
    }

    internal void SetItems(IReadOnlyList<string> items)
    {
        Items = items;
        Changed?.Invoke(this);
    }

    internal void SetPlot(PlotData plot)
    {
        Plot = plot;
        Changed?.Invoke(this);
    }
}

/// <summary>A macro button: a label, the fixed command it sends, and the view it sits in.</summary>
public sealed record MacroButton(string Label, string Command, string View = LayoutHost.DefaultView);

/// <summary>A layout script failed to load.</summary>
public sealed class LayoutException : Exception
{
    public LayoutException(string message, Exception? inner = null) : base(message, inner) { }
}
