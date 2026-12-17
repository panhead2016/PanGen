using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PanGenMac.Core;

/// Segmented downloader, ported from the Windows design: big files come
/// down in 64 MiB segments over up to 12 connections at once, because a
/// single stream from Hugging Face / GitHub is throttled per connection
/// (measured on a real Mac: 66 MB/s falling to 6 MB/s on one stream).
///
/// On-disk format, and the resume promise that matters most: the partial
/// is still `dest + ".part"` with `dest + ".part.json"` beside it, exactly
/// where 2.0-beta.1's single-stream downloader left it. A beta.1 partial
/// is a contiguous prefix; beta.2 adopts it as the prefix and segments
/// only the remainder, so no byte already on disk is fetched again.
/// Segment bytes live in `dest + ".lgparts/000000.part"` … and are
/// assembled onto the end of `.part` in order. `.part` therefore only
/// ever holds a contiguous prefix plus whole assembled segments — never
/// preallocated, never holes — so even a lost state file leaves a valid
/// prefix to resume from. A part file's length is the truth for its
/// segment; state is rewritten (temp + fsync + rename) only after the
/// bytes it claims are fsynced.
///
/// Small files (remainder under one segment) keep the single-stream
/// Range-resume path. If a server ignores Range on a segment (200), the
/// finished contiguous segments are assembled, the segment state is
/// dropped, and the file finishes in one stream from what is on disk.
/// Files only get their final name after exact-size + SHA-256 (or Git
/// blob) verification; a verification failure clears the partial so the
/// next press restarts clean instead of re-verifying bad bytes forever.
public sealed class Downloader : IDisposable
{
    public const long DefaultSegmentBytes = 64L * 1024 * 1024;
    public const int DefaultMaxConnections = 12;

    private readonly HttpClient _http;
    private readonly long _segmentBytes;
    private readonly int _maxConnections;
    private readonly Func<int, TimeSpan, TimeSpan>? _retryDelay;

