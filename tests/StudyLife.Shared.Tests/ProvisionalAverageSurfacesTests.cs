// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests;

/// <summary>
/// The provisional flag of a weight-0-only average (a UK first year) reaches every builder that carries the
/// programme average: stats core, stats programme rows, dashboard, report. Year 1 alone is a preview, a year-2
/// grade turns it into the real average; a scheme without period weights is never provisional.
/// </summary>
public class ProvisionalAverageSurfacesTests
{
    private static readonly DateTime Now = new(2026, 9, 4, 14, 30, 0);

    private static CourseDto Course(int id, int semester, int ects = 10) =>
        new() { Id = id, Semester = semester, Name = $"K{id}", Code = $"K{id}", Color = $"#00000{id}", Icon = "*", Ects = ects };

    private static CourseGoalDto Goal(int courseId, decimal? grade) =>
        new() { CourseId = courseId, CourseName = $"K{courseId}", Grade = grade };

    private static GradingContext Uk() => new(GradingPresets.UnitedKingdom, new Dictionary<int, CourseGradingData>());

    // Year 1: 60 (10 credits) and 70 (10 credits) -> preview 65.
    private static List<CourseDto> YearOne() => [Course(1, 1), Course(2, 2)];
    private static List<CourseGoalDto> YearOneGoals() => [Goal(1, 60m), Goal(2, 70m)];

    // Year 2 adds one graded course (80): the real average is 80 and year 1 is ignored.
    private static List<CourseDto> YearTwo() => [Course(1, 1), Course(2, 2), Course(3, 3)];
    private static List<CourseGoalDto> YearTwoGoals() => [Goal(1, 60m), Goal(2, 70m), Goal(3, 80m)];

    private static StatsCoreSummaryDto Core(GradingContext grading, List<CourseDto> courses, List<CourseGoalDto> goals) =>
        StatsSummaryBuilder.BuildCore(new StatsSummaryInput
        {
            Settings = new UserSettingsDto { SelectedCourseIds = courses.Select(c => c.Id).ToList() },
            AllCourses = courses,
            Goals = goals,
            Grading = grading,
            Now = Now,
        });

    private static DashboardGoalsSummaryDto Dashboard(GradingContext grading, List<CourseDto> courses, List<CourseGoalDto> goals) =>
        DashboardSummaryBuilder.BuildGoals(new DashboardSummaryInput
        {
            Settings = new UserSettingsDto { SelectedCourseIds = courses.Select(c => c.Id).ToList() },
            AllCourses = courses,
            Goals = goals,
            Grading = grading,
            Now = Now,
        });

    private static ReportSummaryDto Report(GradingContext grading, List<CourseDto> courses, List<CourseGoalDto> goals) =>
        ReportSummaryBuilder.Build(new ReportSummaryInput
        {
            Settings = new UserSettingsDto { SelectedCourseIds = courses.Select(c => c.Id).ToList() },
            AllCourses = courses,
            Goals = goals,
            Grading = grading,
        });

    [Fact]
    public void Stats_core_flags_the_year_one_preview_and_clears_it_with_a_year_two_grade()
    {
        var preview = Core(Uk(), YearOne(), YearOneGoals());
        Assert.True(preview.AverageGradeIsProvisional);
        Assert.Equal(65m, preview.AverageGradeNative);

        var real = Core(Uk(), YearTwo(), YearTwoGoals());
        Assert.False(real.AverageGradeIsProvisional);
        Assert.Equal(80m, real.AverageGradeNative);
    }

    [Fact]
    public void Dashboard_flags_the_year_one_preview_and_clears_it_with_a_year_two_grade()
    {
        var preview = Dashboard(Uk(), YearOne(), YearOneGoals());
        Assert.True(preview.AverageGradeIsProvisional);
        Assert.Equal(65m, preview.AverageGradeNative);

        var real = Dashboard(Uk(), YearTwo(), YearTwoGoals());
        Assert.False(real.AverageGradeIsProvisional);
        Assert.Equal(80m, real.AverageGradeNative);
    }

    [Fact]
    public void Report_flags_the_year_one_preview_and_clears_it_with_a_year_two_grade()
    {
        var preview = Report(Uk(), YearOne(), YearOneGoals());
        Assert.True(preview.AverageGradeIsProvisional);
        Assert.Equal(65m, preview.AverageGradeNative);

        var real = Report(Uk(), YearTwo(), YearTwoGoals());
        Assert.False(real.AverageGradeIsProvisional);
        Assert.Equal(80m, real.AverageGradeNative);
    }

    [Fact]
    public void Stats_programme_rows_flag_the_preview_per_programme()
    {
        var input = new StatsSummaryInput
        {
            Settings = new UserSettingsDto { SelectedCourseIds = [1, 2], ActiveStudyProgramId = 10 },
            AllCourses = YearOne(),
            Goals = [.. YearOneGoals(), Goal(4, 2.0m)],
            Grading = Uk(),
            Now = Now,
            HeavyHistory = [],
            StudyPrograms = [new() { Id = 10, Name = "UK" }, new() { Id = 20, Name = "DE" }],
            ProgramCatalogs =
            [
                new() { ProgramId = 10, Courses = YearOne(), Grading = Uk() },
                new() { ProgramId = 20, Courses = [Course(4, 1)] },
            ],
        };

        var rows = StatsSummaryBuilder.BuildExtended(input).ProgramComparison;

        var uk = rows.Single(r => r.Name == "UK");
        Assert.True(uk.GradeIsProvisional);
        Assert.Equal(65m, uk.GradeNative);
        Assert.False(rows.Single(r => r.Name == "DE").GradeIsProvisional);
    }

    [Fact]
    public void A_scheme_without_period_weights_is_never_provisional()
    {
        foreach (var scheme in new[] { GradingPresets.Germany, GradingPresets.Switzerland })
        {
            var grading = new GradingContext(scheme, new Dictionary<int, CourseGradingData>());
            var goals = new List<CourseGoalDto> { Goal(1, scheme == GradingPresets.Germany ? 2.0m : 5.0m) };
            Assert.False(Core(grading, [Course(1, 1)], goals).AverageGradeIsProvisional);
            Assert.False(Dashboard(grading, [Course(1, 1)], goals).AverageGradeIsProvisional);
            Assert.False(Report(grading, [Course(1, 1)], goals).AverageGradeIsProvisional);
        }
    }
}
