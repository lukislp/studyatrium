// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Client.Models;

/// <summary>
/// The working copy of a study programme while a user creates or edits it: the state of
/// <c>StudyProgramEditor</c>, with no UI in it. A new programme (<see cref="ForNew"/>) is built up
/// and sent as one POST (<see cref="ToCreateRequest"/>); an existing one is loaded from
/// <see cref="StudyProgramStructureDto"/> (<see cref="FromStructure"/>) and sent back as one PUT
/// (<see cref="ToUpdateRequest"/>) carrying the version it was loaded at. What is valid is decided
/// by <see cref="StudyProgramRules"/> (Shared), the code the server runs too; this class only asks
/// it, per item, so a form can mark the item that is wrong.
///
/// Courses belong to a semester by their own number; the semester list is only a count, so an empty
/// semester can exist while editing (and is simply not in the request). An elective group is
/// referenced by object, not by name, so renaming a group cannot orphan its courses. Archived
/// courses are not part of the draft (they are not edited here and the server leaves an omitted
/// archived course exactly as it is); only their number is kept, for a note.
/// </summary>
public sealed class StudyProgramDraft
{
    private int _nextLocalId;

    private StudyProgramDraft(int? id, int? version)
    {
        Id = id;
        Version = version;
    }

    /// <summary>Id of the programme being edited; null while a new one is built.</summary>
    public int? Id { get; }

    /// <summary>The structure version this draft was loaded at (what the PUT is based on); null for a new programme.</summary>
    public int? Version { get; }

    public bool IsEdit => Id != null;

    public string Name { get; set; } = "";
    public List<GroupDraft> Groups { get; } = new();
    public List<CourseDraft> Courses { get; } = new();

    /// <summary>How many semesters the editor shows (1..<see cref="StudyProgramRules.MaxSemester"/>).</summary>
    public int SemesterCount { get; private set; } = 1;

    /// <summary>Archived courses of the programme: not shown, not sent, not changed.</summary>
    public int ArchivedCourseCount { get; private set; }

    public static StudyProgramDraft ForNew() => new(null, null);

    public static StudyProgramDraft FromStructure(StudyProgramStructureDto structure)
    {
        var draft = new StudyProgramDraft(structure.Id, structure.Version) { Name = structure.Name };
        var groupsById = new Dictionary<int, GroupDraft>();
        foreach (var group in structure.Groups)
        {
            var added = draft.NewGroup(group.Name, group.EctsQuota);
            added.Id = group.Id;
            groupsById[group.Id] = added;
        }

        foreach (var course in structure.Courses)
        {
            if (course.ArchivedAt != null)
            {
                draft.ArchivedCourseCount++;
                continue;
            }
            draft.Courses.Add(new CourseDraft
            {
                Id = course.Id,
                Semester = course.Semester,
                Name = course.Name,
                Code = course.Code,
                Color = course.Color,
                Icon = course.Icon,
                Ects = course.Ects,
                Elective = draft.Groups.FirstOrDefault(g =>
                    !string.IsNullOrEmpty(course.Group) && string.Equals(g.Name, course.Group, StringComparison.OrdinalIgnoreCase)),
                Topics = course.Topics.Select(t => new TopicDraft { Name = t, PreviousName = t }).ToList(),
            });
        }
        draft.SemesterCount = Math.Clamp(
            Math.Max(1, draft.Courses.Count == 0 ? 1 : draft.Courses.Max(c => c.Semester)),
            StudyProgramRules.MinSemester, StudyProgramRules.MaxSemester);
        return draft;
    }

    // ── Semesters ────────────────────────────────────────────────────────────────────────────

    public IEnumerable<CourseDraft> CoursesOf(int semester) => Courses.Where(c => c.Semester == semester);

    public bool CanAddSemester => SemesterCount < StudyProgramRules.MaxSemester;

    public void AddSemester()
    {
        if (CanAddSemester) SemesterCount++;
    }

