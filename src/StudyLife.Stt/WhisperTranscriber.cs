// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text;
using Whisper.net;

namespace StudyLife.Stt;

/// <summary>
/// Wraps a single loaded Whisper model for local, self-hosted speech-to-text. Unlike Piper's
/// per-language voices, one multilingual Whisper model covers all of StudyAtrium's languages -
/// no per-language registry needed here. The model file comes from an <see cref="IWhisperModelSource"/>
/// (downloaded on first need, see <see cref="WhisperModelStore"/>) and is loaded lazily on first
/// use, not in the constructor: registering this as a DI singleton must not crash the whole app at
/// startup in an environment without the model file (local "dotnet run", tests), the same way a
/// missing Piper voice never crashes startup either.
/// </summary>
public sealed class WhisperTranscriber(IWhisperModelSource modelSource) : IDisposable
{
    private readonly Lock _lock = new();
    private WhisperFactory? _factory;

    /// <summary>Whether the model can be used now; the first call that finds it missing starts its download.</summary>
    public WhisperModelStatus GetModelStatus() => modelSource.Request();

    /// <param name="wavStream">16 kHz mono PCM WAV audio.</param>
    /// <param name="language">
    /// 2-letter language code to bias decoding toward - same convention as TtsController's
    /// "lang" query parameter. Null/empty auto-detects the language from the first samples
    /// instead, at the cost of an extra detection pass.
    /// </param>
    public async Task<string> TranscribeAsync(Stream wavStream, string? language, CancellationToken cancellationToken = default)
    {
        var status = modelSource.Request();
        if (status.State != WhisperModelState.Ready)
            throw new InvalidOperationException(status.Error ?? "the speech-to-text model is not ready");
        var factory = GetOrLoadFactory(status.Path!);
        // Whisper.net's own default thread count reads the HOST's total hardware concurrency
        // (a native call, not cgroup-aware) - under a Kubernetes CPU limit that's a real, measured
        // problem: on a pod capped at 500m, leaving this at the library default spun up threads
        // for however many cores the underlying Pi actually has, all contending for a fraction of
        // one core, and measured ~35-53% SLOWER than pinning it down. Environment.ProcessorCount,
        // unlike Whisper.net's own detection, IS cgroup-aware in modern .NET (confirmed: reports 1
        // under a 500m/0.5-core Docker --cpus limit) - explicitly passing it fixes the mismatch
        // instead of leaving the container to guess from the wrong number.
        var builder = factory.CreateBuilder().WithThreads(Environment.ProcessorCount);
        builder = string.IsNullOrWhiteSpace(language) ? builder.WithLanguageDetection() : builder.WithLanguage(language);
        using var processor = builder.Build();

        var text = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(wavStream, cancellationToken))
        {
            if (text.Length > 0) text.Append(' ');
            text.Append(segment.Text.Trim());
        }
        return text.ToString();
    }

    private WhisperFactory GetOrLoadFactory(string modelPath)
    {
        lock (_lock)
        {
            _factory ??= WhisperFactory.FromPath(modelPath);
            return _factory;
        }
    }

    public void Dispose() => _factory?.Dispose();
}
