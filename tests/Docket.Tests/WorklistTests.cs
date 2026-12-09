using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The worklist core: matching sites with their reviews, what <c>--review</c> records, and hunks. Pure.</summary>
public sealed class WorklistTests
{
    private static Worklist.Site Site(string path, int line, int decision, string code, string text)
    {
        var node = new DecisionNode($"adr/D{decision}", "adr", decision, null);
        var pair = new Audit.Pair(new Citation(path, line, node.Id), node, "docs/adr.md", text, "", 1);
        return new Worklist.Site(pair, new Reviews.Finding("site", path, node.Id, null, Reviews.Hash(code), Reviews.Hash(text), null));
    }

    private const string Rev = "0123456789abcdef0123456789abcdef01234567";

    // Few paths, decisions and contents, so sites share files, decisions and whole keys.
    private static readonly Gen<Worklist.Site[]> SitesGen =
        Gen.Select(Gen.OneOf("a.cs", "b.cs"), Gen.Int[1, 2], Gen.OneOf("x", "y"), Gen.OneOf("t", "u"))
            .Array[0, 6]
            .Select(a => a.Select((t, i) => Site(t.Item1, i + 1, t.Item2, t.Item3, t.Item4)).ToArray());

    private static List<Reviews.Entry> Apply(IEnumerable<Reviews.Entry> entries, (IReadOnlyList<Reviews.Entry> Add, IReadOnlyList<Reviews.Entry> Remove) change)
    {
        var gone = change.Remove.ToHashSet<Reviews.Entry>(ReferenceEqualityComparer.Instance);
        return [.. entries.Where(e => !gone.Contains(e)), .. change.Add];
    }

    [Fact]
    public void Recording_all_leaves_nothing_open_and_nothing_stale() =>
        Gen.Select(SitesGen, SitesGen).Sample((before, after) =>
        {
            var first = Worklist.Build(before, []);
            var entries = Apply([], Worklist.Record(first, before, "complies", Rev, "agent"));
            Worklist.Build(before, entries).Open.Should().BeEmpty();

            var plan = Worklist.Build(after, entries);
            var (targets, missing) = Worklist.Targets(plan, after, ["all"]);
            missing.Should().BeNull();
            var next = Worklist.Build(after, Apply(entries, Worklist.Record(plan, targets, "complies", Rev, "agent")));

            next.Open.Should().BeEmpty();
            // An entry for a file and decision nobody cites any more is left for --prune.
            next.Stale.Should().OnlyContain(e => plan.Open.All(o => o.Site.Path != e.Finding.Path || o.Site.Decision != e.Finding.Decision));
        });

    [Fact]
    public void A_changed_site_carries_the_review_it_expired()
    {
        var old = new[] { Site("a.cs", 1, 1, "x", "t"), Site("a.cs", 90, 1, "y", "t") };
        var entries = Apply([], Worklist.Record(Worklist.Build(old, []), old, "violates", Rev, "agent"));

        var plan = Worklist.Build([old[0], Site("a.cs", 90, 1, "z", "t")], entries);

        plan.Known.Should().ContainSingle().Which.Site.Line.Should().Be(1);
        var open = plan.Open.Should().ContainSingle().Which;
        open.Why.Should().Be("code changed");
        open.Previous!.Finding.Code.Should().Be(Reviews.Hash("y"));
    }

    [Fact]
    public void A_site_changed_on_both_sides_says_both()
    {
        var old = new[] { Site("a.cs", 1, 1, "x", "t") };
        var entries = Apply([], Worklist.Record(Worklist.Build(old, []), old, "complies", Rev, "agent"));

        Worklist.Build([Site("a.cs", 1, 1, "y", "u")], entries).Open[0].Why.Should().Be("code changed, decision changed");
    }

    [Fact]
    public void Recording_a_known_site_again_replaces_its_entry()
    {
        var sites = new[] { Site("a.cs", 1, 1, "x", "t") };
        var entries = Apply([], Worklist.Record(Worklist.Build(sites, []), sites, "unsure", Rev, "agent"));
        var plan = Worklist.Build(sites, entries);

        Worklist.Targets(plan, sites, ["all"]).Targets.Should().BeEmpty();
        var (targets, _) = Worklist.Targets(plan, sites, ["a.cs:1"]);
        entries = Apply(entries, Worklist.Record(plan, targets, "complies", Rev, "agent"));

        entries.Should().ContainSingle().Which.Verdict.Should().Be("complies");
    }

    [Fact]
    public void A_target_may_name_one_of_the_decisions_on_a_line()
    {
        var sites = new[] { Site("a.cs", 1, 1, "x", "t"), Site("a.cs", 1, 2, "x", "u") };
        var plan = Worklist.Build(sites, []);

        Worklist.Targets(plan, sites, ["a.cs:1"]).Targets.Should().HaveCount(2);
        Worklist.Targets(plan, sites, ["a.cs:1@adr/D2"]).Targets.Should().ContainSingle().Which.Decision.Should().Be("adr/D2");
        Worklist.Targets(plan, sites, ["a.cs:2"]).Missing.Should().Be("a.cs:2");
    }

    [Theory]
    [InlineData("@@ -10 +10 @@\n-a\n+b", true)]
    [InlineData("@@ -4 +4 @@\n-a\n+b", false)]
    [InlineData("@@ -3,0 +4,2 @@\n+a\n+b", true)]
    [InlineData("@@ -30 +21 @@\n-a\n+b", false)]
    [InlineData("@@ -9,2 +8,0 @@\n-a\n-b", true)]
    [InlineData("@@ -21 +20,0 @@\n-a", false)]
    public void Hunks_keeps_what_changed_inside_the_window(string hunk, bool inside) =>
        Worklist.Hunks("diff --git a/f b/f\n--- a/f\n+++ b/f\n" + hunk + "\n", 5, 20, 100).Should().Be(inside ? hunk : "");

    [Fact]
    public void Hunks_keeps_a_deletion_at_the_end_of_the_file() =>
        Worklist.Hunks("@@ -21 +20,0 @@\n-a\n", 5, 20, 20).Should().Be("@@ -21 +20,0 @@\n-a");

    [Fact]
    public void A_site_entry_round_trips_and_a_bad_rev_or_verdict_does_not_parse()
    {
        var entry = new Reviews.Entry(Site("a b.cs", 1, 1, "x", "t").Finding, "an agent", "violates", Rev);

        Reviews.ParseLine(entry.Line).Should().Be(entry);
        Reviews.ParseLine(entry.Line.Replace(Rev, "--output=x")).Should().BeNull();
        Reviews.ParseLine(entry.Line.Replace("violates", "fine")).Should().BeNull();
    }

    [Fact]
    public void Entries_are_written_by_check_then_path_then_decision()
    {
        var entries = new[] { ("b.cs", 1), ("a.cs.bak", 1), ("a.cs", 2), ("a.cs", 1) }
            .Select(t => new Reviews.Entry(Site(t.Item1, 1, t.Item2, "x", "t").Finding, "h", "complies", Rev));

        var (parsed, _) = Reviews.Parse(Reviews.Render(null, entries));

        parsed.Select(e => $"{e.Finding.Path} {e.Finding.Decision}").Should()
            .Equal("a.cs adr/D1", "a.cs adr/D2", "a.cs.bak adr/D1", "b.cs adr/D1");
    }
}
