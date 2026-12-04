namespace Docket.Core;

/// <summary>
/// The pure core: parsed documents plus the repo's file list in, graph and diagnostics out. No IO, no clock.
/// </summary>
public static partial class GraphBuilder
{
    /// <param name="citations">Citations found in source files, in path and line order. None by default.</param>
    /// <param name="bareNumbers">Bare numbers written after citations in source files. None by default.</param>
    public static DocGraph Build(
        IReadOnlyList<ParsedDoc> docs,
        IReadOnlySet<string> knownFiles,
        CheckOptions options,
        IReadOnlyList<Citation>? citations = null,
        IReadOnlyList<BareDecisionNumber>? bareNumbers = null
    )
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var doc in docs)
            diagnostics.AddRange(doc.Diagnostics);

        var nodes = AssignIds(docs, options, diagnostics);
        var byId = nodes.Values.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var byPath = nodes.ToDictionary(kv => kv.Key.Path, kv => kv.Key, StringComparer.Ordinal);

        var decisions = new List<DecisionNode>();
        var decisionsById = new Dictionary<string, DecisionNode>(StringComparer.Ordinal);
        foreach (var doc in docs)
        {
            var docId = nodes[doc].Id;

            // Decisions are permanent, so only a type meant to hold them may. They still get ids here, so a reference to
            // one keeps resolving while the doc is fixed. An unknown type is DK005's to report, not this rule's.
            var type = nodes[doc].Type ?? options.TypeOf(doc.Path);
            var misplaced = options.EffectiveTypes.TryGetValue(type, out var spec) && !spec.Decisions;
            if (doc.Decisions.Count > 0 && misplaced)
            {
                diagnostics.Add(
                    Error(
                        "DK031",
                        doc.Path,
                        doc.Decisions[0].Line,
                        "decisions",
                        $"this `{type}` declares {doc.Decisions.Count} decision(s), but `{type}` does not hold decisions; move them to a decision record, or give `{type}` `decisions: true` in .docket.json"
                    )
                );
            }

            foreach (var group in doc.Decisions.GroupBy(d => d.Number))
            {
                var first = group.First();
                var node = new DecisionNode(Schema.DecisionId(docId, first.Number), docId, first.Number, first.SupersededBy, first.Title, misplaced);
                decisions.Add(node);
                decisionsById[node.Id] = node;
                foreach (var dup in group.Skip(1))
                    diagnostics.Add(Error("DK030", doc.Path, dup.Line, $"D{dup.Number}", $"`Decision {dup.Number}` is declared more than once"));
            }
        }

        var resolver = new RefResolver(byId, decisionsById);
        var edges = new List<Edge>();
        var directories = Directories(knownFiles);

        foreach (var doc in docs)
        {
            var from = nodes[doc].Id;

            // A [[ref]] on a Superseded-by: line is checked once below, as the supersession target.
            var supersessionLines = doc.Decisions.Where(d => d.SupersededLine is not null).Select(d => d.SupersededLine!.Value).ToHashSet();
            foreach (var wiki in doc.WikiRefs.Where(w => !supersessionLines.Contains(w.Line)))
            {
                if (resolver.Check(wiki.Target, doc.Path, wiki.Line, diagnostics, unknownDocCode: "DK010"))
                    edges.Add(new Edge(from, wiki.Target, "ref"));
            }

            foreach (var decision in doc.Decisions.Where(d => d.SupersededBy is not null))
            {
                var target = decision.SupersededBy!;
                if (!Schema.IsRef(target))
                    diagnostics.Add(Error("DK012", doc.Path, decision.SupersededLine ?? decision.Line, target, $"`Superseded-by:` must name a [[ref]], found `{target}`"));
                else if (resolver.Check(target, doc.Path, decision.SupersededLine ?? decision.Line, diagnostics, unknownDocCode: "DK012", warnSuperseded: false))
                    edges.Add(new Edge(Schema.DecisionId(from, decision.Number), target, "superseded-by"));
            }

            if (doc.Frontmatter is { } fm)
            {
                foreach (var (name, targets) in fm.Relations)
                {
                    if (!Schema.Relations.Contains(name))
                    {
                        diagnostics.Add(Error("DK005", doc.Path, fm.Line, $"relations.{name}", $"unknown relation `{name}`; expected one of {string.Join(", ", Schema.Relations)}"));
                        continue;
                    }

                    foreach (var target in targets)
                    {
                        if (resolver.Check(target, doc.Path, fm.Line, diagnostics, unknownDocCode: "DK012"))
                            edges.Add(new Edge(from, target, $"relation:{name}"));
                    }
                }
            }

            foreach (var link in doc.Links)
                CheckLink(doc, link, knownFiles, directories, byPath, nodes, edges, diagnostics);
        }

        // A citation is checked like a [[ref]] in prose: it names a doc or a decision that exists, and a superseded one
        // is a warning that names the successor.
        var resolved = (citations ?? []).Where(c => resolver.Check(c.Target, c.Path, c.Line, diagnostics, unknownDocCode: "DK010")).ToList();

        // A number after a citation that names a decision of the cited doc reads as a reference no tool can follow:
        // `why`, `uncited` and permanence never see it. A number that names no decision there is something else.
        var citedOnLine = resolved.Select(c => (c.Path, c.Line, c.Target)).ToHashSet();
        foreach (var bare in bareNumbers ?? [])
        {
            var id = $"{bare.DocId}/D{bare.Number}";
            if (!decisionsById.ContainsKey(id) || citedOnLine.Contains((bare.Path, bare.Line, id)))
                continue;
            diagnostics.Add(new Diagnostic("DK014", Severity.Warning, bare.Path, bare.Line, id,
                $"`{bare.Number}` in `{bare.Text}` reads as decision {bare.Number} of {bare.DocId} but is not a citation; write [[{id}]]"));
        }

        var ordered = diagnostics
            .OrderBy(d => d.Path, StringComparer.Ordinal)
            .ThenBy(d => d.Line)
            .ThenBy(d => d.Code, StringComparer.Ordinal)
            .ToList();

        // Each node lists the citations that name it exactly, in the order they were found, so a reader of the graph can
        // go from a decision to its code.
        var citedBy = resolved
            .GroupBy(c => c.Target, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Citation>)g.ToList(), StringComparer.Ordinal);

        return new DocGraph(
            nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => citedBy.TryGetValue(n.Id, out var c) ? n with { CitedBy = c } : n).ToList(),
            decisions.OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => citedBy.TryGetValue(d.Id, out var c) ? d with { CitedBy = c } : d).ToList(),
            edges,
            ordered
        )
        {
            Citations = resolved,
        };
    }

    private static Dictionary<ParsedDoc, DocNode> AssignIds(IReadOnlyList<ParsedDoc> docs, CheckOptions options, List<Diagnostic> diagnostics)
    {
        var nodes = new Dictionary<ParsedDoc, DocNode>(ReferenceEqualityComparer.Instance);
        var taken = new Dictionary<string, ParsedDoc>(StringComparer.Ordinal);

        // Declared ids first, so a provisional id never takes a name a doc has claimed.
        foreach (var doc in docs)
        {
            var fm = doc.Frontmatter;
            if (fm is null)
            {
                if (options.IsExempt(doc.Path))
                    continue;
                diagnostics.Add(new Diagnostic("DK001", options.RequireFrontmatter ? Severity.Error : Severity.Warning, doc.Path, 1, "frontmatter", "no frontmatter; this doc has only a provisional id"));
                continue;
            }

            if (fm.Type is null)
                diagnostics.Add(Error("DK002", doc.Path, fm.Line, "type", "frontmatter has no `type`"));
            else if (!options.EffectiveTypes.ContainsKey(fm.Type))
                diagnostics.Add(Error("DK005", doc.Path, fm.Line, $"type.{fm.Type}", $"unknown type `{fm.Type}`; expected one of {string.Join(", ", options.EffectiveTypes.Keys)}"));

            if (fm.Id is null)
            {
                diagnostics.Add(Error("DK002", doc.Path, fm.Line, "id", "frontmatter has no `id`"));
                continue;
            }

            if (!Schema.IsDocId(fm.Id))
            {
                diagnostics.Add(Error("DK003", doc.Path, fm.Line, fm.Id, $"id `{fm.Id}` is not lowercase kebab-case"));
                continue;
            }

            if (taken.TryGetValue(fm.Id, out var other))
            {
                diagnostics.Add(Error("DK004", doc.Path, fm.Line, fm.Id, $"id `{fm.Id}` is also declared by {other.Path}"));
                continue;
            }

            taken[fm.Id] = doc;
            nodes[doc] = new DocNode(fm.Id, doc.Path, fm.Type, fm.Status, false, fm.Issues);
        }

        // Provisional ids by priority, so on a collision the spec or ADR keeps the slug people cite and the other doc
        // takes a type suffix (`rate-limiting` vs `rate-limiting-exploration`). The whole path is the last resort.
        var provisional = docs.Where(d => !nodes.ContainsKey(d))
            .OrderBy(d => TypeConvention.Priority(options.TypeOf(d.Path)))
            .ThenBy(d => d.Path, StringComparer.Ordinal);
        foreach (var doc in provisional)
        {
            var id = IdConvention.Derive(doc.Path);
            if (id.Length == 0 || taken.ContainsKey(id))
                id = $"{id}-{options.TypeOf(doc.Path)}";
            if (taken.ContainsKey(id) || !Schema.IsDocId(id))
                id = Unclaimed(IdConvention.FromFullPath(doc.Path), taken);
            taken[id] = doc;
            nodes[doc] = new DocNode(id, doc.Path, doc.Frontmatter?.Type, doc.Frontmatter?.Status, true, doc.Frontmatter?.Issues ?? []);
        }

        return nodes;
    }

    /// <summary>The path-derived id, or the first free <c>-2</c>, <c>-3</c>... suffix of it. Never an id already taken.</summary>
    private static string Unclaimed(string fromPath, Dictionary<string, ParsedDoc> taken)
    {
        var stem = Schema.IsDocId(fromPath) ? fromPath : "doc";
        if (stem == fromPath && !taken.ContainsKey(stem))
            return stem;
        for (var n = 2; ; n++)
        {
            var id = $"{stem}-{n}";
            if (!taken.ContainsKey(id))
                return id;
        }
    }

    private static void CheckLink(
        ParsedDoc doc,
        RelativeLink link,
        IReadOnlySet<string> knownFiles,
        IReadOnlySet<string> directories,
        Dictionary<string, ParsedDoc> byPath,
        Dictionary<ParsedDoc, DocNode> nodes,
        List<Edge> edges,
        List<Diagnostic> diagnostics
    )
    {
        var url = link.Url;
        var hash = url.IndexOf('#', StringComparison.Ordinal);
        var pathPart = hash < 0 ? url : url[..hash];
        var anchor = hash < 0 ? null : url[(hash + 1)..];
        var query = pathPart.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0)
            pathPart = pathPart[..query];

        string target;
        if (pathPart.Length == 0)
        {
            target = doc.Path;
        }
        else
        {
            var resolved = RepoPath.Resolve(doc.Path, Uri.UnescapeDataString(pathPart));
            if (resolved is null)
            {
                diagnostics.Add(new Diagnostic("DK022", Severity.Warning, doc.Path, link.Line, url, $"link `{url}` points outside the repository"));
                return;
            }

            target = resolved;
            if (!knownFiles.Contains(target) && !directories.Contains(target))
            {
                diagnostics.Add(Error("DK020", doc.Path, link.Line, url, $"link `{url}` points at `{target}`, which does not exist"));
                return;
            }
        }

        // A line anchor on a relative link to source drifts: when lines move, it still opens and points elsewhere, and
        // nothing can tell. Name the symbol in the text, or link a commit permalink, which is frozen on purpose.
        if (anchor is not null && LineAnchor().IsMatch(anchor) && !DocketRun.IsMarkdown(target))
            diagnostics.Add(Error("DK023", doc.Path, link.Line, url, $"link `{url}` pins a line number in a file that changes; name the symbol instead, or use a commit permalink"));

        if (!byPath.TryGetValue(target, out var targetDoc))
            return;

        edges.Add(new Edge(nodes[doc].Id, nodes[targetDoc].Id, "link"));

        if (string.IsNullOrEmpty(anchor))
            return;
        var wanted = Uri.UnescapeDataString(anchor);
        if (!targetDoc.Anchors.Contains(wanted) && !targetDoc.Anchors.Contains(wanted.ToLowerInvariant()))
            diagnostics.Add(Error("DK021", doc.Path, link.Line, url, $"link `{url}`: `{target}` has no heading `#{wanted}`"));
    }

    private static HashSet<string> Directories(IReadOnlySet<string> files)
    {
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var slash = file.LastIndexOf('/');
            while (slash > 0)
            {
                if (!dirs.Add(file[..slash]))
                    break;
                slash = file.LastIndexOf('/', slash - 1);
            }
        }

        return dirs;
    }

    private static Diagnostic Error(string code, string path, int line, string subject, string message) =>
        new(code, Severity.Error, path, line, subject, message);

    [System.Text.RegularExpressions.GeneratedRegex("^L[0-9]+(-L[0-9]+)?$")]
    private static partial System.Text.RegularExpressions.Regex LineAnchor();

    private sealed class RefResolver(Dictionary<string, DocNode> docs, Dictionary<string, DecisionNode> decisions)
    {
        /// <summary>Reports why <paramref name="target"/> does not resolve, and returns whether it does.</summary>
        public bool Check(string target, string path, int line, List<Diagnostic> diagnostics, string unknownDocCode, bool warnSuperseded = true)
        {
            if (!Schema.IsRef(target))
            {
                diagnostics.Add(Error("DK003", path, line, target, $"`{target}` is not a valid id (lowercase kebab-case, optionally /D<N>)"));
                return false;
            }

            var (docId, number) = Schema.SplitRef(target);
            if (!docs.ContainsKey(docId))
            {
                diagnostics.Add(Error(unknownDocCode, path, line, target, $"`{target}` names no document"));
                return false;
            }

            if (number is null)
                return true;

            if (!decisions.TryGetValue(target, out var decision))
            {
                diagnostics.Add(Error("DK011", path, line, target, $"`{target}`: `{docId}` has no Decision {number}"));
                return false;
            }

            if (warnSuperseded && decision.SupersededBy is not null)
                diagnostics.Add(new Diagnostic("DK013", Severity.Warning, path, line, target, $"`{target}` is superseded by `{decision.SupersededBy}`"));

            return true;
        }
    }
}
