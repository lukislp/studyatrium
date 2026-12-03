// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// The outline of a rendered page: its headings in document order, read from the markup. A screen
/// reader's heading list (VoiceOver rotor, NVDA headings list) is exactly this list, so the rules are
/// the ones that make it usable (WCAG 1.3.1, 2.4.6): one h1 that comes first, and no level skipped on
/// the way down.
/// </summary>
internal static class HeadingOutline
{
    private const string AllHeadings = "h1, h2, h3, h4, h5, h6";

    /// <summary>The levels (1..6) of the headings in the markup, in document order.</summary>
    public static IReadOnlyList<int> Levels<T>(IRenderedComponent<T> cut) where T : IComponent =>
        Levels(cut.FindAll(AllHeadings));

    public static IReadOnlyList<int> Levels(IEnumerable<IElement> headings) =>
        headings.Select(h => h.TagName[1] - '0').ToList();

    /// <summary>Null when the outline is sound, otherwise what is wrong with it.</summary>
    public static string? Problem(IReadOnlyList<int> levels)
    {
        var h1 = levels.Count(l => l == 1);
        if (h1 != 1) return $"expected exactly one h1, found {h1} (outline: {Describe(levels)})";
        if (levels[0] != 1) return $"the h1 must be the first heading (outline: {Describe(levels)})";
        for (var i = 1; i < levels.Count; i++)
            if (levels[i] > levels[i - 1] + 1)
                return $"level skipped: h{levels[i - 1]} is followed by h{levels[i]} (outline: {Describe(levels)})";
        return null;
    }

    public static string Describe(IEnumerable<int> levels) => string.Join(" ", levels.Select(l => "h" + l));
}

/// <summary>The rules themselves, on markup written out by hand.</summary>
public class HeadingOutlineRuleTests
{
    [Theory]
    [InlineData(new[] { 1 })]
    [InlineData(new[] { 1, 2, 2, 3, 3, 2, 3 })]
    [InlineData(new[] { 1, 2, 3, 4, 2 })]
    public void A_sound_outline_has_no_problem(int[] levels) =>
        Assert.Null(HeadingOutline.Problem(levels));

    [Theory]
    [InlineData(new int[] { })]
    [InlineData(new[] { 2, 2 })]
    [InlineData(new[] { 1, 2, 1 })]
    public void Zero_or_two_h1_is_a_problem(int[] levels) =>
        Assert.Contains("exactly one h1", HeadingOutline.Problem(levels));

    [Fact]
    public void The_h1_must_come_first() =>
        Assert.Contains("first heading", HeadingOutline.Problem([2, 1]));

    [Theory]
    [InlineData(new[] { 1, 3 })]
    [InlineData(new[] { 1, 2, 4 })]
    public void A_skipped_level_is_a_problem(int[] levels) =>
        Assert.Contains("level skipped", HeadingOutline.Problem(levels));
}

/// <summary>PageHeading and SectionHeading: the elements, the classes they keep and the range of levels.</summary>
public class HeadingComponentTests : IDisposable
{
    private readonly BunitContext _ctx = new();

    public void Dispose() => _ctx.Dispose();

    // ---- PageHeading ---------------------------------------------------------------------------

    [Fact]
    public void PageHeading_renders_one_h1_with_the_text()
    {
        var cut = _ctx.Render<PageHeading>(p => p.AddChildContent("Settings"));

        var h1 = cut.Find("h1");
        Assert.Equal("Settings", h1.TextContent);
        Assert.Single(cut.FindAll("h1"));
    }

    [Fact]
    public void PageHeading_can_take_the_focus_by_script_only()
    {
        // FocusOnNavigate focuses it after a navigation; -1 keeps it out of the tab order.
        var cut = _ctx.Render<PageHeading>(p => p.AddChildContent("Settings"));

        Assert.Equal("-1", cut.Find("h1").GetAttribute("tabindex"));
    }

