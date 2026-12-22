// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Server.Configuration;

/// <summary>
/// Master switch for the speech features. False skips the TTS/STT registrations entirely
/// (defense in depth on the worker, which never calls them).
/// </summary>
public sealed class SpeechOptions
{
    public const string SectionName = "Speech";

    public bool Enabled { get; set; } = true;
}

/// <summary>"Read note aloud" (Piper). Paths default to content-root-relative directories, so
/// the options object alone cannot carry the default - see Program.cs.</summary>
public sealed class TtsOptions
{
    public const string SectionName = "Tts";

    /// <summary>ONNX voices baked into the image; null falls back to
    /// &lt;ContentRoot&gt;/tts-voices.</summary>
    public string? VoicesDirectory { get; set; }

    /// <summary>Bounded per-pod cache for synthesized audio, in megabytes.</summary>
    public int CacheSizeMb { get; set; } = 32;
}

/// <summary>Voice dictation (Whisper). The model is not part of the image: it is downloaded once,
/// on the first dictation request, into <see cref="ModelDirectory"/>.</summary>
public sealed class SttOptions
{
    public const string SectionName = "Stt";

    /// <summary>Which model to use: <c>base</c> (fast, weak outside English), <c>small</c> (the
    /// default) or <c>medium</c> (best, slow on a CPU). See <c>StudyLife.Stt.WhisperModelCatalogue</c>.</summary>
    public string Model { get; set; } = StudyLife.Stt.WhisperModelCatalogue.DefaultName;

    /// <summary>Writable, persistent directory that holds the downloaded model; null falls back to
    /// &lt;ContentRoot&gt;/stt-models (a volume in the compose files).</summary>
    public string? ModelDirectory { get; set; }

    /// <summary>Use this ggml file as it is instead of a downloaded model (nothing is downloaded,
    /// <see cref="Model"/> is ignored); null (the default) uses the download.</summary>
    public string? ModelPath { get; set; }
}