    /// <summary>A semester can go while no SAVED course sits in it or after it: removing it moves
    /// every later semester one up, and a saved course must not change its semester behind the
    /// user's back (moving it is an explicit edit of the course). New courses in it go with it.</summary>
    public bool CanRemoveSemester(int semester) =>
        SemesterCount > 1 && semester >= 1 && semester <= SemesterCount
        && !Courses.Any(c => c.IsSaved && c.Semester >= semester);

    public void RemoveSemester(int semester)
    {
        if (!CanRemoveSemester(semester)) return;
        Courses.RemoveAll(c => c.Semester == semester);
        foreach (var course in Courses.Where(c => c.Semester > semester)) course.Semester--;
        SemesterCount--;
    }

    // ── Elective groups ──────────────────────────────────────────────────────────────────────

    /// <summary>Adds a group; the rule it broke when it is refused (empty/too long name, quota below 1, duplicate).</summary>
    public StudyProgramRuleError? TryAddGroup(string? name, int quota)
    {
        var group = new GroupDraft { Name = name ?? "", EctsQuota = quota };
        var existing = new HashSet<string>(Groups.Select(g => StudyProgramRules.NormalizeName(g.Name)), StringComparer.OrdinalIgnoreCase);
        if (StudyProgramRules.ValidateGroup(group, existing) is { } violation) return violation.Error;
        NewGroup(StudyProgramRules.NormalizeName(name), quota);
        return null;
    }

    private GroupDraft NewGroup(string name, int quota)
    {
        var group = new GroupDraft { LocalId = ++_nextLocalId, Name = name, EctsQuota = quota };
        Groups.Add(group);
        return group;
    }

    public GroupDraft? FindGroup(int localId) => Groups.FirstOrDefault(g => g.LocalId == localId);

    /// <summary>Removes a group; its courses become mandatory modules again.</summary>
    public void RemoveGroup(GroupDraft group)
    {
        Groups.Remove(group);
        foreach (var course in Courses.Where(c => c.Elective == group)) course.Elective = null;
    }

    // ── Courses ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Adds a new course made from <paramref name="form"/> (its pending topics included)
    /// to the semester the form is set to; the rule it broke when it is refused.</summary>
    public StudyProgramRuleError? TryAddCourse(CourseDraft form)
    {
        var course = form.Normalized();
        course.CommitPendingTopics();
        if (StudyProgramRules.ValidateCourse(course, GroupNameSet()) is { } violation) return violation.Error;
        Courses.Add(course);
        return null;
    }

    /// <summary>Removes a course the user added in this session. A saved course is never removed
    /// here (archiving and deleting are separate operations); returns whether it was removed.</summary>
    public bool RemoveCourse(CourseDraft course) => !course.IsSaved && Courses.Remove(course);

    public int TotalCourseCount => Courses.Count;

    /// <summary>Creditable ECTS of the draft - same semantics as CourseCatalog.CalcTotalEcts with an
    /// explicit quota dictionary: mandatory modules in full, elective groups up to their quota.</summary>
    public int TotalCreditableEcts =>
        Courses.Where(c => c.Elective == null).Sum(c => c.Ects)
        + Courses.Where(c => c.Elective != null).GroupBy(c => c.Elective!).Sum(g => g.Key.EctsQuota);

    // ── Validation ───────────────────────────────────────────────────────────────────────────

    /// <summary>Checks the whole draft with <see cref="StudyProgramRules"/>; the result tells a form
    /// where each problem is. Empty (<see cref="DraftIssues.Any"/> false) = ready to send.</summary>
    public DraftIssues Validate()
    {
        var issues = new DraftIssues { NameError = StudyProgramRules.ValidateName(Name) != null };

        var groupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Groups)
            if (StudyProgramRules.ValidateGroup(group, groupNames) is { } violation)
                issues.GroupErrors[group] = violation.Error;

