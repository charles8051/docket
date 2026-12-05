using System.Globalization;
using Docket.Core;

namespace Docket;

/// <summary>
/// Shell for <c>docket audit</c>. Selects the citations to audit, then runs two checks:
/// <list type="bullet">
/// <item><c>cite</c>: embeds the decisions and the citing code, ranks each cited decision against its doc's other
/// decisions (<see cref="CitationFit"/>), and reports the citations the embedder placed closer to a sibling. With a
/// hosted model, the model is asked which of the two decisions the code carries out, and only its answers are
/// reported. The embedder is the cheap pass over every citation; the model sees only its hits.</item>
/// <item><c>drift</c>: asks the model whether the code around each citation does what its decision says.</item>
/// </list>
/// By default nothing leaves the machine: the embedder runs in-process and no model is asked. The model calls share
/// one budget, <c>--limit</c>, spent on <c>cite</c> first because its questions are targeted.
/// </summary>
internal static class AuditCommand
{
    public sealed record Settings(
        string? Hosted,
        string Model,
        int? Limit,
        bool DriftOnly,
        IReadOnlyList<string> Checks,
        string? Embed,
        string? EmbedModel,
        string EmbedEndpoint,
        double CiteMargin,
        long? EmbedLimit,
        bool DownloadModel = false,
        bool InstallGpu = false,
        string? ReviewedFile = null,
        string? ReviewedName = null,
        IReadOnlyList<string>? Review = null,
        string? Note = null,
        string By = "human",
        bool Prune = false
    );

    private const int Parallelism = 4;

