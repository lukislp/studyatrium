// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Services;

namespace StudyLife.Client.Tests;

/// <summary>Which address the support page link gets: German for a German UI, English for everything else.</summary>
public class SupportPageLinkTests
{
    [Theory]
    [InlineData("de", "https://legal.lktec.org/studyatrium/support/")]
    [InlineData("de-AT", "https://legal.lktec.org/studyatrium/support/")]
    [InlineData("DE", "https://legal.lktec.org/studyatrium/support/")]
    [InlineData("en", "https://legal.lktec.org/en/studyatrium/support/")]
    [InlineData("fr", "https://legal.lktec.org/en/studyatrium/support/")]
    [InlineData("zh", "https://legal.lktec.org/en/studyatrium/support/")]
    [InlineData("", "https://legal.lktec.org/en/studyatrium/support/")]
    [InlineData(null, "https://legal.lktec.org/en/studyatrium/support/")]
    public void The_support_page_follows_the_language(string? language, string expected)
    {
        Assert.Equal(expected, SupportPageLink.For(language));
    }

    [Fact]
    public void The_constants_are_the_two_published_addresses()
    {
        Assert.Equal("https://legal.lktec.org/studyatrium/support/", SupportPageLink.German);
        Assert.Equal("https://legal.lktec.org/en/studyatrium/support/", SupportPageLink.English);
    }
}
