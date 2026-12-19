// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>One change of a position: the row (assessment or group) and its new sort order.</summary>
public readonly record struct SortChange(int Id, int SortOrder);

/// <summary>The user asked to move a row one place: an assessment or a group, up (-1) or down (+1).</summary>
public readonly record struct RowMove(bool IsGroup, int Id, int Direction);

/// <summary>Where keyboard focus goes after a row moved: the button that was pressed (or its opposite, when the row reached the end of its list). <see cref="Sequence"/> makes each request a new one.</summary>
public sealed record MoveFocus(bool IsGroup, int Id, int Direction, int Sequence);

/// <summary>
/// What the assessment editor shows of ONE course, as plain data and pure calculation: the rows as
/// the API returned them (in their order), the scheme that applies to the course and the final grade
/// entered on it. The grade, the pass state, the band and the projection are the Shared calculator's
/// (<see cref="CourseGradeCalculator"/>), fed through <see cref="AssessmentInputs"/> exactly like the
/// server feeds it, so the numbers here are the numbers of every summary. Nothing here talks to the
/// network or knows a text; the editor builds a new board from each answer of the server.
/// </summary>
public sealed class CourseAssessmentBoard
{
    private readonly GradingScheme _programmeScheme;
    private readonly CourseGradingData? _gradingData;
    private readonly CourseAssessmentsDto _rows;

    public CourseAssessmentBoard(
        int courseId, GradingScheme programmeScheme, CourseGradingData? gradingData, CourseAssessmentsDto rows, decimal? finalGrade)
    {
        CourseId = courseId;
        _programmeScheme = programmeScheme;
        _gradingData = gradingData;
        _rows = rows;
        FinalGrade = finalGrade;
        Groups = rows.Groups.OrderBy(g => g.SortOrder).ThenBy(g => g.Id).ToList();
        var groupIds = Groups.Select(g => g.Id).ToHashSet();
        var ordered = rows.Assessments.OrderBy(a => a.SortOrder).ThenBy(a => a.Id).ToList();
        TopLevel = ordered.Where(a => a.GroupId is not int gid || !groupIds.Contains(gid)).ToList();
        _members = Groups.ToDictionary(g => g.Id, g => (IReadOnlyList<AssessmentDto>)ordered.Where(a => a.GroupId == g.Id).ToList());
        Scheme = Input().ResolveScheme(programmeScheme);
    }

    private readonly Dictionary<int, IReadOnlyList<AssessmentDto>> _members;

    public int CourseId { get; }

    /// <summary>The final grade entered on the course (it wins over the assessments), or null.</summary>
    public decimal? FinalGrade { get; }

    /// <summary>The scheme that applies to this course: the programme's with the course's own scale and pass rule.</summary>
    public GradingScheme Scheme { get; }

    public GradeScale Scale => Scheme.Scale;

    /// <summary>The groups in their order.</summary>
    public IReadOnlyList<AssessmentGroupDto> Groups { get; }

    /// <summary>The assessments without a group, in their order.</summary>
    public IReadOnlyList<AssessmentDto> TopLevel { get; }

    /// <summary>The assessments of a group, in their order.</summary>
    public IReadOnlyList<AssessmentDto> MembersOf(int groupId) =>
        _members.TryGetValue(groupId, out var members) ? members : [];

    public int AssessmentCount => _rows.Assessments.Count;

    public bool HasAssessments => AssessmentCount > 0;

    public bool CanAddAssessment => AssessmentCount < AssessmentRules.MaxAssessmentsPerCourse;

    public bool CanAddGroup => Groups.Count < AssessmentRules.MaxGroupsPerCourse;

    public bool HasFinalGrade => FinalGrade.HasValue;

    /// <summary>The calculator input; <paramref name="withFinalGrade"/> false leaves the entered final grade out (what the assessments alone give).</summary>
    public CourseGradeInput Input(bool withFinalGrade = true) =>
        AssessmentInputs.ForCourse(CourseId, _gradingData, _rows, withFinalGrade ? FinalGrade : null);