    /// <summary>
    /// The citations to audit: all of them, those in the named files, and with <paramref name="since"/> those whose
    /// source file or decision doc changed. Null after printing why, when a path is bad.
    /// </summary>
    public static IReadOnlyList<Citation>? Select(
        DocGraph graph,
        IReadOnlyList<string> files,
        Func<string, string> read,
        IReadOnlyList<string> baseFiles,
        Func<string, string> readBase,
        CheckOptions options,
        string repo,
        string? since,
        IReadOnlyList<string> paths,
        bool ignoresCase)
    {
        var selected = graph.Citations.AsEnumerable();
        if (paths.Count > 0)
        {
            var wanted = paths.Select(p => Path.GetRelativePath(repo, Path.GetFullPath(p)).Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/')).ToList();
            var selection = Why.Select(wanted, files, ignoresCase);
            if (selection.Outside is not null || selection.Empty.Count > 0)
            {
                Console.Error.WriteLine("docket audit: a path is outside the repository or names no source file");
                return null;
            }

            var chosen = selection.Sources.ToHashSet(StringComparer.Ordinal);
            selected = selected.Where(c => chosen.Contains(c.Path));
        }

        if (since is not null)
        {
            // A pair is touched when its source file changed or the doc holding its decision changed.
            var now = files.Where(f => options.IsCited(f) || DocketRun.IsMarkdown(f)).ToDictionary(f => f, read, StringComparer.Ordinal);
            var atBase = baseFiles.ToDictionary(f => f, readBase, StringComparer.Ordinal);
            var changed = Delta.ChangedSources(now, atBase);
            var docPaths = graph.Docs.ToDictionary(d => d.Id, d => d.Path, StringComparer.Ordinal);
            var docOf = graph.Decisions.ToDictionary(d => d.Id, d => docPaths.GetValueOrDefault(d.DocId), StringComparer.Ordinal);
            selected = selected.Where(c => changed.Contains(c.Path) || (docOf.GetValueOrDefault(c.Target) is { } docPath && changed.Contains(docPath)));
        }

        return selected.ToList();
    }

    public static async Task<int> RunAsync(Settings s, DocGraph graph, IReadOnlyList<Citation> selected, CheckOptions options, Func<string, string> read)
    {
        if (options.Citations is not { Count: > 0 })
            return Fail("no code is read for citations; set `citations` in .docket.json");

        // Hosted submission is opt-in per run: decision text and source code leave the machine.
        if (s.Hosted is not null and not "openrouter")
            return Fail($"--hosted {s.Hosted}: only openrouter is known");
        var hosted = s.Hosted is not null;
        var runCite = s.Checks.Contains("cite");
        var runDrift = s.Checks.Contains("drift");
        if (!hosted && runDrift)
            return Fail("the drift check asks a hosted model; pass --hosted openrouter to allow it");
        if (!hosted && runCite && s.Embed == "openrouter")
            return Fail("--embed openrouter sends decision text and source code to a hosted embedder; pass --hosted openrouter to allow it");

        var key = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
        if (hosted && string.IsNullOrWhiteSpace(key))
            return Fail("OPENROUTER_API_KEY is not set");

        // Reviewed findings: someone read them and decided they stand. Each entry hashes what was read, so it lapses on
        // its own when the code or a decision changes.
        var review = s.Review ?? [];
        if (s.ReviewedFile is null && (review.Count > 0 || s.Prune))
            return Fail("--review and --prune need a reviewed file; set `reviewed` in .docket.json");
        string? reviewedText = null;
        IReadOnlyList<Reviews.Entry> entries = [];
        if (s.ReviewedFile is not null && File.Exists(s.ReviewedFile))
        {
            reviewedText = File.ReadAllText(s.ReviewedFile);
            var (parsed, malformed) = Reviews.Parse(reviewedText);
            if (malformed.Count > 0)
                return Fail($"{s.ReviewedName}: line {string.Join(", ", malformed)} is not a reviewed finding");
            entries = parsed;
        }

        var selectedPaths = selected.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var sourceLines = new Dictionary<string, string[]>(StringComparer.Ordinal);
        string[] Lines(string path)
        {
            if (!sourceLines.TryGetValue(path, out var lines))
                sourceLines[path] = lines = read(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');
            return lines;
        }

        var stale = new List<Reviews.Entry>();
        var reported = new List<(Citation Citation, Reviews.Finding Finding)>();
        var reviewedCount = 0;

        if (hosted)
            Console.Error.WriteLine("docket audit: each request carries decision text and an unredacted window of source, secrets included");
        var budget = s.Limit ?? int.MaxValue;
        using var client = hosted ? new OpenRouter(key!, s.Model) : null;
        var usage = new List<Usage>();
        var embedCost = 0.0;

        // cite: the embedder ranks every selected citation; the model is asked only about the ones it flags.
        var citeFindings = 0;
        var citeAsked = 0;
        var citeFlagged = 0;
        if (runCite)
        {
            var all = CitationFit.Candidates(graph, read);
            var sites = CitationFit.Sites(selected, all, read);
            var docs = sites.Select(x => all.First(c => c.Decision.Id == x.Citation.Target).Decision.DocId).ToHashSet(StringComparer.Ordinal);
            var candidates = all.Where(c => docs.Contains(c.Decision.DocId)).ToList();

            IEmbedder embedder;
            if (s.Embed == "onnx")
            {
                if (s.InstallGpu)
                {
                    string? failure;
                    try
                    {
                        failure = await GpuProviders.InstallAsync(m => Console.Error.WriteLine($"docket audit: cite: {m}"), CancellationToken.None);
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
                    {
                        failure = ex.Message;
                    }

                    if (failure is not null)
                        return Fail($"cite: --install-gpu: {failure}");
                }

                var name = s.EmbedModel ?? EmbedModels.DefaultFor(GpuProviders.Registered.Count > 0);
                if (EmbedModels.Find(name) is not { } model)
                    return Fail($"cite: no onnx model named {name}; known: {string.Join(", ", EmbedModels.Catalog.Select(m => m.Name))}");
                IReadOnlyList<EmbedModels.File> unverified;
                try
                {
                    unverified = await ModelCache.UnverifiedAsync(model, CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Fail($"cite: {model.Name} could not be read: {ex.Message}");
                }

                if (unverified.Count > 0)
                {
                    if (!s.DownloadModel)
                        return Fail($"cite: {model.Name} is missing from {ModelCache.Directory(model)} or does not match its pinned hashes; pass --download-model to fetch it ({unverified.Sum(f => f.Size) / 1_000_000.0:0.0} MB from huggingface.co, {model.License} licence)");
                    try
                    {
                        await ModelCache.DownloadAsync(model, unverified, m => Console.Error.WriteLine($"docket audit: cite: {m}"), CancellationToken.None);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or TaskCanceledException)
                    {
                        return Fail($"cite: download of {model.Name} failed: {ex.Message}");
                    }
                }

                try
                {
                    embedder = OnnxEmbedder.Open(model);
                }
                catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or InvalidOperationException)
                {
                    return Fail($"cite: {model.Name} did not load: {ex.Message}");
                }
            }
            else
            {
                try
                {
                    embedder = s.Embed == "openrouter"
                        ? HttpEmbedder.OpenRouter(key!, s.EmbedModel ?? "mistralai/codestral-embed-2505")
                        : HttpEmbedder.Local(s.EmbedEndpoint, s.EmbedModel ?? "text-embedding-nomic-embed-text-v1.5");
                }
                catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
                {
                    return Fail($"cite: --embed-endpoint {s.EmbedEndpoint}: {ex.Message}");
                }
            }

            using var _ = embedder;

            var prefixes = EmbedModels.PrefixesFor(embedder.Model);
            Console.Error.WriteLine($"docket audit: cite: embedding {candidates.Count} decisions and {sites.Count} citations with {embedder.Model} ({embedder.Where})");
            if (s.Embed == "openrouter")
            {
                // Every selected citation is embedded, so --limit does not bound this spend; --embed-limit does. The
                // estimate is four characters to a token, checked before anything is sent.
                var tokens = (candidates.Sum(c => (long)c.Text.Length) + sites.Sum(x => (long)x.Snippet.Length)) / 4;
                if (s.EmbedLimit is { } cap && tokens > cap)
                    return Fail($"cite: about {tokens} tokens to embed on OpenRouter, over --embed-limit {cap}; narrow by path or --since, or raise --embed-limit");
                Console.Error.WriteLine($"docket audit: cite: about {tokens} tokens of embedding, billed by OpenRouter");
            }

            IReadOnlyList<CitationFit.Fit> fits;
            try
            {
                var total = candidates.Count + sites.Count;
                var shownTenth = 0;
                var gate = new Lock();
                void Progress(int done)
                {
                    // One line per tenth of the work, so a slow hosted run shows it is moving.
                    lock (gate)
                    {
                        var tenth = done * 10 / total;
                        if (tenth <= shownTenth)
                            return;
                        shownTenth = tenth;
                        Console.Error.WriteLine($"docket audit: cite: embedded {done} of {total}");
                    }
                }

                var (decisionVectors, c1) = await embedder.EmbedAsync([.. candidates.Select(c => prefixes.Decision + c.Text)], Progress, CancellationToken.None);
                var (siteVectors, c2) = await embedder.EmbedAsync([.. sites.Select(x => prefixes.Code + x.Snippet)], d => Progress(candidates.Count + d), CancellationToken.None);
                embedCost = c1 + c2;
                fits = CitationFit.Score(sites, siteVectors, candidates, decisionVectors);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException or UriFormatException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                return Fail($"cite: {ex.Message}");
            }

            var allFlagged = fits.Where(f => f.RankInDoc > 1 && f.Margin > s.CiteMargin).OrderByDescending(f => f.Margin).ToList();
            var citeMatch = Reviews.Match(allFlagged, CiteFinding, entries.Where(e => e.Finding.Check == "cite"),
                e => selectedPaths.Contains(e.Finding.Path));
            stale.AddRange(citeMatch.Stale);
            reviewedCount += citeMatch.Reviewed.Count;
            var flagged = citeMatch.Open.ToList();
            citeFlagged = flagged.Count;
            var reviewedNote = citeMatch.Reviewed.Count > 0 ? $"; {citeMatch.Reviewed.Count} more already reviewed" : "";
            if (client is null)
            {
                // No model to ask: the ranking is the finding, strongest first.
                foreach (var f in flagged)
                {
                    Console.WriteLine(CitationFit.RenderFlag(f));
                    reported.Add((f.Citation, CiteFinding(f)));
                }

                Console.WriteLine($"cite: {flagged.Count} of {fits.Count} citations sit closer to another decision{reviewedNote}");
                return Finish(s, entries, reviewedText, reported, stale, reviewedCount);
            }

            var asked = flagged.Take(budget).ToList();
            budget -= asked.Count;
            citeAsked = asked.Count;
            Console.Error.WriteLine($"docket audit: cite: {flagged.Count} of {fits.Count} citations sit closer to another decision; asking {s.Model} about {asked.Count}");

            var lines = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var f in asked)
                lines.TryAdd(f.Citation.Path, read(f.Citation.Path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r'));

            var verdicts = await Ask(client, asked,
                f => (Audit.CitationSystemPrompt, Audit.CitationUserPrompt(f, Audit.CodeWindow(lines[f.Citation.Path], f.Citation.Line))),
                Audit.ParseCitationVerdict,
                msg => new Audit.CitationVerdict(Audit.Follows.Unsure, 0, msg),
                usage);

            for (var i = 0; i < asked.Count; i++)
            {
                if (verdicts[i].Follows != Audit.Follows.Other)
                    continue;
                citeFindings++;
                Console.WriteLine(Audit.RenderCitation(asked[i], verdicts[i]));
                reported.Add((asked[i].Citation, CiteFinding(asked[i])));
            }

            Console.WriteLine(Count(verdicts.Select(v => v.Follows.ToString().ToLowerInvariant()),
                $"cite: {citeAsked} of {citeFlagged} flagged citations asked about{reviewedNote}"));
            Console.WriteLine();
        }

        // drift: one question per selected pair, with whatever budget cite left.
        if (runDrift)
        {
            var driftMatch = Reviews.Match(Audit.Pairs(graph, selected, read), DriftFinding, entries.Where(e => e.Finding.Check == "drift"),
                e => selectedPaths.Contains(e.Finding.Path));
            stale.AddRange(driftMatch.Stale);
            reviewedCount += driftMatch.Reviewed.Count;
            var pairs = driftMatch.Open.ToList();
            var found = pairs.Count;
            pairs = [.. pairs.Take(budget)];
            Console.Error.WriteLine($"docket audit: drift: asking {s.Model} about {pairs.Count} of {found} pair(s)");
            if (pairs.Count < found)
                Console.Error.WriteLine($"docket audit: drift: {found - pairs.Count} pair(s) skipped by --limit; narrow by path or --since, or pass --limit all");

            var verdicts = await Ask(client!, pairs,
                p => (Audit.SystemPrompt, Audit.UserPrompt(p)),
                Audit.ParseVerdict,
                msg => new Audit.Verdict(Audit.Agreement.Unsure, 0, msg),
                usage);

            for (var i = 0; i < pairs.Count; i++)
            {
                if (verdicts[i].Agreement != Audit.Agreement.Agrees)
                    reported.Add((pairs[i].Citation, DriftFinding(pairs[i])));
                if (s.DriftOnly && verdicts[i].Agreement == Audit.Agreement.Agrees)
                    continue;
                Console.WriteLine(Audit.Render(pairs[i], verdicts[i]));
            }

            var driftReviewed = driftMatch.Reviewed.Count > 0 ? $"; {driftMatch.Reviewed.Count} more already reviewed" : "";
            Console.WriteLine(Count(verdicts.Select(v => v.Agreement.ToString().ToLowerInvariant()), $"drift: {pairs.Count} pairs asked about{driftReviewed}"));
            Console.WriteLine();
        }

        if (client is not null)
        {
            var cost = usage.Sum(u => u.Cost) + embedCost;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{s.Model} (OpenRouter): {usage.Count} requests, {usage.Sum(u => u.PromptTokens)} prompt and {usage.Sum(u => u.CompletionTokens)} completion tokens; total cost ${cost:0.0000} (embedding ${embedCost:0.0000})"));
        }

        return Finish(s, entries, reviewedText, reported, stale, reviewedCount);

        Reviews.Finding CiteFinding(CitationFit.Fit f) => new(
            "cite", f.Citation.Path, f.Cited.Decision.Id, f.BestSibling!.Decision.Id,
            Reviews.CodeHash(Lines(f.Citation.Path), f.Citation.Line, CitationFit.Before, CitationFit.After),
            Reviews.TextHash(f.Cited.Text), Reviews.TextHash(f.BestSibling.Text));

        Reviews.Finding DriftFinding(Audit.Pair p) => new(
            "drift", p.Citation.Path, p.Decision.Id, null,
            Reviews.CodeHash(Lines(p.Citation.Path), p.Citation.Line, Audit.Before, Audit.After),
            Reviews.TextHash(p.DecisionText), null);
    }

    /// <summary>
    /// Reports the reviewed file's state, then applies <c>--review</c> and <c>--prune</c>. Writes the file only when one
    /// of them changes it. A <c>--review</c> target that names no finding this run reported fails the run unwritten.
    /// </summary>
    private static int Finish(
        Settings s,
        IReadOnlyList<Reviews.Entry> entries,
        string? previous,
        IReadOnlyList<(Citation Citation, Reviews.Finding Finding)> reported,
        IReadOnlyList<Reviews.Entry> stale,
        int reviewedCount)
    {
        if (s.ReviewedFile is null)
            return 0;

        var review = s.Review ?? [];
        var targets = new List<Reviews.Finding>();
        if (review.Contains("all"))
            targets.AddRange(reported.Select(r => r.Finding));
        else
        {
            foreach (var site in review)
            {
                var hits = reported.Where(r => $"{r.Citation.Path}:{r.Citation.Line}" == site).Select(r => r.Finding).ToList();
                if (hits.Count == 0)
                    return Fail($"--review {site}: this run reported no finding there");
                targets.AddRange(hits);
            }
        }

        var added = targets.Distinct().Select(f => new Reviews.Entry(f, s.By)).ToList();
        var pruned = s.Prune ? stale.ToHashSet(ReferenceEqualityComparer.Instance) : [];
        if (reviewedCount > 0)
            Console.Error.WriteLine($"docket audit: {reviewedCount} finding(s) already reviewed in {s.ReviewedName}");
        if (stale.Count > 0 && !s.Prune)
            Console.Error.WriteLine($"docket audit: {stale.Count} entr{(stale.Count == 1 ? "y" : "ies")} in {s.ReviewedName} no longer match{(stale.Count == 1 ? "es" : "")} a finding; --prune removes {(stale.Count == 1 ? "it" : "them")}");

        if (added.Count == 0 && pruned.Count == 0)
            return 0;

        var kept = entries.Where(e => !pruned.Contains(e)).Concat(added).ToList();
        var notes = s.Note is null ? null : added.ToDictionary(e => e.Line, _ => s.Note, StringComparer.Ordinal);
        File.WriteAllText(s.ReviewedFile, Reviews.Render(previous, kept, notes));
        Console.Error.WriteLine($"docket audit: {s.ReviewedName}: {added.Count} review(s) recorded, {pruned.Count} stale entr{(pruned.Count == 1 ? "y" : "ies")} removed");
        return 0;
    }

    private static async Task<TVerdict[]> Ask<TItem, TVerdict>(
        OpenRouter client,
        IReadOnlyList<TItem> items,
        Func<TItem, (string System, string User)> prompt,
        Func<string, TVerdict> parse,
        Func<string, TVerdict> failed,
        List<Usage> usage)
    {
        var verdicts = new TVerdict[items.Count];
        var used = new Usage[items.Count];
        await Parallel.ForAsync(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (i, ct) =>
        {
            try
            {
                var (system, user) = prompt(items[i]);
                var (reply, u) = await client.CompleteAsync(system, user, ct);
                verdicts[i] = parse(reply);
                used[i] = u;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
            {
                verdicts[i] = failed($"request failed: {ex.Message}");
                used[i] = new Usage(0, 0, 0);
            }
        });
        usage.AddRange(used);
        return verdicts;
    }

    /// <summary>A summary line: the label, then how many answers fell in each bucket.</summary>
    private static string Count(IEnumerable<string> answers, string label)
    {
        var groups = answers.GroupBy(a => a).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}");
        var parts = string.Join(", ", groups);
        return parts.Length == 0 ? label : $"{label}: {parts}";
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"docket audit: {message}");
        return 2;
    }
}
