// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

/// <summary>
/// <see cref="ProgrammeGrades"/>: the mapping of goals, courses and a grading context onto the
/// calculators - the owner decisions of the wiring (manual grade wins, partially graded courses
/// are provisional and not counted, archived courses do not count, completion does not matter).
/// </summary>
public class ProgrammeGradesTests
{
    private static CourseDto Course(int id, int ects = 5, int semester = 1, bool archived = false) =>
        new() { Id = id, Ects = ects, Semester = semester, Name = $"K{id}", ArchivedAt = archived ? new DateTime(2026, 1, 1) : null };

    private static CourseGoalDto Goal(int courseId, decimal? grade, bool completed = false) =>
        new() { CourseId = courseId, Grade = grade, CompletedAt = completed ? new DateTime(2026, 2, 1) : null };

    private static GradingContext Context(params (int CourseId, AssessmentInput[] Top, AssessmentGroupInput[] Groups)[] courses) =>
        GradingContext.Germany with
        {
            Courses = courses.ToDictionary(
                c => c.CourseId,
                c => new CourseGradingData(null, null, c.Top, c.Groups)),
        };

    private static AssessmentInput A(decimal weight, decimal? grade) => new(weight, grade);

    [Fact]
    public void Without_context_it_is_the_plain_german_average()
    {
        var grades = ProgrammeGrades.Calculate([Goal(1, 1.0m), Goal(2, 3.0m)], [Course(1, 5), Course(2, 10)]);

        Assert.Equal(35m / 15m, grades.GermanAverage);
        Assert.Equal(grades.GermanAverage, grades.NativeAverage);
        Assert.Equal(GradeScaleKind.GermanGrade, grades.Scheme.Scale.Kind);
        Assert.Equal(2, grades.CountedCourses);
    }

    [Fact]
    public void A_manual_grade_wins_over_assessments()
    {
        var context = Context((1, [A(100m, 1.0m)], []));

        var grades = ProgrammeGrades.Calculate([Goal(1, 3.0m)], [Course(1)], context);

        var course = grades.GradeOf(1);
        Assert.Equal(3.0m, course.EffectiveGrade);
        Assert.Equal("manual", course.GradeSource);
        Assert.False(course.IsProvisional);
        Assert.Equal(1m, course.GradedShare);
        Assert.Equal(3.0m, grades.GermanAverage);
    }

    [Fact]
    public void A_fully_graded_course_without_a_goal_counts_whether_or_not_it_is_completed()
    {
        var context = Context((1, [A(60m, 3.0m), A(40m, 2.0m)], []));

        var grades = ProgrammeGrades.Calculate([], [Course(1)], context);

        var course = grades.GradeOf(1);
        Assert.Equal(2.6m, course.EffectiveGrade);
        Assert.Equal("assessments", course.GradeSource);
        Assert.False(course.IsProvisional);
        Assert.Equal(2.6m, grades.GermanAverage);
    }

    [Fact]
    public void A_partially_graded_course_is_provisional_and_not_in_the_average()
    {
        var context = Context((1, [A(60m, 1.0m), A(40m, null)], []), (2, [A(100m, 3.0m)], []));

        var grades = ProgrammeGrades.Calculate([], [Course(1), Course(2)], context);

        var provisional = grades.GradeOf(1);
        Assert.Equal(1.0m, provisional.EffectiveGrade);
        Assert.True(provisional.IsProvisional);
        Assert.Equal(0.6m, provisional.GradedShare);
        Assert.Equal(3.0m, grades.GermanAverage);
        Assert.Equal(1, grades.CountedCourses);
        Assert.Equal([1, 2], grades.ToCourseGradeDtos().Select(c => c.CourseId));
    }

    [Fact]
    public void A_course_without_any_grade_reads_as_none_and_is_left_out_of_the_list()
    {
        var grades = ProgrammeGrades.Calculate([Goal(1, null)], [Course(1)]);

        var course = grades.GradeOf(1);
        Assert.Null(course.EffectiveGrade);
        Assert.Equal("none", course.GradeSource);
        Assert.False(course.IsProvisional);
        Assert.Equal(0m, course.GradedShare);
        Assert.Empty(grades.ToCourseGradeDtos());
        Assert.Null(grades.GermanAverage);
    }

    [Fact]
    public void An_archived_course_never_counts_even_with_complete_assessments()
    {
        var context = Context((1, [A(100m, 1.0m)], []));

        var grades = ProgrammeGrades.Calculate([Goal(2, 3.0m)], [Course(1, archived: true), Course(2)], context);

        Assert.Equal(3.0m, grades.GermanAverage);
        Assert.Equal(1, grades.CountedCourses);
    }

    [Fact]
    public void Assessments_are_attached_once_when_a_course_has_several_goals()
    {
        var context = Context((1, [A(100m, 4.0m)], []));

        var grades = ProgrammeGrades.Calculate([Goal(1, 2.0m), Goal(1, 3.0m)], [Course(1)], context);

        // Both goals count as before (override grades), the assessments only feed the first input.
        Assert.Equal(2.5m, grades.GermanAverage);
    }

