// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Bunit;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>The Setup page offers "Edit programme" for the active custom programme only (the built-in
/// one has no row to edit), opens the editor on its structure, and shows the new state after a save.
/// Texts render as their keys in these tests (see AiConsentFixtures.Register).</summary>
public class SetupEditProgrammeTests : PageBunitTest
{
    private static readonly StudyProgramSummaryDto BuiltIn = new() { Id = null, Name = "Built-in", IsBuiltIn = true };

    private static StudyProgramStructureDto Structure(int version, string name) => new()
    {
        Id = 7,
        Name = name,
        Version = version,
        Courses = [new() { Id = 100001, Semester = 1, Name = "Analysis", Ects = 5, Color = "#112233", Icon = "📚" }],
    };

    private IRenderedComponent<Setup> RenderSetup(int? activeProgramId, Action<ScriptedServer>? script = null)
    {
        Arrange(server =>
        {
            server.OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = activeProgramId })
                .OnJson("GET api/studyprograms", new[] { BuiltIn, new StudyProgramSummaryDto { Id = 7, Name = "Mine", Version = 4 } });
            script?.Invoke(server);
        });
        return Render<Setup>();
    }

    [Fact]
    public void ACustomProgramme_CanBeEdited()
    {
        var cut = RenderSetup(activeProgramId: 7);

        var button = cut.WaitForElement(".btn-edit-programme", ChainTimeout);

        Assert.Contains("EditProgramButton", button.TextContent);
    }

    [Fact]
    public void TheBuiltInProgramme_IsNeverOfferedForEditing()
    {
        var cut = RenderSetup(activeProgramId: null);
        cut.WaitForElement(".btn-dismiss-programme", ChainTimeout);

        Assert.Empty(cut.FindAll(".btn-edit-programme"));
    }

    [Fact]
    public void TheEditButton_OpensTheEditorOnTheProgrammesStructure()
    {
        var server = default(ScriptedServer);
        var cut = RenderSetup(7, s =>
        {
            server = s;
            s.OnJson("GET api/studyprograms/7/structure", Structure(4, "Mine"));
        });

        cut.WaitForElement(".btn-edit-programme", ChainTimeout).Click();
        cut.WaitForElement("dialog .apm-section", ChainTimeout);

        Assert.Equal(1, server!.Count("GET api/studyprograms/7/structure"));
        Assert.Equal("Analysis", cut.Find("dialog .apm-course-name").TextContent);
    }

    [Fact]
    public void AfterASave_TheSwitcherShowsTheNewName_AndTheSaveIsAnnounced()
    {
        var saved = false;
        var cut = RenderSetup(7, s => s
            .OnJson("GET api/studyprograms/7/structure", Structure(4, "Mine"))
            .On("PUT api/studyprograms/7", _ =>
            {
                saved = true;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Structure(5, "Renamed")) };
            })
            .On("GET api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[] { BuiltIn, new StudyProgramSummaryDto { Id = 7, Name = saved ? "Renamed" : "Mine", Version = saved ? 5 : 4 } }),
            }));
        cut.WaitForElement(".btn-edit-programme", ChainTimeout).Click();
        cut.WaitForElement("dialog .apm-section", ChainTimeout);
        cut.Find("dialog input[maxlength='100']").Input("Renamed");

        cut.Find("dialog .modal-footer .btn-primary").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("dialog"));
            Assert.Contains("Renamed", cut.Find(".programme-select").TextContent);
            Assert.Contains("ProgramSavedMessage", cut.Find("[role=status]").TextContent);
        }, ChainTimeout);
    }

    [Fact]
    public void TheCourseGrid_DoesNotOfferAnArchivedCourse()
    {
        var cut = RenderSetup(7, s => s.OnJson("GET api/courses", new[]
        {
            new CourseDto { Id = 100001, Semester = 1, Name = "Analysis", Ects = 5 },
            new CourseDto { Id = 100002, Semester = 1, Name = "Archived one", Ects = 5, ArchivedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc) },
        }));

        cut.WaitForAssertion(() => Assert.Contains("Analysis", cut.Markup), ChainTimeout);

        Assert.DoesNotContain("Archived one", cut.Find(".course-grid").TextContent);
    }

    [Fact]
    public void AnArchiveInTheOpenEditor_RefreshesTheSwitcherAndTheCourses_WithoutClosingTheDialog()
    {
        var archived = false;
        var cut = RenderSetup(7, s => s
            .OnJson("GET api/studyprograms/7/structure", Structure(4, "Mine"))
            .On("POST api/studyprograms/7/courses/100001/archive", _ =>
            {
                archived = true;
                var after = Structure(5, "Mine");
                after.Courses[0].ArchivedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(after) };
            })
            .On("GET api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[] { BuiltIn, new StudyProgramSummaryDto { Id = 7, Name = "Mine", Version = archived ? 5 : 4 } }),
            })
            .On("GET api/courses", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[]
                {
                    new CourseDto { Id = 100001, Semester = 1, Name = "Analysis", Ects = 5, ArchivedAt = archived ? new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc) : null },
                }),
            }));
        cut.WaitForElement(".btn-edit-programme", ChainTimeout).Click();
        cut.WaitForElement("dialog .apm-section", ChainTimeout);
        cut.Find("dialog .apm-course-edit").Click();

        cut.Find("dialog .apm-course-edit-actions .btn-secondary").Click(); // Archive

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("dialog"));                       // the editor stays open
            Assert.Empty(cut.FindAll("dialog .apm-course-list"));         // the course left the editable list
            Assert.Single(cut.FindAll("dialog .apm-archived-list li"));   // and sits in the archived section
            Assert.DoesNotContain("Analysis", cut.Find(".course-grid").TextContent); // the page behind dropped it too
        }, ChainTimeout);
    }
}
