// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Tts;

namespace StudyLife.Tts.Tests;

/// <summary>
/// Real synthesis with the voices of the image. Runs only where the voice files and
/// libespeak-ng are present: set STUDYLIFE_TTS_VOICES to a directory of "{key}.onnx" pairs (the
/// Dockerfile's /app/tts-voices) - e.g. inside the built image or a container with espeak-ng.
/// Without the variable each test returns at once, so CI machines without the 340 MB of models
/// stay green.
/// </summary>
public class PiperVoiceSynthesisTests
{
    private static string? VoicesDirectory => Environment.GetEnvironmentVariable("STUDYLIFE_TTS_VOICES");

    [Theory]
    [InlineData("fr", "Bonjour, ceci est une phrase de test. Les étudiants révisent leurs examens.")]
    [InlineData("en", "Hello, this is a test sentence. Students revise for their exams.")]
    [InlineData("en-GB", "Hello, this is a test sentence. Students revise for their exams.")]
    [InlineData("de", "Hallo, das ist ein Testsatz. Die Studierenden lernen für ihre Prüfungen.")]
    public void Voice_synthesizes_audible_speech(string lang, string text)
    {
        if (string.IsNullOrEmpty(VoicesDirectory)) return;

        using var registry = new PiperVoiceRegistry(VoicesDirectory);
        var voice = registry.TryGet(lang);
        Assert.NotNull(voice);

        var phonemes = new EspeakPhonemizer().Phonemize(text, voice.EspeakVoice);
        Assert.False(string.IsNullOrWhiteSpace(phonemes));
        var wav = voice.SynthesizeWav(phonemes);

        // 44-byte header + 16-bit PCM: at least one second of audio that is not silence.
        Assert.True(wav.Length > 44 + voice.SampleRate * 2, $"{lang}: only {wav.Length} bytes");
        long peak = 0;
        for (var i = 44; i + 1 < wav.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((long)BitConverter.ToInt16(wav, i)));
        Assert.True(peak > 1000, $"{lang}: audio is silent (peak {peak})");
    }
}
