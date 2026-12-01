using CsCheck;
using Docket.Core;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>Laws of the pure core, checked against generated inputs. CsCheck shrinks a failure to a small case. Pure.</summary>
public sealed class PropertyTests
{
    // Characters that have broken docket before: control characters, every kind of whitespace, the baseline's own
    // syntax, CRLF, surrogates and markdown punctuation.
    private static readonly Gen<char> Nasty = Gen.OneOf(
        Gen.Char['a', 'e'],
        Gen.OneOf(new[] { 0x20, 0x9, 0xD, 0xA, 0x85, 0xA0, 0x2028, 0x3000, 0x0, 0x1F }.Select(c => (char)c).ToArray()),
        Gen.OneOf(new[] { 0x23, 0x3A, 0x2F, 0x5B, 0x5D, 0x60, 0x22, 0x2D, 0x2A, 0x7C, 0x5C, 0x27, 0xE9, 0xD83D, 0xDE00 }.Select(c => (char)c).ToArray())
    );

    private static readonly Gen<string> NastyString = Nasty.Array[0, 12].Select(a => new string(a));

    private static readonly Gen<string> Code = Gen.Int[0, 50].Select(n => $"DK{n:D3}");

    private static readonly Gen<Diagnostic> Error =
        Gen.Select(Code, NastyString, NastyString, (code, path, subject) => new Diagnostic(code, Severity.Error, path, 1, subject, "m"));

    // A few identities repeated often, so multisets have duplicates and overlap.
    private static readonly Gen<string[]> FewIds = Gen.OneOf("DK010::a.md::x", "DK010::a.md::y", "DK020::b.md::z").Array[0, 8];

    // Lines that exercise each part of the parser, in any order.
    private static readonly Gen<string> MarkdownLine = Gen.OneOf(
        Gen.OneOf(
            "---", "id: a", "id: b", "type: adr", "type: spec", "status: open", "relations:", "  supersedes: [b]",
            "issues: [1, x]", "# Title", "## Decision 1: Pick", "## Decision 1", "### Decision 2 - Other", "## Decision 99999999",
            "## 3. Decision 4", "Superseded-by: [[a/D2]]", "Superseded-by: nope", "```", "~~~", "    ```", "> ```", "- ```",
            "[[a]]", "[[a/D1]]", "[[B]]", "[x](b.md#decision-1)", "[x](../../up.md)", "[x](src/F.cs#L3)", "![i](img.png)",
            "<!-- [[a]] -->", "`[[a]]`", "", " ", "\t"
        ),
        NastyString
    );

    private static readonly Gen<string> Markdown =
        Gen.Select(MarkdownLine.Array[0, 20], Gen.OneOf("\n", "\r\n"), (lines, eol) => string.Join(eol, lines));

    // A doc that usually has frontmatter, with ids drawn from a few, so docs often claim the same id.
    private static readonly Gen<string> Doc = Gen.Select(
        Gen.OneOf("", "id: a", "id: b", "id: c").Select(id => id.Length == 0 ? "" : $"---{Environment.NewLine}{id}{Environment.NewLine}type: adr{Environment.NewLine}---{Environment.NewLine}"),
        Markdown,
        (frontmatter, body) => frontmatter + body
    );

    // Lines as an editor counts them: CRLF, LF and a lone CR each end one.
    private static int LineCount(string text) => text.Replace(CrLf, Lf, StringComparison.Ordinal).Split((char)10, (char)13).Length;

    private static readonly string CrLf = new([(char)13, (char)10]);
    private static readonly string Lf = new([(char)10]);

    [Fact]
    public void Any_set_of_identities_round_trips_through_the_baseline_file() =>
        Error.Array[0, 10].Sample(errors =>
        {
            var ids = errors.Select(e => e.Identity).ToList();
            return Baseline.Parse(Baseline.Render(ids)).SequenceEqual(ids.Order(StringComparer.Ordinal));
        });

