// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.JSInterop;
using StudyLife.Client.Components.Setup;
using StudyLife.Client.Services;

namespace StudyLife.Client.Tests;

/// <summary>The text size option model (enum, attribute value, scale factor) and its contract with base.css
/// and js/text-size.js, which only a test can keep in step.</summary>
public class TextSizeModelTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }

    private static string Client(params string[] parts) => RepoFile(["src", "StudyLife.Client", .. parts]);

    [Theory]
    [InlineData(TextSize.System, "system")]
    [InlineData(TextSize.Small, "s")]
    [InlineData(TextSize.Medium, "m")]
    [InlineData(TextSize.Large, "l")]
    [InlineData(TextSize.ExtraLarge, "xl")]
    [InlineData(TextSize.ExtraExtraLarge, "xxl")]
    public void Every_option_has_its_own_key_that_reads_back(TextSize size, string key)
    {
        Assert.Equal(key, TextSizes.ToKey(size));
        Assert.Equal(size, TextSizes.FromKey(key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("huge")]
    [InlineData("system")]
    [InlineData("12")]
    public void An_unknown_or_missing_value_means_system(string? key)
        => Assert.Equal(TextSize.System, TextSizes.FromKey(key));

    [Fact]
    public void A_key_is_read_without_regard_to_case_or_padding() => Assert.Equal(TextSize.ExtraLarge, TextSizes.FromKey(" XL "));

    [Fact]
    public void The_options_are_listed_from_system_to_the_largest_with_growing_factors()
    {
        Assert.Equal(
            [TextSize.System, TextSize.Small, TextSize.Medium, TextSize.Large, TextSize.ExtraLarge, TextSize.ExtraExtraLarge],
            TextSizes.All);
        var factors = TextSizes.All.Where(TextSizes.IsOverride).Select(TextSizes.ScaleFactor).ToArray();
        Assert.Equal(factors.OrderBy(f => f), factors);
        Assert.Equal(1.0, TextSizes.ScaleFactor(TextSize.Medium)); // Medium is the size the app always had
        Assert.Equal(2.0, TextSizes.ScaleFactor(TextSize.ExtraExtraLarge)); // WCAG 1.4.4: 200 %
    }

    [Fact]
    public void System_is_the_only_option_that_does_not_override()
    {
        Assert.False(TextSizes.IsOverride(TextSize.System));
        Assert.All(TextSizes.All.Where(s => s != TextSize.System), s => Assert.True(TextSizes.IsOverride(s)));
        Assert.Equal(1.0, TextSizes.ScaleFactor(TextSize.System));
    }

    [Fact]
    public void Base_css_has_one_rule_per_override_with_the_factor_of_the_model()
    {
        var css = Client("wwwroot", "css", "base.css");
        foreach (var size in TextSizes.All.Where(TextSizes.IsOverride))
        {
            var rule = new Regex($@":root\[{TextSizes.Attribute}=""{TextSizes.ToKey(size)}""\]\s*\{{\s*--text-scale:\s*([0-9.]+);\s*\}}");
            var match = rule.Match(css);
            Assert.True(match.Success, $"base.css has no rule for {TextSizes.ToKey(size)}");
            Assert.Equal(TextSizes.ScaleFactor(size), double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
        }
        // No rule for a key the model does not know, and none for "system" (that is the absence of the attribute).
        var keys = Regex.Matches(css, $@":root\[{TextSizes.Attribute}=""([^""]+)""\]").Select(m => m.Groups[1].Value);
        Assert.Equal(TextSizes.All.Where(TextSizes.IsOverride).Select(TextSizes.ToKey).Order(), keys.Order());
    }

    [Fact]
    public void The_root_font_size_is_a_percentage_times_the_scale_so_the_browsers_own_size_counts()
    {
        var css = Client("wwwroot", "css", "base.css");
        Assert.Contains("html { font-size: calc(93.75% * var(--text-scale)); }", css);
        Assert.DoesNotContain("font-size: 15px", css);
        Assert.Contains("--text-scale: var(--text-scale-system);", css);
    }

    [Fact]
    public void The_script_uses_the_same_attribute_storage_key_and_override_keys_as_the_model()
    {
        var js = Client("wwwroot", "js", "text-size.js");
        Assert.Contains($"var KEY = '{TextSizes.StorageKey}';", js);
        Assert.Contains($"var ATTRIBUTE = '{TextSizes.Attribute}';", js);
        var keys = TextSizes.All.Where(TextSizes.IsOverride).Select(s => $"'{TextSizes.ToKey(s)}'");
        Assert.Contains($"var OVERRIDES = [{string.Join(", ", keys)}];", js);
        foreach (var function in new[] { "applyTextSize", "getTextSize", "setSystemTextScale" })
            Assert.Contains($"window.{function} = ", js);
    }

    [Fact]
    public void The_script_runs_in_the_head_before_the_stylesheets_so_there_is_no_flash()
    {
        var html = Client("wwwroot", "index.html");
        var script = html.IndexOf("js/text-size.js", StringComparison.Ordinal);
        Assert.True(script > 0, "index.html does not load js/text-size.js");
        Assert.True(script < html.IndexOf("css/base.css", StringComparison.Ordinal), "text-size.js must come before the first stylesheet");
        Assert.True(script < html.IndexOf("</head>", StringComparison.Ordinal), "text-size.js must be in the head");
    }

    [Fact]
    public void The_tab_bar_height_is_one_rem_token_used_everywhere_instead_of_64px()
    {
        var base_ = Client("wwwroot", "css", "base.css");
        var responsive = Client("wwwroot", "css", "responsive.css");
        Assert.Matches(@"--tabbar-h:\s*[0-9.]+rem;", base_);
        Assert.DoesNotContain("64px", responsive);
        Assert.Contains("var(--tabbar-h)", responsive);
        Assert.Contains("bottom: calc(var(--tabbar-h) + 0.75rem);", responsive);
    }

    [Fact]
    public void A_scrolling_list_inside_a_modal_body_keeps_its_height_instead_of_being_squeezed_away()
    {
        // .modal-body is a scrolling column; a child with its own overflow (.pdm-list) has min-height 0 and
        // collapsed to a few pixels at 200 % text, hiding the passkeys. tests/a11y/text-scale-reflow.spec.mjs
        // measures it in a browser; this keeps the one shared rule from being dropped.
        var shared = Client("wwwroot", "css", "shared.css");
        Assert.Matches(@"\.modal-body\s*>\s*\*\s*\{\s*flex-shrink:\s*0;\s*\}", shared);
    }

    [Fact]
    public void The_buttons_of_a_modal_footer_wrap_instead_of_overflowing_to_the_left()
    {
        // At 200 % text two footer buttons are wider than the panel; with justify-content: flex-end and no
        // wrapping the first one (Cancel in the server switch dialog) was cut off on the left.
        var shared = Client("wwwroot", "css", "shared.css");
        Assert.Matches(@"\.modal-footer\s*\{[^}]*flex-wrap:\s*wrap;", shared);
    }

    [Fact]
    public void No_font_size_in_the_stylesheets_is_below_the_floor_or_in_pixels()
    {
        var sheets = new[] { "base.css", "shared.css", "responsive.css", "calendar.css", "dashboard.css", "focus.css", "notes.css",
            "planner.css", "progressshare.css", "setup.css", "stats.css" };
        var small = new Regex(@"font-size:\s*(\d*\.?\d+)rem");
        foreach (var sheet in sheets)
        {
            var css = Client("wwwroot", "css", sheet);
            foreach (Match m in small.Matches(css))
                Assert.True(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) >= 0.75, $"{sheet}: {m.Value} is below the 0.75rem floor, use var(--fs-xs)");
            // A pixel size does not follow the text size; the only ones left are the 16 px iOS no-zoom floor of inputs.
            foreach (Match m in Regex.Matches(css, @"font-size:\s*(\d+)px"))
                Assert.Fail($"{sheet}: {m.Value} does not scale with the text size");
        }
    }

    [Fact]
    public void Truncated_text_is_clamped_to_two_lines_instead_of_cut_to_one_with_an_ellipsis()
    {
        var shared = Client("wwwroot", "css", "shared.css");
        var rule = Regex.Match(shared, @"\.truncate\s*\{([^}]*)\}").Groups[1].Value;
        Assert.Contains("-webkit-line-clamp: 2;", rule);
        Assert.Contains("overflow-wrap: anywhere;", rule);
        foreach (var sheet in new[] { "base.css", "calendar.css", "stats.css", "setup.css", "notes.css", "planner.css" })
            Assert.DoesNotContain("text-overflow: ellipsis", Client("wwwroot", "css", sheet));
    }

    [Fact]
    public void A_calendar_session_block_is_exactly_its_span_so_neighbours_never_overlap()
    {
        var calendar = Client("wwwroot", "css", "calendar.css");
        var rule = Regex.Match(calendar, @"\.cal-session\s*\{([^}]*)\}").Groups[1].Value;
        Assert.Contains("top: calc(var(--at) * var(--min-px));", rule);
        Assert.Contains("height: calc(var(--len) * var(--min-px));", rule);
        Assert.Contains("overflow: hidden;", rule);
        Assert.DoesNotContain("min-height", rule);
    }

    [Fact]
    public void The_calendar_grid_is_measured_in_the_rem_based_minute_token_never_in_pixels()
    {
        var baseCss = Client("wwwroot", "css", "base.css");
        Assert.Matches(@"--hour-h:\s*4rem;", baseCss);
        Assert.Contains("--min-px: calc(var(--hour-h) / 60);", baseCss);

        var calendar = Client("wwwroot", "css", "calendar.css");
        Assert.DoesNotContain("1440", calendar);
        foreach (var selector in new[] { @"\.cal-grid", @"\.cal-hours", @"\.day-body" })
        {
            var rule = Regex.Match(calendar, selector + @"\s*\{([^}]*)\}").Groups[1].Value;
            Assert.Matches(@"(min-)?height:\s*calc\(var\(--grid-minutes\) \* var\(--min-px\)\);", rule);
        }
        foreach (var selector in new[] { @"\.cal-now-line", @"\.hour-label" })
            Assert.Contains("top: calc(var(--at) * var(--min-px));", Regex.Match(calendar, selector + @"\s*\{([^}]*)\}").Groups[1].Value);
    }

    [Fact]
    public void A_short_compact_block_keeps_to_one_line_of_the_scaled_text()
    {
        var calendar = Client("wwwroot", "css", "calendar.css");
        Assert.Matches(@"\.cal-session-compact \.cs-name \{[^}]*-webkit-line-clamp: 1;", calendar);
        Assert.Contains("min-height: calc(var(--fs-xs) * var(--cs-lh));", calendar);
    }
}

public class SetupTextSizeCardTests : BunitContext
{
    public SetupTextSizeCardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.SetupVoid("applyTextSize", _ => true).SetVoidResult();
    }

    private IRenderedComponent<SetupTextSizeCard> RenderCard(string? stored = null)
    {
        JSInterop.Setup<string?>("getTextSize").SetResult(stored);
        return this.RenderSettled<SetupTextSizeCard>(p => p
            .Add(c => c.Label, "Text size")
            .Add(c => c.Desc, "Follows your device by default.")
            .Add(c => c.Preview, "Sample text")
            .Add(c => c.OptionLabel, size => size switch
            {
                TextSize.System => "System",
                TextSize.Small => "Small",
                TextSize.Medium => "Medium",
                TextSize.Large => "Large",
                TextSize.ExtraLarge => "Extra large",
                _ => "Largest",
            }));
    }

    private string[] Sent() => JSInterop.Invocations.Where(i => i.Identifier == "applyTextSize").Select(i => (string)i.Arguments[0]!).ToArray();

    private static string Chosen(IRenderedComponent<SetupTextSizeCard> cut) => cut.Find("option[selected]").GetAttribute("value")!;

    [Fact]
    public void The_control_is_a_named_described_select_with_all_six_options_and_a_preview_line()
    {
        var cut = RenderCard();

        var select = cut.Find("select");
        // Named by aria-label with the heading's text (see the card's comment on why not aria-labelledby).
        Assert.Equal("Text size", select.GetAttribute("aria-label"));
        Assert.Equal("text-size-desc", select.GetAttribute("aria-describedby"));
        Assert.Equal("Text size", cut.Find("#text-size-heading").TextContent);
        Assert.Equal(["system", "s", "m", "l", "xl", "xxl"], cut.FindAll("option").Select(o => o.GetAttribute("value")!).ToArray());
        Assert.Equal("System", cut.Find("option[value=system]").TextContent);
        Assert.Equal("Sample text", cut.Find(".text-size-preview").TextContent);
        Assert.Equal("system", Chosen(cut));
    }

    [Fact]
    public void Choosing_a_size_applies_and_persists_it_through_the_script()
    {
        var cut = RenderCard();

        cut.Find("select").Change("xl");

        Assert.Equal(["xl"], Sent());
        Assert.Equal("xl", Chosen(cut));
    }

    [Fact]
    public void Choosing_system_sends_system_which_removes_the_override_and_the_stored_value()
    {
        var cut = RenderCard();

        cut.Find("select").Change("xxl");
        cut.Find("select").Change("system");

        Assert.Equal(["xxl", "system"], Sent());
        Assert.Equal("system", Chosen(cut));
    }

    [Fact]
    public void The_stored_choice_is_shown_when_the_page_opens()
    {
        var cut = RenderCard(stored: "l");

        Assert.Equal("l", Chosen(cut));
        Assert.Empty(Sent()); // reading the choice does not write it back
    }

    [Fact]
    public void An_unknown_value_falls_back_to_system()
    {
        var cut = RenderCard();

        cut.Find("select").Change("giant");

        Assert.Equal(["system"], Sent());
    }
}

