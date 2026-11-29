using System.Text;
using System.Text.RegularExpressions;

namespace Docket.Core;

/// <summary>
/// Decision IDs are permanent. Compares the graph at a base revision with the graph now and reports a decision that
/// was deleted without first being superseded (DK040), unless its doc's type may not hold decisions, one whose title moved to another number (DK041), and a doc
/// whose declared id changed (DK042). It warns when a doc's id passed to a different doc, which moves every reference to
/// it without an error anywhere (DK043). Rewording a decision is allowed: git keeps the old text. Pure: two graphs in,
/// diagnostics out.
/// </summary>
public static partial class Permanence
{
    /// <param name="baseLabel">How the base revision is named in messages, such as <c>origin/main</c>.</param>
    public static IReadOnlyList<Diagnostic> Check(DocGraph before, DocGraph after, string baseLabel)
    {
        var diagnostics = new List<Diagnostic>();
        var afterDocs = after.Docs.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var afterByPath = after.Docs.ToDictionary(d => d.Path, StringComparer.Ordinal);
        var beforeDocs = before.Docs.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var afterDecisions = after.Decisions.ToDictionary(d => d.Id, StringComparer.Ordinal);

        // A doc that kept its path but not its id. Its decisions are compared under the new id, so one id change is
        // one finding rather than one per decision.
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var was in before.Docs)
        {
            if (!afterByPath.TryGetValue(was.Path, out var now) || now.Id == was.Id)
                continue;
            renamed[was.Id] = now.Id;
            if (!was.Provisional && !now.Provisional)
                diagnostics.Add(Error("DK042", now.Path, was.Id, $"this doc's id was `{was.Id}` on {baseLabel} and is now `{now.Id}`; ids never change"));
            else if (afterDocs.TryGetValue(was.Id, out var taker))
                diagnostics.Add(
                    new(
                        "DK043",
                        Severity.Warning,
                        now.Path,
                        1,
                        was.Id,
                        $"`{was.Id}` named this doc on {baseLabel} and now names {taker.Path}, so references to it moved there; to keep them here, give this doc `id: {was.Id}` in frontmatter"
                    )
                );
        }

        // Titles each (doc, number) held at base. A repeated number (DK030) holds more than one.
        var beforeTitles = before
            .Decisions.GroupBy(d => (d.DocId, d.Number))
            .ToDictionary(g => g.Key, g => g.Select(d => Normalize(d.Title)).ToHashSet(StringComparer.Ordinal));

        foreach (var was in before.Decisions)
        {
            // A superseded decision has done its job: it may be deleted, and its number reused for nothing else matters.
            if (was.SupersededBy is not null)
                continue;

            // A decision in a doc whose type may not hold decisions was never a decision record (DK031). Moving it to
            // one, or rewording a heading that only looked like a decision, is the fix, so it is not held in place.
            if (was.Misplaced)
                continue;

            var docId = renamed.GetValueOrDefault(was.DocId, was.DocId);
            var path = afterDocs.TryGetValue(docId, out var doc) ? doc.Path : beforeDocs[was.DocId].Path;
            var title = Normalize(was.Title);
            afterDecisions.TryGetValue(Schema.DecisionId(docId, was.Number), out var now);

            if (now is not null && (title.Length == 0 || Normalize(now.Title) == title))
                continue;

            // A number is the title's new home only if it did not already hold that title at base: a superseded D1 and
            // its successor D2 may share a title, and rewording D2 later moves nothing.
            var moved = title.Length == 0
                ? null
                : after.Decisions.FirstOrDefault(d =>
                    d.DocId == docId
                    && d.Number != was.Number
                    && Normalize(d.Title) == title
                    && !(beforeTitles.TryGetValue((was.DocId, d.Number), out var held) && held.Contains(title))
                );

            if (moved is not null)
            {
                diagnostics.Add(Error("DK041", path, was.Id, $"`{was.Id}` (\"{was.Title}\") is now `{moved.Id}`; a decision keeps its number, so restore it"));
            }
            else if (now is null)
            {
                diagnostics.Add(
                    Error(
                        "DK040",
                        path,
                        was.Id,
                        $"`{was.Id}` (\"{was.Title}\") was on {baseLabel} and is gone; restore it and mark it with `Superseded-by:`, which also makes it safe to delete later"
                    )
                );
            }

            // Otherwise the number is still there under a different title, and no other number took the old title: the
            // decision was reworded, which is allowed.
        }

        return diagnostics;
    }

    /// <summary>The part of a decision heading that identifies it: the text after <c>Decision N</c>, case- and space-folded.</summary>
    public static string Normalize(string heading)
    {
        var rest = DecisionPrefix().Replace(heading, "");
        var sb = new StringBuilder(rest.Length);
        var space = false;
        foreach (var ch in rest.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch))
            {
                space = true;
                continue;
            }

            if (space && sb.Length > 0)
                sb.Append(' ');
            space = false;
            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static Diagnostic Error(string code, string path, string subject, string message) =>
        new(code, Severity.Error, path, 1, subject, message);

    [GeneratedRegex(@"^\s*Decision\s+\d+\s*[:.\-–—]*\s*", RegexOptions.IgnoreCase)]
    private static partial Regex DecisionPrefix();
}
