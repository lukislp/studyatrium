// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

/// <summary>What is wrong with a programme structure. The client maps these to its localized
/// texts; the server answers with <see cref="StudyProgramViolation.Message"/>.</summary>
public enum StudyProgramRuleError
{
    NameEmpty,
    NameTooLong,
    NoCourses,
    TooManyCourses,
    TooManyGroups,
    GroupNameInvalid,
    GroupQuotaInvalid,
    GroupDuplicate,
    CourseNameEmpty,
    CourseEctsInvalid,
    CourseSemesterInvalid,
    CourseGroupUndefined,
    // Only an edit (PUT /api/studyprograms/{id}) can break these.
    VersionRequired,
    GroupUnknown,
    GroupIdDuplicate,
    CourseUnknown,
    CourseIdDuplicate,
    CourseOmitted,
    TopicRenameInvalid,
}

/// <summary>The first broken rule. <see cref="Message"/> is the English text the API answers with
/// (400); it is part of the wire contract, so the wording must not change casually.</summary>
public sealed record StudyProgramViolation(StudyProgramRuleError Error, string Message);

/// <summary>
/// The one definition of what a valid study-programme structure is (name, elective groups with
/// quotas, courses with semester/ECTS/group), shared by the server (StudyProgramService) and the
/// programme editor (StudyProgramDraft in the client) so the two can no longer drift apart. It validates the
/// create-request shape and, through <see cref="IStudyProgramGroupShape"/> and
/// <see cref="IStudyProgramCourseShape"/>, the edit-request shape, so creating and editing
/// follow one rule; what an edit may additionally not do (leave a course out, point at an id
/// the programme does not have) is <see cref="ValidateEdit"/>. The normalisation helpers (trim, defaults, topic list format) live here for the
/// same reason: what the form builds and what the server stores follow one rule.
/// </summary>
public static class StudyProgramRules
{
    public const int MaxNameLength = 100;
    public const int MaxCourses = 300;
    public const int MaxGroups = 50;
    public const int MinSemester = 1;
    public const int MaxSemester = 20;
    public const int MinEcts = 1;

    // Length caps of the request fields (enforced by model validation before the service runs).
    public const int MaxRequestNameLength = 200;
    public const int MaxCodeLength = 50;
    public const int MaxColorLength = 32;
    public const int MaxIconLength = 50;

    public const string DefaultColor = "#6C5CE7";
    public const string DefaultIcon = "\U0001F4DA"; // books

    /// <summary>Checks a whole structure; null = valid. Order of the checks is part of the
    /// observable behaviour (the first violation wins). <paramref name="archivedCourseCount"/>: the
    /// archived courses the programme keeps that are not part of <paramref name="courses"/> (see
    /// <see cref="ValidateContent"/>).</summary>
    public static StudyProgramViolation? Validate(
        string? name,
        IReadOnlyList<IStudyProgramGroupShape>? groups,
        IReadOnlyList<IStudyProgramCourseShape>? courses,
        int archivedCourseCount = 0)
    {
        return ValidateName(name) ?? ValidateContent(groups, courses, archivedCourseCount);
    }

    /// <summary>Everything except the name: course/group counts, the groups, the courses. A form
    /// that shows the name error and the course error side by side asks for the two separately.
    /// A programme needs at least one course, and an archived course is a course:
    /// <paramref name="archivedCourseCount"/> is how many archived courses the programme keeps
    /// outside of <paramref name="courses"/> (an edit may leave them out), so a programme whose
    /// courses are all archived can still be renamed and edited. They count towards
    /// <see cref="MaxCourses"/> as well - they are stored rows like any other.</summary>
    public static StudyProgramViolation? ValidateContent(
        IReadOnlyList<IStudyProgramGroupShape>? groups,
        IReadOnlyList<IStudyProgramCourseShape>? courses,
        int archivedCourseCount = 0)
    {
        if (courses == null || courses.Count + archivedCourseCount == 0)
            return new(StudyProgramRuleError.NoCourses, "At least one course is required.");
        if (courses.Count + archivedCourseCount > MaxCourses)
            return new(StudyProgramRuleError.TooManyCourses, $"At most {MaxCourses} courses per study program.");
        groups ??= Array.Empty<IStudyProgramGroupShape>();
        if (groups.Count > MaxGroups)
            return new(StudyProgramRuleError.TooManyGroups, $"At most {MaxGroups} elective groups per study program.");

        var groupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            if (ValidateGroup(group, groupNames) is { } groupViolation) return groupViolation;

        foreach (var course in courses)
            if (ValidateCourse(course, groupNames) is { } courseViolation) return courseViolation;

        return null;
    }

