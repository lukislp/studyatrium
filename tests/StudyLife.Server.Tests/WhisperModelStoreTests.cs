// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using StudyLife.Server.Configuration;
using StudyLife.Server.Controllers;
using StudyLife.Stt;

namespace StudyLife.Server.Tests;

public class WhisperModelCatalogueTests
{
    [Fact]
    public void Offers_base_small_and_medium_and_defaults_to_small()
    {
        Assert.Equal(["base", "small", "medium"], WhisperModelCatalogue.All.Select(m => m.Name));
        Assert.Equal("small", WhisperModelCatalogue.DefaultName);
        Assert.Equal("small", new SttOptions().Model);
        Assert.NotNull(WhisperModelCatalogue.TryGet(WhisperModelCatalogue.DefaultName));
    }

    [Theory]
    [InlineData("SMALL", "small")]
    [InlineData(" medium ", "medium")]
    public void Lookup_ignores_case_and_whitespace(string name, string expected) =>
        Assert.Equal(expected, WhisperModelCatalogue.TryGet(name)?.Name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tiny")]
    [InlineData("large")]
    public void Unknown_names_are_not_found(string? name) => Assert.Null(WhisperModelCatalogue.TryGet(name));

    [Fact]
    public void Every_entry_is_a_pinned_https_url_with_a_sha256_and_a_size()
    {
        foreach (var m in WhisperModelCatalogue.All)
        {
            Assert.Equal($"ggml-{m.Name}.bin", m.FileName);
            Assert.Equal("https", m.Url.Scheme);
            Assert.Equal($"/ggerganov/whisper.cpp/resolve/{WhisperModelCatalogue.Revision}/{m.FileName}", m.Url.AbsolutePath);
            Assert.Matches("^[0-9a-f]{64}$", m.Sha256);
            Assert.True(m.SizeBytes > 100_000_000);
        }
        Assert.Matches("^[0-9a-f]{40}$", WhisperModelCatalogue.Revision);
    }
}

public sealed class WhisperModelStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("studylife-stt-").FullName;
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("pretend this is a ggml model");

    private static WhisperModelInfo Info(byte[]? content = null)
    {
        content ??= Payload;
        return new WhisperModelInfo("test", "ggml-test.bin", new Uri("https://example.invalid/ggml-test.bin"),
            content.Length, Convert.ToHexStringLower(SHA256.HashData(content)));
    }

    private sealed class FakeDownloader(Func<Stream, CancellationToken, Task> write) : IWhisperModelDownloader
    {
        public int Calls;
        public async Task DownloadAsync(Uri url, Stream destination, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await write(destination, ct);
        }
    }

    private static FakeDownloader Serving(byte[] bytes, TimeSpan? delay = null) => new(async (s, ct) =>
    {
        if (delay is { } d) await Task.Delay(d, ct);
        await s.WriteAsync(bytes, ct);
    });

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private string[] PartFiles() => Directory.GetFiles(_dir, "*.part");

