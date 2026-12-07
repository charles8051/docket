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
    docket audit    [--repo <dir>] [--hosted openrouter] [--check drift|cite]... [--model <id>] [--embed onnx|local|openrouter]
                    [--embed-model <id>[,<id>...]] [--min-agree <n>] [--embed-endpoint <url>] [--embed-limit <tokens|all>]
                    [--cite-margin <x>] [--since <rev>] [--limit <n|all>] [--download-model] [--install-gpu] [--drift-only] [--review <path:line>|all]... [--note <why>] [--by <name>]
                    [--prune] [--no-cache] [<path>...]

      check     report broken references and invalid frontmatter. Fail only on errors that are not already known:
                with --since, the errors at that revision; otherwise, the baseline's.
      baseline  write the current errors to the baseline file
      migrate   add frontmatter (id and type) to every doc that has none; prints the plan unless --write
      why       list the decisions a file, or every file in a folder, cites, and what replaced each superseded one
      delta     summarize as Markdown what a change did to decisions and relations, and the code in it that cites a
                decision; prints nothing when there is nothing to report
      uncited   list the live decisions no code cites; needs `citations` in .docket.json
      audit     check citations with models. `cite`: embed the decisions and the citing code on this machine and list
                each citation whose code sits closer to another decision in the same doc; with --hosted, a model is
                asked which of the two the code carries out. `drift` (needs --hosted): ask whether the code around
                each citation still does what the cited decision says. Advisory: exits 0 whatever it finds.
                --hosted sends decision text and source, unredacted and secrets included, to the provider; the key
                is read from OPENROUTER_API_KEY. For each finding, read the code and both decisions: fix a citation
                that names the wrong decision, and record a right one with
                  docket audit <file> --review <path:line> --by <name> --note "<why>"
                Do not edit the reviewed file by hand; its entries hold hashes only docket computes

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
      --hosted               audit: let a hosted model judge; only `openrouter` is known (default: nothing leaves the machine)
      --model                audit: the model id (default: ~openai/gpt-luna-latest)
      --limit                audit: send at most this many model requests, `cite` first (default: 25; `all` for no cap)
      --check                audit: run this check (repeatable; default: cite, and drift too with --hosted)
      --embed                audit: the embedder for `cite`: `onnx` (default; a catalogued model run in-process),
                             `local` (an OpenAI-compatible server on this machine) or `openrouter` (needs --hosted)
      --embed-model          audit: the embedding model (default: coderankembed for onnx,
                             text-embedding-nomic-embed-text-v1.5 when local, mistralai/codestral-embed-2505 on OpenRouter).
                             Several, comma-separated, each rank every citation with its own cite margin; citations more
                             of them flag are listed first, with how many flag each
      --min-agree            audit: with several embedding models, report, or ask the hosted model about, only the
                             citations at least this many of them flag (default: 1)
      --download-model       audit: fetch the onnx model into the per-user cache if it is missing, checking its SHA-256
      --install-gpu          audit, Windows: have Windows ML install the GPU providers it certifies for this machine
                             (machine-wide; NVIDIA's is about 270 MB)
      --embed-endpoint       audit: the local embeddings API (default: http://localhost:1234/v1)
      --embed-limit          audit: refuse a hosted embedding run estimated above this many tokens (default: 1000000;
                             `all` for no cap); checked before anything is sent
      --cite-margin          audit: flag a citation when another decision beats it by more than this (default: 0.015 for
                             embeddinggemma-2 and 0.025 for gte-modernbert under onnx, 0.05 otherwise); one model only
      --drift-only           audit: print only the pairs the model did not call agreeing
      --review               audit: record the finding this run reported at <path:line> as reviewed, so later runs do not
                             report it while its code and decisions are unchanged (repeatable; `all` for every finding).
                             Needs `reviewed` in .docket.json
      --note                 audit: the reason, written above each entry --review adds
      --by                   audit: who reviewed it, written into each entry (default: human)
      --prune                audit: remove reviewed entries that no longer match a finding
      --no-cache             audit: neither reuse nor keep embeddings and judge replies. By default each is kept in the
                             per-user cache, keyed by every input that shapes it, and unused entries go after 30 days;
                             DOCKET_AUDIT_CACHE moves the cache

    Settings live in .docket.json at the repository root.
    Under GitHub Actions, each new error is also written as an ::error annotation.
    Exit codes: 0 no new errors, 1 new errors (or docs skipped by migrate), 2 usage or environment failure.
    """;

if (args.Length == 0 || args[0] is not ("check" or "baseline" or "migrate" or "why" or "delta" or "uncited" or "audit"))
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
var downloadModel = false;
var installGpu = false;
var review = new List<string>();
string? note = null;
var by = "human";
var prune = false;
var noCache = false;
var checks = new List<string>();
string? embed = null;
string? embedModel = null;
var embedEndpoint = "http://localhost:1234/v1";
double? citeMargin = null;
var minAgree = 1;
long? embedLimit = 1_000_000;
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
        case "--check" when verb == "audit" && i + 1 < args.Length && args[i + 1] is "drift" or "cite":
            checks.Add(args[++i]);
            break;
        case "--embed" when verb == "audit" && i + 1 < args.Length && args[i + 1] is "onnx" or "local" or "openrouter":
            embed = args[++i];
            break;
        case "--embed-model" when verb == "audit" && i + 1 < args.Length:
            embedModel = args[++i];
            break;
        case "--embed-endpoint" when verb == "audit" && i + 1 < args.Length:
            embedEndpoint = args[++i];
            break;
        case "--embed-limit" when verb == "audit" && i + 1 < args.Length && (args[i + 1] == "all" || long.TryParse(args[i + 1], out var el) && el > 0):
            embedLimit = args[++i] == "all" ? null : long.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture);
            break;
        case "--cite-margin" when verb == "audit" && i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mg):
            citeMargin = mg;
            i++;
            break;
        case "--min-agree" when verb == "audit" && i + 1 < args.Length && int.TryParse(args[i + 1], out var ma) && ma > 0:
            minAgree = ma;
            i++;
            break;
        case "--drift-only" when verb == "audit":
            driftOnly = true;
            break;
        case "--download-model" when verb == "audit":
            downloadModel = true;
            break;
        case "--install-gpu" when verb == "audit":
            installGpu = true;
            break;
        case "--review" when verb == "audit" && i + 1 < args.Length && (args[i + 1] == "all" || args[i + 1].Contains(':', StringComparison.Ordinal)):
            review.Add(args[++i]);
            break;
        case "--note" when verb == "audit" && i + 1 < args.Length:
            note = args[++i];
            break;
        case "--by" when verb == "audit" && i + 1 < args.Length && args[i + 1].Trim().Length > 0:
            by = args[++i].Trim();
            break;
        case "--no-cache" when verb == "audit":
            noCache = true;
            break;
        case "--prune" when verb == "audit":
            prune = true;
            break;
        case var path when verb is "why" or "audit" && !path.StartsWith('-'):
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
        case "audit":
        {
            var settings = new AuditCommand.Settings(
                hosted, model, limit, driftOnly,
                checks.Count > 0 ? [.. checks.Distinct()] : hosted is null ? ["cite"] : ["cite", "drift"],
                embed ?? "onnx", embedModel, embedEndpoint, citeMargin, embedLimit, downloadModel, installGpu,
                config.Reviewed is null ? null : RepoFiles.WritablePath(repo, config.Reviewed), config.Reviewed, review, note, by, prune, minAgree,
                noCache ? null : AuditCacheStore.DefaultRoot());
            var selected = AuditCommand.Select(graph, files, Read, baseFiles, readBase, options, repo, since, whyPaths, IgnoresCase(repo));
            if (selected is null)
                return 2;
            return await AuditCommand.RunAsync(settings, graph, selected, options, Read);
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
