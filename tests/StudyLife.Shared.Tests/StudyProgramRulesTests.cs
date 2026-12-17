// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

public class StudyProgramRulesTests
{
    private static CreateStudyProgramCourseDto Course(string name = "Kurs", int ects = 5, int semester = 1, string? group = null) =>
        new() { Name = name, Ects = ects, Semester = semester, Group = group };

    private static List<CreateStudyProgramCourseDto> OneCourse() => new() { Course() };

    [Fact]
    public void AValidStructure_HasNoViolation()
    {
        var groups = new List<CreateStudyProgramGroupDto> { new() { Name = "Wahl", EctsQuota = 10 } };
        var courses = new List<CreateStudyProgramCourseDto> { Course(), Course("Wahlkurs", group: " wahl ", semester: 20) };

        Assert.Null(StudyProgramRules.Validate("  Informatik ", groups, courses));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyName_IsRejected(string? name)
    {
        var violation = StudyProgramRules.Validate(name, null, OneCourse());

        Assert.Equal(StudyProgramRuleError.NameEmpty, violation!.Error);
        Assert.Equal("Name must not be empty.", violation.Message);
    }

    [Fact]
    public void ANameOver100Characters_IsRejected_ButExactly100IsFine()
    {
        Assert.Null(StudyProgramRules.Validate(new string('a', 100), null, OneCourse()));

        var violation = StudyProgramRules.Validate(new string('a', 101), null, OneCourse());
        Assert.Equal(StudyProgramRuleError.NameTooLong, violation!.Error);
        Assert.Equal("Name must be at most 100 characters long.", violation.Message);
    }

    [Fact]
    public void NoCourses_AndTooManyCourses_AreRejected()
    {
        Assert.Equal("At least one course is required.", StudyProgramRules.Validate("P", null, null)!.Message);
        Assert.Equal(StudyProgramRuleError.NoCourses, StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto>())!.Error);

        Assert.Null(StudyProgramRules.Validate("P", null, Enumerable.Range(0, 300).Select(i => Course($"K{i}")).ToList()));
        var tooMany = StudyProgramRules.Validate("P", null, Enumerable.Range(0, 301).Select(i => Course($"K{i}")).ToList());
        Assert.Equal(StudyProgramRuleError.TooManyCourses, tooMany!.Error);
        Assert.Equal("At most 300 courses per study program.", tooMany.Message);
    }

    [Fact]
    public void TooManyGroups_AreRejected()
    {
        var groups = Enumerable.Range(0, 51).Select(i => new CreateStudyProgramGroupDto { Name = $"G{i}", EctsQuota = 5 }).ToList();

        var violation = StudyProgramRules.Validate("P", groups, OneCourse());

        Assert.Equal(StudyProgramRuleError.TooManyGroups, violation!.Error);
        Assert.Equal("At most 50 elective groups per study program.", violation.Message);
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("   ", 5)]
    public void AGroupWithoutAName_IsRejected(string name, int quota)
    {
        var violation = StudyProgramRules.ValidateGroup(new CreateStudyProgramGroupDto { Name = name, EctsQuota = quota }, new HashSet<string>());

        Assert.Equal(StudyProgramRuleError.GroupNameInvalid, violation!.Error);
        Assert.Equal("Every elective group needs a name (max. 100 characters).", violation.Message);
    }

