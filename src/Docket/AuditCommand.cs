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
        double? CiteMargin,
        long? EmbedLimit,
        bool DownloadModel = false,
        bool InstallGpu = false,
        string? ReviewedFile = null,
        string? ReviewedName = null,
        IReadOnlyList<string>? Review = null,
        string? Note = null,
        string By = "human",
        bool Prune = false,
        int MinAgree = 1,
        string? CacheRoot = null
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

        // Vectors and judge replies from earlier runs, keyed by every input that shapes them. Never in the repository.
        var cache = s.CacheRoot is null ? null : new AuditCacheStore(s.CacheRoot, TimeProvider.System);
        var embedReused = 0;
        var embedComputed = 0;
        var repliesReused = 0;
        var repliesAsked = 0;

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

            // Several models may rank the same citations; each embeds in turn and is released before the next loads.
            var names = s.EmbedModel is null
                ? [s.Embed switch
                {
                    "onnx" => EmbedModels.DefaultFor(GpuProviders.Registered.Count > 0),
                    "openrouter" => "mistralai/codestral-embed-2505",
                    _ => "text-embedding-nomic-embed-text-v1.5",
                }]
                : s.EmbedModel.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0)
                return Fail("cite: --embed-model names no model");
            if (names.Count > 1 && s.CiteMargin is not null)
                return Fail("cite: --cite-margin sets one margin; with several models each uses its own");
            if (s.MinAgree > names.Count)
                return Fail($"cite: --min-agree {s.MinAgree} is more than the {names.Count} model(s) named");

            if (s.Embed == "onnx" && s.InstallGpu)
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

            // Every model's texts are looked up before anything is embedded, so the token estimate and the model checks
            // cover only what the cache lacks.
            var source = s.Embed == "local" ? s.EmbedEndpoint : s.Embed!;
            var plans = new List<EmbedPlan>();
            foreach (var name in names)
            {
                var catalogued = s.Embed == "onnx" ? EmbedModels.Find(name) : null;
                if (s.Embed == "onnx" && catalogued is null)
                    return Fail($"cite: no onnx model named {name}; known: {string.Join(", ", EmbedModels.Catalog.Select(m => m.Name))}");
                var modelName = catalogued?.Name ?? name;
                var prefixes = EmbedModels.PrefixesFor(modelName);
                List<string> texts = [.. candidates.Select(c => prefixes.Decision + c.Text), .. sites.Select(x => prefixes.Code + x.Snippet)];
                var keys = texts.Select(t => AuditCache.EmbedKey(source, modelName, catalogued?.Revision, t)).ToList();
                var cached = AuditCache.Usable(cache?.ReadVectors(keys) ?? new Dictionary<string, float[]>());
                var textOf = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var i = 0; i < keys.Count; i++)
                    textOf.TryAdd(keys[i], texts[i]);
                var misses = AuditCache.Misses(keys, cached);
                plans.Add(new EmbedPlan(modelName, catalogued, keys, cached, [.. misses.Select(k => (k, textOf[k]))], textOf));
                embedReused += keys.Count(cached.ContainsKey);
                embedComputed += keys.Count - keys.Count(cached.ContainsKey);
            }

            if (s.Embed == "openrouter")
            {
                // Every selected citation is embedded by every model, so --limit does not bound this spend;
                // --embed-limit does. The estimate is four characters to a token, checked before anything is sent.
                var tokens = plans.Sum(p => p.Misses.Sum(m => (long)m.Text.Length)) / 4;
                if (s.EmbedLimit is { } cap && tokens > cap)
                    return Fail($"cite: about {tokens} tokens to embed on OpenRouter, over --embed-limit {cap}; narrow by path or --since, or raise --embed-limit");
                Console.Error.WriteLine($"docket audit: cite: about {tokens} tokens of embedding, billed by OpenRouter");
            }

            // A model whose every text is cached is neither checked nor loaded.
            foreach (var plan in plans)
            {
                if (plan.Catalogued is null || plan.Misses.Count == 0)
                    continue;
                var failure = await PrepareAsync(s, plan.Catalogued);
                if (failure is not null)
                    return Fail(failure);
            }

            var runs = new List<CiteAgreement.Run>();
            foreach (var plan in plans)
            {
                // A catalogued margin fits the catalogued export; the same name behind an API gets the API default.
                var citeMargin = s.CiteMargin ?? (s.Embed == "onnx" ? EmbedModels.CiteMarginFor(plan.Model) : EmbedModels.DefaultCiteMargin);
                var label = names.Count > 1 ? $"cite: {plan.Model}" : "cite";
                var computed = new Dictionary<string, float[]>(StringComparer.Ordinal);
                var cachedUse = plan.Cached;
                if (plan.Misses.Count == 0)
                {
                    Console.Error.WriteLine($"docket audit: cite: {candidates.Count} decisions and {sites.Count} citations with {plan.Model}, every embedding from the cache");
                }
                else
                {
                    var (embedder, failed) = Open(s, plan.Model, plan.Catalogued, key);
                    if (embedder is null)
                        return Fail(failed!);
                    using var _ = embedder;

                    var reused = plan.Keys.Count(plan.Cached.ContainsKey);
                    Console.Error.WriteLine($"docket audit: cite: embedding {candidates.Count} decisions and {sites.Count} citations with {embedder.Model} ({embedder.Where})"
                        + (reused > 0 ? $"; {reused} from the cache" : ""));
                    try
                    {
                        var total = plan.Misses.Count;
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
                                Console.Error.WriteLine($"docket audit: {label}: embedded {done} of {total}");
                            }
                        }

                        var (vectors, cost) = await embedder.EmbedAsync([.. plan.Misses.Select(m => m.Text)], Progress, CancellationToken.None);
                        embedCost += cost;
                        var stored = plan.Misses.Select(m => m.Key).Zip(vectors).ToList();

                        // A cached vector of another length than the embedder now produces is a miss too.
                        cachedUse = AuditCache.Usable(plan.Cached, vectors[0].Length);
                        var stray = plan.Cached.Keys.Where(k => !cachedUse.ContainsKey(k)).ToList();
                        if (stray.Count > 0)
                        {
                            var (again, cost2) = await embedder.EmbedAsync([.. stray.Select(k => plan.TextOf[k])], null, CancellationToken.None);
                            embedCost += cost2;
                            stored.AddRange(stray.Zip(again));
                            embedComputed += plan.Keys.Count(stray.Contains);
                            embedReused -= plan.Keys.Count(stray.Contains);
                        }

                        foreach (var (k, v) in stored)
                        {
                            computed[k] = v;
                            cache?.WriteVector(k, v);
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException or UriFormatException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
                    {
                        return Fail($"{label}: {ex.Message}");
                    }
                }

                var vectorsAll = AuditCache.Assemble(plan.Keys, cachedUse, computed);
                var decisionVectors = vectorsAll.Take(candidates.Count).ToList();
                var siteVectors = vectorsAll.Skip(candidates.Count).ToList();
                runs.Add(new CiteAgreement.Run(plan.Model, citeMargin, CitationFit.Score(sites, siteVectors, candidates, decisionVectors)));
            }

            var ranked = runs[0].Fits.Count;
            var several = runs.Count > 1;
            var allFlagged = CiteAgreement.Combine(runs, s.MinAgree);
            var citeMatch = Reviews.Match(allFlagged, a => CiteFinding(a.Lead.Fit), entries.Where(e => e.Finding.Check == "cite"),
                e => selectedPaths.Contains(e.Finding.Path));
            stale.AddRange(citeMatch.Stale);
            reviewedCount += citeMatch.Reviewed.Count;
            var flagged = citeMatch.Open.ToList();
            citeFlagged = flagged.Count;
            var reviewedNote = citeMatch.Reviewed.Count > 0 ? $"; {citeMatch.Reviewed.Count} more already reviewed" : "";
            var agreement = several
                ? $" by at least {s.MinAgree} of {runs.Count} models (every flag: {string.Join(", ", CiteAgreement.Tally(runs).Select(t => $"{t.Citations} by {t.Votes}"))})"
                : "";
            if (client is null)
            {
                // No model to ask: the ranking is the finding, most votes and then strongest first.
                foreach (var a in flagged)
                {
                    Console.WriteLine(several ? CiteAgreement.Render(a) : CitationFit.RenderFlag(a.Lead.Fit));
                    reported.Add((a.Citation, CiteFinding(a.Lead.Fit)));
                }

                Console.WriteLine($"cite: {flagged.Count} of {ranked} citations sit closer to another decision{agreement}{reviewedNote}");
                return Done();
            }

            var (asked, verdicts) = await Judge("cite", flagged,
                a => (Audit.CitationSystemPrompt, Audit.CitationUserPrompt(a.Lead.Fit, Audit.CodeWindow(Lines(a.Citation.Path), a.Citation.Line))),
                Audit.ParseCitationVerdict,
                Audit.IsCitationReply,
                msg => new Audit.CitationVerdict(Audit.Follows.Unsure, 0, msg),
                plan => Console.Error.WriteLine($"docket audit: cite: {flagged.Count} of {ranked} citations sit closer to another decision{agreement}; asking {s.Model} about {plan.Ask.Count}{FromCache(plan)}"));
            citeAsked = asked.Count;

            for (var i = 0; i < asked.Count; i++)
            {
                if (verdicts[i].Follows != Audit.Follows.Other)
                    continue;
                citeFindings++;
                Console.WriteLine(Audit.RenderCitation(asked[i].Lead.Fit, verdicts[i]));
                reported.Add((asked[i].Citation, CiteFinding(asked[i].Lead.Fit)));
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
            var open = driftMatch.Open.ToList();
            var (pairs, verdicts) = await Judge("drift", open,
                p => (Audit.SystemPrompt, Audit.UserPrompt(p)),
                Audit.ParseVerdict,
                Audit.IsVerdictReply,
                msg => new Audit.Verdict(Audit.Agreement.Unsure, 0, msg),
                plan =>
                {
                    Console.Error.WriteLine($"docket audit: drift: asking {s.Model} about {plan.Ask.Count} of {open.Count} pair(s){FromCache(plan)}");
                    if (plan.Skipped.Count > 0)
                        Console.Error.WriteLine($"docket audit: drift: {plan.Skipped.Count} pair(s) skipped by --limit; narrow by path or --since, or pass --limit all");
                });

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

        return Done();

        int Done()
        {
            if (cache is null)
            {
                Console.Error.WriteLine("docket audit: cache: off (--no-cache)");
            }
            else
            {
                var replies = hosted ? $"; judge replies {repliesReused} reused, {repliesAsked} asked" : "";
                Console.Error.WriteLine($"docket audit: cache: embeddings {embedReused} reused, {embedComputed} computed{replies}");
                if (cache.Sweep() is > 0 and var swept)
                    Console.Error.WriteLine($"docket audit: cache: removed {swept} entr{(swept == 1 ? "y" : "ies")} unused for {AuditCache.MaxAge.Days} days");
            }

            return Finish(s, entries, reviewedText, reported, stale, reviewedCount);
        }

        string FromCache(AuditCache.AskPlan plan) => plan.Cached.Count > 0 ? $", {plan.Cached.Count} more from the cache" : "";

        // Asks the model about the items the cache cannot answer, within the budget, and keeps each readable reply.
        // Returns the items answered, in order, with their verdicts.
        async Task<(IReadOnlyList<TItem> Items, IReadOnlyList<TVerdict> Verdicts)> Judge<TItem, TVerdict>(
            string check,
            IReadOnlyList<TItem> items,
            Func<TItem, (string System, string User)> prompt,
            Func<string, TVerdict> parse,
            Func<string, bool> keep,
            Func<string, TVerdict> failed,
            Action<AuditCache.AskPlan> announce)
        {
            var prompts = items.Select(prompt).ToList();
            var keys = prompts.Select(p => AuditCache.VerdictKey(check, s.Model, p.System, p.User)).ToList();
            var cached = (cache?.ReadReplies(keys) ?? new Dictionary<string, string>()).Where(e => keep(e.Value)).ToDictionary(StringComparer.Ordinal);
            var plan = AuditCache.PlanAsks(keys, cached.ContainsKey, budget);
            budget -= plan.Ask.Count;
            repliesReused += plan.Cached.Count;
            repliesAsked += plan.Ask.Count;
            announce(plan);

            var replies = await Ask(client!, [.. plan.Ask.Select(i => prompts[i])], usage);
            var answered = new Dictionary<int, TVerdict>();
            foreach (var i in plan.Cached)
                answered[i] = parse(cached[keys[i]]);
            for (var a = 0; a < plan.Ask.Count; a++)
            {
                var (reply, error) = replies[a];
                var i = plan.Ask[a];
                answered[i] = reply is null ? failed(error!) : parse(reply);
                if (reply is not null && keep(reply))
                    cache?.WriteReply(keys[i], reply);
            }

            var order = plan.Answered;
            return ([.. order.Select(i => items[i])], [.. order.Select(i => answered[i])]);
        }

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
    /// Checks a catalogued onnx model against its pinned hashes, fetching what is missing with <c>--download-model</c>.
    /// Every model is checked before any embeds, so a missing second model fails the run before the first one's work.
    /// </summary>
    private static async Task<string?> PrepareAsync(Settings s, EmbedModels.Model model)
    {
        IReadOnlyList<EmbedModels.File> unverified;
        try
        {
            unverified = await ModelCache.UnverifiedAsync(model, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"cite: {model.Name} could not be read: {ex.Message}";
        }

        if (unverified.Count == 0)
            return null;
        if (!s.DownloadModel)
            return $"cite: {model.Name} is missing from {ModelCache.Directory(model)} or does not match its pinned hashes; pass --download-model to fetch it ({unverified.Sum(f => f.Size) / 1_000_000.0:0.0} MB from huggingface.co, {model.License} licence)";
        try
        {
            await ModelCache.DownloadAsync(model, unverified, m => Console.Error.WriteLine($"docket audit: cite: {m}"), CancellationToken.None);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or TaskCanceledException)
        {
            return $"cite: download of {model.Name} failed: {ex.Message}";
        }
    }

    /// <summary>One embedding model's texts: their cache keys in order (decisions, then citations), the vectors the cache
    /// held, and the texts it lacked, each once.</summary>
    private sealed record EmbedPlan(
        string Model,
        EmbedModels.Model? Catalogued,
        IReadOnlyList<string> Keys,
        IReadOnlyDictionary<string, float[]> Cached,
        IReadOnlyList<(string Key, string Text)> Misses,
        IReadOnlyDictionary<string, string> TextOf);

    /// <summary>Opens the embedder for one model: a prepared onnx model, or a model behind an embeddings API. Null
    /// with the reason when it cannot.</summary>
    private static (IEmbedder? Embedder, string? Failure) Open(Settings s, string name, EmbedModels.Model? model, string? key)
    {
        try
        {
            if (model is not null)
                return (OnnxEmbedder.Open(model), null);
            return (s.Embed == "openrouter" ? HttpEmbedder.OpenRouter(key!, name) : HttpEmbedder.Local(s.EmbedEndpoint, name), null);
        }
        catch (Exception ex) when (model is not null && ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or InvalidOperationException)
        {
            return (null, $"cite: {model.Name} did not load: {ex.Message}");
        }
        catch (Exception ex) when (model is null && ex is InvalidOperationException or UriFormatException)
        {
            return (null, $"cite: --embed-endpoint {s.EmbedEndpoint}: {ex.Message}");
        }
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

        var (targets, missing) = Reviews.Targets([.. reported.Select(r => ($"{r.Citation.Path}:{r.Citation.Line}", r.Finding))], s.Review ?? []);
        if (missing is not null)
            return Fail($"--review {missing}: this run reported no finding there");

        var added = targets.Select(f => new Reviews.Entry(f, s.By)).ToList();
        var pruned = s.Prune ? stale.ToHashSet(ReferenceEqualityComparer.Instance) : [];
        if (reviewedCount > 0)
            Console.Error.WriteLine($"docket audit: {reviewedCount} finding(s) already reviewed in {s.ReviewedName}");
        if (stale.Count > 0 && !s.Prune)
            Console.Error.WriteLine($"docket audit: {stale.Count} entr{(stale.Count == 1 ? "y" : "ies")} in {s.ReviewedName} no longer match{(stale.Count == 1 ? "es" : "")} a finding; --prune removes {(stale.Count == 1 ? "it" : "them")}");

        if (added.Count == 0 && pruned.Count == 0)
            return 0;

        var kept = entries.Where(e => !pruned.Contains(e)).Concat(added).ToList();
        var notes = s.Note is null ? null : added.Select(e => e.Line).Distinct().ToDictionary(l => l, _ => s.Note, StringComparer.Ordinal);
        File.WriteAllText(s.ReviewedFile, Reviews.Render(previous, kept, notes));
        Console.Error.WriteLine($"docket audit: {s.ReviewedName}: {added.Count} review(s) recorded, {pruned.Count} stale entr{(pruned.Count == 1 ? "y" : "ies")} removed");
        return 0;
    }

    /// <summary>Each prompt's reply, or why the request failed.</summary>
    private static async Task<(string? Reply, string? Error)[]> Ask(OpenRouter client, IReadOnlyList<(string System, string User)> prompts, List<Usage> usage)
    {
        var replies = new (string?, string?)[prompts.Count];
        var used = new Usage[prompts.Count];
        await Parallel.ForAsync(0, prompts.Count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (i, ct) =>
        {
            try
            {
                var (reply, u) = await client.CompleteAsync(prompts[i].System, prompts[i].User, ct);
                replies[i] = (reply, null);
                used[i] = u;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
            {
                replies[i] = (null, $"request failed: {ex.Message}");
                used[i] = new Usage(0, 0, 0);
            }
        });
        usage.AddRange(used);
        return replies;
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
