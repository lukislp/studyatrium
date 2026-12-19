// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>A semester range with its weight, as a row of the form.</summary>
public sealed class WeightRow
{
    public int FirstSemester { get; set; } = 1;
    public int LastSemester { get; set; } = 1;
    public decimal Weight { get; set; } = 1m;
}

/// <summary>A classification band, as a row of the form. <see cref="LabelKey"/> is what the user types as the band's
/// name; it is normalised to the key format of the rules (lower case, spaces become "_") when the scheme is built.</summary>
public sealed class BandRow
{
    public decimal Threshold { get; set; }
    public string LabelKey { get; set; } = "";
}

/// <summary>
/// The editable state of a programme's <see cref="GradingScheme"/>: what the scheme editor binds to,
/// with no UI and no grade math in it. <see cref="FromScheme"/> loads a scheme (the programme's, or a
/// preset), <see cref="ToScheme"/> builds the scheme to send, and <see cref="Validate"/> asks the same
/// <see cref="GradingSchemeRules"/> the server runs, so a rule lives once. Round trip: for every valid
/// scheme <c>FromScheme(s).ToScheme()</c> equals <c>s</c> field by field (see <see cref="Equivalent"/>).
/// </summary>
public sealed class GradingSchemeForm
{
    private GradingScheme _loaded = GradingPresets.Germany;

    public ScaleForm Scale { get; private set; } = ScaleForm.From(GradingPresets.Germany.Scale, GradingPresets.Germany.PassMark);
    public RoundingMode RoundingMode { get; set; } = RoundingMode.None;
    public int Decimals { get; set; }
    public PassRule PassRule { get; set; } = PassRule.AverageOnly;
    public List<WeightRow> Weights { get; } = new();
    public List<BandRow> Bands { get; } = new();

    /// <summary>The Germany preset, which a new programme and a programme without a stored scheme start with.</summary>
    public static GradingSchemeForm Germany() => FromScheme(GradingPresets.Germany);

    public static GradingSchemeForm FromScheme(GradingScheme scheme)
    {
        var form = new GradingSchemeForm();
        form.Load(scheme);
        form._loaded = scheme;
        return form;
    }

    /// <summary>Replaces everything the form holds with the preset's scheme; false when the preset is unknown.</summary>
    public bool ApplyPreset(string? id)
    {
        if (!GradingPresets.TryGet(id, out var scheme)) return false;
        Load(scheme);
        return true;
    }

    private void Load(GradingScheme scheme)
    {
        Scale = ScaleForm.From(scheme.Scale, scheme.PassMark);
        RoundingMode = scheme.Rounding.Mode;
        Decimals = scheme.Rounding.Decimals;
        PassRule = scheme.PassRule;
        Weights.Clear();
        Weights.AddRange(scheme.Aggregation.PeriodWeights.Select(w => new WeightRow
        {
            FirstSemester = w.FirstSemester,
            LastSemester = w.LastSemester,
            Weight = w.Weight,
        }));
        Bands.Clear();
        Bands.AddRange(scheme.Bands.Select(b => new BandRow { Threshold = b.Threshold, LabelKey = b.LabelKey }));
    }

    /// <summary>Changes the scale kind. Bands are tied to the values of the old scale, so they go with it.</summary>
    public void ChooseScaleKind(GradeScaleKind kind)
    {
        if (kind == Scale.Kind) return;
        Scale.ChooseKind(kind);
        Bands.Clear();
    }

    public void ChooseRounding(RoundingMode mode)
    {
        RoundingMode = mode;
        if (mode == RoundingMode.None) Decimals = 0;
        else if (Decimals == 0) Decimals = 1;
    }

    public WeightRow AddWeight()
    {
        var next = Weights.Count == 0 ? 1 : Weights.Max(w => w.LastSemester) + 1;
        var row = new WeightRow { FirstSemester = next, LastSemester = next, Weight = 1m };
        Weights.Add(row);
        return row;
    }

    public BandRow AddBand()
    {
        var scale = Scale.ToScale();
        // A new band starts at the worse end of the scale, below the one before (best band first).
        var threshold = Bands.Count == 0 ? scale.Best : Bands[^1].Threshold;
        var row = new BandRow { Threshold = threshold };
        Bands.Add(row);
        return row;
    }

    public GradingScheme ToScheme() => new(
        Scale.ToScale(),
        Scale.EffectivePassMark,
        RoundingMode == RoundingMode.None ? GradeRounding.None : new GradeRounding(RoundingMode, Decimals),
        PassRule,
        GradeAggregation.CreditWeightedBy(Weights.Select(w => new SemesterWeight(w.FirstSemester, w.LastSemester, w.Weight)).ToArray()),
        Array.AsReadOnly(Bands.Select(b => new ClassificationBand(b.Threshold, NormalizeLabelKey(b.LabelKey))).ToArray()));

    /// <summary>What <see cref="GradingSchemeRules"/> finds wrong with the scheme the form would send.</summary>
    public IReadOnlyList<GradingSchemeError> Validate() => GradingSchemeRules.Validate(ToScheme());

    /// <summary>The id of the preset the form currently equals, or null for a customised scheme.</summary>
    public string? MatchingPresetId
    {
        get
        {
            var current = ToScheme();
            return GradingPresets.All.FirstOrDefault(p => Equivalent(p.Scheme, current))?.Id;
        }
    }

    /// <summary>Whether the form differs from the scheme it was loaded with (what decides if a save sends it).</summary>
    public bool IsChanged => !Equivalent(_loaded, ToScheme());

    /// <summary>The scheme to put in a request: null when it is unchanged from what was loaded.</summary>
    public GradingScheme? ToSchemeIfChanged() => IsChanged ? ToScheme() : null;

    /// <summary>The key format of a band name: trimmed, lower case, spaces as "_" (the rule allows a-z, 0-9, "_" and ".").</summary>
    public static string NormalizeLabelKey(string? text) =>
        string.Concat((text ?? "").Trim().ToLowerInvariant().Select(c => char.IsWhiteSpace(c) ? '_' : c));

    /// <summary>Field by field equality of two schemes (the records hold lists, so == compares references).</summary>
    public static bool Equivalent(GradingScheme a, GradingScheme b) =>
        a.Scale == b.Scale
        && a.PassMark == b.PassMark
        && a.Rounding == b.Rounding
        && a.PassRule == b.PassRule
        && a.Aggregation.Kind == b.Aggregation.Kind
        && a.Aggregation.PeriodWeights.SequenceEqual(b.Aggregation.PeriodWeights)
        && a.Bands.SequenceEqual(b.Bands);
}
