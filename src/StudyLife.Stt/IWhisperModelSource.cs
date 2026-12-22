// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Stt;

public enum WhisperModelState
{
    /// <summary>The model file is complete and verified; <see cref="WhisperModelStatus.Path"/> is set.</summary>
    Ready,
    /// <summary>The model is being downloaded; ask again shortly.</summary>
    Downloading,
    /// <summary>The model is not available; <see cref="WhisperModelStatus.Error"/> says why.</summary>
    Failed,
}

public sealed record WhisperModelStatus(WhisperModelState State, string? Path = null, string? Error = null);

/// <summary>Where the transcriber gets its model file from. Asking never blocks on a download.</summary>
public interface IWhisperModelSource
{
    /// <summary>The current state; the first call that finds the model missing starts the download.</summary>
    WhisperModelStatus Request();
}

/// <summary>An operator-supplied model file (<c>Stt:ModelPath</c>), used as it is, never downloaded.</summary>
public sealed class FixedWhisperModelSource(string path) : IWhisperModelSource
{
    public WhisperModelStatus Request() => File.Exists(path)
        ? new WhisperModelStatus(WhisperModelState.Ready, path)
        : new WhisperModelStatus(WhisperModelState.Failed, Error: $"model file {path} does not exist");
}
