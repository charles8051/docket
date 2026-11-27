using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Document types a repo declares, and which of them may hold decisions (DK031). Pure.</summary>
public sealed class TypesTests
{
    private static global::Docket.Core.DocGraph Check(CheckOptions options, params (string Path, string Text)[] docs)
    {
        var texts = docs.ToDictionary(d => d.Path, d => d.Text, StringComparer.Ordinal);
        return DocketRun.Check(texts.Keys.ToList(), p => texts[p], options);
    }

    private static string Doc(string id, string type, string body = "") => $"---\nid: {id}\ntype: {type}\n---\n\n# T\n\n{body}\n";

    private const string TwoDecisions = "## Decision 1 — A\n\n## Decision 2 — B\n";

    [Theory]
    [InlineData("adr")]
    [InlineData("feature-adr")]
    [InlineData("service-adr")]
    public void By_default_the_decision_record_types_hold_decisions(string type) =>
        Check(new CheckOptions(), ("docs/a.md", Doc("a", type, TwoDecisions))).Diagnostics.Should().BeEmpty();

    [Theory]
    [InlineData("feature-spec")]
    [InlineData("exploration")]
    [InlineData("guide")]
    public void By_default_other_types_may_not_and_it_is_one_DK031_per_doc(string type)
    {
        var graph = Check(new CheckOptions(), ("docs/a.md", Doc("a", type, TwoDecisions)));
        var finding = graph.Diagnostics.Should().ContainSingle().Subject;
        finding.Code.Should().Be("DK031");
        finding.Severity.Should().Be(Severity.Error);
        finding.Message.Should().Contain("2 decision(s)");
    }

    [Fact]
    public void A_doc_without_decisions_is_fine_whatever_its_type() =>
        Check(new CheckOptions(), ("docs/a.md", Doc("a", "feature-spec", "## Purpose\n"))).Diagnostics.Should().BeEmpty();

    [Fact]
    public void Decisions_in_the_wrong_type_still_resolve_while_the_doc_is_fixed()
    {
        var graph = Check(
            new CheckOptions(),
            ("docs/spec.md", Doc("s", "feature-spec", TwoDecisions)),
            ("docs/b.md", Doc("b", "guide", "See [[s/D2]]."))
        );
        graph.Diagnostics.Select(d => d.Code).Should().Equal("DK031");
        graph.Decisions.Select(d => d.Id).Should().Contain("s/D2");
    }

    [Fact]
    public void A_provisional_doc_is_judged_by_the_type_its_path_gives_it()
    {
        Check(new CheckOptions(), ("docs/feature-specs/x/spec.md", "# X\n\n" + TwoDecisions))
            .Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code).Should().Equal("DK031");
        Check(new CheckOptions(), ("docs/feature-specs/x/adr.md", "# X\n\n" + TwoDecisions))
            .Diagnostics.Where(d => d.Severity == Severity.Error).Should().BeEmpty();
    }

    [Fact]
    public void A_repo_that_declares_types_replaces_the_defaults()
    {
        var options = new CheckOptions(Types: new Dictionary<string, TypeSpec> { ["rfc"] = new(true), ["note"] = new(false) });

        Check(options, ("docs/a.md", Doc("a", "rfc", TwoDecisions))).Diagnostics.Should().BeEmpty();
        Check(options, ("docs/a.md", Doc("a", "note", TwoDecisions))).Diagnostics.Select(d => d.Code).Should().Equal("DK031");
        Check(options, ("docs/a.md", Doc("a", "adr"))).Diagnostics.Select(d => d.Code).Should().Equal("DK005");
    }

    [Fact]
    public void An_unknown_type_is_DK005_alone_not_also_DK031() =>
        Check(new CheckOptions(), ("docs/a.md", Doc("a", "memo", TwoDecisions))).Diagnostics.Select(d => d.Code).Should().Equal("DK005");

    // ------------------------------------------------------------------ config

    [Fact]
    public void The_config_reads_declared_types_and_their_capability()
    {
        var config = DocketConfig.Parse("""{ "types": { "rfc": { "decisions": true }, "note": {} } }""");
        config.Types.Should().BeEquivalentTo(new Dictionary<string, TypeSpec> { ["rfc"] = new(true), ["note"] = new(false) });
        config.ToOptions().EffectiveTypes.Keys.Should().BeEquivalentTo(["rfc", "note"]);
    }

    [Fact]
    public void Without_a_types_section_the_defaults_apply() =>
        DocketConfig.Parse("{}").ToOptions().EffectiveTypes.Should().BeSameAs(Schema.DefaultTypes);

    [Fact]
    public void A_type_rule_must_name_a_type_the_repo_has()
    {
        var ok = () => DocketConfig.Parse("""{ "types": { "rfc": {} }, "typeRules": [ { "path": "rfcs/", "type": "rfc" } ] }""");
        ok.Should().NotThrow();
        var defaultsOk = () => DocketConfig.Parse("""{ "typeRules": [ { "path": "x/", "type": "runbook" } ] }""");
        defaultsOk.Should().NotThrow();
        var missing = () => DocketConfig.Parse("""{ "types": { "rfc": {} }, "typeRules": [ { "path": "x/", "type": "runbook" } ] }""");
        missing.Should().Throw<FormatException>();
    }

    [Theory]
    [InlineData("""{ "types": {} }""")]
    [InlineData("""{ "types": { "Not Kebab": {} } }""")]
    [InlineData("""{ "types": { "rfc": { "decision": true } } }""")]
    public void A_bad_types_section_fails_loudly(string json)
    {
        var parse = () => DocketConfig.Parse(json);
        parse.Should().Throw<FormatException>();
    }
}
