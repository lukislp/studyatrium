// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// There is no built-in programme any more: an account without programmes sees an empty state with
/// both ways to get one (build it, or start from a template), "start from template" makes the
/// user's own copy and activates it, and the old hide/restore controls are gone. Texts render as
/// their keys in these tests (see AiConsentFixtures.Register).
/// </summary>
public class SetupProgrammeTemplateTests : PageBunitTest
{
    private static readonly StudyProgramTemplateDto Template = new()
    {
        Key = "applied-ai",
        Name = "Applied Artificial Intelligence",
        CourseCount = 58,
        SemesterCount = 6,
        TotalEcts = 180,
    };

    [Fact]
    public void WithoutProgrammes_TheEmptyStateOffersBothWaysToStart()
    {
        Arrange(server => server.OnJson("GET api/studyprograms", Array.Empty<StudyProgramSummaryDto>()));
        var cut = Render<Setup>();

        var empty = cut.WaitForElement(".programme-empty", ChainTimeout);

        Assert.Contains("ProgrammeEmptyDesc", empty.TextContent);
        Assert.Contains("AddProgramButton", cut.Find(".btn-add-programme").TextContent);
        Assert.Contains("ProgramFromTemplateButton", cut.Find(".btn-template-programme").TextContent);
        Assert.Empty(cut.FindAll(".programme-select"));
        Assert.Empty(cut.FindAll(".btn-edit-programme"));
    }

    [Fact]
    public void TheHideAndRestoreControlsOfTheBuiltInProgramme_AreGone()
    {
        Arrange(server => server
            .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = 7 })
            .OnJson("GET api/studyprograms", new[] { new StudyProgramSummaryDto { Id = 7, Name = "Mine" } }));
        var cut = Render<Setup>();

        cut.WaitForElement(".btn-delete-programme", ChainTimeout);

        Assert.Empty(cut.FindAll(".btn-dismiss-programme"));
        Assert.Empty(cut.FindAll(".btn-restore-programme"));
        Assert.Empty(cut.FindAll(".programme-empty"));
    }

    [Fact]
    public void WithProgrammesButNoneActive_TheSwitcherSaysSo()
    {
        Arrange(server => server
            .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = null })
            .OnJson("GET api/studyprograms", new[] { new StudyProgramSummaryDto { Id = 7, Name = "Mine" } }));
        var cut = Render<Setup>();

        cut.WaitForElement(".programme-select", ChainTimeout);
        var options = cut.FindAll(".programme-select option");

        Assert.Equal(2, options.Count);
        Assert.Equal("", options[0].GetAttribute("value"));
        Assert.Contains("ProgrammeNoneOption", options[0].TextContent);
    }

    [Fact]
    public void StartFromTemplate_CreatesTheCopy_ActivatesIt_AndAnnouncesIt()
    {
        var created = false;
        var copy = new StudyProgramSummaryDto { Id = 9, Name = "Applied Artificial Intelligence" };
        var server = Arrange(s => s
            .OnJson("GET api/studyprograms/templates", new[] { Template })
            .On("GET api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(created ? new[] { copy } : Array.Empty<StudyProgramSummaryDto>()),
            })
            .On("POST api/studyprograms/from-template", _ =>
            {
                created = true;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(copy) };
            })
            .On("PUT api/settings", request => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(request.Content!.ReadAsStringAsync().Result, System.Text.Encoding.UTF8, "application/json"),
            }));
        var cut = Render<Setup>();
        cut.WaitForElement(".btn-template-programme", ChainTimeout).Click();

        var use = cut.WaitForElement("dialog .btn-use-template", ChainTimeout);
        Assert.Contains("Applied Artificial Intelligence", cut.Find("dialog .template-name").TextContent);
        // The button names its template for screen readers, the list shows the summary.
        Assert.Equal("TemplateUseButtonFor", use.GetAttribute("aria-label"));
        use.Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("dialog")), ChainTimeout);
        var request = server.Bodies.Single(b => b.Contains("templateKey", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("applied-ai", JsonDocument.Parse(request).RootElement.GetProperty("templateKey").GetString());
        cut.WaitForAssertion(() => Assert.Contains(server.Bodies, b => b.Contains("\"activeStudyProgramId\":9")), ChainTimeout);
        var message = cut.WaitForElement("[role=status]", ChainTimeout);
        Assert.Contains("TemplateCreatedMessage", message.TextContent);
    }

    [Fact]
    public void AFailedCopy_KeepsTheDialogOpen_AndSaysSoAsAnAlert()
    {
        Arrange(server => server
            .OnJson("GET api/studyprograms", Array.Empty<StudyProgramSummaryDto>())
            .OnJson("GET api/studyprograms/templates", new[] { Template })
            .On("POST api/studyprograms/from-template", _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var cut = Render<Setup>();
        cut.WaitForElement(".btn-template-programme", ChainTimeout).Click();

        cut.WaitForElement("dialog .btn-use-template", ChainTimeout).Click();

        var alert = cut.WaitForElement("dialog [role=alert]", ChainTimeout);
        Assert.Contains("TemplateCreateFailed", alert.TextContent);
    }

    [Fact]
    public void DeletingTheActiveProgramme_ReadsTheSettingsTheServerChanged()
    {
        var deleted = false;
        var mine = new StudyProgramSummaryDto { Id = 7, Name = "Mine" };
        var other = new StudyProgramSummaryDto { Id = 8, Name = "Other" };
        Arrange(server => server
            .On("GET api/settings", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                // The server moved the active programme to the remaining one.
                Content = JsonContent.Create(new UserSettingsDto { ActiveStudyProgramId = deleted ? 8 : 7, Version = deleted ? 2 : 1 }),
            })
            .On("GET api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(deleted ? new[] { other } : new[] { mine, other }),
            })
            .On("DELETE api/studyprograms/7", _ =>
            {
                deleted = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }));
        var cut = Render<Setup>();
        cut.WaitForElement(".btn-delete-programme", ChainTimeout).Click();

        cut.WaitForElement("dialog .btn-danger", ChainTimeout).Click();

        cut.WaitForAssertion(() =>
        {
            var options = cut.FindAll(".programme-select option");
            Assert.Single(options);
            Assert.Equal("8", cut.Find(".programme-select").GetAttribute("value"));
        }, ChainTimeout);
    }
}
