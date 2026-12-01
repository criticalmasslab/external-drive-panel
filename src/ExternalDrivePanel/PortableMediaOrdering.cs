using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ExternalDrivePanel;

public static class PortableMediaOrdering
{
    public static DateTime? FolderDate(string name)
    {
        // Only complete, calendar-valid date names; never interpret 100APPLE or arbitrary digits.
        var match = Regex.Match(name, @"\A(?<date>20\d{2}(?:0[1-9]|1[0-2])(?:[0-3]\d)?)(?:_+[A-Za-z0-9]*)?\z", RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var date = match.Groups["date"].Value;
        return DateTime.TryParseExact(date, date.Length == 6 ? "yyyyMM" : "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : null;
    }
    public static int Compare(FileSystemEntry left, FileSystemEntry right, string property, ListSortDirection sort)
    {
        var folder = right.IsDirectory.CompareTo(left.IsDirectory); if (folder != 0) return folder;
        var direction = sort == ListSortDirection.Ascending ? 1 : -1;
        DateTime? Date(FileSystemEntry item) => item.IsDirectory ? FolderDate(item.Name) ?? item.ModifiedDate : item.ModifiedDate;
        int comparison;
        if (property == nameof(FileSystemEntry.ModifiedDate))
        {
            var a = Date(left); var b = Date(right);
            if (a.HasValue != b.HasValue) return a.HasValue ? -1 : 1; // Unknown dates last in both directions.
            comparison = Nullable.Compare(a, b);
        }
        else comparison = property switch
        {
            nameof(FileSystemEntry.Size) => Nullable.Compare(left.Size, right.Size),
            nameof(FileSystemEntry.Type) => StringComparer.OrdinalIgnoreCase.Compare(left.Type, right.Type),
            _ => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name)
        };
        if (comparison != 0) return comparison * direction;
        comparison = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        if (comparison == 0) comparison = StringComparer.Ordinal.Compare(left.Name, right.Name);
        if (comparison == 0) comparison = StringComparer.Ordinal.Compare(left.Identity, right.Identity);
        return comparison * direction;
    }
}