    [Fact]
    public void AGroupNameOver100Characters_IsRejected()
    {
        var violation = StudyProgramRules.ValidateGroup(new CreateStudyProgramGroupDto { Name = new string('g', 101), EctsQuota = 5 }, new HashSet<string>());

        Assert.Equal(StudyProgramRuleError.GroupNameInvalid, violation!.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void AGroupQuotaBelowOne_IsRejected(int quota)
    {
        var violation = StudyProgramRules.ValidateGroup(new CreateStudyProgramGroupDto { Name = "G", EctsQuota = quota }, new HashSet<string>());

        Assert.Equal(StudyProgramRuleError.GroupQuotaInvalid, violation!.Error);
        Assert.Equal("Every elective group's ECTS quota must be greater than 0.", violation.Message);
    }

    [Fact]
    public void ADuplicateGroup_IsRejected_IgnoringCaseAndSurroundingSpaces()
    {
        var groups = new List<CreateStudyProgramGroupDto>
        {
            new() { Name = "Wahl", EctsQuota = 5 },
            new() { Name = " WAHL ", EctsQuota = 8 },
        };

        var violation = StudyProgramRules.Validate("P", groups, OneCourse());

        Assert.Equal(StudyProgramRuleError.GroupDuplicate, violation!.Error);
        Assert.Equal("Elective group 'WAHL' is duplicated.", violation.Message);
    }

    [Fact]
    public void ValidateGroup_RecordsTheNameOnlyWhenTheGroupIsValid()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.Null(StudyProgramRules.ValidateGroup(new CreateStudyProgramGroupDto { Name = "A", EctsQuota = 5 }, names));
        Assert.Contains("A", names);
        Assert.NotNull(StudyProgramRules.ValidateGroup(new CreateStudyProgramGroupDto { Name = "B", EctsQuota = 0 }, names));
        Assert.DoesNotContain("B", names);
    }

    [Fact]
    public void ACourseWithoutAName_IsRejected()
    {
        var violation = StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto> { Course("  ") });

        Assert.Equal(StudyProgramRuleError.CourseNameEmpty, violation!.Error);
        Assert.Equal("Every course needs a name.", violation.Message);
    }

    [Fact]
    public void CourseEcts_MustBeAtLeastOne()
    {
        var violation = StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto> { Course(" Analysis ", ects: 0) });

        Assert.Equal(StudyProgramRuleError.CourseEctsInvalid, violation!.Error);
        Assert.Equal("Course 'Analysis': ECTS must be greater than 0.", violation.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    [InlineData(-1)]
    public void ASemesterOutside1To20_IsRejected(int semester)
    {
        var violation = StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto> { Course("Analysis", semester: semester) });

        Assert.Equal(StudyProgramRuleError.CourseSemesterInvalid, violation!.Error);
        Assert.Equal("Course 'Analysis': semester must be between 1 and 20.", violation.Message);
    }

    [Fact]
    public void ACourseInAnUndefinedGroup_IsRejected_ButAnEmptyGroupMeansMandatory()
    {
        var violation = StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto> { Course("Analysis", group: " Ghost ") });
        Assert.Equal(StudyProgramRuleError.CourseGroupUndefined, violation!.Error);
        Assert.Equal("Course 'Analysis': elective group 'Ghost' is not defined.", violation.Message);

