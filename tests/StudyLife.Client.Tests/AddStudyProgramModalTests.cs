// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using StudyLife.Client.Components.Setup;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// The create-programme form no longer carries its own validation: what is valid is decided by
/// StudyProgramRules (the code the server runs too) and the form only maps the outcome to its own
/// texts. Texts render as their keys here (see AiConsentFixtures.Register).
/// </summary>
public class AddStudyProgramModalTests : ConsentBunitTest
{
    private readonly ScriptedServer _server = new ScriptedServer()
        .On("POST api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new StudyProgramSummaryDto { Id = 9, Name = "Created" }),
        });

    private StudyProgramSummaryDto? _created;

    private IRenderedComponent<AddStudyProgramModal> RenderModal()
    {
        AiConsentFixtures.Register(Ctx, _server);
        return Render<AddStudyProgramModal>(p => p
            .Add(c => c.OnCreated, (StudyProgramSummaryDto s) => _created = s));
    }

    private static void Submit(IRenderedComponent<AddStudyProgramModal> cut) =>
        cut.Find(".modal-footer .btn-primary").Click();

    private static void AddCourse(IRenderedComponent<AddStudyProgramModal> cut, string name)
    {
        cut.Find(".apm-course-form input.input").Input(name);
        cut.Find(".apm-course-form-actions .btn-secondary").Click();
    }

    [Fact]
    public void SubmittingAnEmptyForm_ShowsBothErrors_AndSendsNothing()
    {
        var cut = RenderModal();

        Submit(cut);

        Assert.Contains("ProgramErrorNameRequired", cut.Markup);
        Assert.Contains("ProgramErrorNoCourses", cut.Markup);
        Assert.Equal(0, _server.Count("POST api/studyprograms"));
    }

    [Fact]
    public void AddCourse_IsEnabledAsSoonAsACourseNameIsTyped()
    {
        // Found in the v5.16.2 device test: typing the name re-rendered only the course form, so the
        // button's disabled state (decided by the editor) stayed as it was and "+ Add course" never enabled.
        var cut = RenderModal();
        var addButton = () => cut.Find(".apm-course-form-actions .btn-secondary");
        Assert.True(addButton().HasAttribute("disabled"));

        cut.Find(".apm-course-form input.input").Input("Analysis");

        Assert.False(addButton().HasAttribute("disabled"));

        cut.Find(".apm-course-form input.input").Input("   ");

        Assert.True(addButton().HasAttribute("disabled"));
    }

    [Fact]
    public void ANameButNoCourse_ShowsOnlyTheCourseError()
    {
        var cut = RenderModal();
        cut.Find("input[maxlength]").Input("My programme");

        Submit(cut);

        Assert.DoesNotContain("ProgramErrorNameRequired", cut.Markup);
        Assert.Contains("ProgramErrorNoCourses", cut.Markup);
    }

    [Fact]
    public void AGroupWithAQuotaBelowOne_IsRefusedWithTheGroupError()
    {
        var cut = RenderModal();
        cut.Find(".apm-add-group input.input").Input("Wahl");
        cut.Find(".apm-add-group input[type=number]").Change("0");

        cut.Find(".apm-add-group .btn-secondary").Click();

        Assert.Contains("ProgramErrorGroupInvalid", cut.Markup);
        Assert.Empty(cut.FindAll(".apm-group-row"));
    }

    [Fact]
    public void ADuplicateGroup_IsRefusedIgnoringCase()
    {
        var cut = RenderModal();
        void AddGroup(string name)
        {
            cut.Find(".apm-add-group input.input").Input(name);
            cut.Find(".apm-add-group .btn-secondary").Click();
        }

        AddGroup("Wahl");
        AddGroup("WAHL");

        Assert.Single(cut.FindAll(".apm-group-row"));
        Assert.Contains("ProgramErrorDuplicateGroup", cut.Markup);
    }

    [Fact]
    public async Task AValidForm_PostsTheNormalisedStructure_AndReportsTheCreatedProgramme()
    {
        var cut = RenderModal();
        cut.Find("input[maxlength]").Input("  My programme  ");
        AddCourse(cut, "  Analysis ");

        Submit(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_created), ChainTimeout);

        Assert.Equal(9, _created!.Id);
        using var body = JsonDocument.Parse(Assert.Single(_server.Bodies));
        Assert.Equal("My programme", body.RootElement.GetProperty("name").GetString());
        var course = Assert.Single(body.RootElement.GetProperty("courses").EnumerateArray());
        Assert.Equal("Analysis", course.GetProperty("name").GetString());
        Assert.Equal(1, course.GetProperty("semester").GetInt32());
        Assert.Equal(StudyProgramRules.DefaultColor, course.GetProperty("color").GetString());
    }
}
