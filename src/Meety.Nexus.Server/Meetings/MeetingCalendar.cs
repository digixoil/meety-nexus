using System.Globalization;
using System.Text;

namespace Meety.Nexus.Server.Meetings;

/// <summary>A calendar file (RFC 5545) with one meeting, to add it to a calendar. It is only published: nobody
/// answers it, and Nexus keeps nothing of it.</summary>
public static class MeetingCalendar
{
    /// <param name="summary">The title in the calendar.</param>
    /// <param name="link">Where the meeting is.</param>
    /// <param name="startsAt">Planned start.</param>
    /// <param name="endsAt">Planned end.</param>
    /// <param name="host">For the unique ID of the entry.</param>
    /// <param name="now">When the file was made.</param>
    public static string Meeting(string summary, string link, DateTimeOffset startsAt, DateTimeOffset endsAt, string host, DateTimeOffset now)
    {
        StringBuilder file = new();
        foreach (string line in (string[])[
            "BEGIN:VCALENDAR",
            "VERSION:2.0",
            "PRODID:-//Meety Nexus//Meeting//EN",
            "METHOD:PUBLISH",
            "BEGIN:VEVENT",
            $"UID:{Guid.NewGuid():N}@{host}",
            $"DTSTAMP:{Time(now)}",
            $"DTSTART:{Time(startsAt)}",
            $"DTEND:{Time(endsAt)}",
            $"SUMMARY:{Escape(summary)}",
            $"LOCATION:{Escape(link)}",
            $"URL:{link}",
            $"DESCRIPTION:{Escape(link)}",
            "END:VEVENT",
            "END:VCALENDAR"])
        {
            Fold(file, line);
        }

        return file.ToString();
    }

    private static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    /// <summary>Lines of at most 75 bytes, the rest on lines that begin with a space.</summary>
    private static void Fold(StringBuilder file, string line)
    {
        int bytes = 0;
        foreach (Rune rune in line.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 75)
            {
                file.Append("\r\n ");
                bytes = 1;
            }

            file.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }

        file.Append("\r\n");
    }
}
