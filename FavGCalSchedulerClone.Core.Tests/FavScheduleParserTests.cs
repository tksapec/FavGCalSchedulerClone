using System.Text;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Tests;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class FavScheduleParserTests
{
    [Fact]
    public async Task ParseAsync_RejectsMalformedRecordAndKeepsValidNeighbors()
    {
        using var directory = new TestTempDirectory("fav-schedule-parser");
        var first = WriteRecord("first valid");
        var malformed = WriteRecord("bad location");
        var last = WriteRecord("last valid");
        BitConverter.GetBytes(32769).CopyTo(malformed.Bytes, malformed.RecordStart + 38 + "bad location".Length * 2 + 2);
        var path = Path.Combine(directory.RootPath, "mixed.favcal");
        await File.WriteAllBytesAsync(path, Compose(first, malformed, last));

        var result = await new FavScheduleParser().ParseAsync(path, "calendar-key");

        Assert.Equal(1, result.RejectedRecordCount);
        Assert.Equal(["first valid", "last valid"], result.Events.Select(item => item.Event.Title));
        Assert.All(result.Events, item => Assert.Equal("calendar-key", item.Event.CalendarId));
        Assert.Equal(64, result.ContentSha256.Length);
    }

    [Fact]
    public async Task ParseAsync_DoesNotReadGoogleIdAcrossRecordBoundary()
    {
        using var directory = new TestTempDirectory("fav-schedule-id-boundary");
        var broken = WriteRecord("broken id");
        var second = WriteRecord("second valid");
        var third = WriteRecord("third valid");
        var idLengthOffset = broken.RecordStart + 34
            + StringPayloadLength("broken id")
            + StringPayloadLength("room")
            + StringPayloadLength("description")
            + sizeof(int);
        BitConverter.GetBytes(70).CopyTo(broken.Bytes, idLengthOffset);
        var path = Path.Combine(directory.RootPath, "id-boundary.favcal");
        await File.WriteAllBytesAsync(path, Compose(broken, second, third));

        var result = await new FavScheduleParser().ParseAsync(path, "calendar-key");

        Assert.Equal(1, result.RejectedRecordCount);
        Assert.Equal(["second valid", "third valid"], result.Events.Select(item => item.Event.Title));
        Assert.All(result.Events, item => Assert.Equal("legacy-event-id-123", item.Event.GoogleEventId));
    }

    [Fact]
    public async Task ParseAsync_ClassifiesMissingNativeTodoMetadataSeparatelyFromMalformedRecords()
    {
        using var directory = new TestTempDirectory("fav-schedule-todo-tail");
        var todo = WriteRecord("native todo", kind: 0x06);
        var path = Path.Combine(directory.RootPath, "todo.favcal");
        await File.WriteAllBytesAsync(path, todo.Bytes);

        var result = await new FavScheduleParser().ParseAsync(path, "calendar-key");

        Assert.Equal(0, result.RejectedRecordCount);
        var parsed = Assert.Single(result.Events);
        Assert.True(parsed.IsNativeTodo);
        Assert.True(parsed.MissingTodoMetadata);
        Assert.False(parsed.Event.IsTodoLike);
    }

    [Fact]
    public async Task ParseAsync_PreservesNativeTodoWithMetadataAndNoOptionalGoogleId()
    {
        using var directory = new TestTempDirectory("fav-schedule-legacy-todo");
        var todo = WriteRecord("native todo", kind: 0x06, includeGoogleId: false, todoProgress: 40, todoPriority: 2);
        var path = Path.Combine(directory.RootPath, "todo-no-google-id.favcal");
        await File.WriteAllBytesAsync(path, todo.Bytes);

        var result = await new FavScheduleParser().ParseAsync(path, "calendar-key");

        Assert.Equal(0, result.RejectedRecordCount);
        var parsed = Assert.Single(result.Events);
        Assert.False(parsed.MissingTodoMetadata);
        Assert.True(parsed.Event.IsTodoLike);
        Assert.Null(parsed.Event.GoogleEventId);
        Assert.Equal("C", parsed.Event.TodoPriority);
        Assert.Equal(40, parsed.Event.TodoProgress);
    }

    [Fact]
    public async Task ParseAsync_AcceptsValidFavScheduleFileWithZeroCandidateEvents()
    {
        using var directory = new TestTempDirectory("fav-schedule-empty");
        var path = Path.Combine(directory.RootPath, "empty.favcal");
        await File.WriteAllBytesAsync(path, WriteHeaderOnly());

        var result = await new FavScheduleParser().ParseAsync(path, "calendar-key");

        Assert.Empty(result.Events);
        Assert.Equal(0, result.RejectedRecordCount);
    }

    [Fact]
    public async Task Parse_UsesHeaderRecordsAndHashFromOneReadSnapshot()
    {
        using var directory = new TestTempDirectory("fav-schedule-snapshot");
        var path = Path.Combine(directory.RootPath, "snapshot.favcal");
        var original = WriteRecord("confirmed title").Bytes;
        var changed = WriteRecord("later title").Bytes;
        await File.WriteAllBytesAsync(path, original);

        var parser = new FavScheduleParser();
        var snapshot = await parser.ReadSnapshotAsync(path);
        await File.WriteAllBytesAsync(path, changed);
        var parsed = parser.Parse(snapshot, "calendar-key");

        Assert.Contains("Calendar", snapshot.HeaderStrings);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)), snapshot.ContentSha256);
        Assert.Equal(snapshot.ContentSha256, parsed.ContentSha256);
        Assert.Equal("confirmed title", Assert.Single(parsed.Events).Event.Title);
    }

    [Fact]
    public async Task ReadSnapshotAsync_HonorsCancellation()
    {
        using var directory = new TestTempDirectory("fav-schedule-cancel");
        var path = Path.Combine(directory.RootPath, "cancel.favcal");
        await File.WriteAllBytesAsync(path, WriteHeaderOnly());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FavScheduleParser().ReadSnapshotAsync(path, cancellation.Token));
    }

    private static (byte[] Bytes, int RecordStart) WriteRecord(
        string title,
        byte kind = 0x01,
        bool includeGoogleId = true,
        int? todoProgress = null,
        short todoPriority = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write(Encoding.Unicode.GetBytes("FavSchedule"));
        writer.Write(new byte[32]);
        WriteHeaderString(writer, "Calendar");
        writer.Write(new byte[32]);
        var recordStart = checked((int)stream.Position);
        writer.Write(new byte[] { 0x08, 0x00, kind, 0x00 });
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(0);
        writer.Write(new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds());
        writer.Write(new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds());
        writer.Write(60);
        writer.Write((ushort)(5 << 8));
        WriteFavString(writer, title);
        WriteFavString(writer, "room");
        WriteFavString(writer, "description");
        if (includeGoogleId)
        {
            writer.Write(0);
            WriteGoogleId(writer, "legacy-event-id-123");
        }
        if (todoProgress.HasValue)
        {
            writer.Write(todoProgress.Value);
            writer.Write(todoPriority);
        }
        return (stream.ToArray(), recordStart);
    }

    private static byte[] WriteHeaderOnly()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write(Encoding.Unicode.GetBytes("FavSchedule"));
        writer.Write(new byte[64]);
        return stream.ToArray();
    }

    private static byte[] Compose(params (byte[] Bytes, int RecordStart)[] records)
    {
        using var stream = new MemoryStream();
        foreach (var record in records) stream.Write(record.Bytes);
        return stream.ToArray();
    }

    private static int StringPayloadLength(string value) => sizeof(int) + value.Length * sizeof(char) + sizeof(ushort);
    private static void WriteHeaderString(BinaryWriter writer, string value)
    {
        writer.Write(Encoding.Unicode.GetBytes(value));
        writer.Write((ushort)0);
    }
    private static void WriteFavString(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        writer.Write(Encoding.Unicode.GetBytes(value));
        writer.Write((ushort)0);
    }
    private static void WriteGoogleId(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        writer.Write(Encoding.Unicode.GetBytes(value));
    }
}