        foreach (var course in Courses)
            if (StudyProgramRules.ValidateCourse(course, groupNames) is { } violation
                // A course that points at a group that is itself wrong is not wrong on its own:
                // the group row already says what to fix.
                && !(violation.Error == StudyProgramRuleError.CourseGroupUndefined && course.Elective != null && issues.GroupErrors.ContainsKey(course.Elective)))
                issues.CourseErrors[course] = violation.Error;

        var content = StudyProgramRules.ValidateContent(Groups, Courses);
        issues.NoCourses = content?.Error == StudyProgramRuleError.NoCourses;
        issues.LimitExceeded = content?.Error is StudyProgramRuleError.TooManyCourses or StudyProgramRuleError.TooManyGroups;
        // The rules found something the per-item pass did not attribute: the generic failure is the honest answer.
        issues.Other = content != null && !issues.NoCourses && !issues.LimitExceeded
            && issues.GroupErrors.Count == 0 && issues.CourseErrors.Count == 0;
        return issues;
    }

    private HashSet<string> GroupNameSet() =>
        new(Groups.Select(g => StudyProgramRules.NormalizeName(g.Name)), StringComparer.OrdinalIgnoreCase);

    // ── Requests ─────────────────────────────────────────────────────────────────────────────

    public CreateStudyProgramRequestDto ToCreateRequest() => new()
    {
        Name = StudyProgramRules.NormalizeName(Name),
        Groups = Groups.Select(g => new CreateStudyProgramGroupDto
        {
            Name = StudyProgramRules.NormalizeName(g.Name),
            EctsQuota = g.EctsQuota,
        }).ToList(),
        Courses = Courses.Select(c => new CreateStudyProgramCourseDto
        {
            Semester = c.Semester,
            Name = StudyProgramRules.NormalizeName(c.Name),
            Code = StudyProgramRules.NormalizeCode(c.Code),
            Color = StudyProgramRules.NormalizeColor(c.Color),
            Icon = StudyProgramRules.NormalizeIcon(c.Icon),
            Ects = c.Ects,
            Group = GroupNameOf(c),
            Topics = c.StoredTopics().Select(t => t.Name).ToList(),
        }).ToList(),
    };

    /// <summary>The PUT body: everything the draft holds, saved items by id, new ones without, topics
    /// that were renamed with the name they had when loaded (so their ticks follow).</summary>
    public UpdateStudyProgramRequestDto ToUpdateRequest() => new()
    {
        Name = StudyProgramRules.NormalizeName(Name),
        Version = Version,
        Groups = Groups.Select(g => new UpdateStudyProgramGroupDto
        {
            Id = g.Id,
            Name = StudyProgramRules.NormalizeName(g.Name),
            EctsQuota = g.EctsQuota,
        }).ToList(),
        Courses = Courses.Select(c => new UpdateStudyProgramCourseDto
        {
            Id = c.Id,
            Semester = c.Semester,
            Name = StudyProgramRules.NormalizeName(c.Name),
            Code = StudyProgramRules.NormalizeCode(c.Code),
            Color = StudyProgramRules.NormalizeColor(c.Color),
            Icon = StudyProgramRules.NormalizeIcon(c.Icon),
            Ects = c.Ects,
            Group = GroupNameOf(c),
            Topics = c.StoredTopics().Select(t => new StudyProgramTopicEditDto { Name = t.Name, PreviousName = t.PreviousName }).ToList(),
        }).ToList(),
    };

    private static string? GroupNameOf(CourseDraft course) =>
        course.Elective == null ? null : StudyProgramRules.NormalizeName(course.Elective.Name);
}

/// <summary>An elective group of a draft. <see cref="Id"/> is the stored id (null = added now),
/// <see cref="LocalId"/> only tells the groups of one draft apart (for a select).</summary>
public sealed class GroupDraft : IStudyProgramGroupShape
{
    public int? Id { get; set; }
    public int LocalId { get; set; }
    public string Name { get; set; } = "";
    public int EctsQuota { get; set; } = 10;
}

