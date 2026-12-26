// SPDX-License-Identifier: GPL-2.0-only
using System.Globalization;

namespace AmericasLauncher.Services;

/// <summary>
/// The date a game is set to for Chrono Felon: local time, YYYY-MM-DDTHH:MM:SS (a space works for the T; the time is
/// optional). The same shape clockblocker.exe reads (Chrono Felon's crates/shared); checked here before it is passed on.
/// </summary>
public static class GameDate
{
    private static readonly string[] Formats =
    {
        "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
    };

    /// <summary>The local date, or null when the text is not one of the accepted shapes.</summary>
    public static DateTime? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTime.TryParseExact(text.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : null;
    }

    /// <summary>The canonical text clockblocker is given: YYYY-MM-DDTHH:MM:SS.</summary>
    public static string Format(DateTime date) => date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
}