    [Fact]
    public async Task First_request_downloads_verifies_and_publishes_the_file()
    {
        var downloader = Serving(Payload);
        var store = new WhisperModelStore(Info(), _dir, downloader);

        Assert.Equal(WhisperModelState.Downloading, store.Request().State);
        await store.CurrentDownload!;

        var ready = store.Request();
        Assert.Equal(WhisperModelState.Ready, ready.State);
        Assert.Equal(Path.Combine(_dir, "ggml-test.bin"), ready.Path);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(ready.Path!));
        Assert.Empty(PartFiles());
        Assert.Equal(1, downloader.Calls);
    }

    [Fact]
    public async Task A_complete_file_is_used_without_any_download()
    {
        await File.WriteAllBytesAsync(Path.Combine(_dir, "ggml-test.bin"), Payload);
        var downloader = Serving(Payload);
        var store = new WhisperModelStore(Info(), _dir, downloader);

        Assert.Equal(WhisperModelState.Ready, store.Request().State);
        Assert.Equal(0, downloader.Calls);
    }

    [Fact]
    public async Task A_hash_mismatch_is_an_error_and_leaves_no_file()
    {
        var wrong = Payload.ToArray();
        wrong[0] ^= 0xFF; // same size, different bytes
        var store = new WhisperModelStore(Info(), _dir, Serving(wrong));

        store.Request();
        await store.CurrentDownload!;

        var status = store.Request();
        Assert.Equal(WhisperModelState.Failed, status.State);
        Assert.Contains("sha256", status.Error);
        Assert.False(File.Exists(Path.Combine(_dir, "ggml-test.bin")));
        Assert.Empty(PartFiles());
    }

    [Fact]
    public async Task A_truncated_download_is_an_error_and_leaves_no_file()
    {
        var store = new WhisperModelStore(Info(), _dir, Serving(Payload[..10]));

        store.Request();
        await store.CurrentDownload!;

        var status = store.Request();
        Assert.Equal(WhisperModelState.Failed, status.State);
        Assert.Contains("expected", status.Error);
        Assert.False(File.Exists(Path.Combine(_dir, "ggml-test.bin")));
        Assert.Empty(PartFiles());
    }

    [Fact]
    public async Task A_failing_download_is_reported_and_retried_only_after_the_cool_down()
    {
        var time = new ManualTime();
        var fail = true;
        var downloader = new FakeDownloader((s, ct) =>
            fail ? throw new HttpRequestException("no route to host") : s.WriteAsync(Payload, ct).AsTask());
        var messages = new List<string>();
        var store = new WhisperModelStore(Info(), _dir, downloader, messages.Add, time);

        store.Request();
        await store.CurrentDownload!;

        var failed = store.Request();
        Assert.Equal(WhisperModelState.Failed, failed.State);
        Assert.Contains("no route to host", failed.Error);
        Assert.Contains(messages, m => m.Contains("no route to host"));
        Assert.Equal(1, downloader.Calls);

        // Within the cool-down nothing new is started.
        time.Advance(WhisperModelStore.RetryAfter - TimeSpan.FromSeconds(1));
        Assert.Equal(WhisperModelState.Failed, store.Request().State);
        Assert.Equal(1, downloader.Calls);

        // After it, the next request tries again, and now the network is back.
        fail = false;
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(WhisperModelState.Downloading, store.Request().State);
        await store.CurrentDownload!;
        Assert.Equal(WhisperModelState.Ready, store.Request().State);
        Assert.Equal(2, downloader.Calls);
    }

    [Fact]
    public async Task Concurrent_requests_share_one_download()
    {
        var downloader = Serving(Payload, TimeSpan.FromMilliseconds(200));
        var store = new WhisperModelStore(Info(), _dir, downloader);

        var states = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => store.Request().State)));
        await store.CurrentDownload!;

        Assert.All(states, s => Assert.Equal(WhisperModelState.Downloading, s));
        Assert.Equal(1, downloader.Calls);
    }

    [Fact]
    public async Task Two_servers_on_one_directory_download_only_once_and_never_corrupt_the_file()
    {
        var first = Serving(Payload, TimeSpan.FromMilliseconds(300));
        var second = Serving(Payload, TimeSpan.FromMilliseconds(300));
        var a = new WhisperModelStore(Info(), _dir, first);
        var b = new WhisperModelStore(Info(), _dir, second);

        a.Request();
        b.Request();
        await Task.WhenAll(a.CurrentDownload!, b.CurrentDownload!);

        Assert.Equal(1, first.Calls + second.Calls);
        Assert.Equal(WhisperModelState.Ready, a.Request().State);
        Assert.Equal(WhisperModelState.Ready, b.Request().State);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(Path.Combine(_dir, "ggml-test.bin")));
        Assert.Empty(PartFiles());
    }

    [Fact]
    public async Task A_stale_part_file_from_a_crashed_download_is_removed()
    {
        var stale = Path.Combine(_dir, "ggml-test.bin.deadbeef.part");
        await File.WriteAllBytesAsync(stale, [1, 2, 3]);
        var store = new WhisperModelStore(Info(), _dir, Serving(Payload));

        store.Request();
        await store.CurrentDownload!;

        Assert.False(File.Exists(stale));
        Assert.Equal(WhisperModelState.Ready, store.Request().State);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

public class HttpWhisperModelDownloaderTests
{
    private sealed class Handler(HttpStatusCode status, byte[] body) : HttpMessageHandler
    {
        public Uri? Requested;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    [Fact]
    public async Task Streams_the_response_body_into_the_destination()
    {
        var handler = new Handler(HttpStatusCode.OK, [1, 2, 3, 4]);
        var url = new Uri("https://example.invalid/m.bin");
        using var destination = new MemoryStream();

        await new HttpWhisperModelDownloader(new HttpClient(handler)).DownloadAsync(url, destination, default);

        Assert.Equal(url, handler.Requested);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, destination.ToArray());
    }

    [Fact]
    public async Task An_error_status_throws()
    {
        var handler = new Handler(HttpStatusCode.NotFound, []);
        await Assert.ThrowsAsync<HttpRequestException>(() => new HttpWhisperModelDownloader(new HttpClient(handler))
            .DownloadAsync(new Uri("https://example.invalid/m.bin"), new MemoryStream(), default));
    }
}

public sealed class DictationModelAvailabilityTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    private sealed class Source(WhisperModelStatus status) : IWhisperModelSource
    {
        public WhisperModelStatus Request() => status;
    }

    private static async Task<ObjectResult> Dictate(WhisperModelStatus status)
    {
        var controller = new DictationController(new WhisperTranscriber(new Source(status)))
        {
            ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() },
        };
        var result = await controller.Transcribe(audio: null, lang: "fr");
        return Assert.IsType<ObjectResult>(result.Result);
    }

    [Fact]
    public async Task While_the_model_downloads_dictation_answers_503_with_a_retry_hint()
    {
        var result = await Dictate(new WhisperModelStatus(WhisperModelState.Downloading));
        Assert.Equal(503, result.StatusCode);
    }

    [Fact]
    public async Task A_failed_download_answers_503_with_the_reason()
    {
        var result = await Dictate(new WhisperModelStatus(WhisperModelState.Failed, Error: "the model could not be downloaded: boom"));
        Assert.Equal(503, result.StatusCode);
        Assert.Contains("boom", result.Value!.ToString());
    }

    [Fact]
    public void A_configured_model_path_is_ready_only_when_the_file_exists()
    {
        Assert.Equal(WhisperModelState.Ready, new FixedWhisperModelSource(_file).Request().State);
        Assert.Equal(WhisperModelState.Failed, new FixedWhisperModelSource(_file + ".missing").Request().State);
    }

    public void Dispose() => File.Delete(_file);
}
