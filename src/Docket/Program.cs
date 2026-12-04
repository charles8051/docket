using System.Text.Json;
using Docket;
using Docket.Core;

// The imperative shell: argument parsing, git ls-files, file reads and writes, output, exit code. Every rule is in Core/.

const string Usage = """
    docket check    [--repo <dir>] [--baseline <file>] [--since <rev>] [--require-frontmatter] [--graph <out.json>] [--errors-only] [--verbose]
    docket baseline [--repo <dir>] [--baseline <file>] [--require-frontmatter]
    docket migrate  [--repo <dir>] [--write]
    docket why      [--repo <dir>] <path>...
    docket delta    [--repo <dir>] --since <rev>
    docket uncited  [--repo <dir>] [--status <status>]...
    docket fit      [--repo <dir>] [--endpoint <url>] [--embed-model <id>] [--margin <x>] [--top <n>] [--tsv <out>] [<path>...]
    docket audit    [--repo <dir>] --hosted openrouter [--model <id>] [--since <rev>] [--limit <n|all>] [--drift-only] [<path>...]

      check     report broken references and invalid frontmatter. Fail only on errors that are not already known:
                with --since, the errors at that revision; otherwise, the baseline's.
      baseline  write the current errors to the baseline file
      migrate   add frontmatter (id and type) to every doc that has none; prints the plan unless --write
      why       list the decisions a file, or every file in a folder, cites, and what replaced each superseded one
      delta     summarize as Markdown what a change did to decisions and relations, and the code in it that cites a
                decision; prints nothing when there is nothing to report
      uncited   list the live decisions no code cites; needs `citations` in .docket.json
      fit       rank each cited decision against its doc's other decisions by how close a local embedding model
                puts it to the citing code, and list the citations whose code is closer to another decision.
                Experimental and advisory; the endpoint must be on this machine
      audit     ask a model whether the code around each citation still does what the cited decision says. Advisory:
                exits 0 whatever it finds. Sends decision text and source to the provider, so it runs only with
                --hosted; the key is read from OPENROUTER_API_KEY. Source windows are sent unredacted, secrets included

      --repo                 repository root (default: the current directory)
      --baseline             baseline file, relative to the repo (default: `baseline` in .docket.json)
      --since                compare with this revision (a branch, tag or SHA): fail only on errors it does not have,
                             and check decision ids are permanent against it
      --require-frontmatter  a doc without frontmatter is an error, as if .docket.json said so
      --graph                also write the graph as JSON to this path
      --errors-only          print errors, not warnings
      --verbose              also print the errors that are already known
      --write                apply the migration instead of printing it
      --status               only decisions in docs with this status (repeatable; case is ignored)
      --hosted               audit: the hosted provider to send pairs to; only `openrouter` is known
      --model                audit: the model id (default: ~openai/gpt-luna-latest)
      --limit                audit: ask about at most this many pairs (default: 25; `all` for no cap)
      --endpoint             fit: an OpenAI-compatible embeddings API on this machine (default: http://localhost:1234/v1)
      --embed-model          fit: the embedding model (default: text-embedding-nomic-embed-text-v1.5)
      --margin               fit: list a citation when another decision in its doc beats it by more than this (default: 0)
      --tsv                  fit: also write every citation's scores as tab-separated values to this path
      --top                  fit: list at most this many citations, widest margin first (default: 40)
      --drift-only           audit: print only the pairs the model did not call agreeing

    Settings live in .docket.json at the repository root.
    Under GitHub Actions, each new error is also written as an ::error annotation.
    Exit codes: 0 no new errors, 1 new errors (or docs skipped by migrate), 2 usage or environment failure.
    """;

