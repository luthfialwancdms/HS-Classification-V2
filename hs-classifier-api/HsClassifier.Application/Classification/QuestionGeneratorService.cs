using HsClassifier.Domain.Classification;

namespace HsClassifier.Application.Classification;

/// <summary>
/// Task 6.2: Generates questions ONLY for discriminators actually needed by KUM HS 6
/// to choose between child subheadings of the locked heading.
/// 
/// Key principle: questions are heading-specific, not generic.
/// A laptop (8471) never needs "kapasitas m³" — that's for excavators.
/// </summary>
public class QuestionGeneratorService
{
    // Discriminators that actually matter per heading chapter (covering live/animal, food, chemical, textile, metal, machinery)
    // Key = first 2 digits of heading (chapter), Value = relevant fact types
    private static readonly Dictionary<string, string[]> _chapterDiscriminators = new()
    {
        // 01-05: Live animals, meat, fish, dairy
        ["01"] = ["form", "primary_use", "weight"],
        ["02"] = ["form", "bulk_presentation"],
        ["03"] = ["form", "bulk_presentation"],
        ["04"] = ["form", "composition", "bulk_presentation"],
        ["05"] = ["form", "primary_use"],
        // 06-24: Plants, vegetables, fruits, food, beverages
        ["07"] = ["form", "bulk_presentation"],
        ["08"] = ["form", "bulk_presentation"],
        ["09"] = ["form", "bulk_presentation"],
        ["10"] = ["form", "primary_use"],
        ["15"] = ["form", "composition", "bulk_presentation"],
        ["16"] = ["form", "composition", "bulk_presentation"],
        ["17"] = ["form", "composition", "concentration"],
        ["19"] = ["form", "composition", "bulk_presentation"],
        ["20"] = ["form", "composition", "bulk_presentation"],
        ["21"] = ["form", "composition", "bulk_presentation"],
        ["22"] = ["form", "concentration", "bulk_presentation"],
        // 25-27: Minerals, fuels
        ["25"] = ["form", "composition"],
        ["27"] = ["form", "composition"],
        // 28-38: Chemicals, pharmaceuticals, fertilizers, cosmetics
        ["28"] = ["form", "composition", "concentration"],
        ["29"] = ["form", "composition", "concentration"],
        ["30"] = ["form", "concentration", "bulk_presentation"],
        ["31"] = ["form", "composition", "bulk_presentation"],
        ["32"] = ["form", "composition", "bulk_presentation"],
        ["33"] = ["form", "bulk_presentation"],
        ["34"] = ["form", "bulk_presentation"],
        ["38"] = ["form", "composition", "primary_use"],
        // 39-49: Plastics, rubber, leather, wood, paper
        ["39"] = ["composition", "form", "dimensions"],
        ["40"] = ["form", "composition", "primary_use"],
        ["44"] = ["form", "dimensions"],
        ["48"] = ["form", "dimensions", "weight"],
        // 50-63: Textiles & apparel
        ["52"] = ["composition", "form"],
        ["54"] = ["composition", "form"],
        ["55"] = ["composition", "form"],
        ["61"] = ["composition", "primary_use"],
        ["62"] = ["composition", "primary_use"],
        ["64"] = ["material", "primary_use"],
        // 72-83: Metals
        ["72"] = ["composition", "weight", "form"],
        ["73"] = ["weight", "composition", "form"],
        ["74"] = ["composition", "form"],
        ["76"] = ["composition", "form"],
        // 84-90: Machinery, electrical, vehicles, vessels, instruments
        ["84"] = ["weight", "power_rating", "ckd_skd_status", "capacity"],
        ["85"] = ["voltage", "power_rating", "ckd_skd_status"],
        ["87"] = ["weight", "power_rating", "ckd_skd_status"],
        ["89"] = ["weight", "capacity"],
        ["90"] = ["primary_use"],
    };

