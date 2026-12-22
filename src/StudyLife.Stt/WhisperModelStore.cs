// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Security.Cryptography;

namespace StudyLife.Stt;

/// <summary>
/// Keeps one catalogue model in a directory: found there, or downloaded on the first request that
/// needs it. Rules that keep the file trustworthy:
/// <list type="bullet">
/// <item>The download goes into a unique temporary file next to the target, is checked for size and
/// sha256 against the catalogue, and only then renamed into place (atomic on one file system). A
/// failed or mismatching download leaves no file under the final name.</item>
/// <item>One download per process (every caller shares it) and, through an exclusive lock file in
/// the directory, one per host: replicas that share a volume wait for the first one and then find
/// the finished file. Even without the lock (a network file system that ignores it) the unique
/// temporary names mean two downloads can not corrupt each other.</item>
/// <item>After a failure the next attempt waits <see cref="RetryAfter"/>, so a missing network does
/// not turn every dictation request into a new multi-hundred-megabyte download.</item>
/// </list>
/// Progress and failures go to <c>log</c> (a delegate: this library has no logging dependency). A file under the final name counts as ready when its size is the catalogue's: only this class
/// puts files there, after the hash check.
/// </summary>
public sealed class WhisperModelStore(
    WhisperModelInfo model,
    string directory,
    IWhisperModelDownloader downloader,
    Action<string>? log = null,
    TimeProvider? time = null) : IWhisperModelSource
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LockPollInterval = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Task? _download;
    private string? _lastError;
    private DateTimeOffset _lastFailure;

    public string ModelPath => Path.Combine(directory, model.FileName);

    public WhisperModelStatus Request()
    {
        if (IsComplete(ModelPath)) return new WhisperModelStatus(WhisperModelState.Ready, ModelPath);

        lock (_gate)
        {
            if (_download is { IsCompleted: false })
                return new WhisperModelStatus(WhisperModelState.Downloading);

            if (_lastError is not null && _time.GetUtcNow() - _lastFailure < RetryAfter)
                return new WhisperModelStatus(WhisperModelState.Failed, Error: _lastError);

            _lastError = null;
            _download = Task.Run(RunDownloadAsync);
            return new WhisperModelStatus(WhisperModelState.Downloading);
        }
    }

    /// <summary>The running (or last) download; tests await it, the server never does.</summary>
    public Task? CurrentDownload
    {
        get { lock (_gate) return _download; }
    }

    private async Task RunDownloadAsync()
    {
        try
        {
            await EnsureDownloadedAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            var message = $"the speech-to-text model '{model.Name}' could not be downloaded: {ex.Message}";
            log?.Invoke($"{message} ({ex.GetType().Name}); the first dictation request after {RetryAfter.TotalSeconds:0} s tries again");
            lock (_gate)
            {
                _lastError = message;
                _lastFailure = _time.GetUtcNow();
            }
        }
    }

    private async Task EnsureDownloadedAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        await using var hostLock = await AcquireHostLockAsync(ct);

        // Another replica may have finished while this one waited for the lock.
        if (IsComplete(ModelPath)) return;

        // Under the lock nobody else is downloading, so every leftover part file is stale.
        foreach (var stale in Directory.EnumerateFiles(directory, model.FileName + ".*.part"))
            TryDelete(stale);

        var temp = Path.Combine(directory, $"{model.FileName}.{Guid.NewGuid():N}.part");
        try
        {
            log?.Invoke($"Downloading Whisper model '{model.Name}' ({model.SizeBytes} bytes) to {directory}");
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await downloader.DownloadAsync(model.Url, file, ct);

            var size = new FileInfo(temp).Length;
            if (size != model.SizeBytes)
                throw new InvalidDataException($"download has {size} bytes, expected {model.SizeBytes}");
            var hash = await HashAsync(temp, ct);
            if (!string.Equals(hash, model.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("sha256 of the download does not match the expected value");

            File.Move(temp, ModelPath, overwrite: false);
            log?.Invoke($"Whisper model '{model.Name}' is ready");
        }
        catch (IOException) when (IsComplete(ModelPath))
        {
            // Lost a rename race to a process that does not honour the lock; its file is verified too.
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private async Task<IAsyncDisposable> AcquireHostLockAsync(CancellationToken ct)
    {
        var lockPath = Path.Combine(directory, model.FileName + ".lock");
        while (true)
        {
            try
            {
                var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return stream;
            }
            catch (IOException)
            {
                await Task.Delay(LockPollInterval, _time, ct);
            }
        }
    }

    private bool IsComplete(string path) => File.Exists(path) && new FileInfo(path).Length == model.SizeBytes;

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { /* best effort: a stale part file is harmless and cleaned up next time */ }
    }
}
