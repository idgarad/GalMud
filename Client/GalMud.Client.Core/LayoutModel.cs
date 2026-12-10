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
    /// <summary>A system chart in 2D or 3D, with log orbit radii (<see cref="ChartData"/>, INC-015).</summary>
    Chart,
    /// <summary>
    /// A strip of lines across the top of its view, above the buttons and the other windows (INC-021). It holds
    /// lines like a list (set_items, or set_text for one line per text line), sized to its content.
    /// </summary>
    Banner,
    /// <summary>
    /// A log drawn from one or more channels (INC-023, ADR 006): each entry from its source channels that passes the
    /// layout's filter becomes a line, merged in time order, keeping the newest <c>max</c>. Shown like a list.
    /// </summary>
    Log,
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
    /// <summary>The channels the view uses (ADR 006). The client subscribes to them after LOGON.</summary>
    public IReadOnlyList<string> Channels { get; internal set; } = Array.Empty<string>();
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
    /// <summary>A chart window's content; null until the layout sets it.</summary>
    public ChartData? Chart { get; private set; }
    public string Text { get; private set; } = "";
    /// <summary>A list window's lines, as text.</summary>
    public IReadOnlyList<string> Items { get; private set; } = Array.Empty<string>();
    /// <summary>A list window's lines, with the object each one is about, if any (INC-011).</summary>
    public IReadOnlyList<ListItem> Entries { get; private set; } = Array.Empty<ListItem>();
    /// <summary>A log window's source channels (INC-023); empty for other kinds.</summary>
    public IReadOnlyList<string> Sources { get; internal set; } = Array.Empty<string>();

    /// <summary>Raised after the text or items change, on the thread that changed them.</summary>
    public event Action<LayoutWindow>? Changed;

    internal void SetText(string text)
    {
        Text = text;
        Changed?.Invoke(this);
    }

    internal void SetItems(IReadOnlyList<ListItem> entries)
    {
        Entries = entries;
        Items = entries.Select(e => e.Text).ToList();
        Changed?.Invoke(this);
    }

    internal void SetPlot(PlotData plot)
    {
        Plot = plot;
        Changed?.Invoke(this);
    }

    internal void SetChart(ChartData chart)
    {
        Chart = chart;
        Changed?.Invoke(this);
    }
}

/// <summary>
/// One line of a list or banner window (INC-011). <see cref="ObjectId"/> and <see cref="ObjectKind"/> tie it to a
/// game object, which gives it the menus the layout declares for that kind. <see cref="Style"/> is one of
/// <see cref="Styles"/>, or null for plain (INC-021).
/// </summary>
public sealed record ListItem(string Text, string? ObjectId = null, string? ObjectKind = null, string? Style = null)
{
    /// <summary>The line styles a layout may use: emphasis, de-emphasis, and a warning.</summary>
    public static readonly IReadOnlyList<string> Styles = new[] { "bold", "dim", "alert" };

    public override string ToString() => Text;
}

/// <summary>
/// An entry of an object's menu (INC-011): a command to send, with the object's id filled in, or a submenu.
/// Exactly one of <see cref="Command"/> and a non-empty <see cref="Items"/>.
/// </summary>
public sealed record MenuEntry(string Label, string? Command, IReadOnlyList<MenuEntry> Items);

/// <summary>A macro button: a label, the fixed command it sends, and the view it sits in.</summary>
public sealed record MacroButton(string Label, string Command, string View = LayoutHost.DefaultView);

/// <summary>A layout script failed to load.</summary>
public sealed class LayoutException : Exception
{
    public LayoutException(string message, Exception? inner = null) : base(message, inner) { }
}
