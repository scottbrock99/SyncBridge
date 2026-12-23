using System.Globalization;

namespace SyncBridge.Core;

/// <summary>
/// Names for a run's archive folder and log: "2026-12-23_120000", then "2026-12-23_120000-2" and so on
/// when that second is already taken.
/// </summary>
public static class RunName
{
    const string TimeFormat = "yyyy-MM-dd_HHmmss";

    public static string Format(DateTime local, int number) =>
        local.ToString(TimeFormat, CultureInfo.InvariantCulture) + (number > 1 ? "-" + number.ToString(CultureInfo.InvariantCulture) : "");

    public static bool TryParse(string name, out DateTime local, out int number)
    {
        number = 1;
        int length = TimeFormat.Length;
        if (!DateTime.TryParseExact(name.Length > length ? name[..length] : name, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)) return false;
        return name.Length == length ||
               (name[length] == '-' && int.TryParse(name.AsSpan(length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out number));
    }
}