    [Fact]
    public void Rewriting_keeps_exactly_the_errors_and_settles_after_one_pass() =>
        Gen.Select(Markdown, Error.Array[0, 6]).Sample((previous, errors) =>
        {
            var ids = errors.Select(e => e.Identity).ToList();
            var once = Baseline.Rewrite(previous, ids);
            return Baseline.Parse(once).SequenceEqual(ids.Order(StringComparer.Ordinal)) && Baseline.Rewrite(once, ids) == once;
        });

    [Fact]
    public void An_identity_without_a_backslash_names_one_finding() =>
        Gen.Select(Error, Error)
            .Where((a, b) => !(a.Path + a.Subject + b.Path + b.Subject).Contains('\\'))
            .Sample((a, b) => (a.Identity == b.Identity) == ((a.Code, a.Path, a.Subject) == (b.Code, b.Path, b.Subject)));

    [Fact]
    public void The_gate_splits_every_error_into_new_or_known() =>
        Gen.Select(FewIds, FewIds).Sample((now, known) =>
        {
            var verdict = Gate.Decide(now, known);
            var newCounts = verdict.New.GroupBy(i => i).ToDictionary(g => g.Key, g => g.Count());
            return verdict.New.Count + verdict.Known == now.Length
                && now.GroupBy(i => i).All(g => newCounts.GetValueOrDefault(g.Key) == Math.Max(0, g.Count() - known.Count(k => k == g.Key)))
                && verdict.Passes == (verdict.New.Count == 0);
        });

    [Fact]
    public void The_known_errors_cover_both_sources_and_ignore_their_order() =>
        Gen.Select(FewIds, FewIds).Sample((atBase, baseline) =>
        {
            var known = Gate.Known(atBase, baseline);
            return Gate.Decide(atBase, known).Passes
                && Gate.Decide(baseline, known).Passes
                && known.SequenceEqual(Gate.Known(baseline, atBase));
        });