    [Fact]
    public void PageHeading_has_no_class_of_its_own_unless_asked()
    {
        var cut = _ctx.Render<PageHeading>(p => p.AddChildContent("Settings"));

        Assert.Null(cut.Find("h1").GetAttribute("class"));
    }

    [Fact]
    public void PageHeading_hidden_is_visually_hidden_but_still_an_h1()
    {
        var cut = _ctx.Render<PageHeading>(p => p.Add(c => c.Hidden, true).AddChildContent("Calendar"));

        var h1 = cut.Find("h1");
        Assert.Equal("visually-hidden", h1.GetAttribute("class"));
        Assert.Equal("Calendar", h1.TextContent);
    }

    [Fact]
    public void PageHeading_keeps_the_callers_class_and_attributes()
    {
        var cut = _ctx.Render<PageHeading>(p => p
            .Add(c => c.Hidden, true)
            .Add(c => c.Class, "page-title")
            .AddUnmatched("id", "page-h1")
            .AddChildContent("Calendar"));

        var h1 = cut.Find("h1");
        Assert.Equal("visually-hidden page-title", h1.GetAttribute("class"));
        Assert.Equal("page-h1", h1.Id);
    }

    // ---- SectionHeading ------------------------------------------------------------------------

    [Fact]
    public void SectionHeading_is_an_h2_with_the_setup_label_look_by_default()
    {
        var cut = _ctx.Render<SectionHeading>(p => p.AddChildContent("Theme"));

        var h2 = cut.Find("h2");
        Assert.Equal("ss-label", h2.GetAttribute("class"));
        Assert.Equal("Theme", h2.TextContent);
    }

    [Theory]
    [InlineData(SectionHeadingVariant.SetupLabel, "ss-label")]
    [InlineData(SectionHeadingVariant.CardLabel, "card-label")]
    [InlineData(SectionHeadingVariant.Inherit, "sl-heading-plain")]
    public void SectionHeading_keeps_the_class_of_the_div_it_replaces(SectionHeadingVariant variant, string expected)
    {
        var cut = _ctx.Render<SectionHeading>(p => p.Add(c => c.Variant, variant).AddChildContent("x"));

        Assert.Equal(expected, cut.Find("h2").GetAttribute("class"));
    }

    [Theory]
    [InlineData(2, "h2")]
    [InlineData(3, "h3")]
    [InlineData(4, "h4")]
    public void SectionHeading_renders_the_requested_level(int level, string tag)
    {
        var cut = _ctx.Render<SectionHeading>(p => p.Add(c => c.Level, level).AddChildContent("x"));

        Assert.Single(cut.FindAll(tag));
        Assert.Single(cut.FindAll("h1, h2, h3, h4, h5, h6"));
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(0, 2)]
    [InlineData(1, 2)] // never an h1: that is PageHeading
    [InlineData(5, 4)]
    [InlineData(99, 4)]
    public void SectionHeading_moves_a_level_outside_the_range_into_it(int requested, int rendered)
    {
        Assert.Equal(rendered, SectionHeading.ClampLevel(requested));

        var cut = _ctx.Render<SectionHeading>(p => p.Add(c => c.Level, requested).AddChildContent("x"));
        Assert.Single(cut.FindAll("h" + rendered));
    }

    [Fact]
    public void SectionHeading_passes_id_style_and_extra_classes_through()
    {
        var cut = _ctx.Render<SectionHeading>(p => p
            .Add(c => c.Id, "card-title")
            .Add(c => c.Class, "extra")
            .AddUnmatched("style", "margin-top:1rem")
            .AddChildContent("Theme"));

        var h2 = cut.Find("h2");
        Assert.Equal("card-title", h2.Id);
        Assert.Equal("ss-label extra", h2.GetAttribute("class"));
        Assert.Equal("margin-top:1rem", h2.GetAttribute("style"));
    }

    [Fact]
    public void SectionHeading_without_an_id_renders_no_id_attribute()
    {
        var cut = _ctx.Render<SectionHeading>(p => p.AddChildContent("Theme"));

        Assert.False(cut.Find("h2").HasAttribute("id"));
    }
}