    // Human-friendly questions scoped per fact + context (neutral wording across all goods)
    private static readonly Dictionary<string, string> _questionTemplates = new()
    {
        ["weight"]            = "Berapa berat barang ini? (contoh: 500 gram, 25 kg, 21 ton)",
        ["power_rating"]      = "Berapa daya output mesin/alat ini? (contoh: 100 kW, 375 kVA, 18 HP)",
        ["voltage"]           = "Berapa tegangan kerja perangkat ini? (contoh: 220V, 380V, 24V DC)",
        ["capacity"]          = "Berapa kapasitas angkut/tampung barang ini? (contoh: 5 ton GVW, 1.2 m³)",
        ["ckd_skd_status"]    = "Apakah barang dikirim CKD (terurai penuh) atau non-CKD (utuh)?",
        ["composition"]       = "Apa komposisi atau kandungan utama barang ini? (contoh: senyawa murni 98%, campuran, katun 100%, paduan aluminium)",
        ["concentration"]     = "Berapa kadar/konsentrasi bahan aktifnya? (contoh: 98%, alkohol 40%, dosis eceran)",
        ["bulk_presentation"] = "Bagaimana penyajian/kemasannya? (curah/drum, kemasan eceran, tablet, kaleng)",
        ["primary_use"]       = "Untuk kegunaan apa barang ini? (industri, konsumsi, bibit, medis, rumah tangga, dll.)",
        ["form"]              = "Dalam wujud/bentuk apa barang ini? (hidup, segar/dingin, beku, cair, gas, serbuk, lembaran, dll.)",
        ["dimensions"]        = "Berapa ukuran/ketebalan utama barang ini?",
        ["material"]          = "Apa bahan penyusun utama barang ini?",
    };

    /// <summary>
    /// Generate questions ONLY for missing discriminators relevant to the given heading.
    /// Returns empty list if heading is unambiguous (e.g. 8471 laptop with no CKD ambiguity).
    /// </summary>
    public List<ClassificationQuestion> GenerateQuestions(
        FactSet facts,
        List<CandidateHeading> candidates)
    {
        // No candidates → no useful questions
        if (candidates.Count == 0) return [];

        var questions = new List<ClassificationQuestion>();

        // Collect discriminators actually needed across retained candidates
        var neededFacts = candidates
            .SelectMany(c => GetRelevantDiscriminators(c))
            .Distinct()
            .ToList();

        foreach (var factType in neededFacts)
        {
            // Skip if answered, not applicable, or captured under an alias / spec text
            if (facts.IsAnswered(factType)) continue;

            var gain = EstimateGain(factType, candidates);
            if (gain < 0.1) continue;

            questions.Add(new ClassificationQuestion
            {
                FactType = factType,
                QuestionText = GetQuestion(factType),
                InformationGain = gain,
                Impact = BuildImpact(factType, candidates),
            });
        }

        return questions.OrderByDescending(q => q.InformationGain).Take(2).ToList();
    }

    private static IEnumerable<string> GetRelevantDiscriminators(CandidateHeading c)
    {
        // Use the heading's explicit required discriminators first
        if (c.RequiredDiscriminators.Count > 0)
            return c.RequiredDiscriminators;

        // Fall back to chapter-level discriminators
        var chapter = c.ChapterCode ?? (c.Code.Length >= 2 ? c.Code[..2] : "84");
        return _chapterDiscriminators.TryGetValue(chapter, out var disc) ? disc : [];
    }

    private static double EstimateGain(string factType, List<CandidateHeading> candidates)
    {
        // Higher gain = ask first
        var baseGain = factType switch
        {
            "ckd_skd_status"    => 0.8,   // CKD vs non-CKD is major split in machinery/vehicles
            "form"              => 0.75,  // live/fresh/frozen/liquid/gas/powder splits chapters 01-38
            "weight"            => 0.7,   // GVW splits vehicles, weight splits machinery/metals
            "composition"       => 0.65,  // pure vs mixture, fiber/alloy content
            "concentration"     => 0.6,
            "power_rating"      => 0.6,
            "voltage"           => 0.6,
            "capacity"          => 0.55,
            "bulk_presentation" => 0.5,
            "primary_use"       => 0.45,
            _ => 0.2
        };

        // Boost if multiple candidates affected
        var boost = Math.Min(candidates.Count * 0.05, 0.2);
        return baseGain + boost;
    }

    private static CandidateImpact BuildImpact(string factType, List<CandidateHeading> candidates)
    {
        var half = Math.Max(candidates.Count / 2, 1);
        return new CandidateImpact
        {
            CandidatesAffected = candidates.Count,
            RetainedCodes = candidates.Take(half).Select(c => c.Code).ToList(),
            EliminatedCodes = candidates.Skip(half).Select(c => c.Code).ToList(),
        };
    }

    private static string GetQuestion(string factType)
        => _questionTemplates.TryGetValue(factType, out var q) ? q
           : $"Informasi tentang {factType.Replace("_", " ")}?";
}