public class TextSizeInteropTests : BunitContext
{
    [Fact]
    public async Task A_host_without_the_script_means_system_and_changes_are_silently_ignored()
    {
        JSInterop.Setup<string?>("getTextSize").SetException(new JSException("getTextSize is not defined"));
        JSInterop.SetupVoid("applyTextSize", _ => true).SetException(new JSException("applyTextSize is not defined"));
        var js = JSInterop.JSRuntime;

        Assert.Equal(TextSize.System, await TextSizeInterop.GetAsync(js));
        await TextSizeInterop.SetAsync(js, TextSize.Large); // does not throw
    }
}

public class TextSizeFromSystemTests
{
    private sealed class AppPlatform : IClientPlatform
    {
        public string Name => "ios";
        public bool TextSizeFromSystem => true;
    }

    [Fact]
    public void The_browser_keeps_the_picker_and_a_shell_can_take_it_away()
    {
        IClientPlatform browser = new BrowserClientPlatform();
        IClientPlatform app = new AppPlatform();
        Assert.False(browser.TextSizeFromSystem);
        Assert.True(app.TextSizeFromSystem);
    }

    [Fact]
    public void Setup_shows_the_card_only_where_the_system_does_not_decide()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var setup = File.ReadAllText(Path.Combine(dir!.FullName, "src", "StudyLife.Client", "Pages", "Setup.razor"));
        Assert.Matches(@"@if \(!Platform\.TextSizeFromSystem\)\s*\{\s*<SetupTextSizeCard", setup);
    }
}
