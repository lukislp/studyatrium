// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

/// <summary>
/// StudyMetrics.CalcCurrentSemester is the one definition of "current semester", shared by the
/// statistics page's semester comparison and the metrics API's currentSemester.
/// </summary>
public class CalcCurrentSemesterTests
{
    private static CourseDto Course(int id, int semester) => new() { Id = id, Name = $"C{id}", Semester = semester, Ects = 5 };

    private static readonly List<CourseDto> Program = new()
    {
        Course(1, 1), Course(2, 2), Course(3, 2), Course(4, 3), Course(5, 3), Course(6, 3), Course(7, 4),
    };

    [Fact]
    public void PicksTheMostCommonSemesterAmongTheActiveCourses()
    {
        // Active: 2, 4, 5, 7 -> semester 3 twice, 2 and 4 once.
        var result = StudyMetrics.CalcCurrentSemester(Program, new[] { 2, 4, 5, 7 }, Array.Empty<int>());

        Assert.NotNull(result);
        Assert.Equal(3, result!.Number);
        Assert.Equal(new[] { 4, 5 }, result.Courses.Select(c => c.Id));
    }

    [Fact]
    public void Tie_GoesToTheHigherSemester()
    {
        // Active: 2, 3 (semester 2) and 4, 5 (semester 3) - two each.
        var result = StudyMetrics.CalcCurrentSemester(Program, new[] { 2, 3, 4, 5 }, Array.Empty<int>());

        Assert.Equal(3, result!.Number);
        Assert.Equal(2, result.Courses.Count);
    }

    [Fact]
    public void Tie_OfOneCoursePerSemester_GoesToTheHighest()
    {
        var result = StudyMetrics.CalcCurrentSemester(Program, new[] { 1, 2, 7 }, Array.Empty<int>());

        Assert.Equal(4, result!.Number);
        Assert.Equal(new[] { 7 }, result.Courses.Select(c => c.Id));
    }

    [Fact]
    public void NoSelection_IsNull()
    {
        Assert.Null(StudyMetrics.CalcCurrentSemester(Program, Array.Empty<int>(), Array.Empty<int>()));
    }

    [Fact]
    public void EverythingSelectedIsCompleted_IsNull()
    {
        Assert.Null(StudyMetrics.CalcCurrentSemester(Program, new[] { 4, 5 }, new[] { 4, 5 }));
    }

    [Fact]
    public void CompletedCourses_AreNeitherCountedNorListed()
    {
        // Without the completed filter semester 3 (4, 5, 6) would win; with it only 6 is left there,
        // against 2 and 3 in semester 2.
        var result = StudyMetrics.CalcCurrentSemester(Program, new[] { 2, 3, 4, 5, 6 }, new[] { 4, 5 });

        Assert.Equal(2, result!.Number);
        Assert.Equal(new[] { 2, 3 }, result.Courses.Select(c => c.Id));
    }

    [Fact]
    public void SelectedCoursesOfAnotherProgramme_AreIgnored()
    {
        // The settings' selection spans every programme; 100001-100003 belong to another one
        // (custom-course id range) and must not pull the semester of THIS programme.
        var other = new List<CourseDto> { Course(100001, 5), Course(100002, 5), Course(100003, 5) };
        var selected = new[] { 2, 100001, 100002, 100003 };

        var result = StudyMetrics.CalcCurrentSemester(Program, selected, Array.Empty<int>());
        Assert.Equal(2, result!.Number);
        Assert.Equal(new[] { 2 }, result.Courses.Select(c => c.Id));

        var otherResult = StudyMetrics.CalcCurrentSemester(other, selected, Array.Empty<int>());
        Assert.Equal(5, otherResult!.Number);
        Assert.Equal(3, otherResult.Courses.Count);
    }

    [Fact]
    public void Courses_AreInCatalogOrder_NotSelectionOrder()
    {
        var result = StudyMetrics.CalcCurrentSemester(Program, new[] { 6, 4, 5 }, Array.Empty<int>());

        Assert.Equal(new[] { 4, 5, 6 }, result!.Courses.Select(c => c.Id));
    }

    [Fact]
    public void DuplicateSelectedIds_CountOnce()
    {
        // 2 selected twice must not outvote 4 + 5.
        var result = StudyMetrics.CalcCurrentSemester(Program, new[] { 2, 2, 2, 4, 5 }, Array.Empty<int>());

        Assert.Equal(3, result!.Number);
    }
}