    public static StudyProgramViolation? ValidateName(string? name)
    {
        var trimmed = NormalizeName(name);
        if (trimmed.Length == 0)
            return new(StudyProgramRuleError.NameEmpty, "Name must not be empty.");
        if (trimmed.Length > MaxNameLength)
            return new(StudyProgramRuleError.NameTooLong, $"Name must be at most {MaxNameLength} characters long.");
        return null;
    }

    /// <summary>Checks one elective group and, when it is fine, records its name in
    /// <paramref name="groupNames"/> (case-insensitive set) so duplicates are caught.</summary>
    public static StudyProgramViolation? ValidateGroup(IStudyProgramGroupShape group, ISet<string> groupNames)
    {
        var groupName = NormalizeName(group.Name);
        if (groupName.Length is 0 or > MaxNameLength)
            return new(StudyProgramRuleError.GroupNameInvalid,
                $"Every elective group needs a name (max. {MaxNameLength} characters).");
        if (group.EctsQuota < MinEcts)
            return new(StudyProgramRuleError.GroupQuotaInvalid, "Every elective group's ECTS quota must be greater than 0.");
        if (!groupNames.Add(groupName))
            return new(StudyProgramRuleError.GroupDuplicate, $"Elective group '{groupName}' is duplicated.");
        return null;
    }

    /// <param name="groupNames">The (case-insensitive) names of the structure's elective groups.</param>
    public static StudyProgramViolation? ValidateCourse(IStudyProgramCourseShape course, ISet<string> groupNames)
    {
        if (string.IsNullOrWhiteSpace(course.Name))
            return new(StudyProgramRuleError.CourseNameEmpty, "Every course needs a name.");
        var courseName = course.Name.Trim();
        if (course.Ects < MinEcts)
            return new(StudyProgramRuleError.CourseEctsInvalid, $"Course '{courseName}': ECTS must be greater than 0.");
        if (course.Semester < MinSemester || course.Semester > MaxSemester)
            return new(StudyProgramRuleError.CourseSemesterInvalid,
                $"Course '{courseName}': semester must be between {MinSemester} and {MaxSemester}.");
        if (!string.IsNullOrWhiteSpace(course.Group) && !groupNames.Contains(course.Group.Trim()))
            return new(StudyProgramRuleError.CourseGroupUndefined,
                $"Course '{courseName}': elective group '{course.Group.Trim()}' is not defined.");
        return null;
    }

    /// <summary>An edit must carry the version it was based on: without one there is nothing to
    /// detect a concurrent change with.</summary>
    public static StudyProgramViolation? ValidateVersion(int? version) =>
        version.HasValue
            ? null
            : new(StudyProgramRuleError.VersionRequired, "Version is required: send the version the edit is based on.");

    /// <summary>Validates an edit request as a whole: the structure rules above plus the
    /// edit-only ones against what the programme currently holds. Check <see cref="ValidateVersion"/>
    /// and the version match first (a stale edit is a conflict, not a validation error).</summary>
    public static StudyProgramViolation? ValidateUpdate(UpdateStudyProgramRequestDto request, StudyProgramBaseline baseline)
    {
        // Archived courses the request leaves out stay in the programme and count as its courses.
        var listed = request.Courses.Where(c => c.Id.HasValue).Select(c => c.Id!.Value).ToHashSet();
        var archivedLeftOut = baseline.Courses.Count(c => c.Value.Archived && !listed.Contains(c.Key));
        return Validate(request.Name, request.Groups, request.Courses, archivedLeftOut) ?? ValidateEdit(request, baseline);
    }