/// <summary>A topic of a course. <see cref="PreviousName"/> is the name it was loaded with (null =
/// added now); when <see cref="Name"/> differs, the save is a rename and keeps the topic's ticks.</summary>
public sealed class TopicDraft
{
    public string Name { get; set; } = "";
    public string? PreviousName { get; set; }
}

/// <summary>A course of a draft. <see cref="Id"/> is the course id of the API (null = added now,
/// not yet saved).</summary>
public sealed class CourseDraft : IStudyProgramCourseShape
{
    public int? Id { get; set; }
    public int Semester { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Color { get; set; } = StudyProgramRules.DefaultColor;
    public string Icon { get; set; } = StudyProgramRules.DefaultIcon;
    public int Ects { get; set; } = 5;
    public GroupDraft? Elective { get; set; }
    public List<TopicDraft> Topics { get; set; } = new();

    /// <summary>Topic names typed but not yet added to <see cref="Topics"/> (comma-separated).</summary>
    public string PendingTopics { get; set; } = "";

    public bool IsSaved => Id != null;

    string? IStudyProgramCourseShape.Group => Elective == null ? null : StudyProgramRules.NormalizeName(Elective.Name);

    /// <summary>Adds the typed topics (comma-separated) that are not in the list yet and clears the input.</summary>
    public void CommitPendingTopics()
    {
        foreach (var name in StudyProgramRules.SplitTopics(PendingTopics).Select(StudyProgramRules.NormalizeTopic))
            if (name.Length > 0 && Topics.All(t => StudyProgramRules.NormalizeTopic(t.Name) != name))
                Topics.Add(new TopicDraft { Name = name });
        PendingTopics = "";
    }

    public void RemoveTopic(TopicDraft topic) => Topics.Remove(topic);

    /// <summary>The topics as they will be stored: normalised, without empty or repeated names
    /// (a topic left empty counts as removed).</summary>
    public IEnumerable<TopicDraft> StoredTopics()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var topic in Topics)
        {
            var name = StudyProgramRules.NormalizeTopic(topic.Name);
            if (name.Length > 0 && seen.Add(name))
                yield return new TopicDraft { Name = name, PreviousName = topic.PreviousName };
        }
    }

    /// <summary>A copy with the values a stored course would have (trimmed, defaults, clamped) -
    /// what the "add course" form turns into.</summary>
    public CourseDraft Normalized() => new()
    {
        Semester = Semester,
        Name = StudyProgramRules.NormalizeName(Name),
        Code = StudyProgramRules.NormalizeCode(Code),
        Color = Color,
        Icon = StudyProgramRules.NormalizeIcon(Icon),
        Ects = Math.Clamp(Ects, 1, 60),
        Elective = Elective,
        Topics = Topics.Select(t => new TopicDraft { Name = t.Name }).ToList(),
        PendingTopics = PendingTopics,
    };

    /// <summary>The empty "add course" form that follows this one: keeps colour, ECTS and group -
    /// typical input series (several courses of one group) then only need name and code.</summary>
    public CourseDraft NextForm() => new()
    {
        Semester = Semester,
        Color = Color,
        Ects = Ects,
        Elective = Elective,
    };
}

/// <summary>What <see cref="StudyProgramDraft.Validate"/> found, by place.</summary>
public sealed class DraftIssues
{
    public bool NameError { get; init; }
    public bool NoCourses { get; set; }
    /// <summary>Too many courses or groups for one programme.</summary>
    public bool LimitExceeded { get; set; }
    /// <summary>A rule was broken that no field of the form explains.</summary>
    public bool Other { get; set; }
    public Dictionary<GroupDraft, StudyProgramRuleError> GroupErrors { get; } = new();
    public Dictionary<CourseDraft, StudyProgramRuleError> CourseErrors { get; } = new();

    public bool Any => NameError || NoCourses || LimitExceeded || Other || GroupErrors.Count > 0 || CourseErrors.Count > 0;
}
