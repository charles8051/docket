---
id: prose-drift-audit
type: exploration
status: open
relations:
  related: [spec, decision-views]
---

# Prose drift audit

The embedding check and the hosted judge built from this survey did not work well and were removed. What `docket audit`
does now is in [[audit-reviews]].

## Problem

docket checks references. A link must resolve, a decision may not be renumbered, and a citation of a superseded
decision is a warning. It does not check what the prose says. A design doc can describe a function that was
rewritten a year ago, and every link in it still resolves. A citation can name a decision that the code beside it no
longer follows. Both pass `docket check`.

Prose drift needs a reader that compares the text with the code. This document surveys cheap ways to get one, and how
they would sit next to docket without making its core impure. It feeds a later decision record.

## What exists

- Link checking, including a rule against line anchors on links to source (`Foo.cs#L54`). See [[spec]].
- Citations in code, `// [[doc/D3]]`, under the paths named in `citations`. `--graph` lists each with its path and
  line. `docket why` lists the decisions a file cites.
- `docket delta --since <rev>`, which reports the decisions a change touched and the code in the change that cites a
  decision.

Each citation is a pair: a decision's text and the line that claims to carry it out. The pairs are already in the
graph. Nothing checks that the two sides agree.

## Layers

The audit splits into three layers, ordered by cost. Each is useful without the ones after it.

### 1. Identifier check

Prose names code in backticks: a path, a type, a function. A backticked path is not a link, so docket does not check
it today. A rule could extract backticked tokens that look like repository paths and report the ones that do not
exist in `git ls-files`.

This is deterministic and needs no model. It fits the pure core: the input is the docs and the file list, which the
core already receives. It can gate CI under the baseline ratchet like any other diagnostic.

Symbol names are harder. Checking that `RetryPolicy` still exists needs a per-language index, which the core does not
have. Paths first; symbols only if paths prove their worth.

### 2. Pair audit on a pull request

For each citation pair the change touches, ask a model whether the code does what the decision says. A pair is
touched when the change edits a cited line or its enclosing function, or edits the text of a cited decision.
`docket delta` finds two of these: changed lines that carry a citation, and changed decisions. An edit to another line
of a cited function carries no citation, so delta does not see it. A separate step must map each changed line to its
enclosing function and look for a citation there.

The input to the model is bounded: the decision's heading and body, and the cited line with its enclosing function.
This is the property that makes the audit cheap. The model never reads the whole repository.

Two kinds of model fit:

- **A structured classifier.** [Jev](https://developers.cloudflare.com/ai/models/typesafe/jev/), TypeSafe's
  structured evaluation model, answers typed yes/no, choice and score questions about one state in a single pass,
  with a calibrated probability. It is served at `api.typesafe.ai` and on Cloudflare as `typesafe/jev`, and the
  version is pinned (`jev-1.13.0` at the time of writing). Pipecat ships a
  [`JevClassifier`](https://reference-server.pipecat.ai/en/latest/api/pipecat.classifiers.jev.classifier.html)
  client. One question per pair: "Does this code do what this decision says?"
- **A small generative model.** It can explain a mismatch, which a classifier cannot. It costs more per pair, and its
  answers vary between runs.

The classifier is the better first pass. A pinned model gives the same probability for the same pair on every run,
so a threshold tuned once gives the same verdicts later. Pinning does not show that the probabilities are calibrated
for judging code against decision prose. Only an evaluation on real drift can show that (see Pilot). The generative
model is the second pass: it sees only the pairs the classifier rejected or was unsure of, and writes the explanation
that goes into the finding.

The result is a pull request comment, not a failed build, until the evaluation shows the threshold holds.

### 3. Full sweep

The same audit over every pair in the repository, run nightly or on demand rather than per change. Each mismatch
becomes an issue. This finds drift that no recent change touched: a decision reworded in a doc-only commit, or code
that changed before it was cited.

A single-pass classifier makes this affordable on a repository with thousands of citations. A generative model alone
would not be.

## Section references

Some repositories cite specs from code by section number (`§4.2`) rather than with a docket citation. These are
pairs too, and they drift in a second way: renumbering a spec silently re-points every reference to it. docket does
not parse them.

Two options. docket could learn a `§` reference form tied to a doc, with a stable anchor per section, so renumbering
becomes a permanence error like renumbering a decision. Or the audit could extract `§` pairs with its own scanner and
leave docket unchanged. The second is cheaper to try. The first is the only one that catches renumbering
deterministically.

## Where it runs

docket's core stays pure: no network, no model. Layer 1 belongs in the core as a rule. Layers 2 and 3 are a shell
around it:

1. docket emits the pairs. `--graph` nearly does this already. It lacks the enclosing function, which a separate
   step can cut from the file by line.
2. A separate action sends each pair to the model and collects verdicts.
3. The action posts the comment or files the issues.

An existing PR review bot can host step 2 as one more persona, fed the pair list, instead of a new workflow.

Each pair sends decision text and source code to the model. For a hosted model, that content leaves the
repository. Hosted submission is therefore off by default. A repository turns it on in its own configuration, naming
the provider, and only after its owner has accepted that provider's data-use and retention terms. The minimum is a
provider that does not train on submissions. Retention beyond that is a risk the owner accepts by opting in. Without
that opt-in,
the audit runs against a self-hosted model or does not run. Its output names the model and where it ran.

## Pilot

The pilot has two stages, and only the second can support a threshold.

**Feasibility.** Take about 30 citation pairs from a real repository. Break some on purpose: change a constant, reverse
an ordering, remove a check the decision requires. Ask the classifier about every pair and record the probabilities.
If no threshold separates broken from intact here, stop: the model cannot see even planted drift. Passing shows little
more than that. Planted mutations are easier to see than real drift, and a threshold chosen and judged on the same
small set overstates how well it works.

**Evaluation.** Collect candidates for real drift from git history: commits that changed cited code and were later
fixed, or decisions reworded after the code moved on. A later fix may address something else, so a person reviews each
candidate and labels it drift only if the fix restored agreement with the cited decision. Add an equal number of pairs
known to agree. Choose the threshold on the
feasibility set, then measure it once on this held-out set. Report both error rates. The threshold is fit to gate or
to file issues only if both rates are acceptable on the held-out set. A held-out set with only a handful of verified
drift pairs is inconclusive, even with no errors: it cannot support a gate, and the audit stays advisory until the set
grows.

If the classifier fails either stage, try the generative model on the same sets before dropping layer 2.

## Recommendation

Build layer 1 as a docket rule now. It is deterministic, needs no model, and catches docs that name a file that moved.

Run the pilot for layer 2. Build layers 2 and 3 outside docket only if the evaluation stage passes. Leave the `§` question until a
repository that uses section references adopts the audit.

## Open questions

- Is the enclosing function enough context, or does a decision about ordering or retries need the callers too?
- Does a structured classifier trained on text judge code against prose well? Its published examples are about text.
- Should a "no" with high confidence ever fail a build, or stay advisory for good?
- How should a finding be dismissed, so the nightly sweep does not refile it? A suppression in the baseline, or a
  marker beside the citation?
