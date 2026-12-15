using System.Text;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using SqlSugar;

namespace PatChes.Xpt.Tests;

public sealed class LiteDbFileStorageTests
{
    [Fact]
    public async Task UniformMultiChunkFile_SupportsBatchReadCopySeekAndDisposal()
    {
        using var fixture = new LiteDbFixture();
        var payload = CreateDeterministicBytes(LiteDbFileStorage.MaxChunkSize * 5 + 12_345);
        var storageId = ObjectId.NewObjectId().ToString();

        using (var source = new MemoryStream(payload))
            fixture.Database.FileStorage.Upload(storageId, "large.xpt", source);

        // 1. Exact single-allocation TryReadAllBytes
        var allBytes = LiteDbFileStorage.TryReadAllBytes(fixture.Database, storageId);
        Assert.NotNull(allBytes);
        Assert.Equal(payload, allBytes);

        // 2. Batched async staging to disk
        var stagedPath = Path.Combine(fixture.TempDir, "staged.xpt");
        await LiteDbFileStorage.CopyToFileAsync(fixture.Database, storageId, stagedPath, FileMode.CreateNew);
        Assert.Equal(payload, await File.ReadAllBytesAsync(stagedPath));

        // 3. Sequential read with Span<byte> and position progress reporting
        var reportedPositions = new List<long>();
        using (var sequential = LiteDbFileStorage.OpenRead(fixture.Database, storageId, reportPosition: reportedPositions.Add))
        {
            Assert.Equal(payload.Length, sequential.Length);
            var actual = new byte[payload.Length];
            var total = 0;
            var chunk = new byte[19_997]; // intentionally unaligned with 261,120-byte chunks
            while (true)
            {
                var read = sequential.Read(chunk.AsSpan());
                if (read == 0)
                    break;
                Buffer.BlockCopy(chunk, 0, actual, total, read);
                total += read;
            }

            Assert.Equal(payload.Length, total);
            Assert.Equal(payload, actual);
            Assert.NotEmpty(reportedPositions);
            Assert.Equal(payload.Length, reportedPositions[^1]);
        }

        // 4. Random O(1) seeks (tail, middle, relative, start) and deterministic disposal
        var seekStream = LiteDbFileStorage.TryOpenRead(fixture.Database, storageId);
        Assert.NotNull(seekStream);
        try
        {
            // Tail 80 bytes (matches SasTransportDataSource.GetObservationCount())
            Assert.Equal(payload.Length - 80, seekStream.Seek(-80, SeekOrigin.End));
            var tail = new byte[80];
            Assert.Equal(80, seekStream.Read(tail, 0, tail.Length));
            Assert.Equal(payload[^80..], tail);

            // Middle chunk boundary straddling chunks 2 and 3
            var crossOffset = LiteDbFileStorage.MaxChunkSize * 3 - 512;
            Assert.Equal(crossOffset, seekStream.Seek(crossOffset, SeekOrigin.Begin));
            var cross = new byte[1024];
            Assert.Equal(1024, seekStream.Read(cross, 0, cross.Length));
            Assert.Equal(payload[crossOffset..(crossOffset + 1024)], cross);

            // Relative seek backward
            Assert.Equal(crossOffset, seekStream.Seek(-1024, SeekOrigin.Current));
            var reread = new byte[128];
            Assert.Equal(128, seekStream.Read(reread, 0, reread.Length));
            Assert.Equal(payload[crossOffset..(crossOffset + 128)], reread);

            // Back to start
            seekStream.Position = 0;
            var head = new byte[64];
            Assert.Equal(64, seekStream.Read(head, 0, head.Length));
            Assert.Equal(payload[..64], head);
        }
        finally
        {
            seekStream.Dispose();
        }

        Assert.False(seekStream.CanRead);
        Assert.False(seekStream.CanSeek);
        Assert.Throws<ObjectDisposedException>(() => _ = seekStream.Length);
        Assert.Throws<ObjectDisposedException>(() => _ = seekStream.Position);
        Assert.Throws<ObjectDisposedException>(() => seekStream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<ObjectDisposedException>(() => seekStream.Read(new byte[16], 0, 16));
    }

    [Fact]
    public void NonUniformFlushedFile_HandlesExactReadAndMiddleSeekFallback()
    {
        using var fixture = new LiteDbFixture();

        // Case A: Multiple short flushes where chunkCount > ceil(length / MaxChunkSize)
        var shortSizes = new[] { 50_000, 120_000, 80_000, 10_000 };
        var shortPayload = CreateDeterministicBytes(shortSizes.Sum());
        var shortId = ObjectId.NewObjectId().ToString();
        WriteFlushedChunks(fixture.Database, shortId, "short.bin", shortPayload, shortSizes);

        Assert.Equal(shortPayload, LiteDbFileStorage.TryReadAllBytes(fixture.Database, shortId));
        VerifyRandomAndSequentialReads(fixture.Database, shortId, shortPayload, [0, 49_990, 169_995, shortPayload.Length - 64]);

        // Case B: Adversarial non-uniform file where chunkCount == ceil(length / MaxChunkSize):
        // chunk 0 is short by 1000 bytes, chunk 1 is full, chunk 2 absorbs the 1000 bytes.
        // Jumping directly to middle chunk 1 first must detect non-uniformity via the last chunk check.
        var adversarialSizes = new[] { LiteDbFileStorage.MaxChunkSize - 1_000, LiteDbFileStorage.MaxChunkSize, 2_000 };
        var adversarialPayload = CreateDeterministicBytes(adversarialSizes.Sum());
        var adversarialId = ObjectId.NewObjectId().ToString();
        WriteFlushedChunks(fixture.Database, adversarialId, "adversarial.bin", adversarialPayload, adversarialSizes);

        var chunkLengths = fixture.Database.GetCollection("_chunks")
            .Find(Query.Between(
                "_id",
                new BsonDocument { ["f"] = adversarialId, ["n"] = 0 },
                new BsonDocument { ["f"] = adversarialId, ["n"] = 10 }))
            .Select(doc => doc["data"].AsBinary.Length)
            .ToArray();
        Assert.Equal(adversarialSizes, chunkLengths);

        using (var middleFirstStream = LiteDbFileStorage.OpenRead(fixture.Database, adversarialId))
        {
            var middleOffset = LiteDbFileStorage.MaxChunkSize + 500;
            middleFirstStream.Seek(middleOffset, SeekOrigin.Begin);
            var actual = new byte[4_096];
            Assert.Equal(actual.Length, middleFirstStream.Read(actual, 0, actual.Length));
            Assert.Equal(adversarialPayload[middleOffset..(middleOffset + actual.Length)], actual);
        }

        Assert.Equal(adversarialPayload, LiteDbFileStorage.TryReadAllBytes(fixture.Database, adversarialId));
    }

    [Fact]
    public async Task EmptyMissingAndCancelledOperations_BehaveCleanlyWithoutLeftoverFiles()
    {
        using var fixture = new LiteDbFixture();

        // Missing file
        var missingId = ObjectId.NewObjectId().ToString();
        var missingDest = Path.Combine(fixture.TempDir, "missing.bin");
        Assert.Null(LiteDbFileStorage.TryOpenRead(fixture.Database, missingId));
        Assert.Null(LiteDbFileStorage.TryReadAllBytes(fixture.Database, missingId));
        Assert.Throws<FileNotFoundException>(() => LiteDbFileStorage.OpenRead(fixture.Database, missingId));
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            LiteDbFileStorage.CopyToFileAsync(fixture.Database, missingId, missingDest));
        Assert.False(File.Exists(missingDest));

        // Empty (0-byte) file
        var emptyId = ObjectId.NewObjectId().ToString();
        using (var emptySource = new MemoryStream([]))
            fixture.Database.FileStorage.Upload(emptyId, "empty.bin", emptySource);

        var emptyBytes = LiteDbFileStorage.TryReadAllBytes(fixture.Database, emptyId);
        Assert.NotNull(emptyBytes);
        Assert.Empty(emptyBytes);

        using (var emptyStream = LiteDbFileStorage.OpenRead(fixture.Database, emptyId))
        {
            Assert.Equal(0, emptyStream.Length);
            Assert.Equal(0, emptyStream.Read(new byte[8], 0, 8));
        }

        var emptyDest = Path.Combine(fixture.TempDir, "empty.bin");
        await LiteDbFileStorage.CopyToFileAsync(fixture.Database, emptyId, emptyDest);
        Assert.True(File.Exists(emptyDest));
        Assert.Empty(await File.ReadAllBytesAsync(emptyDest));

        // Pre-cancelled copy cleans up and throws OperationCanceledException
        var largeId = ObjectId.NewObjectId().ToString();
        using (var largeSource = new MemoryStream(CreateDeterministicBytes(LiteDbFileStorage.MaxChunkSize * 2)))
            fixture.Database.FileStorage.Upload(largeId, "cancel.bin", largeSource);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledDest = Path.Combine(fixture.TempDir, "cancelled.bin");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LiteDbFileStorage.CopyToFileAsync(fixture.Database, largeId, cancelledDest, FileMode.CreateNew, cts.Token));
        Assert.False(File.Exists(cancelledDest));
    }

    [Fact]
    public async Task MultiChunkXptPreview_ReadsRandomMiddleAndTailPagesFromLiteDb()
    {
        using var fixture = new LiteDbFixture();
        const int rowCount = 12_000; // 12,000 * 64 bytes = ~768 KB (>3 LiteDB chunks)
        var xptBytes = CreateMultiChunkXpt(rowCount);
        Assert.True(xptBytes.Length > LiteDbFileStorage.MaxChunkSize * 2);

        var storageId = ObjectId.NewObjectId();
        using (var stream = new MemoryStream(xptBytes))
            fixture.Database.FileStorage.Upload(storageId.ToString(), "lb.xpt", stream);

        var projectFile = new ProjectFile
        {
            Id = ObjectId.NewObjectId(),
            ProjectId = 1,
            FileType = ProjectFileType.Sdtm,
            FileName = "lb.xpt",
            Size = xptBytes.Length,
            StorageId = storageId
        };

        using var sqlSugar = new SqlSugarScope(new ConnectionConfig
        {
            ConnectionString = $"Data Source={Path.Combine(fixture.TempDir, "dummy.db")}",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = true
        });
        IXptPreviewReader reader = new SdtmXptImportService(fixture.Database, sqlSugar);

        var preview = await reader.OpenPreviewAsync(projectFile, CancellationToken.None);
        Assert.NotNull(preview);
        Assert.Equal(rowCount, preview.Count);
        Assert.Equal(["USUBJID", "LBTEST"], preview.Columns);

        var middleRows = await preview.ReadPageAsync(6_000, 3, null, CancellationToken.None);
        Assert.Equal(3, middleRows.Length);
        Assert.Equal("SUBJ-006000", middleRows[0][0]);
        Assert.Equal("TEST-006000", middleRows[0][1]);
        Assert.Equal("SUBJ-006002", middleRows[2][0]);

        var tailRows = await preview.ReadPageAsync(rowCount - 2, 2, null, CancellationToken.None);
        Assert.Equal(2, tailRows.Length);
        Assert.Equal($"SUBJ-{rowCount - 2:D6}", tailRows[0][0]);
        Assert.Equal($"SUBJ-{rowCount - 1:D6}", tailRows[1][0]);
    }

    private static void VerifyRandomAndSequentialReads(
        ILiteDatabase database,
        string storageId,
        byte[] expected,
        int[] probeOffsets)
    {
        using var stream = LiteDbFileStorage.OpenRead(database, storageId);
        foreach (var offset in probeOffsets)
        {
            var len = Math.Min(64, expected.Length - offset);
            stream.Seek(offset, SeekOrigin.Begin);
            var actual = new byte[len];
            Assert.Equal(len, stream.Read(actual, 0, len));
            Assert.Equal(expected[offset..(offset + len)], actual);
        }

        stream.Seek(0, SeekOrigin.Begin);
        var full = new byte[expected.Length];
        var read = 0;
        while (read < full.Length)
        {
            var n = stream.Read(full, read, Math.Min(16_384, full.Length - read));
            if (n == 0)
                break;
            read += n;
        }

        Assert.Equal(expected.Length, read);
        Assert.Equal(expected, full);
    }

    private static void WriteFlushedChunks(
        ILiteDatabase database,
        string storageId,
        string fileName,
        byte[] payload,
        int[] chunkSizes)
    {
        using var writeStream = database.FileStorage.OpenWrite(storageId, fileName);
        var offset = 0;
        foreach (var size in chunkSizes)
        {
            writeStream.Write(payload, offset, size);
            writeStream.Flush();
            offset += size;
        }
    }

    private static byte[] CreateDeterministicBytes(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
            data[i] = (byte)((i * 31 + (i >> 8) * 17 + 7) & 0xFF);
        return data;
    }

    private static byte[] CreateMultiChunkXpt(int rowCount)
    {
        using var stream = new MemoryStream();

        void WriteCard(string text)
        {
            var card = new byte[80];
            Array.Fill(card, (byte)' ');
            var encoded = Encoding.ASCII.GetBytes(text);
            Array.Copy(encoded, card, Math.Min(encoded.Length, 80));
            stream.Write(card, 0, 80);
        }

        WriteCard("HEADER RECORD*******LIBRARY HEADER RECORD!!!!!!!000000000000000000000000000000");
        WriteCard("SAS     SAS     SASLIB  9.4     WIN     01JAN25:00:00:0001JAN25:00:00:00");
        WriteCard("01JAN25:00:00:00");
        WriteCard("HEADER RECORD*******MEMBER  HEADER RECORD!!!!!!!000000000000000001600000000140");
        WriteCard("HEADER RECORD*******DSCRPTR HEADER RECORD!!!!!!!000000000000000000000000000000");
        WriteCard("SAS     LB      SASDATA 9.4     WIN     01JAN25:00:00:0001JAN25:00:00:00");
        WriteCard("01JAN25:00:00:00                        LB");
        WriteCard("HEADER RECORD*******NAMESTR HEADER RECORD!!!!!!!000000000200000000000000000000");

        var namestr = new byte[320]; // 2 variables * 140 bytes = 280 -> padded to 320 (multiple of 80)
        Array.Fill(namestr, (byte)' ');
        WriteNamestr(namestr, 0, "USUBJID", "Unique Subject Identifier", 32, 1, 0);
        WriteNamestr(namestr, 140, "LBTEST", "Lab Test Name", 32, 2, 32);
        stream.Write(namestr, 0, namestr.Length);

        WriteCard("HEADER RECORD*******OBS     HEADER RECORD!!!!!!!000000000000000000000000000000");

        var obsLength = rowCount * 64;
        var paddedLength = ((obsLength + 79) / 80) * 80;
        var obs = new byte[paddedLength];
        Array.Fill(obs, (byte)' ');
        for (var i = 0; i < rowCount; i++)
        {
            var rowOffset = i * 64;
            var subj = Encoding.ASCII.GetBytes($"SUBJ-{i:D6}");
            var test = Encoding.ASCII.GetBytes($"TEST-{i:D6}");
            Buffer.BlockCopy(subj, 0, obs, rowOffset, subj.Length);
            Buffer.BlockCopy(test, 0, obs, rowOffset + 32, test.Length);
        }

        stream.Write(obs, 0, obs.Length);
        return stream.ToArray();
    }

    private static void WriteNamestr(
        byte[] buffer,
        int offset,
        string name,
        string label,
        short length,
        short varNum,
        int npos)
    {
        WriteInt16Be(buffer, offset + 0, 2); // char
        WriteInt16Be(buffer, offset + 2, 0);
        WriteInt16Be(buffer, offset + 4, length);
        WriteInt16Be(buffer, offset + 6, varNum);
        WriteAscii(buffer, offset + 8, name, 8);
        WriteAscii(buffer, offset + 16, label, 40);
        WriteAscii(buffer, offset + 56, string.Empty, 8);
        WriteInt16Be(buffer, offset + 64, 0);
        WriteInt16Be(buffer, offset + 66, 0);
        WriteInt16Be(buffer, offset + 68, 0);
        WriteInt16Be(buffer, offset + 70, 0);
        WriteInt32Be(buffer, offset + 84, npos);
    }

    private static void WriteInt16Be(byte[] buffer, int offset, short value)
    {
        buffer[offset] = (byte)(value >> 8);
        buffer[offset + 1] = (byte)value;
    }

    private static void WriteInt32Be(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static void WriteAscii(byte[] buffer, int offset, string value, int width)
    {
        for (var i = 0; i < width; i++)
            buffer[offset + i] = (byte)' ';
        var bytes = Encoding.ASCII.GetBytes(value);
        Buffer.BlockCopy(bytes, 0, buffer, offset, Math.Min(bytes.Length, width));
    }

    private sealed class LiteDbFixture : IDisposable
    {
        public string TempDir { get; } = Directory.CreateTempSubdirectory("patches-litedb-tests-").FullName;
        public LiteDatabase Database { get; }

        public LiteDbFixture()
        {
            var dbPath = Path.Combine(TempDir, "files.db");
            Database = new LiteDatabase($"Filename={dbPath};Connection=direct");
        }

        public void Dispose()
        {
            Database.Dispose();
            try
            {
                Directory.Delete(TempDir, recursive: true);
            }
            catch
            {
                // Ignore transient file handle cleanup issues in temp directory.
            }
        }
    }
}
