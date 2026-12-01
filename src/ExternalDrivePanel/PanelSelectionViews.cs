using System.Windows.Controls;

namespace ExternalDrivePanel;

// Use WPF's selection transactions instead of issuing one notification per row.
public sealed class PanelListBox : ListBox
{
    internal void ReplaceSelection(object[] items) => SetSelectedItems(items);
}

public sealed class PanelDataGrid : DataGrid
{
    internal void ReplaceSelection(HashSet<object> wanted)
    {
        BeginUpdateSelectedItems();
        try
        {
            var existing = SelectedItems.Cast<object>().ToHashSet();
            foreach (var item in existing) if (!wanted.Contains(item)) SelectedItems.Remove(item);
            foreach (var item in wanted) if (!existing.Contains(item)) SelectedItems.Add(item);
        }
        finally { EndUpdateSelectedItems(); }
    }
}
