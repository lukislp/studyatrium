// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using StudyLife.Client.Components.Setup;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// The edit dialog of a custom programme: prefilled from GET structure, sent back as one PUT with the
/// loaded version, a 409 answered with a message and an explicit reload instead of an overwrite, and the
/// shared rules shown next to the field that breaks them. Texts render as their keys here (see
/// AiConsentFixtures.Register).
/// </summary>
public class EditStudyProgramModalTests : ConsentBunitTest
{
    private const int ProgramId = 7;
    private const string StructureRoute = "GET api/studyprograms/7/structure";
    private const string UpdateRoute = "PUT api/studyprograms/7";

    private static StudyProgramStructureDto Structure(int version = 4, string name = "Mine") => new()
    {
        Id = ProgramId,
        Name = name,
        Version = version,
        Groups = [new() { Id = 70, Name = "Wahl", EctsQuota = 10 }],
        Courses =
        [
            new() { Id = 100001, Semester = 1, Name = "Analysis", Code = "A1", Color = "#112233", Icon = "∫", Ects = 5, Topics = ["Limits", "Series"] },
            new() { Id = 100002, Semester = 3, Name = "Option", Ects = 5, Group = "Wahl", Color = "#445566", Icon = "📚" },
            new() { Id = 100003, Semester = 2, Name = "Old", Ects = 5, ArchivedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        ],
    };

    private readonly ScriptedServer _server = new();
    private StudyProgramStructureDto? _saved;
    private bool _closed;

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status) { Content = JsonContent.Create(body) };

    private IRenderedComponent<EditStudyProgramModal> RenderModal(StudyProgramStructureDto? loaded = null)
    {
        if (loaded != null) _server.OnJson(StructureRoute, loaded);
        _server.OnJson(UpdateRoute, Structure(5));
        AiConsentFixtures.Register(Ctx, _server);
        var cut = Render<EditStudyProgramModal>(p => p
            .Add(c => c.ProgramId, ProgramId)
            .Add(c => c.OnClose, () => _closed = true)
            .Add(c => c.OnSaved, (StudyProgramStructureDto s) => _saved = s));
        cut.WaitForElement(".apm-section", ChainTimeout);
        return cut;
    }

    private IRenderedComponent<EditStudyProgramModal> RenderLoaded() => RenderModal(Structure());

    private static void Save(IRenderedComponent<EditStudyProgramModal> cut) => cut.Find(".modal-footer .btn-primary").Click();

    private JsonElement SentBody()
    {
        var body = Assert.Single(_server.Bodies);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static IElement CourseRow(IRenderedComponent<EditStudyProgramModal> cut, string name) =>
        cut.FindAll(".apm-course-item").Single(i => i.QuerySelector(".apm-course-name")!.TextContent == name);

    private static void OpenCourse(IRenderedComponent<EditStudyProgramModal> cut, string name) =>
        CourseRow(cut, name).QuerySelector(".apm-course-edit")!.Click();

    [Fact]
    public void TheDialog_IsPrefilledFromTheStructure_WithoutArchivedCourses()
    {
        var cut = RenderLoaded();

        Assert.Equal("Mine", cut.Find("input[maxlength='100']").GetAttribute("value"));
        Assert.Equal(["Analysis", "Option"], cut.FindAll(".apm-course-name").Select(e => e.TextContent));
        Assert.Single(cut.FindAll(".apm-group-row"));
        Assert.Equal(3, cut.FindAll(".apm-semester").Count); // semester 2 is empty but shown
        Assert.Contains("ProgramEditArchivedNote", cut.Markup.Replace("{0}", "")); // the note is shown (text key)
    }

    [Fact]
    public void TheNameField_TakesTheInitialFocusOfTheDialog()
    {
        var cut = RenderLoaded();

        Assert.NotNull(cut.Find("input[maxlength='100']").GetAttribute("autofocus"));
    }

    [Fact]
    public void ASavedCourse_HasNoRemoveButton_ANewOneHas()
    {
        var cut = RenderLoaded();
        Assert.Empty(CourseRow(cut, "Analysis").QuerySelectorAll(".cm-delete:not(.apm-course-edit)"));

        var semester2 = cut.FindAll(".apm-semester")[1];
        semester2.QuerySelector(".apm-course-form input.input")!.Input("Algebra");
        semester2.QuerySelector(".apm-course-form-actions .btn-secondary")!.Click();

        Assert.Single(CourseRow(cut, "Algebra").QuerySelectorAll(".cm-delete:not(.apm-course-edit)"));
    }

    [Fact]
    public async Task AddingACourse_ToASemester_IsSentWithoutAnId_AndWithTheLoadedVersion()
    {
        var cut = RenderLoaded();
        var semester2 = cut.FindAll(".apm-semester")[1];
        semester2.QuerySelector(".apm-course-form input.input")!.Input("Algebra");
        semester2.QuerySelector(".apm-course-form-actions .btn-secondary")!.Click();

        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_saved), ChainTimeout);