    /// <summary>The rules that only exist because the programme already has rows: ids must belong
    /// to it and be used once, every active course must stay in the request (an edit never
    /// deletes), and a topic rename must name an existing topic of that course.</summary>
    public static StudyProgramViolation? ValidateEdit(UpdateStudyProgramRequestDto request, StudyProgramBaseline baseline)
    {
        var groupIds = new HashSet<int>();
        foreach (var group in request.Groups)
        {
            if (group.Id is not int groupId) continue;
            if (!baseline.GroupIds.Contains(groupId))
                return new(StudyProgramRuleError.GroupUnknown, $"Elective group {groupId} does not belong to this study program.");
            if (!groupIds.Add(groupId))
                return new(StudyProgramRuleError.GroupIdDuplicate, $"Elective group {groupId} is listed twice.");
        }

        var courseIds = new HashSet<int>();
        foreach (var course in request.Courses)
        {
            var courseName = NormalizeName(course.Name);
            BaselineCourse? existing = null;
            if (course.Id is int courseId)
            {
                if (!baseline.Courses.TryGetValue(courseId, out existing))
                    return new(StudyProgramRuleError.CourseUnknown, $"Course {courseId} does not belong to this study program.");
                if (!courseIds.Add(courseId))
                    return new(StudyProgramRuleError.CourseIdDuplicate, $"Course {courseId} is listed twice.");
            }

            var renamedFrom = new HashSet<string>(StringComparer.Ordinal);
            foreach (var topic in course.Topics)
            {
                if (string.IsNullOrWhiteSpace(topic.PreviousName)) continue;
                var previous = NormalizeTopic(topic.PreviousName);
                if (existing is null || NormalizeTopic(topic.Name).Length == 0
                    || !existing.Topics.Contains(previous) || !renamedFrom.Add(previous))
                    return new(StudyProgramRuleError.TopicRenameInvalid,
                        $"Course '{courseName}': topic '{previous}' cannot be renamed (it must be an existing topic of the course, once).");
            }
        }

        foreach (var (id, course) in baseline.Courses)
            if (!course.Archived && !courseIds.Contains(id))
                return new(StudyProgramRuleError.CourseOmitted,
                    $"Course '{course.Name}' cannot be left out of an edit; courses are only ever removed by archiving or deleting them.");
        return null;
    }

    public static string NormalizeName(string? name) => name?.Trim() ?? "";

    public static string NormalizeCode(string? code) => code?.Trim() ?? "";

    public static string NormalizeColor(string? color) =>
        string.IsNullOrWhiteSpace(color) ? DefaultColor : color.Trim();

    public static string NormalizeIcon(string? icon) =>
        string.IsNullOrWhiteSpace(icon) ? DefaultIcon : icon.Trim();

    /// <summary>The stored topic list: comma-separated like CourseGoalEntity.CompletedTopics. The
    /// format cannot carry commas within a topic name by design, so they are filtered out.</summary>
    public static string NormalizeTopics(IEnumerable<string>? topics) =>
        string.Join(",", topics?
            .Select(NormalizeTopic)
            .Where(t => t.Length > 0) ?? Enumerable.Empty<string>());

    /// <summary>One topic name as it is stored (and as CourseGoalEntity.CompletedTopics compares it).</summary>
    public static string NormalizeTopic(string? topic) => (topic ?? "").Trim().Replace(",", "");

    /// <summary>
    /// The completed-topics list of a course's goal after the course's topics were renamed: every
    /// ticked topic whose old name is renamed takes the new one, all at once (so swapping two names
    /// works), duplicates collapse. Ticks of topics that were not renamed stay, even if the topic
    /// is gone from the course (they are history).
    /// </summary>
    public static string RenameCompletedTopics(string? completedTopics, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return completedTopics ?? "";
        var renamed = SplitTopics(completedTopics).Select(t => renames.TryGetValue(t, out var to) ? to : t);
        return string.Join(",", renamed.Distinct(StringComparer.Ordinal));
    }

    /// <summary>The old-to-new name pairs an edit asks for on one course (topics with a
    /// PreviousName that differs from the Name).</summary>
    public static Dictionary<string, string> TopicRenames(IEnumerable<StudyProgramTopicEditDto> topics)
    {
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var topic in topics)
        {
            if (string.IsNullOrWhiteSpace(topic.PreviousName)) continue;
            var from = NormalizeTopic(topic.PreviousName);
            var to = NormalizeTopic(topic.Name);
            if (from != to) renames[from] = to;
        }
        return renames;
    }

    /// <summary>Inverse of <see cref="NormalizeTopics"/>: the stored/typed comma-separated text as a list.</summary>
    public static List<string> SplitTopics(string? topics) =>
        (topics ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

/// <summary>The part of a programme an edit is checked against, with course ids as clients see
/// them (CourseDto.Id), group ids as stored.</summary>
public sealed record StudyProgramBaseline(
    IReadOnlySet<int> GroupIds,
    IReadOnlyDictionary<int, BaselineCourse> Courses);

/// <param name="Topics">The topic names the course holds now (normalised).</param>
public sealed record BaselineCourse(string Name, bool Archived, IReadOnlySet<string> Topics);
