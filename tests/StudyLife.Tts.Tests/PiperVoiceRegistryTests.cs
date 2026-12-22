// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Tts;

namespace StudyLife.Tts.Tests;

public class PiperVoiceRegistryTests : IDisposable
{
    private readonly string _empty = Directory.CreateTempSubdirectory("studylife-voices-").FullName;

    [Theory]
    [InlineData("en", "en")]
    [InlineData("de", "de")]
    [InlineData("fr", "fr")]
    [InlineData("en-GB", "en-gb")]
    [InlineData("en-gb", "en-gb")]
    [InlineData("en_GB", "en-gb")]
    [InlineData(" EN-gb ", "en-gb")]
    public void VoiceKey_maps_the_tags_the_image_has_voices_for(string lang, string expected) =>
        Assert.Equal(expected, PiperVoiceRegistry.VoiceKey(lang));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("xx")]
    [InlineData("en-US")]
    [InlineData("pt-BR")]
    [InlineData("../en")]
    [InlineData("en-gb/../../etc/passwd")]
    public void VoiceKey_rejects_everything_else_so_no_client_string_becomes_a_path(string? lang) =>
        Assert.Null(PiperVoiceRegistry.VoiceKey(lang));

    [Theory]
    [InlineData("en-GB")]
    [InlineData("fr")]
    [InlineData("xx")]
    public void TryGet_without_installed_files_is_null(string lang)
    {
        using var registry = new PiperVoiceRegistry(_empty);
        Assert.Null(registry.TryGet(lang));
    }

    public void Dispose() => Directory.Delete(_empty, recursive: true);
}
