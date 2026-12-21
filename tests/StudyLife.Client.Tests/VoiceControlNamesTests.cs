// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using System.Text.RegularExpressions;

namespace StudyLife.Client.Tests;

/// <summary>
/// Voice Control (iOS) and Voice Access (Android) operate a control by saying its name, and the name is
/// the visible label (WCAG 2.5.3). A hyphen look-alike inside a word (U+2010 hyphen, U+2011 non-breaking
/// hyphen, U+2012 figure dash, U+2013 en dash) looks like "-" but is not the "-" that speech recognition
/// writes: the German "Server‑URL" with U+2011 could not be clicked by saying it, "Datenschutzerklärung"
/// could. Control names use the plain hyphen U+002D. Running text may keep its non-breaking hyphens.
/// Read from the shipped tables, in every language.
/// </summary>
public class VoiceControlNamesTests
{
    private static readonly Regex LookAlikeInWord = new(@"(?<=\w)[‐-–](?=\w)");

    /// <summary>Keys whose text is the accessible name of a control: the app's first-start server screen,
    /// the server bar on the sign-in screen and the legal links under it.</summary>
    public static TheoryData<string, string> ControlNames => new()
    {
        { "AppFirstRunText", "ServerUrlLabel" },
        { "AppFirstRunText", "Connect" },
        { "AppFirstRunText", "UseAnyway" },
        { "AppFirstRunText", "SetupGuideLink" },
        { "AppFirstRunText", "SupportPageLink" },
        { "AppFirstRunText", "UsePasskeyAddress" },
        { "NativeAppSettingsText", "ChangeServerButton" },
        { "NativeAppSettingsText", "ChangeServerConfirmButton" },
        { "AboutText", "PrivacyPolicy" },
        { "AboutText", "Imprint" },
        { "AboutText", "PublisherImprint" },
        { "AboutText", "AccessibilityStatement" },
        { "AboutText", "TermsOfUse" },
        { "AboutText", "OperatorTermsOfUse" },
        { "AboutText", "AppTermsOfUse" },
        { "ConnectedServicesText", "TermsLink" },
    };

    [Theory]
    [MemberData(nameof(ControlNames))]
    public void A_control_name_uses_the_plain_hyphen_in_every_language(string table, string key)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var files = Directory.GetFiles(Path.Combine(dir!.FullName, "src", "StudyLife.Client", "i18ntext"), $"{table}.*.json");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))![key];
            var match = LookAlikeInWord.Match(text);
            Assert.False(match.Success,
                $"{Path.GetFileName(file)} {key} = \"{text}\": U+{(match.Success ? (int)match.Value[0] : 0):X4} inside a word, use \"-\" (U+002D)");
        }
    }
    /// <summary>
    /// iOS Voice Control did not match the spoken "Server-URL" (abbreviation plus hyphen) to the label, so
    /// "Serveradresse klicken" is the name people can say. It stays one plain word: letters only, no hyphen,
    /// no abbreviation.
    /// </summary>
    [Fact]
    public void The_German_server_address_label_is_one_speakable_word()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var file = Path.Combine(dir!.FullName, "src", "StudyLife.Client", "i18ntext", "AppFirstRunText.de.json");
        var label = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!["ServerUrlLabel"];
        Assert.Equal("Serveradresse", label);
        Assert.Matches(@"^\p{L}+$", label);
    }
}
