using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Decision ids are permanent: every rule, and every edit that must stay allowed. Pure, on two in-memory revisions.</summary>
public sealed class PermanenceTests
{
    private static global::Docket.Core.DocGraph Graph(params (string Path, string Text)[] docs)
    {
        var texts = docs.ToDictionary(d => d.Path, d => d.Text, StringComparer.Ordinal);
        return DocketRun.Check(texts.Keys.ToList(), p => texts[p], new CheckOptions());
    }

    private static string Adr(string id, string body) => $"---\nid: {id}\ntype: feature-adr\n---\n\n# ADR\n\n{body}";

    private static IReadOnlyList<Diagnostic> Compare((string, string)[] before, (string, string)[] after) =>
        Permanence.Check(Graph(before), Graph(after), "main");

    private const string Two = "## Decision 1 — Use a queue\n\nText.\n\n## Decision 2 — Retry three times\n\nText.\n";

    [Fact]
    public void An_unchanged_doc_is_clean() =>
        Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("a", Two))]).Should().BeEmpty();

    [Fact]
    public void Rewording_a_decisions_title_or_body_is_allowed()
    {
        var after = "## Decision 1 — Use a durable queue\n\nNew text.\n\n## Decision 2 — Retry three times\n\nRewritten.\n";
        Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("a", after))]).Should().BeEmpty();
    }

    [Fact]
    public void Adding_a_decision_is_allowed()
    {
        var after = Two + "\n## Decision 3 — Log every retry\n";
        Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("a", after))]).Should().BeEmpty();
    }

    [Fact]
    public void Deleting_a_live_decision_is_DK040()
    {
        var after = "## Decision 1 — Use a queue\n\nText.\n";
        var found = Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("a", after))]);
        found.Should().ContainSingle(d => d.Code == "DK040" && d.Subject == "a/D2" && d.Severity == Severity.Error);
    }

    [Fact]
    public void Deleting_a_doc_with_live_decisions_is_DK040_for_each()
    {
        var found = Compare([("docs/a.md", Adr("a", Two)), ("docs/b.md", "---\nid: b\ntype: guide\n---\n# B\n")], [("docs/b.md", "---\nid: b\ntype: guide\n---\n# B\n")]);
        found.Select(d => (d.Code, d.Subject)).Should().BeEquivalentTo([("DK040", "a/D1"), ("DK040", "a/D2")]);
        found.Should().OnlyContain(d => d.Path == "docs/a.md");
    }

    private static string Spec(string id, string body) => $"---\nid: {id}\ntype: feature-spec\n---\n\n# Spec\n\n{body}";

    [Fact]
    public void A_decision_in_a_type_that_may_not_hold_decisions_may_be_moved_out()
    {
        var before = new[] { ("docs/s.md", Spec("s", Two)), ("docs/a.md", Adr("a", "Context.\n")) };
        var after = new[] { ("docs/s.md", Spec("s", "See the ADR.\n")), ("docs/a.md", Adr("a", Two)) };
        Compare(before, after).Should().BeEmpty();
    }

    [Fact]
    public void A_heading_that_only_read_like_a_decision_may_be_reworded()
    {
        var before = Spec("s", "## Decision 23 is a layering inversion\n\nText.\n");
        var after = Spec("s", "## The layering inversion in Decision 23\n\nText.\n");
        Compare([("docs/s.md", before)], [("docs/s.md", after)]).Should().BeEmpty();
    }

    [Fact]
    public void Renumbering_a_decision_in_a_type_that_may_not_hold_decisions_is_not_DK041()
    {
        var after = "## Decision 2 — Use a queue\n\nText.\n\n## Decision 3 — Retry three times\n\nText.\n";
        Compare([("docs/s.md", Spec("s", Two))], [("docs/s.md", Spec("s", after))]).Should().BeEmpty();
    }

    [Fact]
    public void A_decision_record_beside_a_misplaced_one_stays_permanent()
    {
        var before = new[] { ("docs/s.md", Spec("s", Two)), ("docs/a.md", Adr("a", Two)) };
        var after = new[] { ("docs/s.md", Spec("s", "Gone.\n")), ("docs/a.md", Adr("a", "## Decision 1 — Use a queue\n")) };
        Compare(before, after).Select(d => (d.Code, d.Subject)).Should().BeEquivalentTo([("DK040", "a/D2")]);
    }

    [Fact]
    public void A_decision_superseded_on_the_base_may_be_deleted()
    {
        var before = Two.Replace("Retry three times\n\nText.", "Retry three times\n\nSuperseded-by: [[a/D1]]");
        var after = "## Decision 1 — Use a queue\n\nText.\n";
        Compare([("docs/a.md", Adr("a", before))], [("docs/a.md", Adr("a", after))]).Should().BeEmpty();
    }

    /// <summary>Superseding happens in the same change as the deletion would: the base still says live, so it must stay.</summary>
    [Fact]
    public void Superseding_and_deleting_in_one_change_is_still_DK040()
    {
        var after = "## Decision 1 — Use a queue\n\nText.\n";
        Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("a", after))]).Should().Contain(d => d.Code == "DK040");
    }

    [Fact]
    public void Swapping_two_decision_numbers_is_DK041_for_each()
    {
        var after = "## Decision 1 — Retry three times\n\nText.\n\n## Decision 2 — Use a queue\n\nText.\n";
        var found = Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("a", after))]);
        found.Select(d => (d.Code, d.Subject)).Should().BeEquivalentTo([("DK041", "a/D1"), ("DK041", "a/D2")]);
    }

    [Fact]
    public void Renumbering_after_a_deletion_is_DK041_not_DK040()
    {
        var before = Two + "\n## Decision 3 — Log every retry\n";
        var after = "## Decision 1 — Use a queue\n\n## Decision 2 — Log every retry\n";
        var found = Compare([("docs/a.md", Adr("a", before))], [("docs/a.md", Adr("a", after))]);
        found.Should().Contain(d => d.Code == "DK041" && d.Subject == "a/D3" && d.Message.Contains("a/D2"));
    }

    [Fact]
    public void Moving_a_doc_keeps_its_decisions()
    {
        Compare([("docs/a.md", Adr("a", Two))], [("docs/elsewhere/a.md", Adr("a", Two))]).Should().BeEmpty();
    }

    [Fact]
    public void Changing_a_declared_id_is_one_DK042_not_a_DK040_per_decision()
    {
        var found = Compare([("docs/a.md", Adr("a", Two))], [("docs/a.md", Adr("renamed", Two))]);
        found.Should().ContainSingle().Which.Code.Should().Be("DK042");
    }

    [Fact]
    public void A_new_doc_taking_an_existing_docs_provisional_id_is_DK043()
    {
        // The spec outranks the exploration, so it takes `rate-limiting` and the exploration falls to a suffixed id.
        var exploration = ("docs/explorations/rate-limiting.md", "# Rate limiting\n");
        var spec = ("docs/feature-specs/rate-limiting/spec.md", "# Rate limiting spec\n");
        var found = Compare([exploration], [exploration, spec]);
        found.Should().ContainSingle()
            .Which.Should().Match<Diagnostic>(d =>
                d.Code == "DK043" && d.Severity == Severity.Warning && d.Path == "docs/explorations/rate-limiting.md" && d.Subject == "rate-limiting");
    }

    [Fact]
    public void Declaring_the_kept_id_after_a_DK043_is_clean()
    {
        var before = ("docs/explorations/rate-limiting.md", "# Rate limiting\n");
        var declared = ("docs/explorations/rate-limiting.md", "---\nid: rate-limiting\ntype: exploration\n---\n# Rate limiting\n");
        var spec = ("docs/feature-specs/rate-limiting/spec.md", "# Rate limiting spec\n");
        Compare([before], [declared, spec]).Should().BeEmpty();
    }

    [Fact]
    public void Giving_a_provisional_doc_its_declared_id_is_not_DK042()
    {
        var found = Compare([("docs/adr/0007-x.md", "# X\n\n" + Two)], [("docs/adr/0007-x.md", Adr("adr-0007", Two))]);
        found.Should().BeEmpty();
    }

    [Fact]
    public void A_bare_decision_heading_cannot_be_matched_by_title_so_only_its_absence_counts()
    {
        var before = "## Decision 1\n\n## Decision 2\n";
        Compare([("docs/a.md", Adr("a", before))], [("docs/a.md", Adr("a", "## Decision 1\n"))]).Select(d => d.Code).Should().Equal("DK040");
        Compare([("docs/a.md", Adr("a", before))], [("docs/a.md", Adr("a", before))]).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Decision 3 — Use a Queue", "use a queue")]
    [InlineData("Decision 3: use   a queue", "use a queue")]
    [InlineData("decision 3. Use a queue ", "use a queue")]
    [InlineData("Decision 3", "")]
    public void Titles_normalise_without_their_number(string heading, string expected) =>
        Permanence.Normalize(heading).Should().Be(expected);
}
