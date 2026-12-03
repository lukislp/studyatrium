// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Shared;

/// <summary>Which existing look a <see cref="SectionHeading"/> keeps. The heading element changes, the
/// look does not: each value maps to the CSS class the plain div used to carry.</summary>
public enum SectionHeadingVariant
{
    /// <summary>The small upper-case label of a Setup / Stats card (<c>.ss-label</c>).</summary>
    SetupLabel,

    /// <summary>The small upper-case label of a Dashboard / Planner card (<c>.card-label</c>).</summary>
    CardLabel,

    /// <summary>No look of its own: the heading takes font, colour and case from its parent
    /// (<c>.sl-heading-plain</c>), for a heading inside an element that is already styled.</summary>
    Inherit,
}