    // segmentBytes / maxConnections / retryDelay are injectable only so
    // tests can use small segments and no real backoff; the app always
    // gets the production defaults (64 MiB, 12 connections). Files are
    // downloaded one at a time by the caller, so 12 is the total across
    // the whole batch, matching Windows.
    public Downloader(HttpMessageHandler? handler = null,
        long segmentBytes = DefaultSegmentBytes,
        int maxConnections = DefaultMaxConnections,
        Func<int, TimeSpan, TimeSpan>? retryDelay = null)
    {
        _segmentBytes = segmentBytes > 0 ? segmentBytes
            : throw new ArgumentOutOfRangeException(nameof(segmentBytes));
        _maxConnections = Math.Max(1, maxConnections);
        _retryDelay = retryDelay;
        // HTTP/1.1 so segments really are separate connections, not one
        // multiplexed HTTP/2 stream the CDN can throttle as one.
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = _maxConnections,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"PanGen-Mac/{PanGenVersion.Version}");
    }

    public void Dispose() => _http.Dispose();

    /// Batch progress. Eta is for the whole batch at the measured speed
    /// of this session (resumed prefix bytes never inflate the speed);
    /// null until some real bytes have moved. Connections is how many
    /// parallel streams this file is using (1 = single stream).
    public sealed record Progress(long DoneBytes, long TotalBytes, double BytesPerSecond,
        string File, TimeSpan? Eta = null, int Connections = 1);

    /// Persisted beside the partial. The first three fields are the
    /// beta.1 single-stream state, byte-compatible: a beta.1 state file
    /// deserializes with the segment fields at their defaults, which is
    /// how beta.2 knows the partial is a plain prefix to adopt.
    public sealed record PartState(string Url, long RemoteBytes, string? Etag,
        long PrefixBytes = 0, long SegmentBytes = 0, int AssembledSegments = 0);

    public static bool StateMatches(PartState? state, string url, long remoteBytes, string? etag) =>
        state is not null && state.Url == url && state.RemoteBytes == remoteBytes &&
        (state.Etag is null || etag is null || state.Etag == etag);

    /// Parse "bytes 123-456/789". Returns the start, or null if unusable.
    public static long? ContentRangeStart(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        var t = header.Trim();
        if (!t.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase)) return null;
        var dash = t.IndexOf('-', 6);
        if (dash < 0) return null;
        return long.TryParse(t[6..dash].Trim(), out var v) ? v : null;
    }

    // ---- segment arithmetic (pure, tested directly) ----

    public static int SegmentCount(long remoteBytes, long prefixBytes, long segmentBytes) =>
        remoteBytes <= prefixBytes ? 0
            : (int)((remoteBytes - prefixBytes + segmentBytes - 1) / segmentBytes);

    public static long SegmentStart(long prefixBytes, long segmentBytes, int segment) =>
        prefixBytes + segment * segmentBytes;

    public static long SegmentEnd(long remoteBytes, long prefixBytes, long segmentBytes, int segment) =>
        Math.Min(SegmentStart(prefixBytes, segmentBytes, segment) + segmentBytes, remoteBytes);

    public static long SegmentLength(long remoteBytes, long prefixBytes, long segmentBytes, int segment) =>
        SegmentEnd(remoteBytes, prefixBytes, segmentBytes, segment) -
        SegmentStart(prefixBytes, segmentBytes, segment);

    /// Partial length when exactly this many segments are assembled.
    public static long SegmentBoundary(long remoteBytes, long prefixBytes, long segmentBytes, int assembled) =>
        assembled == 0 ? prefixBytes
            : SegmentEnd(remoteBytes, prefixBytes, segmentBytes, assembled - 1);

    public static async Task<string> Sha256Hex(string path, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// Git blob ID: SHA-1 of "blob <size>\0" + file bytes. Not a raw SHA-256.
    public static async Task<string> GitBlobHex(string path, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        using var sha = SHA1.Create();
        var header = Encoding.ASCII.GetBytes($"blob {info.Length}\0");
        sha.TransformBlock(header, 0, header.Length, null, 0);
        await using var fs = File.OpenRead(path);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = await fs.ReadAsync(buffer, ct)) > 0)
            sha.TransformBlock(buffer, 0, read, null, 0);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    public static async Task Verify(string path, RemoteFile file, CancellationToken ct = default)
    {
        var actual = new FileInfo(path).Length;
        if (actual != file.Bytes)
            throw new InvalidOperationException(
                $"{file.Path} is {actual:N0} bytes, expected exactly {file.Bytes:N0}. It was not installed.");
        if (file.Sha256 is { } sha)
        {
            var got = await Sha256Hex(path, ct);
            if (!string.Equals(got, sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"{file.Path} failed its SHA-256 check (got {got[..16]}..., expected {sha[..16]}...). It was not installed.");
        }
        else if (file.GitBlob is { } blob)
        {
            var got = await GitBlobHex(path, ct);
            if (!string.Equals(got, blob, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"{file.Path} failed its checksum check. It was not installed.");
        }
    }

    /// Already installed = final name present at the exact size with no
    /// partial state beside it. Files only get their final name after
    /// verification, so this never trusts a partial.
    public static bool Installed(string dest, RemoteFile file) =>
        File.Exists(dest) && new FileInfo(dest).Length == file.Bytes && !File.Exists(dest + ".part.json");

    private sealed class PermanentDownloadException(string message) : Exception(message);
    private sealed class RetryAfterException(TimeSpan wait, string message) : Exception(message)
    {
        public TimeSpan Wait { get; } = wait;
    }
    private sealed class TransientDownloadException(string message, TimeSpan? retryAfter = null)
        : Exception(message)
    {
        public TimeSpan? RetryAfter { get; } = retryAfter;
    }
    private sealed class RangeUnsupportedException : Exception { }

    private static long Length(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
    private static string PartsDir(string dest) => dest + ".lgparts";
    private static string PartPath(string dest, int segment) =>
        Path.Combine(PartsDir(dest), $"{segment:D6}.part");

    private static void DeleteParts(string dest)
    {
        if (Directory.Exists(PartsDir(dest))) Directory.Delete(PartsDir(dest), recursive: true);
    }

    private static void ClearPartial(string dest, string part, string statePath)
    {
        if (File.Exists(part)) File.Delete(part);
        if (File.Exists(statePath)) File.Delete(statePath);
        if (File.Exists(statePath + ".tmp")) File.Delete(statePath + ".tmp");
        DeleteParts(dest);
    }

    private static void Truncate(string path, long length)
    {
        using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        fs.SetLength(length);
        fs.Flush(flushToDisk: true);
    }

    private static void WriteState(string statePath, PartState state)
    {
        // Temp + fsync + rename: a crash leaves the old state or the new
        // state, never half of one.
        var tmp = statePath + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(JsonSerializer.SerializeToUtf8Bytes(state));
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, statePath, overwrite: true);
    }

    /// Thread-safe batch progress: segment threads add bytes, one lock
    /// throttles and reports so progress never goes backwards or tears.
    private sealed class Reporter(Action<Progress>? onProgress, string file,
        long batchDoneBefore, long batchTotal, long fileBytes, int connections)
    {
        private readonly object _lock = new();
        private long _done;            // bytes of THIS file on disk (prefix + parts)
        private long _sessionStart;    // _done when this session started
        private DateTimeOffset _started = DateTimeOffset.Now;
        private DateTimeOffset _last = DateTimeOffset.MinValue;

        public void Init(long doneOnDisk)
        {
            lock (_lock)
            {
                _done = Math.Clamp(doneOnDisk, 0, fileBytes);
                _sessionStart = _done;
                _started = DateTimeOffset.Now;
            }
            Report(force: true);
        }

        public void Add(long bytes)
        {
            Interlocked.Add(ref _done, bytes);
            Report();
        }

        public void Report(bool force = false)
        {
            if (onProgress is null) return;
            lock (_lock)
            {
                var now = DateTimeOffset.Now;
                if (!force && (now - _last).TotalMilliseconds < 250) return;
                _last = now;
                var done = Math.Clamp(Interlocked.Read(ref _done), 0, fileBytes);
                var moved = Math.Max(0, done - _sessionStart);
                var seconds = Math.Max(0.001, (now - _started).TotalSeconds);
                var bps = moved / seconds;
                var batchDone = Math.Min(batchTotal, batchDoneBefore + done);
                TimeSpan? eta = bps > 0 && batchDone < batchTotal
                    ? TimeSpan.FromSeconds((batchTotal - batchDone) / bps)
                    : batchDone >= batchTotal ? TimeSpan.Zero : null;
                onProgress(new Progress(batchDone, batchTotal, bps, file, eta, connections));
            }
        }
    }

    public async Task Download(string url, RemoteFile file, string dest,
        Action<Progress>? onProgress, long batchDoneBefore, long batchTotal, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (Installed(dest, file))
        {
            DeleteParts(dest); // leftovers beside a verified file are junk
            onProgress?.Invoke(new Progress(batchDoneBefore + file.Bytes, batchTotal, 0,
                file.Path, TimeSpan.Zero, 1));
            return;
        }
        var part = dest + ".part";
        var statePath = dest + ".part.json";
        Exception? lastError = null;
        for (var attempt = 0; attempt <= 4; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadOnce(url, file, dest, part, statePath, onProgress,
                    batchDoneBefore, batchTotal, ct);
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (PermanentDownloadException) { throw; }
            catch (Exception ex)
            {
                lastError = ex;
                if (attempt == 4) break;
                var suggested = ex is RetryAfterException r ? r.Wait
                    : ex is TransientDownloadException { RetryAfter: { } ra } ? ra
                    : TimeSpan.FromSeconds(Math.Min(30, 5 * (attempt + 1)));
                var wait = _retryDelay?.Invoke(attempt + 1, suggested) ?? suggested;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
        }
        throw new InvalidOperationException(
            $"Downloading {file.Path} failed after retries: {lastError?.Message} The partial file was kept; pressing download again resumes it.", lastError);
    }

    private async Task DownloadOnce(string url, RemoteFile file, string dest, string part,
        string statePath, Action<Progress>? onProgress, long batchDoneBefore, long batchTotal,
        CancellationToken ct)
    {
        // HEAD for size + raw ETag.
        long remoteBytes = file.Bytes;
        string? etag = null;
        using (var head = new HttpRequestMessage(HttpMethod.Head, url))
        using (var resp = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            if (resp.StatusCode == HttpStatusCode.NotFound)
                throw new PermanentDownloadException($"{file.Path} was not found at its pinned URL (404). Nothing was retried or deleted.");
            if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
                throw new RetryAfterException(TimeSpan.FromSeconds(Math.Min(120, wait.TotalSeconds)),
                    $"the server asked PanGen to wait ({(int)resp.StatusCode})");
            }
            if (resp.IsSuccessStatusCode)
            {
                if (resp.Content.Headers.ContentLength is { } len) remoteBytes = len;
                etag = resp.Headers.ETag?.ToString();
            }
        }
        if (remoteBytes != file.Bytes)
            throw new PermanentDownloadException(
                $"{file.Path} at its pinned URL is {remoteBytes:N0} bytes, but PanGen pins exactly {file.Bytes:N0}. Refusing a changed file.");

        // Load prior state. A beta.1 state (no segment fields) is a plain
        // prefix; a beta.2 state carries the segment plan. A corrupt state
        // keeps the .part as a prefix (final SHA-256 still guards it, and
        // a failed check clears it) but drops untrusted segment parts. A
        // state for a different URL/size/ETag means the server copy
        // changed: that file starts fresh.
        PartState? state = null;
        var stateCorrupt = false;
        if (File.Exists(statePath))
        {
            try { state = JsonSerializer.Deserialize<PartState>(await File.ReadAllTextAsync(statePath, ct)); }
            catch { stateCorrupt = true; }
        }
        if (stateCorrupt) { DeleteParts(dest); state = null; }
        else if (state is not null && !StateMatches(state, url, remoteBytes, etag))
        {
            ClearPartial(dest, part, statePath);
            state = null;
        }

        long have = Length(part);
        if (have > remoteBytes) { ClearPartial(dest, part, statePath); state = null; have = 0; }

        if (have < remoteBytes)
        {
            var segmented = PrepareSegments(dest, part, statePath, url, remoteBytes, etag, state, have);
            if (segmented is not null)
            {
                var done = await DownloadSegmented(url, file, dest, part, statePath, segmented,
                    onProgress, batchDoneBefore, batchTotal, ct);
                if (!done)
                {
                    // Range unsupported: contiguous finished segments were
                    // assembled inside; finish single-stream from disk.
                    have = Length(part);
                    if (have < remoteBytes)
                        await DownloadSingle(url, file, part, have, onProgress,
                            batchDoneBefore, batchTotal, ct);
                }
            }
            else
            {
                WriteState(statePath, new PartState(url, remoteBytes, etag));
                await DownloadSingle(url, file, part, have, onProgress,
                    batchDoneBefore, batchTotal, ct);
            }
        }

        try
        {
            await Verify(part, file, ct);
        }
        catch (InvalidOperationException ex)
        {
            // Bad bytes must not be re-verified forever: clear the partial
            // so the next press downloads clean.
            ClearPartial(dest, part, statePath);
            throw new PermanentDownloadException(
                ex.Message + " The bad partial was deleted; pressing download again starts this file clean.");
        }
        File.Move(part, dest, overwrite: true);
        if (File.Exists(statePath)) File.Delete(statePath);
        DeleteParts(dest);
        onProgress?.Invoke(new Progress(batchDoneBefore + file.Bytes, batchTotal, 0,
            file.Path, TimeSpan.Zero, 1));
    }

    /// Decide the segment plan, or null for single-stream. Adopts an
    /// existing segmented state (with crash recovery), or creates one
    /// with the bytes already on disk — including a beta.1 single-stream
    /// partial — as the prefix. Only the remainder is segmented.
    private PartState? PrepareSegments(string dest, string part, string statePath, string url,
        long remoteBytes, string? etag, PartState? state, long have)
    {
        if (state is { SegmentBytes: > 0 })
        {
            var count = SegmentCount(remoteBytes, state.PrefixBytes, state.SegmentBytes);
            if (state.PrefixBytes < 0 || state.PrefixBytes > remoteBytes ||
                state.AssembledSegments < 0 || state.AssembledSegments > count)
            {
                // Nonsense state: segments discarded, .part kept as prefix.
                DeleteParts(dest);
                state = null;
            }
            else
            {
                // Crash safety. Assembly appends one segment, fsyncs, then
                // rewrites state, so .part can be longer than state claims
                // (crash mid-append: truncate to the boundary) but should
                // never be shorter. If it is, assembled is recomputed down
                // to the last whole segment really present.
                var expected = SegmentBoundary(remoteBytes, state.PrefixBytes,
                    state.SegmentBytes, state.AssembledSegments);
                if (have > expected) Truncate(part, expected);
                else if (have < expected)
                {
                    if (have < state.PrefixBytes)
                    {
                        DeleteParts(dest);
                        state = null; // prefix itself is gone; keep what's left
                    }
                    else
                    {
                        var k = state.AssembledSegments;
                        while (k > 0 && SegmentBoundary(remoteBytes, state.PrefixBytes,
                                   state.SegmentBytes, k) > have) k--;
                        var boundary = SegmentBoundary(remoteBytes, state.PrefixBytes,
                            state.SegmentBytes, k);
                        if (have != boundary) Truncate(part, boundary);
                        state = state with { AssembledSegments = k };
                        WriteState(statePath, state);
                    }
                }
                if (state is not null)
                {
                    Directory.CreateDirectory(PartsDir(dest));
                    for (var seg = 0; seg < count; seg++)
                    {
                        var p = PartPath(dest, seg);
                        if (seg < state.AssembledSegments) { if (File.Exists(p)) File.Delete(p); }
                        else if (Length(p) > SegmentLength(remoteBytes, state.PrefixBytes,
                                     state.SegmentBytes, seg))
                            File.Delete(p); // cannot be this segment; refetch
                    }
                    return state;
                }
                have = Length(part);
            }
        }
        else
        {
            // No segment plan yet: parts without a plan are never trusted.
            DeleteParts(dest);
        }

        if (remoteBytes - have < _segmentBytes) return null; // small remainder: one stream
        var fresh = new PartState(url, remoteBytes, etag,
            PrefixBytes: have, SegmentBytes: _segmentBytes, AssembledSegments: 0);
        if (!File.Exists(part)) File.WriteAllBytes(part, Array.Empty<byte>());
        Directory.CreateDirectory(PartsDir(dest));
        WriteState(statePath, fresh);
        return fresh;
    }

    /// True when the file is complete on disk; false when the server
    /// ignored Range and the caller should finish single-stream.
    private async Task<bool> DownloadSegmented(string url, RemoteFile file, string dest,
        string part, string statePath, PartState state, Action<Progress>? onProgress,
        long batchDoneBefore, long batchTotal, CancellationToken ct)
    {
        var remote = state.RemoteBytes;
        var count = SegmentCount(remote, state.PrefixBytes, state.SegmentBytes);
        long onDisk = SegmentBoundary(remote, state.PrefixBytes, state.SegmentBytes,
            state.AssembledSegments);
        for (var seg = state.AssembledSegments; seg < count; seg++)
            onDisk += Math.Min(Length(PartPath(dest, seg)),
                SegmentLength(remote, state.PrefixBytes, state.SegmentBytes, seg));
        var connections = Math.Min(_maxConnections, Math.Max(1, count - state.AssembledSegments));
        var reporter = new Reporter(onProgress, file.Path, batchDoneBefore, batchTotal,
            file.Bytes, connections);
        reporter.Init(onDisk);

        using var gate = new SemaphoreSlim(_maxConnections);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var rangeUnsupported = 0;
        var tasks = Enumerable.Range(state.AssembledSegments, count - state.AssembledSegments)
            .Select(async seg =>
            {
                try
                {
                    await DownloadSegmentWithRetries(url, file, dest, state, seg, gate,
                        reporter, linked.Token);
                }
                catch (RangeUnsupportedException)
                {
                    if (Interlocked.Exchange(ref rangeUnsupported, 1) == 0) linked.Cancel();
                }
            }).ToList();
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) when (rangeUnsupported != 0 && !ct.IsCancellationRequested)
        { /* siblings cancelled for the fallback, not by the user */ }

        if (rangeUnsupported != 0)
        {
            ct.ThrowIfCancellationRequested();
            // Keep every contiguous finished segment, then drop the plan.
            await Assemble(dest, part, statePath, state, contiguousOnly: true, reporter, ct);
            if (File.Exists(statePath)) File.Delete(statePath);
            DeleteParts(dest);
            return false;
        }
        await Assemble(dest, part, statePath, state, contiguousOnly: false, reporter, ct);
        return true;
    }

    private async Task DownloadSegmentWithRetries(string url, RemoteFile file, string dest,
        PartState state, int seg, SemaphoreSlim gate, Reporter reporter, CancellationToken ct)
    {
        var segLen = SegmentLength(state.RemoteBytes, state.PrefixBytes, state.SegmentBytes, seg);
        for (var attempt = 1; ; attempt++)
        {
            var have = Length(PartPath(dest, seg));
            if (have == segLen) return;
            if (have > segLen) { File.Delete(PartPath(dest, seg)); have = 0; }
            try
            {
                // The connection slot is held only for the request itself,
                // so a segment in backoff never blocks the others.
                await gate.WaitAsync(ct);
                try { await DownloadSegmentAttempt(url, file, dest, state, seg, have, reporter, ct); }
                finally { gate.Release(); }
                return;
            }
            catch (TransientDownloadException ex)
            {
                if (attempt >= 4)
                    throw new IOException(
                        $"{file.Path} segment {seg + 1} failed after 4 attempts: {ex.Message} " +
                        "The partial files were kept; pressing download again resumes them.", ex);
                var suggested = ex.RetryAfter is { } ra
                    ? TimeSpan.FromSeconds(Math.Clamp(ra.TotalSeconds, 0, 120))
                    : TimeSpan.FromSeconds(attempt switch { 1 => 2, 2 => 5, _ => 10 });
                var wait = _retryDelay?.Invoke(attempt, suggested) ?? suggested;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
        }
    }

    private async Task DownloadSegmentAttempt(string url, RemoteFile file, string dest,
        PartState state, int seg, long partBytes, Reporter reporter, CancellationToken ct)
    {
        var start = SegmentStart(state.PrefixBytes, state.SegmentBytes, seg) + partBytes;
        var end = SegmentEnd(state.RemoteBytes, state.PrefixBytes, state.SegmentBytes, seg) - 1;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(start, end);
        HttpResponseMessage resp;
        try { resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        { throw new TransientDownloadException(ex.Message); }
        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.OK) throw new RangeUnsupportedException();
            if (resp.StatusCode == HttpStatusCode.NotFound)
                throw new PermanentDownloadException($"{file.Path} was not found at its pinned URL (404).");
            if (IsRetryable(resp.StatusCode))
                throw new TransientDownloadException(
                    $"server said {(int)resp.StatusCode}", RetryAfterOf(resp));
            if (resp.StatusCode != HttpStatusCode.PartialContent)
                throw new PermanentDownloadException(
                    $"{file.Path}: server said {(int)resp.StatusCode} downloading a segment.");
            // Bytes are trusted only when Content-Range is exactly what
            // was asked for; anything else is not written at all.
            var range = resp.Content.Headers.ContentRange;
            if (range is null || !range.HasRange || range.Unit != "bytes" ||
                range.From != start || range.To != end ||
                (range.Length is { } total && total != state.RemoteBytes) ||
                (resp.Content.Headers.ContentLength is { } len && len != end - start + 1))
                throw new TransientDownloadException("server sent the wrong byte range");

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            await using var fs = new FileStream(PartPath(dest, seg), FileMode.Append,
                FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            var remaining = end - start + 1;
            var buffer = new byte[1 << 20];
            while (remaining > 0)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(
                        buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                { throw new TransientDownloadException("connection dropped: " + ex.Message); }
                if (read == 0) break;
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                remaining -= read;
                reporter.Add(read);
            }
            await fs.FlushAsync(ct);
            fs.Flush(flushToDisk: true); // part length is truth; make it durable
            if (remaining > 0)
                throw new TransientDownloadException("connection ended early");
        }
    }

    /// Append finished segments onto .part in order. Order matters: bytes
    /// fsynced, then state claims them, then the part goes. With
    /// contiguousOnly, stops at the first unfinished segment (Range
    /// fallback); otherwise every segment must be complete.
    private async Task Assemble(string dest, string part, string statePath, PartState state,
        bool contiguousOnly, Reporter reporter, CancellationToken ct)
    {
        var count = SegmentCount(state.RemoteBytes, state.PrefixBytes, state.SegmentBytes);
        await using var dst = new FileStream(part, FileMode.Append, FileAccess.Write,
            FileShare.None, 1 << 20, useAsync: true);
        var buffer = new byte[1 << 20];
        while (state.AssembledSegments < count)
        {
            var seg = state.AssembledSegments;
            var segLen = SegmentLength(state.RemoteBytes, state.PrefixBytes,
                state.SegmentBytes, seg);
            if (Length(PartPath(dest, seg)) != segLen)
            {
                if (contiguousOnly) return;
                throw new IOException(
                    $"segment {seg + 1} of {count} is incomplete, so the file was not assembled");
            }
            long copied = 0;
            await using (var src = new FileStream(PartPath(dest, seg), FileMode.Open,
                             FileAccess.Read, FileShare.None, 1 << 20, useAsync: true))
            {
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    copied += read;
                }
            }
            if (copied != segLen)
                throw new IOException($"segment {seg + 1} of {count} changed while assembling");
            await dst.FlushAsync(ct);
            dst.Flush(flushToDisk: true);
            state = state with { AssembledSegments = seg + 1 };
            WriteState(statePath, state);
            File.Delete(PartPath(dest, seg));
            reporter.Report(force: true);
        }
    }

    private static bool IsRetryable(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout ||
        status == HttpStatusCode.TooManyRequests || (int)status >= 500;

    private static TimeSpan? RetryAfterOf(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        if (ra?.Delta is { } delta) return delta;
        if (ra?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    /// Single-stream Range resume: small files and the Range-unsupported
    /// fallback. `have` is the contiguous prefix already on disk.
    private async Task DownloadSingle(string url, RemoteFile file, string part, long have,
        Action<Progress>? onProgress, long batchDoneBefore, long batchTotal, CancellationToken ct)
    {
        var reporter = new Reporter(onProgress, file.Path, batchDoneBefore, batchTotal,
            file.Bytes, connections: 1);
        reporter.Init(have);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            var wait = RetryAfterOf(resp) ?? TimeSpan.FromSeconds(30);
            throw new RetryAfterException(TimeSpan.FromSeconds(Math.Min(120, wait.TotalSeconds)),
                $"the server asked PanGen to wait ({(int)resp.StatusCode})");
        }
        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new PermanentDownloadException($"{file.Path} was not found at its pinned URL (404).");
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} downloading {file.Path}");
        if (have > 0)
        {
            if (resp.StatusCode == HttpStatusCode.OK)
            {
                have = 0; // Range ignored: single stream from the start
                reporter.Init(0);
            }
            else
            {
                var start = ContentRangeStart(resp.Content.Headers.ContentRange?.ToString());
                if (start != have)
                    throw new HttpRequestException(
                        $"the server answered a resume from byte {have:N0} with Content-Range starting at {start?.ToString() ?? "nothing"}; nothing was written");
            }
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        var buffer = new byte[1 << 20];
        long written = have;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            written += read;
            if (written > file.Bytes)
                throw new PermanentDownloadException($"{file.Path} sent more bytes than its pinned size. Refusing it.");
            reporter.Add(read);
        }
        await fs.FlushAsync(ct);
        fs.Flush(flushToDisk: true);
        if (written != file.Bytes)
            throw new TransientDownloadException(
                $"connection ended early at {written:N0} of {file.Bytes:N0} bytes");
        reporter.Report(force: true);
    }
}
