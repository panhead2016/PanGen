using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PanGenMac.Core;

/// Single-stream Range-resume downloader with exact-size skip, ETag/size
/// change detection, partials kept on cancel, real byte progress, and
/// size + hash verification before a file is ever given its final name.
/// (The Windows build downloads in parallel segments; this beta does not,
/// and Help does not promise segmented speed. An 11.2 GB model on one
/// connection takes a while — the progress line says the real speed.)
public sealed class Downloader : IDisposable
{
    private readonly HttpClient _http;

    public Downloader(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"PanGen-Mac/{PanGenVersion.Version}");
    }

    public void Dispose() => _http.Dispose();

    public sealed record Progress(long DoneBytes, long TotalBytes, double BytesPerSecond, string File);

    public sealed record PartState(string Url, long RemoteBytes, string? Etag);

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

    public static async Task<string> Sha256Hex(string path, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// Git blob ID: SHA-1 of "blob <size>\\0" + file bytes. Not a raw SHA-256.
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
                    $"{file.Path} failed its SHA-256 check (got {got[..16]}..., expected {sha[..16]}...). It was not installed. Delete the partial download and try again.");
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
    /// partial beside it. Files only get their final name after verification,
    /// so this never trusts a partial.
    public static bool Installed(string dest, RemoteFile file) =>
        File.Exists(dest) && new FileInfo(dest).Length == file.Bytes && !File.Exists(dest + ".part.json");

    public async Task Download(string url, RemoteFile file, string dest,
        Action<Progress>? onProgress, long batchDoneBefore, long batchTotal, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (Installed(dest, file))
        {
            onProgress?.Invoke(new Progress(batchDoneBefore + file.Bytes, batchTotal, 0, file.Path));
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
                await DownloadOnce(url, file, dest, part, statePath, onProgress, batchDoneBefore, batchTotal, ct);
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (PermanentDownloadException) { throw; }
            catch (Exception ex)
            {
                lastError = ex;
                if (attempt == 4) break;
                var wait = ex is RetryAfterException r ? r.Wait : TimeSpan.FromSeconds(Math.Min(30, 5 * (attempt + 1)));
                await Task.Delay(wait, ct);
            }
        }
        throw new InvalidOperationException(
            $"Downloading {file.Path} failed after retries: {lastError?.Message} The partial file was kept; pressing download again resumes it.", lastError);
    }

    private sealed class PermanentDownloadException(string message) : Exception(message);
    private sealed class RetryAfterException(TimeSpan wait, string message) : Exception(message)
    {
        public TimeSpan Wait { get; } = wait;
    }

    private async Task DownloadOnce(string url, RemoteFile file, string dest, string part, string statePath,
        Action<Progress>? onProgress, long batchDoneBefore, long batchTotal, CancellationToken ct)
    {
        // HEAD for size + raw ETag.
        long remoteBytes = file.Bytes;
        string? etag = null;
        using (var head = new HttpRequestMessage(HttpMethod.Head, url))
        using (var resp = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            if (resp.StatusCode == HttpStatusCode.NotFound)
                throw new PermanentDownloadException($"{file.Path} was not found at its pinned URL (404). Nothing was retried or deleted.");
            if (resp.IsSuccessStatusCode)
            {
                if (resp.Content.Headers.ContentLength is { } len) remoteBytes = len;
                etag = resp.Headers.ETag?.ToString();
            }
        }
        if (remoteBytes != file.Bytes)
            throw new PermanentDownloadException(
                $"{file.Path} at its pinned URL is {remoteBytes:N0} bytes, but PanGen pins exactly {file.Bytes:N0}. Refusing a changed file.");

        PartState? state = null;
        if (File.Exists(statePath))
        {
            try { state = JsonSerializer.Deserialize<PartState>(await File.ReadAllTextAsync(statePath, ct)); }
            catch { state = null; } // corrupt state: restart the file, keep nothing untrusted
        }
        long have = 0;
        if (File.Exists(part) && StateMatches(state, url, remoteBytes, etag))
        {
            have = new FileInfo(part).Length;
            if (have > remoteBytes) { File.Delete(part); have = 0; }
        }
        else if (File.Exists(part)) File.Delete(part);
        await File.WriteAllTextAsync(statePath, JsonSerializer.Serialize(new PartState(url, remoteBytes, etag)), ct);

        if (have < remoteBytes)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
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
            var started = DateTimeOffset.Now;
            var sessionStart = have;
            var lastReport = DateTimeOffset.MinValue;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                have += read;
                if (have > remoteBytes)
                    throw new PermanentDownloadException($"{file.Path} sent more bytes than its pinned size. Refusing it.");
                var now = DateTimeOffset.Now;
                if ((now - lastReport).TotalMilliseconds >= 250 || have == remoteBytes)
                {
                    lastReport = now;
                    var seconds = Math.Max(0.001, (now - started).TotalSeconds);
                    onProgress?.Invoke(new Progress(batchDoneBefore + have, batchTotal,
                        (have - sessionStart) / seconds, file.Path));
                }
            }
            await fs.FlushAsync(ct);
            fs.Flush(flushToDisk: true);
        }
        await Verify(part, file, ct);
        File.Move(part, dest, overwrite: true);
        File.Delete(statePath);
        onProgress?.Invoke(new Progress(batchDoneBefore + file.Bytes, batchTotal, 0, file.Path));
    }
}