        Assert.Null(StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto> { Course(group: "  ") }));
    }

    [Fact]
    public void TheFirstViolationWins_InTheOrderNameCoursesGroupsCourses()
    {
        var badGroup = new List<CreateStudyProgramGroupDto> { new() { Name = "", EctsQuota = 0 } };
        var badCourse = new List<CreateStudyProgramCourseDto> { Course("", ects: 0) };

        Assert.Equal(StudyProgramRuleError.NameEmpty, StudyProgramRules.Validate("", badGroup, badCourse)!.Error);
        Assert.Equal(StudyProgramRuleError.NoCourses, StudyProgramRules.Validate("P", badGroup, new List<CreateStudyProgramCourseDto>())!.Error);
        Assert.Equal(StudyProgramRuleError.GroupNameInvalid, StudyProgramRules.Validate("P", badGroup, badCourse)!.Error);
        Assert.Equal(StudyProgramRuleError.CourseNameEmpty, StudyProgramRules.Validate("P", null, badCourse)!.Error);
    }

    [Fact]
    public void ValidateContent_LeavesTheNameToTheCaller()
    {
        Assert.Null(StudyProgramRules.ValidateContent(null, OneCourse()));
        Assert.Equal(StudyProgramRuleError.NoCourses, StudyProgramRules.ValidateContent(null, null)!.Error);
        Assert.Equal(StudyProgramRuleError.NameEmpty, StudyProgramRules.ValidateName(" ")!.Error);
    }

    [Fact]
    public void Normalisation_TrimsAndFillsDefaults()
    {
        Assert.Equal("Name", StudyProgramRules.NormalizeName("  Name "));
        Assert.Equal("", StudyProgramRules.NormalizeName(null));
        Assert.Equal("", StudyProgramRules.NormalizeCode(null));
        Assert.Equal("C1", StudyProgramRules.NormalizeCode(" C1 "));
        Assert.Equal(StudyProgramRules.DefaultColor, StudyProgramRules.NormalizeColor("  "));
        Assert.Equal("#112233", StudyProgramRules.NormalizeColor(" #112233 "));
        Assert.Equal(StudyProgramRules.DefaultIcon, StudyProgramRules.NormalizeIcon(null));
        Assert.Equal("X", StudyProgramRules.NormalizeIcon(" X "));
    }

    [Fact]
    public void Topics_AreStoredWithoutCommasAndBlanks_AndReadBackAsAList()
    {
        var stored = StudyProgramRules.NormalizeTopics(new[] { " Limits ", "a,b", "", "  " });

        Assert.Equal("Limits,ab", stored);
        Assert.Equal(new List<string> { "Limits", "ab" }, StudyProgramRules.SplitTopics(stored));
        Assert.Equal("", StudyProgramRules.NormalizeTopics(null));
        Assert.Empty(StudyProgramRules.SplitTopics(null));
        Assert.Equal(new List<string> { "x", "y" }, StudyProgramRules.SplitTopics(" x , ,y "));
    }

    private static StudyProgramBaseline Baseline(bool archivedSecond = false) => new(
        new HashSet<int> { 1 },
        new Dictionary<int, BaselineCourse>
        {
            [100001] = new("A", false, new HashSet<string> { "T1", "T2" }),
            [100002] = new("B", archivedSecond, new HashSet<string>()),
        });

    private static UpdateStudyProgramRequestDto Edit(params UpdateStudyProgramCourseDto[] courses) => new()
    {
        Name = "P",
        Version = 0,
        Groups = new() { new() { Id = 1, Name = "G", EctsQuota = 5 } },
        Courses = courses.ToList(),
    };

    private static UpdateStudyProgramCourseDto Edited(int? id, params StudyProgramTopicEditDto[] topics) =>
        new() { Id = id, Name = "Kurs", Topics = topics.ToList() };

    [Fact]
    public void Version_IsRequired()
    {
        Assert.Equal(StudyProgramRuleError.VersionRequired, StudyProgramRules.ValidateVersion(null)!.Error);
        Assert.Null(StudyProgramRules.ValidateVersion(0));
    }

    [Fact]
    public void AnEditThatListsEverything_IsValid_AndAnArchivedCourseMayBeLeftOut()
    {
        Assert.Null(StudyProgramRules.ValidateUpdate(Edit(Edited(100001), Edited(100002), Edited(null)), Baseline()));
        Assert.Null(StudyProgramRules.ValidateUpdate(Edit(Edited(100001)), Baseline(archivedSecond: true)));
    }

    [Fact]
    public void AnEdit_CannotLeaveOutAnActiveCourse_OrUseForeignOrRepeatedIds()
    {
        Assert.Equal(StudyProgramRuleError.CourseOmitted,
            StudyProgramRules.ValidateUpdate(Edit(Edited(100001)), Baseline())!.Error);
        Assert.Equal(StudyProgramRuleError.CourseUnknown,
            StudyProgramRules.ValidateUpdate(Edit(Edited(100001), Edited(100002), Edited(100003)), Baseline())!.Error);
        Assert.Equal(StudyProgramRuleError.CourseIdDuplicate,
            StudyProgramRules.ValidateUpdate(Edit(Edited(100001), Edited(100001), Edited(100002)), Baseline())!.Error);

        var foreignGroup = Edit(Edited(100001), Edited(100002));
        foreignGroup.Groups[0].Id = 9;
        Assert.Equal(StudyProgramRuleError.GroupUnknown, StudyProgramRules.ValidateUpdate(foreignGroup, Baseline())!.Error);
        var repeatedGroup = Edit(Edited(100001), Edited(100002));
        repeatedGroup.Groups.Add(new() { Id = 1, Name = "G2", EctsQuota = 5 });
        Assert.Equal(StudyProgramRuleError.GroupIdDuplicate, StudyProgramRules.ValidateUpdate(repeatedGroup, Baseline())!.Error);
    }

    [Fact]
    public void ArchivedCourses_CountTowardsTheAtLeastOneCourseRule()
    {
        // A programme whose courses are all archived has nothing active left, but is still a programme.
        Assert.Null(StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto>(), archivedCourseCount: 2));
        Assert.Null(StudyProgramRules.ValidateContent(null, new List<CreateStudyProgramCourseDto>(), archivedCourseCount: 1));
        Assert.Equal(StudyProgramRuleError.NoCourses,
            StudyProgramRules.Validate("P", null, new List<CreateStudyProgramCourseDto>(), archivedCourseCount: 0)!.Error);
    }

    [Fact]
    public void ArchivedCourses_CountTowardsTheCourseLimit()
    {
        var courses = Enumerable.Range(0, 299).Select(i => Course($"K{i}")).ToList();

        Assert.Null(StudyProgramRules.Validate("P", null, courses, archivedCourseCount: 1));
        Assert.Equal(StudyProgramRuleError.TooManyCourses,
            StudyProgramRules.Validate("P", null, courses, archivedCourseCount: 2)!.Error);
    }

    [Fact]
    public void AnEditMayRenameAProgrammeWhoseCoursesAreAllArchived()
    {
        var baseline = new StudyProgramBaseline(
            new HashSet<int> { 1 },
            new Dictionary<int, BaselineCourse>
            {
                [100001] = new("A", true, new HashSet<string>()),
                [100002] = new("B", true, new HashSet<string>()),
            });

        Assert.Null(StudyProgramRules.ValidateUpdate(Edit(), baseline));
    }

    [Fact]
    public void AnEditWithNoCoursesAtAll_IsStillRejected()
    {
        var baseline = new StudyProgramBaseline(new HashSet<int> { 1 }, new Dictionary<int, BaselineCourse>());

        Assert.Equal(StudyProgramRuleError.NoCourses, StudyProgramRules.ValidateUpdate(Edit(), baseline)!.Error);
    }

    [Fact]
    public void ATopicRename_MustNameAnExistingTopicOfThatCourse()
    {
        var ok = Edit(Edited(100001, new StudyProgramTopicEditDto { Name = "New", PreviousName = "T1" }), Edited(100002));
        Assert.Null(StudyProgramRules.ValidateUpdate(ok, Baseline()));

        var unknown = Edit(Edited(100001, new StudyProgramTopicEditDto { Name = "New", PreviousName = "nope" }), Edited(100002));
        Assert.Equal(StudyProgramRuleError.TopicRenameInvalid, StudyProgramRules.ValidateUpdate(unknown, Baseline())!.Error);
        var onNewCourse = Edit(Edited(100001), Edited(100002), Edited(null, new StudyProgramTopicEditDto { Name = "New", PreviousName = "T1" }));
        Assert.Equal(StudyProgramRuleError.TopicRenameInvalid, StudyProgramRules.ValidateUpdate(onNewCourse, Baseline())!.Error);
        var twice = Edit(Edited(100001, new StudyProgramTopicEditDto { Name = "X", PreviousName = "T1" }, new StudyProgramTopicEditDto { Name = "Y", PreviousName = "T1" }), Edited(100002));
        Assert.Equal(StudyProgramRuleError.TopicRenameInvalid, StudyProgramRules.ValidateUpdate(twice, Baseline())!.Error);
    }

    [Fact]
    public void RenamedTopics_MoveTheirTicks_AllAtOnce()
    {
        var swap = StudyProgramRules.TopicRenames(new List<StudyProgramTopicEditDto>
        {
            new() { Name = "B", PreviousName = "A" }, new() { Name = "A", PreviousName = "B" }, new() { Name = "C", PreviousName = "C" },
        });

        Assert.Equal(2, swap.Count);
        Assert.Equal("B,A", StudyProgramRules.RenameCompletedTopics("A,B", swap));
        Assert.Equal("B,Kept", StudyProgramRules.RenameCompletedTopics("A,Kept", swap)); // an unrenamed tick stays
        Assert.Equal("X", StudyProgramRules.RenameCompletedTopics("A,B", new Dictionary<string, string> { ["A"] = "X", ["B"] = "X" }));
        Assert.Equal("A", StudyProgramRules.RenameCompletedTopics("A", new Dictionary<string, string>()));
    }
}
