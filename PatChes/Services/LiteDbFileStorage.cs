using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;

namespace PatChes.Services;

/// <summary>
/// High-throughput, bounded-memory helpers for reading large files from LiteDB <c>FileStorage</c>.
/// Avoids <see cref="LiteFileStream{TFileId}"/>'s O(N) linear chunk scan on <see cref="Stream.Seek"/>,
/// batches sequential <c>_chunks</c> B-tree range scans while releasing database cursors immediately
/// between batches, and eliminates LOH double-allocations when reading or staging large files.
/// </summary>
internal static class LiteDbFileStorage
{
    internal const int MaxChunkSize = LiteFileStream<string>.MAX_CHUNK_SIZE; // 261,120 bytes (~255 KB)
    private const int CopyBatchChunkCount = 8; // ~2 MB per B-tree range scan

    internal static Stream? TryOpenRead(
        ILiteDatabase database,
        string storageId,
        CancellationToken cancellationToken = default,
        Action<long>? reportPosition = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        cancellationToken.ThrowIfCancellationRequested();

        var fileInfo = database.FileStorage.FindById(storageId);
        if (fileInfo is null)
            return null;

        return new LiteDbSeekableReadStream(database, storageId, fileInfo, cancellationToken, reportPosition);
    }

    internal static Stream OpenRead(
        ILiteDatabase database,
        string storageId,
        CancellationToken cancellationToken = default,
        Action<long>? reportPosition = null) =>
        TryOpenRead(database, storageId, cancellationToken, reportPosition)
        ?? throw new FileNotFoundException($"Stored LiteDB file '{storageId}' was not found.", storageId);

    internal static byte[]? TryReadAllBytes(
        ILiteDatabase database,
        string storageId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        cancellationToken.ThrowIfCancellationRequested();

        var fileInfo = database.FileStorage.FindById(storageId);
        if (fileInfo is null)
            return null;

        if (fileInfo.Length == 0)
            return [];

        if (fileInfo.Length > Array.MaxLength)
            throw new IOException($"Stored file '{fileInfo.Filename}' ({fileInfo.Length:N0} bytes) exceeds maximum byte array length.");

        var result = new byte[checked((int)fileInfo.Length)];
        var chunks = database.GetCollection("_chunks");
        var fileId = new BsonValue(storageId);
        var totalChunks = Math.Max(fileInfo.Chunks, 0);
        var offset = 0;

        for (var start = 0; start < totalChunks && offset < result.Length; start += CopyBatchChunkCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var end = Math.Min(start + CopyBatchChunkCount - 1, totalChunks - 1);
            var batch = FetchChunkBatch(chunks, fileId, start, end, cancellationToken);
            foreach (var (_, data) in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var toCopy = Math.Min(data.Length, result.Length - offset);
                if (toCopy <= 0)
                    break;
                Buffer.BlockCopy(data, 0, result, offset, toCopy);
                offset += toCopy;
            }
        }

        if (offset < result.Length)
        {
            // Fallback in case _files.chunks metadata is stale/zero while chunk documents exist.
            using var fallback = new LiteDbSeekableReadStream(database, storageId, fileInfo, cancellationToken, reportPosition: null);
            fallback.Position = offset;
            while (offset < result.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = fallback.Read(result, offset, result.Length - offset);
                if (read == 0)
                    break;
                offset += read;
            }
        }

        return offset == result.Length ? result : result[..offset];
    }

