// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Tts;

/// <summary>
/// Lazily loads and caches one <see cref="PiperVoice"/> per language code from a directory
/// containing "{lang}.onnx" + "{lang}.onnx.json" pairs. Loading a voice does real work (ONNX
/// Runtime session init), so each one is loaded once on first use and reused across requests,
/// not per-call. Which languages are actually present is a deployment concern (see the
/// server's Dockerfile), not something this class decides.
/// <para>
/// A voice key is a supported language code ("en", "fr", ...) or, for the one region the image
/// ships a second voice for, <see cref="BritishEnglish"/> ("en-gb": files "en-gb.onnx" +
/// "en-gb.onnx.json"). A client that asks for "en-GB" (any case, "_" or "-") gets the British
/// voice; where that voice is not installed it gets the plain "en" voice instead.
/// </para>
/// </summary>
public sealed class PiperVoiceRegistry(string voicesDirectory) : IDisposable
{
    /// <summary>The voice key of the British English voice (en_GB-cori-high).</summary>
    public const string BritishEnglish = "en-gb";

    private readonly Dictionary<string, PiperVoice> _loaded = new();
    private readonly Lock _lock = new();

    /// <summary>
    /// The voice key a client's language tag asks for, or null when the tag is not one the
    /// product has voices for. Only the product's own language codes (a fixed lower-case set)
    /// and <see cref="BritishEnglish"/> may become a file name, so no client string builds a
    /// path and the answer cannot probe the file system (audit L7).
    /// </summary>
    public static string? VoiceKey(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return null;
        var normalized = lang.Trim().Replace('_', '-').ToLowerInvariant();
        if (normalized == BritishEnglish) return BritishEnglish;
        return SupportedLanguages.IsSupported(normalized) ? normalized : null;
    }

    public PiperVoice? TryGet(string lang)
    {
        var key = VoiceKey(lang);
        if (key is null) return null;

        lock (_lock)
        {
            if (_loaded.TryGetValue(key, out var cached)) return cached;

            var voice = Load(key);
            // Region voice not installed: the language's own voice still reads the note.
            if (voice is null && key == BritishEnglish) return TryGet("en");
            if (voice is not null) _loaded[key] = voice;
            return voice;
        }
    }

    private PiperVoice? Load(string key)
    {
        var modelPath = Path.Combine(voicesDirectory, $"{key}.onnx");
        var configPath = Path.Combine(voicesDirectory, $"{key}.onnx.json");
        if (!File.Exists(modelPath) || !File.Exists(configPath)) return null;
        return new PiperVoice(modelPath, configPath);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var voice in _loaded.Values) voice.Dispose();
            _loaded.Clear();
        }
    }
}
