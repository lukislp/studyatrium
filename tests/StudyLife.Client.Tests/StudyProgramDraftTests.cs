// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Models;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>The working copy behind the programme editor: how a loaded structure becomes a draft and
/// a draft becomes the PUT body, and that "what is valid" stays StudyProgramRules' answer.</summary>
public class StudyProgramDraftTests
{
    private static StudyProgramStructureDto Structure() => new()
    {
        Id = 7,
        Name = "Mine",
        Version = 4,
        Groups = [new() { Id = 70, Name = "Wahl", EctsQuota = 10 }],
        Courses =
        [
            new() { Id = 100001, Semester = 1, Name = "Analysis", Code = "A1", Color = "#112233", Icon = "∫", Ects = 5, Topics = ["Limits", "Series"] },
            new() { Id = 100002, Semester = 3, Name = "Option", Ects = 5, Group = "Wahl", Color = "#445566", Icon = "📚" },
            new() { Id = 100003, Semester = 2, Name = "Old", Ects = 5, ArchivedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        ],
    };

    [Fact]
    public void LoadingAStructure_KeepsIds_AndLeavesArchivedCoursesOut()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());

        Assert.Equal(7, draft.Id);
        Assert.Equal(4, draft.Version);
        Assert.Equal(["Analysis", "Option"], draft.Courses.Select(c => c.Name));
        Assert.Equal(1, draft.ArchivedCourseCount);
        Assert.Equal(3, draft.SemesterCount); // an empty semester 2 shows while editing
        Assert.All(draft.Courses, c => Assert.True(c.IsSaved));
        Assert.Same(draft.Groups[0], draft.Courses[1].Elective);
    }

    [Fact]
    public void TheUpdateRequest_CarriesTheLoadedVersion_AndTheIdsOfSavedItems()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        draft.Name = "  Renamed ";
        Assert.Null(draft.TryAddCourse(new CourseDraft { Semester = 2, Name = " New one " }));

        var request = draft.ToUpdateRequest();

        Assert.Equal("Renamed", request.Name);
        Assert.Equal(4, request.Version);
        Assert.Equal(70, Assert.Single(request.Groups).Id);
        Assert.Equal([100001, 100002, null], request.Courses.Select(c => c.Id));
        Assert.Equal("New one", request.Courses[2].Name);
        Assert.Equal("Wahl", request.Courses[1].Group);
        Assert.Null(request.Courses[0].Group);
        Assert.DoesNotContain(request.Courses, c => c.Name == "Old"); // archived: omitted, untouched by the server
    }

    [Fact]
    public void ARenamedTopic_KeepsThePreviousName_AnAddedOneHasNone()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        var analysis = draft.Courses[0];
        analysis.Topics[0].Name = "Limes";
        analysis.PendingTopics = "Integrals, Series";
        analysis.CommitPendingTopics();

        var topics = draft.ToUpdateRequest().Courses[0].Topics;

        Assert.Equal(["Limes", "Series", "Integrals"], topics.Select(t => t.Name));
        Assert.Equal(["Limits", "Series", null], topics.Select(t => t.PreviousName));
    }

    [Fact]
    public void ATopicLeftEmptyOrRepeated_IsNotSent()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        var analysis = draft.Courses[0];
        analysis.Topics[0].Name = "  ";
        analysis.Topics[1].Name = "Limes";
        analysis.Topics.Add(new TopicDraft { Name = "Limes" });

        var topics = draft.ToUpdateRequest().Courses[0].Topics;

        Assert.Equal("Limes", Assert.Single(topics).Name);
    }

    [Fact]
    public void RenamingAGroup_KeepsItsCoursesInIt()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        draft.Groups[0].Name = "Electives";

        var request = draft.ToUpdateRequest();

        Assert.Equal("Electives", request.Groups[0].Name);
        Assert.Equal(70, request.Groups[0].Id);
        Assert.Equal("Electives", request.Courses[1].Group);
    }

    [Fact]
    public void RemovingAGroup_MakesItsCoursesMandatoryAgain()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());

        draft.RemoveGroup(draft.Groups[0]);

        Assert.Null(draft.ToUpdateRequest().Courses[1].Group);
        Assert.Empty(draft.ToUpdateRequest().Groups);
    }

    [Fact]
    public void ASavedCourse_CannotBeRemoved_ANewOneCan()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        var added = new CourseDraft { Semester = 1, Name = "Temp" };
        Assert.Null(draft.TryAddCourse(added));
        var temp = draft.Courses.Last();

        Assert.False(draft.RemoveCourse(draft.Courses[0]));
        Assert.True(draft.RemoveCourse(temp));
        Assert.Equal(2, draft.Courses.Count);
    }

    [Fact]
    public void MovingACourse_ChangesOnlyItsSemester()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        draft.Courses[0].Semester = 3;

        Assert.Equal([3, 3], draft.ToUpdateRequest().Courses.Select(c => c.Semester));
        Assert.Equal(2, draft.CoursesOf(3).Count());
    }

    [Fact]
    public void ASemester_WithSavedCoursesInOrAfterIt_CannotBeRemoved()
    {
        var draft = StudyProgramDraft.FromStructure(Structure()); // saved courses in 1 and 3

        Assert.False(draft.CanRemoveSemester(1));
        Assert.False(draft.CanRemoveSemester(2)); // course in 3 would move up
        Assert.False(draft.CanRemoveSemester(3));
        draft.AddSemester();
        Assert.True(draft.CanRemoveSemester(4));
        draft.RemoveSemester(4);
        Assert.Equal(3, draft.SemesterCount);
    }

    [Fact]
    public void ANewDraft_RemovesAnySemester_WithItsCourses()
    {
        var draft = StudyProgramDraft.ForNew();
        draft.AddSemester();
        Assert.Null(draft.TryAddCourse(new CourseDraft { Semester = 2, Name = "B" }));

        draft.RemoveSemester(1);

        Assert.Equal(1, draft.SemesterCount);
        Assert.Equal(1, draft.Courses.Single().Semester);
    }

    [Fact]
    public void Validate_PointsAtTheItemThatIsWrong()
    {
        var draft = StudyProgramDraft.FromStructure(Structure());
        draft.Name = " ";
        draft.Courses[0].Name = "";
        draft.Groups[0].EctsQuota = 0;

        var issues = draft.Validate();

        Assert.True(issues.NameError);
        Assert.Equal(StudyProgramRuleError.CourseNameEmpty, issues.CourseErrors[draft.Courses[0]]);
        Assert.Equal(StudyProgramRuleError.GroupQuotaInvalid, issues.GroupErrors[draft.Groups[0]]);
        Assert.True(issues.Any);
    }

    [Fact]
    public void Validate_AnUntouchedStructure_IsClean()
    {
        Assert.False(StudyProgramDraft.FromStructure(Structure()).Validate().Any);
    }

    [Fact]
    public void Validate_NoCourses_IsItsOwnFinding()
    {
        var draft = StudyProgramDraft.ForNew();
        draft.Name = "X";

        var issues = draft.Validate();

        Assert.True(issues.NoCourses);
        Assert.False(issues.NameError);
    }

    [Fact]
    public void AGroupWithTheSameNameTwice_IsRefused_IgnoringCase()
    {
        var draft = StudyProgramDraft.ForNew();

        Assert.Null(draft.TryAddGroup("Wahl", 10));
        Assert.Equal(StudyProgramRuleError.GroupDuplicate, draft.TryAddGroup("WAHL", 10));
        Assert.Equal(StudyProgramRuleError.GroupQuotaInvalid, draft.TryAddGroup("Other", 0));
        Assert.Single(draft.Groups);
    }

    [Fact]
    public void TheCreateRequest_IsNormalised()
    {
        var draft = StudyProgramDraft.ForNew();
        draft.Name = "  Prog ";
        Assert.Null(draft.TryAddCourse(new CourseDraft { Name = " A ", Code = " c1 ", Ects = 500, PendingTopics = "x, y" }));

        var request = draft.ToCreateRequest();

        Assert.Equal("Prog", request.Name);
        var course = Assert.Single(request.Courses);
        Assert.Equal(("A", "c1", 60), (course.Name, course.Code, course.Ects));
        Assert.Equal(["x", "y"], course.Topics);
    }
}
