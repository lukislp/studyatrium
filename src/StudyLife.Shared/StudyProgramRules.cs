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
}

/// <summary>The first broken rule. <see cref="Message"/> is the English text the API answers with
/// (400); it is part of the wire contract, so the wording must not change casually.</summary>
public sealed record StudyProgramViolation(StudyProgramRuleError Error, string Message);

/// <summary>
/// The one definition of what a valid study-programme structure is (name, elective groups with
/// quotas, courses with semester/ECTS/group), shared by the server (StudyProgramService) and the
/// client form (AddStudyProgramModal) so the two can no longer drift apart. It validates the
/// create-request shape, which is also the structure an edit will carry, so a later update reuses
/// it unchanged. The normalisation helpers (trim, defaults, topic list format) live here for the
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
    /// observable behaviour (the first violation wins).</summary>
    public static StudyProgramViolation? Validate(
        string? name,
        IReadOnlyList<CreateStudyProgramGroupDto>? groups,
        IReadOnlyList<CreateStudyProgramCourseDto>? courses)
    {
        return ValidateName(name) ?? ValidateContent(groups, courses);
    }

    /// <summary>Everything except the name: course/group counts, the groups, the courses. A form
    /// that shows the name error and the course error side by side asks for the two separately.</summary>
    public static StudyProgramViolation? ValidateContent(
        IReadOnlyList<CreateStudyProgramGroupDto>? groups,
        IReadOnlyList<CreateStudyProgramCourseDto>? courses)
    {
        if (courses == null || courses.Count == 0)
            return new(StudyProgramRuleError.NoCourses, "At least one course is required.");
        if (courses.Count > MaxCourses)
            return new(StudyProgramRuleError.TooManyCourses, $"At most {MaxCourses} courses per study program.");
        groups ??= Array.Empty<CreateStudyProgramGroupDto>();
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
    public static StudyProgramViolation? ValidateGroup(CreateStudyProgramGroupDto group, ISet<string> groupNames)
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
    public static StudyProgramViolation? ValidateCourse(CreateStudyProgramCourseDto course, ISet<string> groupNames)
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
            .Select(t => t.Trim().Replace(",", ""))
            .Where(t => t.Length > 0) ?? Enumerable.Empty<string>());

    /// <summary>Inverse of <see cref="NormalizeTopics"/>: the stored/typed comma-separated text as a list.</summary>
    public static List<string> SplitTopics(string? topics) =>
        (topics ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
