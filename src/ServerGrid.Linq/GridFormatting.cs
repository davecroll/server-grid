using System.Globalization;

namespace ServerGrid.Linq;

/// <summary>Formats values for value-list searches the same way front ends display them.</summary>
internal static class GridFormatting
{
    public static string Format(object? value, string? format) => value switch
    {
        null => "",
        DateOnly d => d.ToString(format ?? "yyyy-MM-dd", CultureInfo.CurrentCulture),
        DateTime dt => dt.ToString(format ?? "yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
        IFormattable f when format is not null => f.ToString(format, CultureInfo.CurrentCulture),
        _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? "",
    };
}
