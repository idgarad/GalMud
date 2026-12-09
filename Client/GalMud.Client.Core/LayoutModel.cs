namespace GalMud.Client.Core;

/// <summary>How a layout window shows its content.</summary>
public enum WindowKind
{
    /// <summary>A block of text.</summary>
    Text,
    /// <summary>A list of lines.</summary>
    List,
}

/// <summary>A display window declared by a layout script. Its content is set by the script's handlers.</summary>
public sealed class LayoutWindow
{
    public LayoutWindow(string id, string title, WindowKind kind)
    {
        Id = id;
        Title = title;
        Kind = kind;
    }

    public string Id { get; }
    public string Title { get; }
    public WindowKind Kind { get; }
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
}

/// <summary>A macro button: a label and the fixed command it sends.</summary>
public sealed record MacroButton(string Label, string Command);

/// <summary>A layout script failed to load.</summary>
public sealed class LayoutException : Exception
{
    public LayoutException(string message, Exception? inner = null) : base(message, inner) { }
}