    [Fact]
    public void A_percentage_programme_keeps_the_german_grade_and_adds_the_native_average()
    {
        var scheme = GradingPresets.Germany with
        {
            Scale = GradeScale.Percentage,
            PassMark = 40m,
            Rounding = GradeRounding.HalfUp(1),
        };
        var context = new GradingContext(scheme, new Dictionary<int, CourseGradingData>());

        var grades = ProgrammeGrades.Calculate([Goal(1, 70m)], [Course(1)], context);

        Assert.Equal(70m, grades.NativeAverage);
        Assert.Equal(2.5m, grades.GermanAverage);
        Assert.Equal(GradeScaleKind.Percentage, grades.Scheme.Scale.Kind);
    }

    [Fact]
    public void Year_weights_apply_to_the_programme_but_not_to_a_single_semester()
    {
        var weights = GradingPresets.Germany with
        {
            Aggregation = GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 1m)),
        };
        var context = new GradingContext(weights, new Dictionary<int, CourseGradingData>());
        var courses = new[] { Course(1, semester: 1), Course(2, semester: 3) };
        var goals = new[] { Goal(1, 1.0m), Goal(2, 3.0m) };

        Assert.Equal(3.0m, ProgrammeGrades.Calculate(goals, courses, context).GermanAverage);
        Assert.Equal(1.0m, ProgrammeGrades.Calculate(goals.Take(1), courses.Take(1), context.WithoutPeriodWeights()).GermanAverage);
        // Year 1 alone (weight 0) is only a flagged preview of the plain average; with a year-2 grade it is gone.
        var preview = ProgrammeGrades.Calculate(goals.Take(1), courses.Take(1), context);
        Assert.Equal(1.0m, preview.GermanAverage);
        Assert.True(preview.IsAverageProvisional);
        Assert.False(ProgrammeGrades.Calculate(goals, courses, context).IsAverageProvisional);
    }

    [Fact]
    public void The_source_ids_are_stable()
    {
        Assert.Equal("manual", ProgrammeGrades.SourceId(GradeSource.Override));
        Assert.Equal("assessments", ProgrammeGrades.SourceId(GradeSource.Derived));
        Assert.Equal("none", ProgrammeGrades.SourceId(GradeSource.None));
    }

    // The German-grade line of the summary cards: the native average plus its German equivalent.
    // The pages show the equivalent only for a scale other than the German grade.

    [Fact]
    public void A_german_programme_has_its_average_as_the_german_grade_without_conversion()
    {
        var grades = ProgrammeGrades.Calculate([Goal(1, 1.7m, completed: true)], [Course(1)], GradingContext.Germany);

        Assert.Equal(GradeScaleKind.GermanGrade, grades.Scheme.Scale.Kind);
        Assert.Equal(1.7m, grades.NativeAverage);
        Assert.Equal(1.7m, grades.GermanAverage);
    }

    [Theory]
    [InlineData("uk", 64, 2.8)]
    [InlineData("uk", 40, 4.0)]
    [InlineData("ch", 5, 2.5)]
    [InlineData("ch", 6, 1.0)]
    public void A_foreign_programme_converts_its_average_to_a_german_grade(string presetId, double grade, double expectedGerman)
    {
        Assert.True(GradingPresets.TryGet(presetId, out var scheme));
        var context = GradingContext.Germany with { Scheme = scheme };

        // Semester 3: the UK preset weighs year 1 (semesters 1-2) with 0.
        var grades = ProgrammeGrades.Calculate([Goal(1, (decimal)grade, completed: true)], [Course(1, semester: 3)], context);

        Assert.Equal((decimal)grade, grades.NativeAverage);
        Assert.Equal((decimal)expectedGerman, grades.GermanAverage);
    }

    [Fact]
    public void A_german_style_grade_in_a_percentage_programme_is_a_failing_percentage()
    {
        // What the v5.16.2 device test showed: 1.7 entered as a final grade in a programme whose scheme
        // is a percentage scale (pass 40) is 1.7 %, so its German equivalent is 5.0 - the conversion is
        // right, the grade was entered on the wrong scale (the input suggested "e.g. 1,3").
        var context = GradingContext.Germany with { Scheme = GradingPresets.Germany with { Scale = GradeScale.Percentage, PassMark = 40m } };

        var grades = ProgrammeGrades.Calculate([Goal(1, 1.7m, completed: true)], [Course(1)], context);

        Assert.Equal(1.7m, grades.NativeAverage);
        Assert.Equal(5.0m, grades.GermanAverage);
    }

    [Fact]
    public void The_scheme_of_a_course_is_the_programmes_with_the_courses_own_scale()
    {
        var context = GradingContext.Germany with
        {
            Scheme = GradingPresets.UnitedKingdom,
            Courses = new Dictionary<int, CourseGradingData>
            {
                [1] = new(new CourseScaleOverride(GradeScale.German, 4.0m), PassRule.EveryAssessment, [], []),
            },
        };

        var overridden = context.SchemeOfCourse(1);
        Assert.Equal(GradeScale.German, overridden.Scale);
        Assert.Equal(4.0m, overridden.PassMark);
        Assert.Equal(PassRule.EveryAssessment, overridden.PassRule);
        Assert.Same(GradingPresets.UnitedKingdom, context.SchemeOfCourse(2));
    }
}
