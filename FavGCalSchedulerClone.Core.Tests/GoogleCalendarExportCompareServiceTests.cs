using System.IO.Compression;
using System.Text;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class GoogleCalendarExportCompareServiceTests
{
    [Fact]
    public async Task LoadFromZipAsync_RejectsExpandedEntryLargerThanConfiguredLimit()
    {
        var zipPath = CreateZip(("calendar.ics", ValidCalendar("UID:1")));
        try
        {
            var service = new GoogleCalendarExportCompareService(new GoogleCalendarExportLimits(
                MaximumArchiveBytes: 1_000_000,
                MaximumArchiveEntryCount: 10,
                MaximumIcsEntryCount: 5,
                MaximumEntryExpandedBytes: 64,
                MaximumTotalExpandedBytes: 128,
                MaximumLineCharacters: 128,
                MaximumEventCount: 10));

            await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadFromZipAsync(zipPath));
        }
        finally { File.Delete(zipPath); }
    }

    [Fact]
    public async Task LoadFromZipAsync_RejectsTooManyArchiveEntriesIncludingNonIcsFiles()
    {
        var zipPath = CreateZip(("calendar.ics", ValidCalendar("UID:1")), ("padding.txt", "x"), ("extra.dat", "x"));
        try
        {
            var service = new GoogleCalendarExportCompareService(new GoogleCalendarExportLimits(
                MaximumArchiveBytes: 1_000_000,
                MaximumArchiveEntryCount: 2,
                MaximumIcsEntryCount: 5,
                MaximumEntryExpandedBytes: 100_000,
                MaximumTotalExpandedBytes: 100_000,
                MaximumLineCharacters: 10_000,
                MaximumEventCount: 10));

            await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadFromZipAsync(zipPath));
        }
        finally { File.Delete(zipPath); }
    }

    [Fact]
    public async Task LoadFromZipAsync_PreservesMultipleCalendarsFoldedLinesAndTimezone()
    {
        var first = "BEGIN:VCALENDAR\r\nX-WR-CALNAME:Work\r\nBEGIN:VEVENT\r\nUID:evt-1\r\nSUMMARY:Long sum\r\n mary\r\nDTSTART;TZID=Asia/Tokyo:20261202T090000\r\nDTEND;TZID=Asia/Tokyo:20261202T100000\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        var second = ValidCalendar("UID:evt-2\r\nSUMMARY:Second");
        var zipPath = CreateZip(("work.ics", first), ("home.ics", second));
        try
        {
            var data = await new GoogleCalendarExportCompareService().LoadFromZipAsync(zipPath);

            Assert.Equal(2, data.Events.Count);
            Assert.Equal("Work, home", data.CalendarName);
            Assert.Equal("Long summary", data.Events[0].Summary);
            Assert.Equal(TimeSpan.FromHours(9), data.Events[0].Start.Offset);
            Assert.Equal("evt-2", data.Events[1].Uid);
        }
        finally { File.Delete(zipPath); }
    }

    [Fact]
    public async Task LoadFromZipAsync_RejectsTooManyEvents()
    {
        var zipPath = CreateZip(("calendar.ics", ValidCalendar("UID:1") + ValidCalendar("UID:2")));
        try
        {
            var service = new GoogleCalendarExportCompareService(new GoogleCalendarExportLimits(
                MaximumArchiveBytes: 1_000_000,
                MaximumArchiveEntryCount: 10,
                MaximumIcsEntryCount: 5,
                MaximumEntryExpandedBytes: 100_000,
                MaximumTotalExpandedBytes: 100_000,
                MaximumLineCharacters: 10_000,
                MaximumEventCount: 1));

            await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadFromZipAsync(zipPath));
        }
        finally { File.Delete(zipPath); }
    }

    [Fact]
    public async Task LoadFromZipAsync_RejectsTotalExpandedBytesAcrossEntries()
    {
        var content = ValidCalendar("UID:1");
        var zipPath = CreateZip(("one.ics", content), ("two.ics", content));
        try
        {
            var service = new GoogleCalendarExportCompareService(new GoogleCalendarExportLimits(
                MaximumArchiveBytes: 1_000_000,
                MaximumArchiveEntryCount: 10,
                MaximumIcsEntryCount: 5,
                MaximumEntryExpandedBytes: Encoding.UTF8.GetByteCount(content) + 2,
                MaximumTotalExpandedBytes: Encoding.UTF8.GetByteCount(content) + 2,
                MaximumLineCharacters: 10_000,
                MaximumEventCount: 10));

            await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadFromZipAsync(zipPath));
        }
        finally { File.Delete(zipPath); }
    }

    [Fact]
    public async Task LoadFromZipAsync_RejectsOverlongContentLine()
    {
        var zipPath = CreateZip(("calendar.ics", ValidCalendar($"SUMMARY:{new string('x', 80)}")));
        try
        {
            var service = new GoogleCalendarExportCompareService(new GoogleCalendarExportLimits(
                MaximumArchiveBytes: 1_000_000,
                MaximumArchiveEntryCount: 10,
                MaximumIcsEntryCount: 5,
                MaximumEntryExpandedBytes: 100_000,
                MaximumTotalExpandedBytes: 100_000,
                MaximumLineCharacters: 64,
                MaximumEventCount: 10));

            await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadFromZipAsync(zipPath));
        }
        finally { File.Delete(zipPath); }
    }

    [Fact]
    public async Task LoadFromZipAsync_HonorsCancellationWhileReadingArchive()
    {
        var zipPath = CreateZip(("calendar.ics", ValidCalendar("UID:1")));
        try
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GoogleCalendarExportCompareService().LoadFromZipAsync(zipPath, cancellation.Token));
        }
        finally { File.Delete(zipPath); }
    }

    private static string CreateZip(params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"calendar-{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var item in entries)
        {
            using var stream = archive.CreateEntry(item.Name).Open();
            var bytes = Encoding.UTF8.GetBytes(item.Content);
            stream.Write(bytes);
        }
        return path;
    }

    private static string ValidCalendar(string eventContent) =>
        $"BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\n{eventContent}\r\nDTSTART:20261202T090000Z\r\nDTEND:20261202T100000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
}
