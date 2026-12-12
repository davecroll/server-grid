using System.Globalization;

namespace ServerGrid.Blazor;

/// <summary>Display formatting for cell and filter-list values.</summary>
internal static class GridFormat
{
    public static string Format(object? value, string? format)
    {
        switch (value)
        {
            case null: return string.Empty;
            case string s: return s;
            case bool b: return b ? "Yes" : "No";
            case IFormattable f when !string.IsNullOrEmpty(format): return FormatWith(f, format);
            case DateOnly d: return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case DateTime dt: return dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            case DateTimeOffset dto: return dto.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            case IFormattable f: return f.ToString(null, CultureInfo.CurrentCulture);
            default: return value.ToString() ?? string.Empty;
        }
    }

    private static string FormatWith(IFormattable value, string format)
    {
        try
        {
            return value.ToString(format, CultureInfo.CurrentCulture);
        }
        catch (FormatException)
        {
            // Schema formats are shared with the JS front end, where "D" means "plain integer" for any number;
            // .NET only accepts it for integral types. Anything else that does not apply falls back to the default.
            return format[0] is 'D' or 'd'
                ? value.ToString("0", CultureInfo.CurrentCulture)
                : value.ToString(null, CultureInfo.CurrentCulture);
        }
    }
}