    /// <summary>The course's result as the summaries calculate it: the final grade wins when there is one.</summary>
    public CourseGradeResult Result => CourseGradeCalculator.Calculate(Input(), _programmeScheme);

    /// <summary>The classification band of the grade, or null (no grade, no bands, below all of them).</summary>
    public ClassificationBand? Band => Result.Grade is { } grade ? Scheme.Classify(grade) : null;

    /// <summary>
    /// "What do I need": the average the outstanding assessments must reach for the course grade to
    /// reach <paramref name="target"/>. A final grade means nothing is outstanding; the editor does not
    /// ask for a projection then (it asks to remove the final grade first).
    /// </summary>
    public GradeProjection Project(decimal target) => CourseGradeCalculator.Project(Input(), _programmeScheme, target);

    /// <summary>True when a target is a value of the course's scale (the range a typed target must be in).</summary>
    public bool IsValidTarget(decimal target) => target >= Scale.Min && target <= Scale.Max;

    /// <summary>Whether a projection makes sense: a scale with a range (not pass/fail), assessments, and no final grade overriding them.</summary>
    public bool CanProject => Scale.Kind != GradeScaleKind.PassFail && HasAssessments && !HasFinalGrade;

    /// <summary>The position of an assessment among the ones it sits with (its group, or the top level), 1-based, and how many there are.</summary>
    public (int Position, int Count) PositionOfAssessment(AssessmentDto assessment)
    {
        var siblings = SiblingsOf(assessment);
        return (siblings.ToList().FindIndex(a => a.Id == assessment.Id) + 1, siblings.Count);
    }

    public (int Position, int Count) PositionOfGroup(AssessmentGroupDto group) =>
        (Groups.ToList().FindIndex(g => g.Id == group.Id) + 1, Groups.Count);

    /// <summary>The new sort orders when an assessment moves one place (-1 up, +1 down) within its group / the top level; empty when it cannot move.</summary>
    public IReadOnlyList<SortChange> MoveAssessment(int assessmentId, int direction)
    {
        var assessment = _rows.Assessments.FirstOrDefault(a => a.Id == assessmentId);
        return assessment is null
            ? []
            : Reorder(SiblingsOf(assessment).Select(a => new SortChange(a.Id, a.SortOrder)).ToList(), assessmentId, direction);
    }

    /// <summary>The new sort orders when a group moves one place.</summary>
    public IReadOnlyList<SortChange> MoveGroup(int groupId, int direction) =>
        Reorder(Groups.Select(g => new SortChange(g.Id, g.SortOrder)).ToList(), groupId, direction);

    private IReadOnlyList<AssessmentDto> SiblingsOf(AssessmentDto assessment) =>
        assessment.GroupId is int groupId && _members.ContainsKey(groupId) ? MembersOf(groupId) : TopLevel;

    /// <summary>
    /// Swaps an item with its neighbour. The sort orders of the neighbours are reused when they are all
    /// different (two rows change); a list with ties (a row written with an explicit order) is
    /// numbered afresh 0..n-1, so the move always takes effect. Only rows whose order changes are returned.
    /// </summary>
    private static IReadOnlyList<SortChange> Reorder(IReadOnlyList<SortChange> siblings, int id, int direction)
    {
        var index = siblings.ToList().FindIndex(s => s.Id == id);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= siblings.Count) return [];

        var order = siblings.Select(s => s.Id).ToList();
        (order[index], order[target]) = (order[target], order[index]);
        var values = siblings.Select(s => s.SortOrder).ToList();
        var assigned = values.Distinct().Count() == values.Count ? values : Enumerable.Range(0, values.Count).ToList();
        var before = siblings.ToDictionary(s => s.Id, s => s.SortOrder);

        var changes = new List<SortChange>();
        for (var i = 0; i < order.Count; i++)
        {
            if (before[order[i]] != assigned[i]) changes.Add(new SortChange(order[i], assigned[i]));
        }
        return changes;
    }
}