        var body = SentBody();
        Assert.Equal(4, body.GetProperty("version").GetInt32());
        var added = body.GetProperty("courses").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Algebra");
        Assert.Equal(JsonValueKind.Null, added.GetProperty("id").ValueKind);
        Assert.Equal(2, added.GetProperty("semester").GetInt32());
        Assert.Equal(3, body.GetProperty("courses").GetArrayLength()); // archived "Old" is left out
    }

    [Fact]
    public async Task MovingACourse_ToAnotherSemester_IsSentWithItsId()
    {
        var cut = RenderLoaded();
        OpenCourse(cut, "Analysis");

        cut.Find(".apm-course-edit-panel .apm-input-semester select").Change("2");
        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_saved), ChainTimeout);

        var analysis = SentBody().GetProperty("courses").EnumerateArray().Single(c => c.GetProperty("id").ValueKind == JsonValueKind.Number && c.GetProperty("id").GetInt32() == 100001);
        Assert.Equal(2, analysis.GetProperty("semester").GetInt32());
    }

    [Fact]
    public async Task RenamingATopic_SendsThePreviousName()
    {
        var cut = RenderLoaded();
        OpenCourse(cut, "Analysis");

        cut.Find(".apm-course-edit-panel .apm-topic-row input").Input("Limes");
        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_saved), ChainTimeout);

        var topics = SentBody().GetProperty("courses").EnumerateArray().First().GetProperty("topics").EnumerateArray().ToList();
        Assert.Equal("Limes", topics[0].GetProperty("name").GetString());
        Assert.Equal("Limits", topics[0].GetProperty("previousName").GetString());
        Assert.Equal("Series", topics[1].GetProperty("previousName").GetString());
    }

    [Fact]
    public async Task AddingAndRemovingATopic_IsSent()
    {
        var cut = RenderLoaded();
        OpenCourse(cut, "Analysis");
        var panel = cut.Find(".apm-course-edit-panel");
        panel.QuerySelectorAll(".apm-topic-row .cm-delete")[1].Click(); // remove "Series"
        cut.Find(".apm-course-edit-panel .apm-topic-add input").Input("Integrals");
        cut.Find(".apm-course-edit-panel .apm-topic-add .btn-secondary").Click();

        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_saved), ChainTimeout);

        var topics = SentBody().GetProperty("courses").EnumerateArray().First().GetProperty("topics").EnumerateArray().ToList();
        Assert.Equal(["Limits", "Integrals"], topics.Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(JsonValueKind.Null, topics[1].GetProperty("previousName").ValueKind);
    }

    [Fact]
    public async Task ASuccessfulSave_ReportsTheNewStructure()
    {
        var cut = RenderLoaded();
        cut.Find("input[maxlength='100']").Input("Renamed");

        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_saved), ChainTimeout);

        Assert.Equal(5, _saved!.Version);
        Assert.Equal("Renamed", SentBody().GetProperty("name").GetString());
    }

    [Fact]
    public async Task AConflict_IsAnnounced_NothingIsOverwritten_AndReloadingShowsTheCurrentState()
    {
        var cut = RenderModal(Structure());
        _server.On(UpdateRoute, _ => Json(HttpStatusCode.Conflict, Structure(version: 9, name: "Changed elsewhere")));
        cut.Find("input[maxlength='100']").Input("My edit");

        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.Contains("ProgramConflictMessage", cut.Markup), ChainTimeout);

        Assert.Null(_saved);
        Assert.Contains("ProgramConflictMessage", cut.Find("[role=alert]").TextContent);
        Assert.NotNull(cut.Find(".modal-footer .btn-primary").GetAttribute("disabled")); // no second write over the other change
        Assert.Equal(1, _server.Count(UpdateRoute));

        cut.Find(".apm-reload").Click();
        await cut.WaitForAssertionAsync(() =>
        {
            Assert.Equal("Changed elsewhere", cut.Find("input[maxlength='100']").GetAttribute("value"));
            Assert.DoesNotContain("ProgramConflictMessage", cut.Markup);
        }, ChainTimeout);

        // After the reload the edit is based on the current version again.
        _server.OnJson(UpdateRoute, Structure(10));
        Save(cut);
        await cut.WaitForAssertionAsync(() => Assert.NotNull(_saved), ChainTimeout);
        using var second = JsonDocument.Parse(_server.Bodies[1]);
        Assert.Equal(9, second.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public void AnEmptyCourseName_IsShownNextToTheCourse_AndNothingIsSent()
    {
        var cut = RenderLoaded();
        OpenCourse(cut, "Analysis");
        cut.Find(".apm-course-edit-panel .apm-course-form input.input").Input("");

        Save(cut);

        Assert.Contains("ProgramErrorCourseName", cut.Find(".apm-course-edit-panel").TextContent);
        Assert.Equal("true", cut.Find(".apm-course-edit-panel .apm-course-form input.input").GetAttribute("aria-invalid"));
        Assert.Equal(0, _server.Count(UpdateRoute));
    }

    [Fact]
    public void AnErrorOfAClosedCourse_OpensItsForm()
    {
        var cut = RenderLoaded();
        OpenCourse(cut, "Option");
        cut.Find(".apm-course-edit-panel .apm-course-form input.input").Input("");
        CourseRow(cut, "").QuerySelector(".apm-course-edit")!.Click(); // close it again
        Assert.Empty(cut.FindAll(".apm-course-edit-panel"));

        Save(cut);

        Assert.Single(cut.FindAll(".apm-course-edit-panel"));
        Assert.Contains("ProgramErrorCourseName", cut.Markup);
    }

    [Fact]
    public void AGroupWithoutAName_IsShownNextToTheGroup()
    {
        var cut = RenderLoaded();
        cut.Find(".apm-group-row .apm-group-name-input").Input("");

        Save(cut);

        Assert.Contains("ProgramErrorGroupInvalid", cut.Find(".apm-group-list").TextContent);
        Assert.Equal(0, _server.Count(UpdateRoute));
    }

    [Fact]
    public void RenamingAGroup_KeepsTheCourseInIt()
    {
        var cut = RenderLoaded();

        cut.Find(".apm-group-row .apm-group-name-input").Input("Electives");

        Assert.Equal("Electives", CourseRow(cut, "Option").QuerySelector(".apm-course-group-pill")!.TextContent);
    }

    [Fact]
    public void AProgrammeThatCannotBeLoaded_ShowsAnErrorAndARetry()
    {
        AiConsentFixtures.Register(Ctx, _server);
        var cut = Render<EditStudyProgramModal>(p => p.Add(c => c.ProgramId, ProgramId));

        cut.WaitForAssertion(() => Assert.Contains("ProgramLoadFailed", cut.Markup), ChainTimeout);
        _server.OnJson(StructureRoute, Structure());
        cut.Find(".modal-footer .btn-primary").Click();

        cut.WaitForElement(".apm-section", ChainTimeout);
    }

    [Fact]
    public void Cancel_ClosesWithoutSending()
    {
        var cut = RenderLoaded();

        cut.Find(".modal-footer .btn-secondary").Click();

        Assert.True(_closed);
        Assert.Equal(0, _server.Count(UpdateRoute));
    }
}
