namespace Docket.Core;

/// <summary>A markdown file as the shell read it. <see cref="Path"/> is repo-relative with forward slashes.</summary>
public sealed record SourceDoc(string Path, string Text);

public enum Severity
{
    Warning,
    Error,
}

/// <summary>
/// One finding. <see cref="Subject"/> is the thing the finding is about (a link target, an id), so
/// <c>Code::Path::Subject</c> identifies a finding without a line number and survives unrelated edits.
/// </summary>
public sealed record Diagnostic(string Code, Severity Severity, string Path, int Line, string Subject, string Message)
{
    /// <summary>
    /// One line of a baseline. A control character anywhere in the path or the subject, and whitespace at the end of the
    /// line, are written as <c>\uXXXX</c>: <see cref="Baseline.Parse"/> splits lines and trims them, so either would keep
    /// the entry from ever matching. An identity that needs no escape is unchanged.
    /// </summary>
    public string Identity => $"{Code}::{Escape(Path, escapeTrailingWhitespace: false)}::{Escape(Subject, escapeTrailingWhitespace: true)}";

    private static string Escape(string s, bool escapeTrailingWhitespace)
    {
        var tail = s.Length;
        if (escapeTrailingWhitespace)
        {
            while (tail > 0 && char.IsWhiteSpace(s[tail - 1]))
                tail--;
        }

        if (tail == s.Length && !s.Any(char.IsControl))
            return s;
        var sb = new System.Text.StringBuilder(s.Length + 8);
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsControl(s[i]) || i >= tail)
                sb.Append("\\u").Append(((int)s[i]).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            else
                sb.Append(s[i]);
        }

        return sb.ToString();
    }
}

public sealed record Frontmatter(
    string? Id,
    string? Type,
    string? Status,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Relations,
    IReadOnlyList<int> Issues,
    int Line
);

/// <summary>
/// A <c>Decision N</c> heading. <see cref="SupersededBy"/> is the raw reference after <c>Superseded-by:</c>.
/// <see cref="Title"/> is the heading's rendered text.
/// </summary>
public sealed record DecisionHeading(int Number, int Line, string? SupersededBy, int? SupersededLine = null, string Title = "");

/// <summary>A markdown link or image whose URL is not absolute. <see cref="Url"/> is as written.</summary>
public sealed record RelativeLink(string Url, int Line);

/// <summary>A <c>[[id]]</c> or <c>[[id/DN]]</c> reference in prose.</summary>
public sealed record WikiRef(string Target, int Line);

/// <summary>Everything the core needs from one file, extracted without looking at any other file.</summary>
public sealed record ParsedDoc(
    string Path,
    Frontmatter? Frontmatter,
    IReadOnlySet<string> Anchors,
    IReadOnlyList<DecisionHeading> Decisions,
    IReadOnlyList<RelativeLink> Links,
    IReadOnlyList<WikiRef> WikiRefs,
    IReadOnlyList<Diagnostic> Diagnostics
);

/// <summary>A document in the graph. <see cref="Provisional"/> is true when the id was derived from the path.</summary>
public sealed record DocNode(string Id, string Path, string? Type, string? Status, bool Provisional, IReadOnlyList<int> Issues)
{
    /// <summary>The citations in code that name this whole doc, in <see cref="DocGraph.Citations"/> order.</summary>
    public IReadOnlyList<Citation> CitedBy { get; init; } = [];
}

/// <summary>
/// A decision in the graph. <see cref="Misplaced"/> is true when its doc's type may not hold decisions (DK031): it has an
/// id so references resolve, but it is not permanent.
/// </summary>
public sealed record DecisionNode(string Id, string DocId, int Number, string? SupersededBy, string Title = "", bool Misplaced = false)
{
    /// <summary>The citations in code that name this decision, in <see cref="DocGraph.Citations"/> order. A citation of its doc is not one.</summary>
    public IReadOnlyList<Citation> CitedBy { get; init; } = [];
}

/// <summary>A <c>[[ref]]</c> in a comment in a source file. <see cref="Target"/> resolves: one that does not is a diagnostic.</summary>
public sealed record Citation(string Path, int Line, string Target);

/// <summary>
/// A bare number written after a citation in the same comment, as in <c>[[doc/D4]] + 15</c>: it reads as decision
/// <see cref="Number"/> of <see cref="DocId"/> but is not a citation. <see cref="Line"/> is the citation's line.
/// </summary>
public sealed record BareDecisionNumber(string Path, int Line, string DocId, int Number, string Text);

/// <summary>An edge. <see cref="Kind"/> is <c>link</c>, <c>ref</c>, or <c>relation:&lt;name&gt;</c>.</summary>
public sealed record Edge(string From, string To, string Kind);

public sealed record DocGraph(
    IReadOnlyList<DocNode> Docs,
    IReadOnlyList<DecisionNode> Decisions,
    IReadOnlyList<Edge> Edges,
    IReadOnlyList<Diagnostic> Diagnostics
)
{
    /// <summary>Every citation in code that resolves, ordered by path and line.</summary>
    public IReadOnlyList<Citation> Citations { get; init; } = [];

    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);
}

/// <param name="RequireFrontmatter">A doc without frontmatter is an error (DK001), not a warning.</param>
/// <param name="FrontmatterExempt">
/// Paths that never need frontmatter: an entry ending in <c>/</c> is a folder prefix, anything else an exact path.
/// Exempt docs are still parsed and their links still checked. Only DK001 is skipped.
/// </param>
/// <param name="Citations">
/// Paths whose non-markdown files are read for citations, as <see cref="PathRule"/>s. Null or empty reads none.
/// </param>
/// <param name="TypeRules">Repo-specific types, tried in order before <see cref="TypeConvention"/>.</param>
/// <param name="Types">The repo's document types and what each may hold. Null means <see cref="Schema.DefaultTypes"/>.</param>
public sealed record CheckOptions(
    bool RequireFrontmatter = false,
    IReadOnlyList<string>? FrontmatterExempt = null,
    IReadOnlyList<TypeRule>? TypeRules = null,
    IReadOnlyDictionary<string, TypeSpec>? Types = null,
    IReadOnlyList<string>? Citations = null
)
{
    public IReadOnlyDictionary<string, TypeSpec> EffectiveTypes => Types ?? Schema.DefaultTypes;

    /// <summary>Whether <paramref name="path"/> is read for citations.</summary>
    public bool IsCited(string path) =>
        Citations is { } cited && !DocketRun.IsMarkdown(path) && cited.Any(c => PathRule.Matches(c, path));

    public bool IsExempt(string path) => FrontmatterExempt is { } exempt && exempt.Any(e => PathRule.Matches(e, path));

    /// <summary>The type a doc at <paramref name="path"/> gets when its frontmatter is written for it.</summary>
    public string TypeOf(string path) =>
        TypeRules?.FirstOrDefault(r => PathRule.Matches(r.Path, path))?.Type ?? TypeConvention.Of(path);
}

/// <summary>What a document type may hold. <see cref="Decisions"/>: it may declare <c>Decision N</c> headings.</summary>
public sealed record TypeSpec(bool Decisions);

/// <summary>A repo's own type for a path. <see cref="Path"/> follows <see cref="PathRule"/>.</summary>
public sealed record TypeRule(string Path, string Type);

/// <summary>A path in config: ending in <c>/</c> is a folder prefix, anything else an exact path.</summary>
public static class PathRule
{
    public static bool Matches(string rule, string path) =>
        rule.EndsWith('/') ? path.StartsWith(rule, StringComparison.Ordinal) : path == rule;
}
