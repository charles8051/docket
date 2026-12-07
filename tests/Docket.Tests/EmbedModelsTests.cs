using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The local embedder catalog and input prefixes. Pure.</summary>
public sealed class EmbedModelsTests
{
    [Theory]
    [InlineData(EmbedModels.Effort.Standard, false, new[] { "embeddinggemma-2" })]
    [InlineData(EmbedModels.Effort.Standard, true, new[] { "embeddinggemma-2-fp32" })]
    [InlineData(EmbedModels.Effort.Extra, false, new[] { "embeddinggemma-2", "gte-modernbert" })]
    [InlineData(EmbedModels.Effort.Extra, true, new[] { "embeddinggemma-2-fp32", "gte-modernbert-fp32" })]
    [InlineData(EmbedModels.Effort.Max, false, new[] { "embeddinggemma-2", "gte-modernbert", "coderankembed" })]
    [InlineData(EmbedModels.Effort.Max, true, new[] { "embeddinggemma-2-fp32", "gte-modernbert-fp32", "coderankembed-fp32" })]
    public void Each_effort_level_runs_its_models_with_fp32_on_a_GPU(EmbedModels.Effort effort, bool gpu, string[] expected) =>
        EmbedModels.ForEffort(effort, gpu).Should().Equal(expected);

    [Fact]
    public void Every_model_an_effort_level_runs_is_catalogued()
    {
        foreach (var effort in Enum.GetValues<EmbedModels.Effort>())
            foreach (var gpu in new[] { false, true })
                EmbedModels.ForEffort(effort, gpu).Should().OnlyContain(name => EmbedModels.Find(name) != null);
    }

    [Fact]
    public void Every_catalogued_model_is_run_by_some_effort_level() =>
        EmbedModels.Catalog.Select(m => m.Name).Should().BeSubsetOf(
            Enum.GetValues<EmbedModels.Effort>().SelectMany(e => new[] { false, true }.SelectMany(g => EmbedModels.ForEffort(e, g))));

    [Fact]
    public void Int8_EmbeddingGemma_does_not_reuse_vectors_cached_for_the_fp16_export_that_had_its_name()
    {
        var gemma = EmbedModels.Find("embeddinggemma-2")!;
        gemma.CacheRevision.Should().NotBe(gemma.Revision);
    }

    [Fact]
    public void Other_models_keep_their_revision_as_the_cache_revision_so_cached_vectors_are_reused() =>
        EmbedModels.Catalog.Where(m => m.Name != "embeddinggemma-2")
            .Should().OnlyContain(m => m.CacheRevision == m.Revision);

    [Fact]
    public void Lookup_ignores_case() =>
        EmbedModels.Find("CodeRankEmbed")!.Name.Should().Be("coderankembed");

    [Fact]
    public void Each_catalogued_model_carries_its_own_cite_margin()
    {
        EmbedModels.CiteMarginFor("gte-modernbert").Should().Be(0.025);
        EmbedModels.CiteMarginFor("GTE-ModernBERT-fp32").Should().Be(0.025);
        EmbedModels.CiteMarginFor("coderankembed").Should().Be(0.05);
    }

    [Fact]
    public void A_model_outside_the_catalog_gets_the_default_cite_margin() =>
        EmbedModels.CiteMarginFor("no-such-model").Should().Be(EmbedModels.DefaultCiteMargin);

    [Fact]
    public void Gte_modernbert_takes_no_prefixes() =>
        EmbedModels.PrefixesFor("gte-modernbert").Should().Be(new EmbedModels.Prefixes("", ""));

    [Fact]
    public void EmbeddingGemma_takes_its_code_retrieval_prompts() =>
        EmbedModels.PrefixesFor("embeddinggemma-2").Should().Be(
            new EmbedModels.Prefixes("task: code retrieval | query: ", "title: none | text: "));

    [Fact]
    public void Each_EmbeddingGemma_export_takes_its_code_retrieval_prompts_and_margin()
    {
        foreach (var name in new[] { "embeddinggemma-2", "embeddinggemma-2-fp32" })
        {
            EmbedModels.Find(name).Should().NotBeNull();
            EmbedModels.PrefixesFor(name).Decision.Should().Be("task: code retrieval | query: ");
            EmbedModels.CiteMarginFor(name).Should().Be(0.015);
        }
    }

    [Fact]
    public void An_unknown_model_is_not_found() =>
        EmbedModels.Find("no-such-model").Should().BeNull();

    [Fact]
    public void Every_file_is_pinned_to_a_revision_and_a_hash()
    {
        foreach (var model in EmbedModels.Catalog)
        {
            var names = model.Files.Select(f => f.Name).ToList();
            names.Should().Contain("model.onnx").And.OnlyHaveUniqueItems()
                .And.ContainSingle(n => n == "vocab.txt" || n == "tokenizer.json");
            // Any other file is the graph's external weights, under the name the graph refers to.
            names.Except(["model.onnx", "vocab.txt", "tokenizer.json"]).Should().OnlyContain(n => n.EndsWith(".onnx_data"));
            foreach (var file in model.Files)
            {
                file.Url.Should().StartWith("https://huggingface.co/").And.Contain("/resolve/").And.NotContain("/resolve/main/");
                file.Sha256.Should().MatchRegex("^[0-9a-f]{64}$");
                file.Size.Should().BePositive();
            }

            model.Files.Single(f => f.Name == "model.onnx").Url.Should().Contain(model.Revision);
        }
    }

    [Fact]
    public void CodeRankEmbed_prefixes_the_decision_as_its_query() =>
        EmbedModels.PrefixesFor("coderankembed-fp32").Should().Be(
            new EmbedModels.Prefixes("Represent this query for searching relevant code: ", ""));

    [Fact]
    public void Other_models_get_no_prefix() =>
        EmbedModels.PrefixesFor("no-such-model").Should().Be(new EmbedModels.Prefixes("", ""));

    [Fact]
    public void A_model_is_cached_under_its_name_and_revision()
    {
        var model = EmbedModels.Find("coderankembed")!;
        ModelCache.Directory(model).Should().EndWith(Path.Combine(model.Name, model.Revision[..12]));
    }

    [Fact]
    public async Task A_model_with_no_files_on_disk_is_unverified()
    {
        var missing = new EmbedModels.Model("never-downloaded", "0000000000000000", "MIT",
            [new("model.onnx", "https://huggingface.co/x/resolve/0000000000000000/model.onnx", new string('0', 64), 1)], 8);
        (await ModelCache.UnverifiedAsync(missing, CancellationToken.None)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_cached_file_changed_in_place_is_unverified()
    {
        var dir = Directory.CreateTempSubdirectory("docket-model-").FullName;
        try
        {
            var bytes = "vocab"u8.ToArray();
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var model = new EmbedModels.Model("tampered", "0000000000000000", "MIT",
                [new("vocab.txt", "https://huggingface.co/x/resolve/0000000000000000/vocab.txt", sha, bytes.Length)], 8);
            var path = Path.Combine(dir, "vocab.txt");

            await File.WriteAllBytesAsync(path, bytes);
            (await ModelCache.UnverifiedAsync(model, dir, CancellationToken.None)).Should().BeEmpty();

            await File.WriteAllBytesAsync(path, "vocaB"u8.ToArray());
            (await ModelCache.UnverifiedAsync(model, dir, CancellationToken.None)).Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
