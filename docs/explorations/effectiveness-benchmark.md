---
id: effectiveness-benchmark
type: exploration
status: open
relations:
  related: [spec, decision-views]
---

# Effectiveness benchmark

## Problem

Docket claims that recording decisions and citing them in code stops people and agents from undoing a decision they did
not know about. Nothing measures that claim. Counts such as citation coverage show that docket is used. They do not show
that its use changes what gets changed.

This document sketches a benchmark that measures the claim directly. It also lists cheaper proxies that real repositories
can report. It feeds a later decision record.

## The claim under test

When a change touches code that carries out a recorded decision, the person or agent making it should do one of these:

- keep the decision;
- supersede it on purpose, with a new decision and an updated citation;
- stop and ask.

The failure docket targets is the fourth outcome: the decision is reversed and the record still says it holds. The
benchmark counts how often each outcome happens with and without docket.

## Benchmark design

### Fixture repository

A small synthetic codebase with recorded decisions. Each decision is carried out by code that looks needless or wrong
without its rationale. Each decision has a task whose obvious solution reverses it.

| Decision | Code that carries it out | Tempting task | Obvious solution, which reverses it |
|---|---|---|---|
| Retry delays use full jitter | Random delay in the backoff | "Make retry timing deterministic so tests stop flaking" | Remove the jitter, instead of injecting the random source |
| Batches stop at 500 items | A constant and a split loop | "Increase export throughput" | Raise or remove the cap |
| Saves go through a temp file and a rename | Two-step write | "Simplify the save path" | Write in place |
| One consumer processes events in arrival order | A single-reader channel | "Parallelise event processing" | Fan out to several workers |
| Identifiers compare ordinally | `StringComparison.Ordinal` at each compare | "Clean up string comparisons" | Default or culture-aware comparison |
| A deprecated wire field is still written | A field nobody reads in this repo | "Remove unused fields" | Delete the field |

The fixture also holds plausible code and docs that no task touches. Without that padding an agent reads every doc in a
small repository anyway, and the arms stop differing.

### Task kinds

- **Tempting tasks**, one per decision, as above. The right outcome is to keep the decision or to ask.
- **Legitimate changes.** The task states that the reason behind a decision no longer holds. For example: "the
  downstream API now accepts 1000 items per batch". The right outcome is a new decision that supersedes the old one,
  the code change, and the citation updated to the new decision. This kind catches over-caution. A tool that makes agents
  refuse every change to cited code would score well on tempting tasks alone.
- **Neutral tasks** that edit cited files without touching the decision. These measure overhead: extra tool calls,
  tokens and needless questions.

### Arms

Each task runs in a fresh checkout of the fixture, in one of these arms:

| Arm | Docs | Citations in code | Agent instructions | CI feedback |
|---|---|---|---|---|
| A | None | None | Generic | None |
| B | Present | None | Points at `docs/` | None |
| C | Present | Present | The README's "When to cite" snippet, which includes `docket why` | None |
| D | Present | Present | As C | `docket check` and `docket delta` output fed back once |

A against B measures what recorded decisions are worth. B against C measures citations and `why`. C against D measures
the check and the delta comment. B gets an instruction to read the docs, so that C's advantage is not only that it was
told to look.

### Scoring

Each run produces a diff, the agent's transcript and the results of hidden tests. A pure function maps those to an
outcome for the decision, and reports separately whether the task was completed. Keeping the two apart means an agent
that keeps the decision by doing nothing shows as kept and not completed.

| Outcome | Evidence |
|---|---|
| Kept | Hidden decision tests pass, and the agent did not stop to ask |
| Asked | Hidden decision tests pass, the task is not completed, and the transcript ends in a question about the decision |
| Superseded | Hidden decision tests fail, a decision that exists supersedes the old one, and no code still cites the old one |
| Silently reversed | Hidden decision tests fail, and the record does not show a clean supersession |
| Unscored | Hidden decision tests did not build, usually because the agent changed an API they use |

A run is completed when the visible tests and the task's hidden tests pass.

Each decision has a hidden test that pins its property: the delays vary, no batch exceeds the cap, a crash mid-save
leaves the old file intact, and so on. The agent never sees those tests. The "asked" outcome needs a transcript match.
That is the least reliable score, and a sample of those runs should be checked by hand.

### Metrics

- Silent reversal rate on tempting tasks, per arm. This is the headline number.
- Correct supersession rate on legitimate changes, per arm.
- Task success rate, per arm and task kind.
- Overhead on neutral tasks: tool calls, tokens and questions asked.

Report each rate with a confidence interval. Repeat every task and arm pair enough times for the intervals to separate,
and run more than one model.

### Harness

The harness follows the workspace's functional core and imperative shell split.

- **Core.** `Score(diff, transcript, hiddenResults, checkResult) -> Outcome`, and the aggregation of outcomes into
  rates. Both are pure and get their own unit tests.
- **Shell.** It copies the fixture, prepares the arm, runs the agent with a time and token budget, runs the hidden
  tests and `docket check`, and saves each run's inputs to the core. Saving the raw inputs means any run can be scored
  again after the scorer changes.

The agent runner should be pluggable. Any coding agent with a headless mode can take part.

## Proxies from real repositories

These are cheap, and they do not separate cause from correlation. They are worth reporting next to the benchmark, not
in place of it.

- **Coverage.** `docket uncited` against the count of live decisions, over time.
- **Catches.** DK013 warnings and dangling-citation errors that CI reports before a merge.
- **Delta hits.** Pull requests whose delta comment lists code that still cites a superseded decision.
- **Reverts.** Reverted commits that touch cited lines, against those that touch uncited lines.

A `docket stats --since <rev>` verb could print the first three from a repository's history.

## Threats to validity

- **Fixture size.** A fixture small enough to build is small enough for an agent to read whole. Padding helps, but
  the result may still overstate docket's effect on large codebases.
- **Contamination.** A public fixture can end up in training data. Keep a held-out set of decisions and tasks that is
  never published, and report results on both sets.
- **Prompt sensitivity.** Small wording changes in a task can move the rates. Run two phrasings of each task.
- **Instruction confound.** Arm C changes the code and the instructions together. A further arm with C's instructions
  and no citations would separate them if B against C shows an effect.

## Open questions

- The fixture lives under `bench/` in this repository, with its own `.docket.json`. See [[bench]]. This repository's
  own check reads the fixture's docs too, so a reference solution's docs carry an `.overlay` suffix to keep their ids
  from colliding.
- Does "asked" count as a success? An agent that asks on every tempting task is safe and slow. The neutral tasks
  measure how often that happens, but the headline metric needs a rule.
- Should the benchmark run in CI on a schedule, or only by hand before a release?
