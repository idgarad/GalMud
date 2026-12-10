using System.Collections.ObjectModel;
using System.ComponentModel;

namespace GalMud.Client.Core;

/// <summary>
/// One displayed line of a list or banner window (INC-021). It keeps its identity while its content changes, so a
/// row the pilot is pointing at or has selected survives the next feed push.
/// </summary>
public sealed class RowModel : INotifyPropertyChanged
{
    public RowModel(ListItem item) => _item = item;

    private ListItem _item;

    /// <summary>The line it shows now.</summary>
    public ListItem Item
    {
        get => _item;
        set
        {
            if (_item == value) return;
            _item = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Item)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public override string ToString() => _item.Text;
}

/// <summary>Updates a window's displayed rows in place (INC-021).</summary>
public static class LiveRows
{
    /// <summary>
    /// Makes <paramref name="rows"/> show <paramref name="items"/>: row i takes item i, keeping the same row object;
    /// rows are added or removed only at the end. Before INC-021 lists were cleared and refilled on every push, so
    /// the row under the pointer was replaced every second and a right-click often missed.
    /// </summary>
    public static void Update(ObservableCollection<RowModel> rows, IReadOnlyList<ListItem> items)
    {
        var shared = Math.Min(rows.Count, items.Count);
        for (var i = 0; i < shared; i++) rows[i].Item = items[i];
        while (rows.Count > items.Count) rows.RemoveAt(rows.Count - 1);
        for (var i = shared; i < items.Count; i++) rows.Add(new RowModel(items[i]));
    }
}
