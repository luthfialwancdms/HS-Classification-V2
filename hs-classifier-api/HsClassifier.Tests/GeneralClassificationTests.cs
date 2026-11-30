using HsClassifier.Application.Classification;
using HsClassifier.Domain.Classification;
using HsClassifier.Infrastructure.Services;

namespace HsClassifier.Tests;

public class GeneralClassificationTests
{
    [Theory]
    [InlineData("01", "Hidup")]
    [InlineData("03", "Beku")]
    [InlineData("28", "Cair")]
    [InlineData("29", "Cair")]
    [InlineData("52", "Padat")]
    public void Non_machine_chapters_generate_neutral_non_machinery_questions(string chapter, string _)
    {
        var qgen = new QuestionGeneratorService();
        var facts = new FactExtractionService().ExtractFromInput(new() { ["generic_name"] = "barang uji" });
        var candidate = new CandidateHeading { Code = chapter + "01", ChapterCode = chapter, Description = "Test" };

        var questions = qgen.GenerateQuestions(facts, [candidate]);

        Assert.NotEmpty(questions);
        Assert.DoesNotContain(questions, q => q.FactType is "ckd_skd_status" or "voltage" or "power_rating" or "capacity");
        Assert.DoesNotContain(questions, q => q.QuestionText.Contains("unit ini", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TermSuggesterPrompt_includes_physical_form_composition_and_specs()
    {
        var facts = new FactExtractionService().ExtractFromInput(new()
        {
            ["generic_name"] = "asam sulfat",
            ["form"] = "Cair / Larutan",
            ["composition"] = "98% H2SO4",
            ["supporting_documents"] = "kemurnian 98% dalam drum",
        });

        var msg = TermSuggesterPrompt.UserMessage(facts);

        Assert.Contains("form: Cair / Larutan", msg);
        Assert.Contains("composition: 98% H2SO4", msg);
        Assert.Contains("supporting_documents: kemurnian 98% dalam drum", msg);
    }
}
