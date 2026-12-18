// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>
/// Executes a grading scheme for ONE course: derived grade, coverage, provisional state, pass
/// decision and projection. Pure and static: no I/O, no clock, decimal arithmetic.
/// <para>
/// Weights. Weights are relative. A group is a single weighted unit among the top-level
/// assessments; inside it, the items share the group's weight in proportion to their own weights.
/// If all weights on one level are 0 (or negative), every unit on that level counts equally - a
/// course with only unweighted assessments is the plain mean. A group without items is ignored.
/// Every item therefore ends up with one flat "effective weight", and grade, coverage and
/// projection are all computed from that one list.
/// </para>
/// <para>
/// Rounding. The scheme's rounding is applied once, to the course grade - never to a group's
/// mean or any other intermediate value. A final-grade override is shown as entered, not rounded.
/// </para>
/// </summary>
public static class CourseGradeCalculator
{
    private readonly record struct Weighted(decimal Weight, decimal? Grade);

    /// <summary>Calculates the course's result under its resolved scheme (see <see cref="CourseGradeInput.ResolveScheme"/>).</summary>
    public static CourseGradeResult Calculate(CourseGradeInput course, GradingScheme programmeScheme)
    {
        var scheme = course.ResolveScheme(programmeScheme);

        if (course.OverrideGrade is { } final)
        {
            var status = scheme.IsPassing(final) ? PassStatus.Passed : PassStatus.Failed;
            return new CourseGradeResult(
                course.CourseId, final, GradeSource.Override, 1m, false, status, scheme.Scale, scheme.PassMark);
        }

        var items = Flatten(course);
        var total = 0m;
        var graded = 0m;
        var sum = 0m;
        var anyFailedItem = false;
        foreach (var item in items)
        {
            total += item.Weight;
            if (item.Grade is not { } grade) continue;
            graded += item.Weight;
            sum += item.Weight * grade;
            if (!scheme.IsPassing(grade)) anyFailedItem = true;
        }

        var coverage = total > 0m ? graded / total : 0m;
        if (graded <= 0m)
        {
            // Nothing (with weight) is graded: no grade, though a failed zero-weight item still fails
            // under every_assessment.
            var early = scheme.PassRule == PassRule.EveryAssessment && anyFailedItem
                ? PassStatus.Failed
                : PassStatus.Undecided;
            return new CourseGradeResult(
                course.CourseId, null, GradeSource.None, coverage, true, early, scheme.Scale, scheme.PassMark);
        }

        var derived = scheme.Rounding.Apply(sum / graded);
        var provisional = coverage < 1m;
        return new CourseGradeResult(
            course.CourseId, derived, GradeSource.Derived, coverage, provisional,
            DecidePass(scheme, derived, provisional, anyFailedItem), scheme.Scale, scheme.PassMark);
    }

    /// <summary>
    /// Pass decision of a derived grade. A provisional course is undecided - its average can still
    /// move - except that under every_assessment one failed assessment already decides "failed".
    /// </summary>
    private static PassStatus DecidePass(GradingScheme scheme, decimal grade, bool provisional, bool anyFailedItem)
    {
        if (scheme.PassRule == PassRule.EveryAssessment && anyFailedItem) return PassStatus.Failed;
        if (provisional) return PassStatus.Undecided;
        return scheme.IsPassing(grade) ? PassStatus.Passed : PassStatus.Failed;
    }

    /// <summary>
    /// "What do I need": the average the remaining (ungraded) weight must reach so the course
    /// grade reaches <paramref name="target"/> (a value of the course's scale). Direction-aware.
    /// The comparison uses the unrounded course grade, so with a rounding scheme the answer can be
    /// up to half a rounding step too strict, never too lenient. A course with a final grade has
    /// nothing remaining.
    /// </summary>
    public static GradeProjection Project(CourseGradeInput course, GradingScheme programmeScheme, decimal target)
    {
        if (course.OverrideGrade.HasValue) return new GradeProjection(ProjectionOutcome.NoRemaining, null);
        var scale = course.ResolveScheme(programmeScheme).Scale;

        var items = Flatten(course);
        var remaining = 0m;
        var gradedWeight = 0m;
        var gradedSum = 0m;
        foreach (var item in items)
        {
            if (item.Grade is { } grade)
            {
                gradedWeight += item.Weight;
                gradedSum += item.Weight * grade;
            }
            else
            {
                remaining += item.Weight;
            }
        }
        if (remaining <= 0m) return new GradeProjection(ProjectionOutcome.NoRemaining, null);

        var all = gradedWeight + remaining;
        var ifWorst = (gradedSum + remaining * scale.Worst) / all;
        if (scale.Compare(ifWorst, target) >= 0) return new GradeProjection(ProjectionOutcome.AlreadySecured, null);

        var ifBest = (gradedSum + remaining * scale.Best) / all;
        if (scale.Compare(ifBest, target) < 0) return new GradeProjection(ProjectionOutcome.Unreachable, null);

        var required = (target * all - gradedSum) / remaining;
        return new GradeProjection(ProjectionOutcome.Required, required);
    }

    /// <summary>The flat list of every item with its effective weight (see the type remarks).</summary>
    private static List<Weighted> Flatten(CourseGradeInput course)
    {
        var assessments = course.Assessments ?? Array.Empty<AssessmentInput>();
        var groups = course.Groups ?? Array.Empty<AssessmentGroupInput>();

        // Top-level units: each single assessment, and each non-empty group.
        var unitWeightSum = 0m;
        foreach (var assessment in assessments) unitWeightSum += NonNegative(assessment.Weight);
        foreach (var group in groups)
        {
            if (group.Items is not { Count: > 0 }) continue;
            unitWeightSum += NonNegative(group.Weight);
        }
        var equalUnits = unitWeightSum <= 0m;

        var result = new List<Weighted>();
        foreach (var assessment in assessments)
        {
            result.Add(new Weighted(UnitWeight(assessment.Weight, equalUnits), assessment.Grade));
        }
        foreach (var group in groups)
        {
            if (group.Items is not { Count: > 0 } items) continue;
            var unitWeight = UnitWeight(group.Weight, equalUnits);
            var itemWeightSum = 0m;
            foreach (var item in items) itemWeightSum += NonNegative(item.Weight);
            foreach (var item in items)
            {
                var share = itemWeightSum > 0m ? NonNegative(item.Weight) / itemWeightSum : 1m / items.Count;
                result.Add(new Weighted(unitWeight * share, item.Grade));
            }
        }
        return result;
    }

    private static decimal UnitWeight(decimal weight, bool equalUnits) => equalUnits ? 1m : NonNegative(weight);

    private static decimal NonNegative(decimal weight) => weight > 0m ? weight : 0m;
}