if (args.Length == 0 || args[0] is not ("check" or "baseline" or "migrate" or "why" or "delta" or "uncited" or "audit" or "fit"))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var verb = args[0];
var repo = Directory.GetCurrentDirectory();
string? graphOut = null;
string? baselineArg = null;
string? since = null;
var requireFrontmatter = false;
var errorsOnly = false;
var verbose = false;
var write = false;
var whyPaths = new List<string>();
var statuses = new List<string>();
string? hosted = null;
var model = "~openai/gpt-luna-latest";
int? limit = 25;
var driftOnly = false;
var endpoint = "http://localhost:1234/v1";
var embedModel = "text-embedding-nomic-embed-text-v1.5";
var margin = 0.0;
var top = 40;
string? tsvOut = null;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--repo" when i + 1 < args.Length:
            repo = Path.GetFullPath(args[++i]);
            break;
        case "--baseline" when verb is "check" or "baseline" && i + 1 < args.Length:
            baselineArg = args[++i];
            break;
        case "--since" when verb is "check" or "delta" or "audit" && i + 1 < args.Length:
            since = args[++i];
            break;
        case "--graph" when verb == "check" && i + 1 < args.Length:
            graphOut = args[++i];
            break;
        case "--require-frontmatter" when verb is "check" or "baseline":
            requireFrontmatter = true;
            break;
        case "--errors-only" when verb == "check":
            errorsOnly = true;
            break;
        case "--verbose" when verb == "check":
            verbose = true;
            break;
        case "--write" when verb == "migrate":
            write = true;
            break;
        case "--status" when verb == "uncited" && i + 1 < args.Length:
            statuses.Add(args[++i]);
            break;
        case "--hosted" when verb == "audit" && i + 1 < args.Length:
            hosted = args[++i];
            break;
        case "--model" when verb == "audit" && i + 1 < args.Length:
            model = args[++i];
            break;
        case "--limit" when verb == "audit" && i + 1 < args.Length && (args[i + 1] == "all" || int.TryParse(args[i + 1], out var n) && n > 0):
            limit = args[++i] == "all" ? null : int.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--endpoint" when verb == "fit" && i + 1 < args.Length:
            endpoint = args[++i];
            break;
        case "--embed-model" when verb == "fit" && i + 1 < args.Length:
            embedModel = args[++i];
            break;
        case "--margin" when verb == "fit" && i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mg):
            margin = mg;
            i++;
            break;
        case "--top" when verb == "fit" && i + 1 < args.Length && int.TryParse(args[i + 1], out var tp) && tp > 0:
            top = tp;
            i++;
            break;
        case "--tsv" when verb == "fit" && i + 1 < args.Length:
            tsvOut = args[++i];
            break;
        case "--drift-only" when verb == "audit":
            driftOnly = true;
            break;
        case var path when verb is "why" or "audit" or "fit" && !path.StartsWith('-'):
            whyPaths.Add(path);
            break;
        default:
            Console.Error.WriteLine($"unknown argument `{args[i]}` for `{verb}`\n\n{Usage}");
            return 2;
    }
}

IReadOnlyList<string> files;
DocketConfig config;
try
{
    files = RepoFiles.List(repo);
    config = RepoFiles.LoadConfig(repo);
}
catch (Exception ex) when (ex is InvalidOperationException or FormatException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"docket: {ex.Message}");
    return 2;
}

