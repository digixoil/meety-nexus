using System.Text;
using Meety.Nexus.Server.Meetings;

namespace Meety.Nexus.UnitTests;

public sealed class MeetingCalendarTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 14, 9, 30, 0, TimeSpan.FromHours(1));

    [Fact]
    public void Meeting_IsOneEntryInUtc_WithLinesThatEndInCrLf()
    {
        string file = MeetingCalendar.Meeting("Meeting with Bob", "https://meet.test/conference/abc", Start, Start.AddHours(1), "nexus.test", Start);
        string[] lines = file.Split("\r\n");
        Assert.Equal(string.Empty, lines[^1]);
        Assert.DoesNotContain('\n', string.Concat(lines));
        Assert.Equal(["BEGIN:VCALENDAR", "VERSION:2.0"], lines[..2]);
        Assert.Contains("METHOD:PUBLISH", lines);
        Assert.Contains("DTSTART:20270114T083000Z", lines);
        Assert.Contains("DTEND:20270114T093000Z", lines);
        Assert.Contains("URL:https://meet.test/conference/abc", lines);
        Assert.Matches("^UID:[0-9a-f]{32}@nexus\\.test$", lines.Single(line => line.StartsWith("UID:", StringComparison.Ordinal)));
    }

    [Fact]
    public void Texts_AreEscaped_AndLongLinesFolded()
    {
        string name = "Bob; Berg, \"Ö\" " + new string('é', 60);
        string file = MeetingCalendar.Meeting($"Meeting with {name}", "https://meet.test/conference/abc", Start, Start.AddHours(1), "nexus.test", Start);
        Assert.All(file.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        string summary = file.Replace("\r\n ", string.Empty, StringComparison.Ordinal).Split("\r\n").Single(line => line.StartsWith("SUMMARY:", StringComparison.Ordinal));
        Assert.Equal($"SUMMARY:Meeting with Bob\\; Berg\\, \"Ö\" {new string('é', 60)}", summary);
    }
}