    internal static async Task CopyToFileAsync(
        ILiteDatabase database,
        string storageId,
        string destinationPath,
        FileMode fileMode = FileMode.CreateNew,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        cancellationToken.ThrowIfCancellationRequested();

        var fileInfo = database.FileStorage.FindById(storageId)
            ?? throw new FileNotFoundException($"Stored LiteDB file '{storageId}' was not found.", storageId);

        var fileOptions = new FileStreamOptions
        {
            Mode = fileMode,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = MaxChunkSize,
            PreallocationSize = Math.Max(0, fileInfo.Length),
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };

        var succeeded = false;
        try
        {
            await using var output = new FileStream(destinationPath, fileOptions);
            if (fileInfo.Length == 0)
            {
                succeeded = true;
                return;
            }

            var chunks = database.GetCollection("_chunks");
            var fileId = new BsonValue(storageId);
            var totalChunks = Math.Max(fileInfo.Chunks, 0);
            long written = 0;

            for (var start = 0; start < totalChunks && written < fileInfo.Length; start += CopyBatchChunkCount)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var end = Math.Min(start + CopyBatchChunkCount - 1, totalChunks - 1);
                // Fetch a small batch and immediately dispose the LiteDB cursor before awaiting disk I/O.
                var batch = FetchChunkBatch(chunks, fileId, start, end, cancellationToken);
                foreach (var (_, data) in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var toWrite = (int)Math.Min(data.Length, fileInfo.Length - written);
                    if (toWrite <= 0)
                        break;
                    await output.WriteAsync(data.AsMemory(0, toWrite), cancellationToken).ConfigureAwait(false);
                    written += toWrite;
                }
            }

            if (written < fileInfo.Length)
            {
                using var fallback = new LiteDbSeekableReadStream(database, storageId, fileInfo, cancellationToken, reportPosition: null);
                fallback.Position = written;
                var buffer = new byte[81920];
                while (written < fileInfo.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = fallback.Read(buffer, 0, (int)Math.Min(buffer.Length, fileInfo.Length - written));
                    if (read == 0)
                        break;
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    written += read;
                }
            }

            succeeded = true;
        }
        finally
        {
            if (!succeeded)
            {
                try
                {
                    if (File.Exists(destinationPath))
                        File.Delete(destinationPath);
                }
                catch
                {
                    // Best-effort cleanup of partially staged file on cancellation or error.
                }
            }
        }
    }

    private static List<(int Index, byte[] Data)> FetchChunkBatch(
        ILiteCollection<BsonDocument> chunks,
        BsonValue fileId,
        int startIndex,
        int endIndex,
        CancellationToken cancellationToken)
    {
        var list = new List<(int Index, byte[] Data)>(Math.Max(1, endIndex - startIndex + 1));
        if (startIndex == endIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var doc = chunks.FindById(new BsonDocument { ["f"] = fileId, ["n"] = startIndex });
            if (doc is not null && doc["data"].AsBinary is { } singleData)
                list.Add((startIndex, singleData));
            return list;
        }

        // B-tree range scan on primary key _id = { f, n }; enumerator is disposed immediately after this batch.
        var startKey = new BsonDocument { ["f"] = fileId, ["n"] = startIndex };
        var endKey = new BsonDocument { ["f"] = fileId, ["n"] = endIndex };
        foreach (var doc in chunks.Find(Query.Between("_id", startKey, endKey)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (doc["data"].AsBinary is not { } data)
                continue;
            var index = doc["_id"].IsDocument && doc["_id"].AsDocument.TryGetValue("n", out var nValue)
                ? nValue.AsInt32
                : startIndex + list.Count;
            list.Add((index, data));
        }

        return list;
    }

    /// <summary>
    /// Readable, seekable stream over LiteDB <c>_chunks</c> with O(1) seek for uniform chunks,
    /// adaptive small-batch range prefetching for sequential scans, bounded LRU chunk caching,
    /// and deterministic memory release on <see cref="Dispose(bool)"/>.
    /// </summary>
    private sealed class LiteDbSeekableReadStream : Stream
    {
        private const int MaxCachedChunks = 8; // ~2 MB upper bound per open stream
        private const int SequentialPrefetchCount = 4; // ~1 MB per range query during sequential scan

        private readonly ILiteCollection<BsonDocument> _chunks;
        private readonly BsonValue _fileId;
        private readonly long _length;
        private readonly int _chunkCount;
        private readonly CancellationToken _cancellationToken;
        private readonly Action<long>? _reportPosition;

        private readonly Dictionary<int, CacheEntry> _cache = new(MaxCachedChunks);
        private Dictionary<int, int>? _nonUniformChunkLengths;
        private bool _uniformChunks;
        private bool _uniformVerified;
        private int _verifiedUniformPrefix;
        private long _cacheClock;
        private long _position;
        private int _lastRequestedChunkIndex = -1;
        private bool _sequentialForward;
        private bool _disposed;

        public LiteDbSeekableReadStream(
            ILiteDatabase database,
            string storageId,
            LiteFileInfo<string> fileInfo,
            CancellationToken cancellationToken,
            Action<long>? reportPosition)
        {
            _chunks = database.GetCollection("_chunks");
            _fileId = new BsonValue(storageId);
            _length = Math.Max(0, fileInfo.Length);
            _chunkCount = Math.Max(0, fileInfo.Chunks);
            _cancellationToken = cancellationToken;
            _reportPosition = reportPosition;
            _uniformChunks = _length == 0 ||
                (_chunkCount > 0 &&
                 (long)(_chunkCount - 1) * MaxChunkSize < _length &&
                 _length <= (long)_chunkCount * MaxChunkSize);
            _uniformVerified = _length == 0 || _chunkCount <= 1;
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _length;
            }
        }

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _position;
            }
            set => Seek(value, SeekOrigin.Begin);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0)
                throw new ArgumentOutOfRangeException(nameof(offset), "Seek position cannot be negative.");

            if (target != _position)
                _sequentialForward = false;

            _position = Math.Min(target, _length);
            return _position;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (buffer.Length - offset < count)
                throw new ArgumentException("Offset and count exceed buffer bounds.");

            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _cancellationToken.ThrowIfCancellationRequested();

            if (buffer.IsEmpty || _position >= _length)
                return 0;

            var totalRead = 0;
            while (totalRead < buffer.Length && _position < _length)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (!TryResolveChunkAtPosition(_position, out var chunkData, out var offsetInChunk))
                    break;

                var available = chunkData.Length - offsetInChunk;
                if (available <= 0)
                    break;

                var toCopy = Math.Min(buffer.Length - totalRead, available);
                chunkData.AsSpan(offsetInChunk, toCopy).CopyTo(buffer.Slice(totalRead, toCopy));
                totalRead += toCopy;
                _position += toCopy;
            }

            if (totalRead > 0)
                _reportPosition?.Invoke(_position);

            return totalRead;
        }

        private bool TryResolveChunkAtPosition(long position, out byte[] chunkData, out int offsetInChunk)
        {
            if (_uniformChunks)
            {
                var chunkIndex = checked((int)(position / MaxChunkSize));
                offsetInChunk = (int)(position % MaxChunkSize);

                // If jumping into a middle chunk before confirming prior chunks, verify via the last chunk's length:
                // since every LiteDB chunk is <= MaxChunkSize and chunks sum to _length, the last chunk matching
                // expectedLastLength proves all earlier chunks are exactly MaxChunkSize.
                if (!_uniformVerified && chunkIndex > _verifiedUniformPrefix && chunkIndex < _chunkCount - 1)
                {
                    var lastIndex = _chunkCount - 1;
                    var lastData = GetChunk(lastIndex);
                    var expectedLastLength = (int)(_length - (long)lastIndex * MaxChunkSize);
                    if (lastData is null || lastData.Length != expectedLastLength)
                    {
                        _uniformChunks = false;
                        if (lastData is not null)
                            _nonUniformChunkLengths = new Dictionary<int, int> { [lastIndex] = lastData.Length };
                        return TryResolveNonUniformChunk(position, out chunkData, out offsetInChunk);
                    }

                    _uniformVerified = true;
                }

                var data = GetChunk(chunkIndex);
                if (data is null)
                {
                    chunkData = [];
                    offsetInChunk = 0;
                    return false;
                }

                var expectedLength = chunkIndex < _chunkCount - 1
                    ? MaxChunkSize
                    : (int)(_length - (long)(_chunkCount - 1) * MaxChunkSize);

                if (data.Length == expectedLength)
                {
                    if (chunkIndex == _chunkCount - 1)
                        _uniformVerified = true;
                    else if (chunkIndex == _verifiedUniformPrefix)
                        _verifiedUniformPrefix = chunkIndex + 1;

                    chunkData = data;
                    return true;
                }

                // File was written with non-uniform Flush() chunk sizes; fall back to exact cumulative lengths.
                _uniformChunks = false;
                _nonUniformChunkLengths = new Dictionary<int, int> { [chunkIndex] = data.Length };
            }

            return TryResolveNonUniformChunk(position, out chunkData, out offsetInChunk);
        }

        private bool TryResolveNonUniformChunk(long position, out byte[] chunkData, out int offsetInChunk)
        {
            _nonUniformChunkLengths ??= new Dictionary<int, int>();
            long cumulative = 0;
            for (var index = 0; ; index++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (!_nonUniformChunkLengths.TryGetValue(index, out var chunkLength))
                {
                    var loaded = GetChunk(index);
                    if (loaded is null)
                    {
                        chunkData = [];
                        offsetInChunk = 0;
                        return false;
                    }

                    chunkLength = loaded.Length;
                    _nonUniformChunkLengths[index] = chunkLength;
                    if (position < cumulative + chunkLength)
                    {
                        chunkData = loaded;
                        offsetInChunk = (int)(position - cumulative);
                        return true;
                    }
                }
                else if (position < cumulative + chunkLength)
                {
                    var loaded = GetChunk(index);
                    if (loaded is null)
                    {
                        chunkData = [];
                        offsetInChunk = 0;
                        return false;
                    }

                    chunkData = loaded;
                    offsetInChunk = (int)(position - cumulative);
                    return true;
                }

                cumulative += chunkLength;
                if (cumulative >= _length)
                {
                    chunkData = [];
                    offsetInChunk = 0;
                    return false;
                }
            }
        }

        private byte[]? GetChunk(int chunkIndex)
        {
            if (_cache.TryGetValue(chunkIndex, out var entry))
            {
                entry.LastUsed = ++_cacheClock;
                UpdateSequentialState(chunkIndex);
                return entry.Data;
            }

            var isContinuingSequential = _lastRequestedChunkIndex >= 0 && chunkIndex == _lastRequestedChunkIndex + 1;
            var fetchCount = _uniformChunks && (_sequentialForward || isContinuingSequential) && _chunkCount > 0
                ? Math.Min(SequentialPrefetchCount, Math.Max(1, _chunkCount - chunkIndex))
                : 1;

            var batch = FetchChunkBatch(_chunks, _fileId, chunkIndex, chunkIndex + fetchCount - 1, _cancellationToken);
            byte[]? requested = null;
            foreach (var (index, data) in batch)
            {
                CacheChunk(index, data);
                if (index == chunkIndex)
                    requested = data;
            }

            UpdateSequentialState(chunkIndex);
            return requested;
        }

        private void UpdateSequentialState(int chunkIndex)
        {
            if (chunkIndex == _lastRequestedChunkIndex)
                return;
            _sequentialForward = _lastRequestedChunkIndex >= 0 && chunkIndex == _lastRequestedChunkIndex + 1;
            _lastRequestedChunkIndex = chunkIndex;
        }

        private void CacheChunk(int chunkIndex, byte[] data)
        {
            if (_cache.TryGetValue(chunkIndex, out var existing))
            {
                existing.Data = data;
                existing.LastUsed = ++_cacheClock;
                return;
            }

            if (_cache.Count >= MaxCachedChunks)
            {
                var oldestKey = -1;
                var oldestClock = long.MaxValue;
                foreach (var pair in _cache)
                {
                    if (pair.Value.LastUsed < oldestClock)
                    {
                        oldestClock = pair.Value.LastUsed;
                        oldestKey = pair.Key;
                    }
                }

                if (oldestKey >= 0)
                    _cache.Remove(oldestKey);
            }

            _cache[chunkIndex] = new CacheEntry(data, ++_cacheClock);
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _cache.Clear();
                    _nonUniformChunkLengths?.Clear();
                    _nonUniformChunkLengths = null;
                }

                _disposed = true;
            }

            base.Dispose(disposing);
        }

        private sealed class CacheEntry(byte[] data, long lastUsed)
        {
            public byte[] Data { get; set; } = data;
            public long LastUsed { get; set; } = lastUsed;
        }
    }
}
