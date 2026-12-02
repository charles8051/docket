using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Docket.Core;

/// <summary>Extracts a <see cref="ParsedDoc"/> from one file. Looks at no other file.</summary>
public static partial class DocParser
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseYamlFrontMatter()
        .UsePreciseSourceLocation()
        .Build();

    public static ParsedDoc Parse(SourceDoc source)
    {
        // File.ReadAllText strips a BOM and decoding a git blob keeps it. Both sides must parse the same text. Markdig, like
        // an editor, ends a line at a lone CR too, so every line number here must count it.
        var text = (source.Text.StartsWith('\uFEFF') ? source.Text[1..] : source.Text)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var diagnostics = new List<Diagnostic>();
        var frontmatter = ParseFrontmatter(source.Path, text, diagnostics);

        var document = Markdown.Parse(text, Pipeline);
        var lines = text.Split('\n');

        var headings = document.Descendants<HeadingBlock>().ToList();
        var anchors = Anchors(headings, text);
        var decisions = Decisions(source.Path, headings, text, lines, CodeLines(document, text), diagnostics);
        var links = Links(document);
        var wikiRefs = WikiRefs(document, text);
        UnclosedFences(source.Path, document, lines, diagnostics);

        return new ParsedDoc(source.Path, frontmatter, anchors, decisions, links, wikiRefs, diagnostics);
    }

    // ---------------------------------------------------------------- frontmatter

    private static Frontmatter? ParseFrontmatter(string path, string text, List<Diagnostic> diagnostics)
    {
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
            return null;

        var end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        if (end < 0 && text.EndsWith("\n---", StringComparison.Ordinal))
            end = text.Length - 4;
        if (end < 0)
        {
            diagnostics.Add(Error("DK002", path, 1, "frontmatter", "frontmatter opens with --- but never closes"));
            return null;
        }

        var yaml = text[4..(end + 1)];
        object? root;
        try
        {
            root = new DeserializerBuilder().Build().Deserialize<object>(yaml);
        }
        catch (YamlException ex)
        {
            diagnostics.Add(Error("DK002", path, (int)ex.Start.Line + 1, "frontmatter", $"frontmatter is not valid YAML: {ex.Message}"));
            return null;
        }

        if (root is not Dictionary<object, object> map)
        {
            diagnostics.Add(Error("DK002", path, 1, "frontmatter", "frontmatter must be a mapping"));
            return null;
        }

        // Frontmatter that declares neither key belongs to some other tool (a Claude skill's name/description, a
        // static-site generator's layout). It is not ours to validate, and the doc counts as having none.
        if (!map.ContainsKey("id") && !map.ContainsKey("type"))
            return null;

        string? Scalar(string key)
        {
            if (!map.TryGetValue(key, out var value) || value is null)
                return null;
            if (value is string s)
                return s;
            diagnostics.Add(Error("DK002", path, 1, key, $"`{key}` must be a single value"));
            return null;
        }

        var relations = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (map.TryGetValue("relations", out var rel) && rel is not null)
        {
            if (rel is Dictionary<object, object> relMap)
            {
                foreach (var (key, value) in relMap)
                {
                    var name = key.ToString() ?? "";
                    var targets = AsStringList(value);
                    if (targets is null)
                        diagnostics.Add(Error("DK002", path, 1, $"relations.{name}", $"`relations.{name}` must be a list of ids"));
                    else
                        relations[name] = targets;
                }
            }
            else
            {
                diagnostics.Add(Error("DK002", path, 1, "relations", "`relations` must be a mapping of relation name to a list of ids"));
            }
        }

        var issues = new List<int>();
        if (map.TryGetValue("issues", out var iss) && iss is not null)
        {
            var raw = AsStringList(iss);
            foreach (var item in raw ?? [])
            {
                if (int.TryParse(item.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
                    issues.Add(n);
                else
                    diagnostics.Add(Error("DK002", path, 1, "issues", $"`issues` entry `{item}` is not an issue number"));
            }
            if (raw is null)
                diagnostics.Add(Error("DK002", path, 1, "issues", "`issues` must be a list of issue numbers"));
        }

        return new Frontmatter(Scalar("id"), Scalar("type"), Scalar("status"), relations, issues, 1);
    }

    private static List<string>? AsStringList(object? value) =>
        value switch
        {
            List<object> list when list.All(i => i is string) => list.Cast<string>().ToList(),
            string single => [single],
            _ => null,
        };

    // ---------------------------------------------------------------- headings

    /// <summary>GitHub's heading anchors, plus explicit <c>&lt;a name|id="..."&gt;</c> anchors.</summary>
    private static HashSet<string> Anchors(IEnumerable<HeadingBlock> headings, string text)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var heading in headings)
        {
            var slug = Slug.Of(InlineText(heading.Inline));
            if (seen.TryGetValue(slug, out var count))
            {
                seen[slug] = count + 1;
                anchors.Add($"{slug}-{count}");
            }
            else
            {
                seen[slug] = 1;
                anchors.Add(slug);
            }
        }

        foreach (Match m in HtmlAnchor().Matches(text))
            anchors.Add(m.Groups[1].Value);

        return anchors;
    }

    /// <summary>The 0-based lines inside fenced or indented code blocks, fences included.</summary>
    private static HashSet<int> CodeLines(MarkdownDocument document, string text)
    {
        var result = new HashSet<int>();
        foreach (var block in document.Descendants<CodeBlock>())
        {
            var end = block.Line;
            for (var k = block.Span.Start; k < block.Span.End && k < text.Length; k++)
            {
                if (text[k] == '\n')
                    end++;
            }

            for (var line = block.Line; line <= end; line++)
                result.Add(line);
        }

        return result;
    }

    private static List<DecisionHeading> Decisions(string path, List<HeadingBlock> headings, string text, string[] lines, HashSet<int> codeLines, List<Diagnostic> diagnostics)
    {
        var decisions = new List<DecisionHeading>();
        for (var i = 0; i < headings.Count; i++)
        {
            var heading = headings[i];
            if (heading.Level is < 2 or > 4)
                continue;
            var title = InlineText(heading.Inline);
            var match = DecisionTitle().Match(title);
            if (!match.Success)
            {
                // A number no `[[doc/DN]]` can reach (seven digits, a leading zero, a non-ASCII digit) is not a decision.
                // A well-formed number followed by prose (`Decision 23 is a layering inversion`) is a heading about a
                // decision, and is not reported.
                var loose = LooksLikeDecision().Match(title);
                if (loose.Success && !WellFormedNumber().IsMatch(loose.Groups[1].Value))
                    diagnostics.Add(new Diagnostic("DK032", Severity.Warning, path, heading.Line + 1, title.Trim(), $"`{title.Trim()}` is not a decision: its number must be 0 to 999999, in ASCII digits with no leading zero"));
                else if (!loose.Success && heading.Level > 2 && NumberedHeading().IsMatch(title) && (NumberedDecision().IsMatch(title) || UnderDecisionSection(headings, i)))
                    diagnostics.Add(new Diagnostic("DK033", Severity.Warning, path, heading.Line + 1, title.Trim(), $"`{title.Trim()}` is numbered like a decision but is not one: only a heading that starts `Decision <N>` declares one"));
                continue;
            }

            // The section runs to the next heading at the same or a higher level, or to the next decision at any level:
            // a nested decision's `Superseded-by:` is its own. It ends where that heading starts: a setext heading's
            // line is its underline, and its title comes before it.
            var endLine = lines.Length;
            for (var j = i + 1; j < headings.Count; j++)
            {
                if (headings[j].Level <= heading.Level || DecisionTitle().IsMatch(InlineText(headings[j].Inline)))
                {
                    endLine = text.AsSpan(0, Math.Min(headings[j].Span.Start, text.Length)).Count('\n');
                    break;
                }
            }

            string? supersededBy = null;
            int? supersededLine = null;
            for (var line = heading.Line + 1; line < endLine && line < lines.Length; line++)
            {
                if (codeLines.Contains(line))
                    continue;
                var sup = SupersededLine().Match(lines[line]);
                if (!sup.Success)
                    continue;
                var value = sup.Groups[1].Value.Trim();
                var wiki = WikiRefPattern().Match(value);
                supersededBy = wiki.Success ? wiki.Groups[1].Value : value;
                supersededLine = line + 1;
                break;
            }

            decisions.Add(new DecisionHeading(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), heading.Line + 1, supersededBy, supersededLine, title.Trim(), Body(lines, heading.Line, endLine)));
        }

        return decisions;
    }

    /// <summary>
    /// A decision's text: its section after the heading, without the blank lines around it. Lines inside it are kept as
    /// written. Markdig puts a setext heading's line on its underline, so the line after it starts the body for both kinds.
    /// </summary>
    private static string Body(string[] lines, int headingLine, int endLine)
    {
        var start = Math.Min(headingLine + 1, lines.Length);
        var section = lines[start..Math.Max(start, Math.Min(endLine, lines.Length))].ToList();
        while (section.Count > 0 && string.IsNullOrWhiteSpace(section[0]))
            section.RemoveAt(0);
        while (section.Count > 0 && string.IsNullOrWhiteSpace(section[^1]))
            section.RemoveAt(section.Count - 1);
        return string.Join('\n', section);
    }

    /// <summary>The rendered text of a heading, which is what GitHub slugs.</summary>
    private static string InlineText(ContainerInline? container)
    {
        if (container is null)
            return "";
        var sb = new StringBuilder();
        Append(container, sb);
        return sb.ToString();

        static void Append(Inline inline, StringBuilder sb)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case HtmlInline:
                    break;
                case ContainerInline nested:
                    foreach (var child in nested)
                        Append(child, sb);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- links

    private static List<RelativeLink> Links(MarkdownDocument document)
    {
        var links = new List<RelativeLink>();
        foreach (var link in document.Descendants<LinkInline>())
        {
            var url = link.Url;
            if (string.IsNullOrWhiteSpace(url) || Absolute().IsMatch(url) || url.StartsWith("//", StringComparison.Ordinal))
                continue;
            links.Add(new RelativeLink(url, link.Line + 1));
        }

        return links;
    }

    /// <summary><c>[[ref]]</c> anywhere in the text except inside code and the frontmatter.</summary>
    private static List<WikiRef> WikiRefs(MarkdownDocument document, string text)
    {
        var masked = new bool[text.Length];
        void Mask(int start, int end)
        {
            for (var i = Math.Max(0, start); i <= end && i < masked.Length; i++)
                masked[i] = true;
        }

        foreach (var block in document.Descendants<CodeBlock>())
            Mask(block.Span.Start, block.Span.End);
        foreach (var block in document.Descendants<YamlFrontMatterBlock>())
            Mask(block.Span.Start, block.Span.End);
        foreach (var code in document.Descendants<CodeInline>())
            Mask(code.Span.Start, code.Span.End);

        var refs = new List<WikiRef>();
        foreach (Match m in WikiRefLoose().Matches(text))
        {
            if (masked[m.Index])
                continue;
            var line = 1;
            for (var i = 0; i < m.Index; i++)
                if (text[i] == '\n')
                    line++;
            refs.Add(new WikiRef(m.Groups[1].Value.Trim(), line));
        }

        return refs;
    }

    /// <summary>
    /// A fence whose closing line carries text after it never closes, so the block runs to the end of the file and every
    /// heading after it is gone. The only other symptom is a <c>DK021</c> on each link to one of those headings, in
    /// whichever doc holds the link, so this points at the cause.
    /// </summary>
    private static void UnclosedFences(string path, MarkdownDocument document, string[] lines, List<Diagnostic> diagnostics)
    {
        var lastLine = Array.FindLastIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        foreach (var fence in document.Descendants<FencedCodeBlock>())
        {
            if (fence.ClosingFencedCharCount > 0)
                continue;

            // A fence inside a list item or a block quote also ends, unclosed, where its container ends. Only one that
            // reaches the last line of the file swallows the rest of it.
            var end = fence.Lines.Count > 0 ? fence.Lines.Lines[fence.Lines.Count - 1].Line : fence.Line;
            if (end < lastLine)
                continue;

            var opening = fence.Line < lines.Length ? lines[fence.Line].Trim() : "```";
            diagnostics.Add(new Diagnostic("DK024", Severity.Warning, path, fence.Line + 1, opening,
                $"the fenced code block opened by `{opening}` never closes, so it runs to the end of the file and hides every heading after it"));
        }
    }

    private static Diagnostic Error(string code, string path, int line, string subject, string message) =>
        new(code, Severity.Error, path, line, subject, message);

    /// <summary>The heading's nearest enclosing heading reads `Decision` or `Decisions`, with no number.</summary>
    private static bool UnderDecisionSection(List<HeadingBlock> headings, int index)
    {
        var level = headings[index].Level;
        for (var j = index - 1; j >= 0; j--)
        {
            if (headings[j].Level < level)
                return DecisionSection().IsMatch(InlineText(headings[j].Inline));
        }

        return false;
    }

    // The number ends the heading or is followed by a separator, so `Decision 23 is …` is not a decision.
    [GeneratedRegex(@"^Decision\s+(0|[1-9][0-9]{0,5})(?=\s*(?:[—–:.,(\-]|$))", RegexOptions.CultureInvariant)]
    private static partial Regex DecisionTitle();

    [GeneratedRegex(@"^Decision\s+(\p{N}+)", RegexOptions.CultureInvariant)]
    private static partial Regex LooksLikeDecision();

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,5})$", RegexOptions.CultureInvariant)]
    private static partial Regex WellFormedNumber();

    /// <summary>`1. Title`, `1 — Title`, `§1 — Title`: a number, then a separator.</summary>
    [GeneratedRegex(@"^§?\s*\p{N}+\s*[—–:.\-]", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedHeading();

    /// <summary>`§1 — Decision 17: Title`: a section number in front of the decision number.</summary>
    [GeneratedRegex(@"^§?\s*\p{N}+\s*[—–:.\-]\s*Decision\s+\p{N}+(?=\s*(?:[—–:.,(\-]|$))", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedDecision();

    [GeneratedRegex(@"^\s*Decisions?\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DecisionSection();

    [GeneratedRegex(@"^\s*[*_]*Superseded-by:[*_]*\s*(.+)$")]
    private static partial Regex SupersededLine();

    [GeneratedRegex(@"\[\[([^\[\]\n]+)\]\]")]
    private static partial Regex WikiRefPattern();

    /// <summary>Any <c>[[...]]</c>, so a malformed id is reported rather than silently ignored.</summary>
    [GeneratedRegex(@"\[\[([^\[\]\n]{1,120})\]\]")]
    private static partial Regex WikiRefLoose();

    [GeneratedRegex(@"<a\s+(?:name|id)\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAnchor();

    [GeneratedRegex("^[a-zA-Z][a-zA-Z0-9+.-]*:")]
    private static partial Regex Absolute();
}