    [Fact]
    public void The_report_marks_new_exactly_the_errors_the_gate_fails_on() =>
        Gen.Select(Gen.Int[0, 7].Array[0, 10], FewIds).Sample((picks, known) =>
        {
            // Errors and warnings drawn from a small pool, so identities repeat and some match the known list.
            var pool = new[]
            {
                new Diagnostic("DK010", Severity.Error, "a.md", 1, "x", "m"),
                new Diagnostic("DK010", Severity.Error, "a.md", 2, "x", "m"),
                new Diagnostic("DK010", Severity.Error, "a.md", 1, "y", "m"),
                new Diagnostic("DK020", Severity.Error, "b.md", 1, "z", "m"),
                new Diagnostic("DK010", Severity.Warning, "a.md", 1, "x", "m"),
                new Diagnostic("DK013", Severity.Warning, "a.md", 1, "x", "m"),
                new Diagnostic("DK021", Severity.Error, "c.md", 1, "q", "m"),
                new Diagnostic("DK020", Severity.Error, "b.md", 9, "z", "m"),
            };
            var diagnostics = picks.Select(i => pool[i]).ToList();
            var lines = Report.Classify(diagnostics, known);
            var errors = diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Identity).ToList();
            var verdict = Gate.Decide(errors, known);
            var markedNew = lines.Where(l => l.Diagnostic.Severity == Severity.Error && !l.Known).Select(l => l.Diagnostic.Identity);
            return markedNew.Order(StringComparer.Ordinal).SequenceEqual(verdict.New.Order(StringComparer.Ordinal))
                && lines.All(l => l.Diagnostic.Severity == Severity.Error || !l.Known);
        });

    [Fact]
    public void The_parser_takes_any_text() =>
        Gen.OneOf(Markdown, NastyString).Sample(text =>
        {
            var doc = DocParser.Parse(new SourceDoc("docs/a.md", text));
            var lineCount = LineCount(text);
            return doc.Diagnostics.All(d => d.Line >= 1 && d.Line <= lineCount + 1)
                && doc.WikiRefs.All(w => w.Line >= 1 && w.Line <= lineCount);
        });

    [Fact]
    public void The_check_takes_any_set_of_docs_in_any_order() =>
        Gen.Select(Doc.Array[1, 5], Gen.Int).Sample((texts, seed) =>
        {
            var files = texts.Select((t, i) => ($"docs/d{i}.md", t)).ToDictionary(f => f.Item1, f => f.t);
            var rng = new Random(seed);
            var shuffled = files.Keys.OrderBy(_ => rng.Next()).ToList();
            var a = DocketRun.Check(files.Keys.ToList(), p => files[p], new CheckOptions());
            var b = DocketRun.Check(shuffled, p => files[p], new CheckOptions());
            // As JSON, because record equality compares the lists inside a node by reference.
            return System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);
        });

    private static DocGraph GraphOf(string[] texts) =>
        DocketRun.Check(texts.Select((_, i) => $"docs/d{i}.md").ToList(), p => texts[int.Parse(p[6..^3], System.Globalization.CultureInfo.InvariantCulture)], new CheckOptions());

    [Fact]
    public void A_change_that_changes_nothing_has_an_empty_delta() =>
        Doc.Array[1, 5].Sample(texts =>
        {
            var graph = GraphOf(texts);
            return Delta.Render(Delta.Compute(graph, GraphOf(texts), new HashSet<string>()), "base").Length == 0;
        });

    [Fact]
    public void Reversing_a_change_swaps_what_it_added_and_removed() =>
        Gen.Select(Doc.Array[1, 4], Doc.Array[1, 4]).Sample((was, now) =>
        {
            var before = GraphOf(was);
            var after = GraphOf(now);
            var forward = Delta.Compute(before, after, new HashSet<string>());
            var back = Delta.Compute(after, before, new HashSet<string>());
            return forward.Added.Select(d => d.Id).SequenceEqual(back.Removed.Select(d => d.Id))
                && forward.Removed.Select(d => d.Id).SequenceEqual(back.Added.Select(d => d.Id))
                && forward.Retitled.Count == back.Retitled.Count
                && forward.Relations.Count == back.Relations.Count;
        });

    [Fact]
    public void Every_citation_found_is_a_ref_on_a_line_of_the_file() =>
        Gen.OneOf(Markdown, NastyString).Sample(text =>
        {
            var lineCount = LineCount(text);
            return Citations.Scan("src/a.cs", text).All(c => Schema.IsRef(c.Target) && c.Line >= 1 && c.Line <= lineCount);
        });

    [Fact]
    public void Text_with_no_comment_marker_has_no_citations() =>
        Gen.OneOf(Markdown, NastyString)
            .Select(t => t.Replace("/", "", StringComparison.Ordinal).Replace("#", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal).Replace("*", "", StringComparison.Ordinal))
            .Sample(text => Citations.Scan("src/a.cs", text).Count == 0);
}

/// <summary>A lone CR ends a line, as in an editor and in Markdig. Found by <see cref="PropertyTests"/>. Pure.</summary>
public sealed class LoneCarriageReturnTests
{
    private static readonly string Cr = new([(char)13]);

    [Fact]
    public void A_reference_after_a_lone_cr_has_the_line_an_editor_shows()
    {
        var doc = DocParser.Parse(new SourceDoc("a.md", string.Join(Cr, "a", "b", "[[x]]", "## Decision 1", "[[y]]")));

        doc.WikiRefs.Select(w => (w.Target, w.Line)).Should().Equal(("x", 3), ("y", 5));
        doc.Decisions.Single().Line.Should().Be(4);
    }

    [Fact]
    public void A_comment_ends_at_a_lone_cr() =>
        Citations.Scan("a.cs", string.Join(Cr, "// [[a]]", "x = [[b]];")).Should().Equal(new Citation("a.cs", 1, "a"));
}