// Everything from here reads or writes files. A file that cannot be read, or an output path that cannot be written,
// is an environment failure (exit 2), not a crash.
try
{
    string Read(string path) => File.ReadAllText(Path.Combine(repo, path));
    var options = config.ToOptions(requireFrontmatter);
    var graph = DocketRun.Check(files, Read, options);
    var baselinePath = baselineArg ?? config.Baseline;
    IReadOnlyList<string>? errorsAtBase = null;
    DocGraph? before = null;
    IReadOnlyList<string> baseFiles = [];
    Func<string, string> readBase = _ => "";

    if (verb == "delta" && since is null)
    {
        Console.Error.WriteLine($"docket delta: --since is required\n\n{Usage}");
        return 2;
    }

    if (since is not null)
    {
        try
        {
            (baseFiles, readBase) = RepoFiles.AtRevision(repo, since, path => DocketRun.IsMarkdown(path) || options.IsCited(path));
            before = DocketRun.Check(baseFiles, readBase, options);
            errorsAtBase = Baseline.Errors(before);
            var permanence = Permanence.Check(before, graph, since);
            graph = graph with { Diagnostics = [.. graph.Diagnostics, .. permanence] };
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"docket: --since {since}: {ex.Message}");
            return 2;
        }
    }

    switch (verb)
    {
        case "fit":
        {
            if (options.Citations is not { Count: > 0 })
            {
                Console.Error.WriteLine("docket fit: no code is read for citations; set `citations` in .docket.json");
                return 2;
            }

            var cites = graph.Citations.AsEnumerable();
            if (whyPaths.Count > 0)
            {
                var wanted = whyPaths.Select(p => Path.GetRelativePath(repo, Path.GetFullPath(p)).Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/')).ToList();
                var selection = Why.Select(wanted, files, IgnoresCase(repo));
                if (selection.Outside is not null || selection.Empty.Count > 0)
                {
                    Console.Error.WriteLine("docket fit: a path is outside the repository or names no source file");
                    return 2;
                }

                var chosen = selection.Sources.ToHashSet(StringComparer.Ordinal);
                cites = cites.Where(c => chosen.Contains(c.Path));
            }

            var candidates = CitationFit.Candidates(graph, Read);
            var sites = CitationFit.Sites(cites, candidates, Read);

            // Nomic's embedders expect a task prefix on every input; the code asks which decision it carries out.
            var nomic = embedModel.Contains("nomic", StringComparison.OrdinalIgnoreCase);
            var docPrefix = nomic ? "search_document: " : "";
            var codePrefix = nomic ? "search_query: " : "";

            IReadOnlyList<float[]> candidateVectors, siteVectors;
            try
            {
                using var embedder = new LocalEmbedder(endpoint, embedModel);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Console.Error.WriteLine($"docket fit: embedding {candidates.Count} decisions and {sites.Count} citations with {embedModel} at {endpoint}");
                candidateVectors = await embedder.EmbedAsync([.. candidates.Select(c => docPrefix + c.Text)], null, CancellationToken.None);
                siteVectors = await embedder.EmbedAsync([.. sites.Select(x => codePrefix + x.Snippet)], null, CancellationToken.None);
                Console.Error.WriteLine($"docket fit: embedded in {watch.Elapsed.TotalSeconds:0.0}s");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException or UriFormatException)
            {
                Console.Error.WriteLine($"docket fit: {ex.Message}");
                return 2;
            }

            var fits = CitationFit.Score(sites, siteVectors, candidates, candidateVectors);
            var flagged = fits.Where(f => f.RankInDoc > 1 && f.Margin > margin).OrderByDescending(f => f.Margin).ToList();
            foreach (var f in flagged.Take(top))
                Console.WriteLine(CitationFit.Render(f));

            if (tsvOut is not null)
                File.WriteAllLines(tsvOut, [CitationFit.TsvHeader, .. fits.Select(CitationFit.Tsv)]);

            var withSiblings = fits.Where(f => f.DocSize > 1).ToList();
            var first = withSiblings.Count(f => f.RankInDoc == 1);
            var scores = fits.Select(f => f.CitedScore).Order().ToList();
            var median = scores.Count == 0 ? 0 : scores[scores.Count / 2];
            Console.WriteLine();
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{fits.Count} citations: {first} of {withSiblings.Count} with siblings rank their cited decision first in its doc; {flagged.Count} have a closer sibling by more than {margin:0.000}"));
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"cited decision first overall: {fits.Count(f => f.RankOverall == 1)}; median cited score {median:0.000}"));
            return 0;
        }

        case "audit":
        {
            if (options.Citations is not { Count: > 0 })
            {
                Console.Error.WriteLine("docket audit: no code is read for citations; set `citations` in .docket.json");
                return 2;
            }

            // Hosted submission is opt-in per run: the pairs carry decision text and source code off the machine.
            if (hosted != "openrouter")
            {
                Console.Error.WriteLine("docket audit: sends decision text and source code to a hosted model; pass --hosted openrouter to allow it");
                return 2;
            }

            var key = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
            {
                Console.Error.WriteLine("docket audit: OPENROUTER_API_KEY is not set");
                return 2;
            }

            var selected = graph.Citations.AsEnumerable();
            if (whyPaths.Count > 0)
            {
                var wanted = whyPaths.Select(p => Path.GetRelativePath(repo, Path.GetFullPath(p)).Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/')).ToList();
                var selection = Why.Select(wanted, files, IgnoresCase(repo));
                if (selection.Outside is not null || selection.Empty.Count > 0)
                {
                    Console.Error.WriteLine("docket audit: a path is outside the repository or names no source file");
                    return 2;
                }

                var chosen = selection.Sources.ToHashSet(StringComparer.Ordinal);
                selected = selected.Where(c => chosen.Contains(c.Path));
            }

            if (since is not null)
            {
                // A pair is touched when its source file changed or the doc holding its decision changed.
                var now = files.Where(f => options.IsCited(f) || DocketRun.IsMarkdown(f)).ToDictionary(f => f, Read, StringComparer.Ordinal);
                var atBase = baseFiles.ToDictionary(f => f, readBase, StringComparer.Ordinal);
                var changed = Delta.ChangedSources(now, atBase);
                var docOf = graph.Decisions.ToDictionary(d => d.Id, d => graph.Docs.FirstOrDefault(doc => doc.Id == d.DocId)?.Path, StringComparer.Ordinal);
                selected = selected.Where(c => changed.Contains(c.Path) || (docOf.GetValueOrDefault(c.Target) is { } docPath && changed.Contains(docPath)));
            }

            // Each pair is one billable request; a default cap keeps a large repository from running up a bill by accident.
            var pairs = Audit.Pairs(graph, selected, Read);
            var found = pairs.Count;
            if (limit is { } max)
                pairs = [.. pairs.Take(max)];
            Console.Error.WriteLine($"docket audit: asking {model} on OpenRouter about {pairs.Count} of {found} pair(s)");
            if (pairs.Count < found)
                Console.Error.WriteLine($"docket audit: {found - pairs.Count} pair(s) skipped by --limit; narrow by path or --since, or pass --limit all");
            Console.Error.WriteLine("docket audit: each request carries the decision text and an unredacted window of source, secrets included");

            using var client = new OpenRouter(key, model);
            var verdicts = new Audit.Verdict[pairs.Count];
            var usages = new Usage[pairs.Count];
            await Parallel.ForAsync(0, pairs.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, ct) =>
            {
                try
                {
                    var (reply, usage) = await client.CompleteAsync(Audit.SystemPrompt, Audit.UserPrompt(pairs[i]), ct);
                    verdicts[i] = Audit.ParseVerdict(reply);
                    usages[i] = usage;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
                {
                    verdicts[i] = new Audit.Verdict(Audit.Agreement.Unsure, 0, $"request failed: {ex.Message}");
                    usages[i] = new Usage(0, 0, 0);
                }
            });

            for (var i = 0; i < pairs.Count; i++)
            {
                if (driftOnly && verdicts[i].Agreement == Audit.Agreement.Agrees)
                    continue;
                Console.WriteLine(Audit.Render(pairs[i], verdicts[i]));
            }

            Console.WriteLine();
            var drifted = verdicts.Count(v => v.Agreement == Audit.Agreement.Drifted);
            var unsure = verdicts.Count(v => v.Agreement == Audit.Agreement.Unsure);
            Console.WriteLine($"{pairs.Count} pairs audited by {model} (OpenRouter): {pairs.Count - drifted - unsure} agree, {drifted} drifted, {unsure} unsure");
            var cost = usages.Sum(u => u.Cost);
            var perPair = pairs.Count == 0 ? 0 : cost / pairs.Count;
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{usages.Sum(u => u.PromptTokens)} prompt and {usages.Sum(u => u.CompletionTokens)} completion tokens, ${cost:0.0000} (${perPair:0.0000} per pair)"));
            return 0;
        }

        case "delta":
        {
            var now = files.Where(options.IsCited).ToDictionary(f => f, Read, StringComparer.Ordinal);
            var atBase = baseFiles.Where(options.IsCited).ToDictionary(f => f, readBase, StringComparer.Ordinal);
            var changed = Delta.ChangedSources(now, atBase);
            var text = Delta.Render(Delta.Compute(before!, graph, changed), since!);
            if (text.Length == 0)
                Console.Error.WriteLine($"docket delta: no decision changes since {since}");
            else
                Console.Write(text);
            return 0;
        }

        case "uncited":
        {
            // Without citations every decision reads as uncited, which says nothing.
            if (options.Citations is not { Count: > 0 })
            {
                Console.Error.WriteLine("docket uncited: no code is read for citations; set `citations` in .docket.json");
                return 2;
            }

            var uncited = Coverage.Uncited(graph, statuses);
            foreach (var (doc, decision) in uncited)
                Console.WriteLine(Coverage.Render(doc, decision));
            var live = Coverage.Live(graph, statuses).Count;
            var scope = statuses.Count == 0 ? "" : $" in docs with status {string.Join(" or ", statuses)}";
            Console.WriteLine($"{uncited.Count} of {live} live decisions{scope} have no citation");
            return 0;
        }

        case "why":
        {
            if (whyPaths.Count == 0)
            {
                Console.Error.WriteLine("docket why: name a file or folder");
                Console.Error.WriteLine();
                Console.Error.WriteLine(Usage);
                return 2;
            }

            // A path is relative to the current directory, as a shell user types it. A folder means every file in it.
            var wanted = whyPaths.Select(p => Path.GetRelativePath(repo, Path.GetFullPath(p)).Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/')).ToList();

            var selection = Why.Select(wanted, files, IgnoresCase(repo));
            if (selection.Outside is { } outside)
            {
                Console.Error.WriteLine($"docket why: `{outside}` is outside the repository");
                return 2;
            }

            if (selection.Empty.Count > 0)
            {
                Console.Error.WriteLine($"docket why: no source file at {string.Join(", ", selection.Empty.Select(i => whyPaths[i]))}");
                return 2;
            }

            var sources = selection.Sources;

            var explanations = Why.Explain(graph, sources.SelectMany(f => Citations.Scan(f, Read(f))));
            foreach (var e in explanations)
                Console.WriteLine(Why.Render(e));
            if (explanations.Count == 0)
                Console.WriteLine($"no citations in {sources.Count} file(s)");
            return 0;
        }

        case "migrate":
        {
            var plan = Migration.PlanFor(graph, Read, options);
            foreach (var change in plan.Changes)
            {
                Console.WriteLine($"{change.Path}: id: {change.Id}, type: {change.Type}");
                if (write)
                    File.WriteAllText(Path.Combine(repo, change.Path), change.NewText);
            }

            foreach (var skip in plan.Skipped)
                Console.WriteLine($"{skip.Path}: skipped: {skip.Reason}");

            Console.WriteLine();
            Console.WriteLine($"{plan.Changes.Count} docs {(write ? "migrated" : "to migrate (run with --write to apply)")}, {plan.Skipped.Count} skipped");
            return plan.Skipped.Count > 0 ? 1 : 0;
        }

        case "baseline":
        {
            if (baselinePath is null)
            {
                Console.Error.WriteLine("docket: no baseline file; pass --baseline or set `baseline` in .docket.json");
                return 2;
            }

            var errorsNow = Baseline.Errors(graph);
            var baselineFile = Path.Combine(repo, baselinePath);
            var previous = File.Exists(baselineFile) ? File.ReadAllText(baselineFile) : null;
            File.WriteAllText(baselineFile, Baseline.Rewrite(previous, errorsNow));
            Console.WriteLine($"wrote {errorsNow.Count} errors to {baselinePath}");
            return 0;
        }
    }

    // A configured baseline that is missing is an empty one: every error is new. Failing closed beats a gate that
    // silently stops gating because a file was renamed.
    IReadOnlyList<string>? baseline = null;
    if (baselinePath is not null)
    {
        var full = Path.Combine(repo, baselinePath);
        baseline = File.Exists(full) ? Baseline.Parse(File.ReadAllText(full)) : [];
    }

    var gated = errorsAtBase is not null || baseline is not null;
    var known = gated ? Gate.Known(errorsAtBase, baseline) : [];
    var lines = Report.Classify(graph.Diagnostics, known);
    var hidden = 0;
    foreach (var (d, isKnown) in lines)
    {
        if (errorsOnly && d.Severity != Severity.Error)
            continue;
        if (isKnown && !verbose)
        {
            hidden++;
            continue;
        }

        var label = d.Severity == Severity.Warning ? "warning" : "error";
        Console.WriteLine($"{d.Path}:{d.Line}: {label} {d.Code}{(isKnown ? " (known)" : "")}: {d.Message}");
    }

    if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
    {
        var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? repo;
        foreach (var (d, _) in lines.Where(l => l.Diagnostic.Severity == Severity.Error && !l.Known))
            Console.WriteLine(Report.Annotation(d, Path.GetRelativePath(workspace, Path.Combine(repo, d.Path)).Replace('\\', '/')));
    }

    var errors = graph.Diagnostics.Count(d => d.Severity == Severity.Error);
    var warnings = graph.Diagnostics.Count - errors;
    Console.WriteLine();
    var cited = graph.Citations.Count > 0 ? $", {graph.Citations.Count} citations" : "";
    Console.WriteLine($"{graph.Docs.Count} docs, {graph.Decisions.Count} decisions, {graph.Edges.Count} edges{cited}: {errors} errors, {warnings} warnings");
    foreach (var group in graph.Diagnostics.GroupBy(d => d.Code).OrderBy(g => g.Key, StringComparer.Ordinal))
        Console.WriteLine($"  {group.Key}: {group.Count()}");
    if (hidden > 0)
        Console.WriteLine($"{hidden} known error(s) not shown; --verbose shows them");

    if (graphOut is not null)
    {
        var json = JsonSerializer.Serialize(graph, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        File.WriteAllText(graphOut, json);
    }

    if (!gated)
        return errors > 0 ? 1 : 0;

    var knownLabel = (errorsAtBase, baseline) switch
    {
        (not null, not null) => $"{since} and baseline {baselinePath}",
        (not null, null) => since!,
        _ => $"baseline {baselinePath}",
    };
    var errorsNowList = Baseline.Errors(graph);
    var verdict = Gate.Decide(errorsNowList, known);
    Console.WriteLine();
    foreach (var id in verdict.New)
        Console.WriteLine($"NEW   {id}");
    Console.WriteLine($"against {knownLabel}: {verdict.New.Count} new, {verdict.Known} known");

    // A baseline entry that is gone never fails the check, but it is slack a fixed error could return through.
    if (baseline is not null)
    {
        var staleness = Gate.Decide(errorsNowList, baseline);
        if (staleness.Gone.Count > 0)
            Console.WriteLine($"baseline {baselinePath} lists {staleness.Gone.Count} error(s) that are gone; run `docket baseline` to drop them");
    }

    if (verdict.Passes)
        return 0;
    Console.WriteLine("Fix each NEW error, or, if it is to stay, record it with `docket baseline`.");
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"docket: {ex.Message}");
    return 2;
}

// Whether the volume ignores case is asked of the volume, not the OS.
static bool IgnoresCase(string repo)
{
    var root = Path.GetFullPath(repo).TrimEnd(Path.DirectorySeparatorChar);
    return root.ToUpperInvariant() != root.ToLowerInvariant() && Directory.Exists(root.ToUpperInvariant()) && Directory.Exists(root.ToLowerInvariant());
}
