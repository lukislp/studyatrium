// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Stt;

/// <summary>One downloadable Whisper model: where it lives, how big it is and the sha256 it must have.</summary>
public sealed record WhisperModelInfo(string Name, string FileName, Uri Url, long SizeBytes, string Sha256);

/// <summary>
/// The Whisper models a server can be told to use (setting <c>Stt:Model</c>), as pure data. The
/// multilingual ggml files of ggerganov/whisper.cpp (MIT licence) are pinned to one commit of the
/// Hugging Face repository: the sha256 values are Hugging Face's own LFS object ids for that
/// commit, so a changed or tampered download is refused. Bump <see cref="Revision"/> and all
/// sums together.
/// </summary>
public static class WhisperModelCatalogue
{
    public const string Revision = "5359861c739e955e79d9a303bcbc70fb988958b1";

    /// <summary>The model used when nothing is configured: usable French and German on CPU-only hosts.</summary>
    public const string DefaultName = "small";

    public static IReadOnlyList<WhisperModelInfo> All { get; } =
    [
        Create("base", 147_951_465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
        Create("small", 487_601_967, "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
        Create("medium", 1_533_763_059, "6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208"),
    ];

    public static string Names => string.Join(", ", All.Select(m => m.Name));

    /// <summary>Looks a model up by its name (case-insensitive); null for an unknown name.</summary>
    public static WhisperModelInfo? TryGet(string? name) =>
        All.FirstOrDefault(m => string.Equals(m.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static WhisperModelInfo Create(string name, long size, string sha256) =>
        new(name, $"ggml-{name}.bin",
            new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/{Revision}/ggml-{name}.bin"),
            size, sha256);
}
