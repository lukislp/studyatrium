// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Stt;

/// <summary>Fetches the bytes behind a URL into a stream; the seam that lets tests run without a network.</summary>
public interface IWhisperModelDownloader
{
    Task DownloadAsync(Uri url, Stream destination, CancellationToken cancellationToken);
}

/// <summary>Plain HTTPS download (redirects followed, as Hugging Face hands large files to its CDN).
/// The hash check of <see cref="WhisperModelStore"/> is what makes the bytes trustworthy.</summary>
public sealed class HttpWhisperModelDownloader(HttpClient http) : IWhisperModelDownloader
{
    public async Task DownloadAsync(Uri url, Stream destination, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        await body.CopyToAsync(destination, cancellationToken);
    }
}
