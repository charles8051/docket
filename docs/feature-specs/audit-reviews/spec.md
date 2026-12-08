---
id: audit-reviews
type: feature-spec
status: accepted
relations:
  related: [spec, prose-drift-audit]
---

# Reviewed audit findings

## Problem

`docket audit` is advisory, and most of what it reports is not a defect. The `cite` check flags a citation when its
code embeds closer to a sibling decision than to the cited one. The embedder judges topic, not intent, so many flags
are citations a reader would keep. A hosted judge removes some of them, but costs money on every run and is itself
wrong some of the time. The `drift` check has the same shape: a pair the model calls `drifted` or `unsure` may have
been read and found fine.

Today nothing records that a finding was read. Every run reports the same findings again, so real new ones are lost
among known ones, and a hosted run asks the model the same questions again.

The reader is usually the agent that ran the audit. It can read the whole repository, not only the window a hosted
judge is shown, so it resolves a finding better and at no extra cost: it fixes the citation, or records the finding
as reviewed with its reason. The reviewed file is the record of those decisions, for a person to check.

A recorded review has to expire on its own. A reviewer's judgement holds for the code and the decisions they read.
When the code around the citation changes, or either decision is rewritten, the judgement no longer applies and the
finding must come back. Moving code, renaming a file or reformatting must not bring it back.

The [prose drift audit](../../explorations/prose-drift-audit.md) left this open: "How should a finding be dismissed,
so the nightly sweep does not refile it?" This spec answers it with a file beside the baseline, not a marker in code.

## Behavior

### The reviewed file

`.docket.json` gains a `reviewed` key: the path of the reviewed file, relative to the repository root. Without the
key, `audit` behaves as it does today. A configured file that does not exist is empty. The path may not be absolute
or contain `..`, and `audit` refuses to use it when the file or a directory on the way to it is a symbolic link or
junction: `audit` writes this file, and it must write only inside the repository.

The file holds one entry per line, with `#` comments allowed, in the same layout as the baseline. A run of `#` lines
directly above an entry is the reviewer's note for that entry and moves with it.

```
# This method only totals the invoice; D2 is the decision it carries out.
cite::src/Billing/Invoice.cs::billing-adr/D2::billing-adr/D1 code=3f9a0c71d2e4 decision=81c2b6e09a17 other=07de5f3a8c90 by=agent
drift::src/Sync/Retry.cs::sync-adr/D4 code=b21e7740c3fa decision=5c0d19ae4b72 by=human
```

An entry has two parts.

- **The identity** names what was reviewed: the check, the citing file, the cited decision, and for `cite` the
  sibling decision it lost to. It has no line number, so moving code does not change it. Spaces, colons, backslashes
  and control characters in the path are written as `\uXXXX`, so the identity is one token.
- **The fingerprints** record what the reviewer read. Each is the first 12 hex digits of a SHA-256.
  - `code` hashes the window the check reads: for `cite`, the 3 lines before and 30 after the citation; for `drift`,
    the 15 before and 40 after. The citations the scanner finds in that window are removed, and any other `[[...]]`
    text is hashed as code. Lines are trimmed and blank lines dropped before hashing, so reindenting or adding blank
    lines does not change it.
  - `decision` and, for `cite`, `other` hash the decision text the check reads: its heading to the next heading at
    the same or a higher level, or the next decision heading, with whitespace collapsed.
- **`by`** says who reviewed it, as `--by` gave it. It does not affect matching.

### Matching

Matching is a pure function in the core. It takes the current findings with their fingerprints and the parsed file,
and returns three sets.

- **Reviewed:** a finding whose identity and fingerprints all equal an entry's. Identities compare as a multiset,
  like the baseline, so two citations of the same decision in one file need two entries.
- **New:** a finding with no matching entry. This includes a finding whose identity is listed but whose code or
  decision text has changed since.
- **Stale:** an entry that no finding matches. The citation was fixed, removed, now cites the sibling as well, or its
  fingerprints changed.

A reviewed finding is not reported, and a hosted run does not ask the model about it.

An entry is in scope when its check ran and its file was among the selected citations. Entries outside a run's scope,
such as `drift` entries in a run without `--hosted`, or entries for files a path argument left out, are neither
matched nor stale.

### How each change plays out

| Change | Result |
|---|---|
| Code moves within the file, or blank lines and indentation change | Same identity and fingerprints: still reviewed |
| A line in the hashed window is edited | `code` differs: the finding is new again, and the old entry is stale |
| The cited or sibling decision's text is edited | Its hash differs: new again |
| The citing file is renamed | The identity differs: new again. A rename keeps the code, but the reviewer judged it in its old place |
| A decision is renumbered | The identity differs: new again. `check` reports the move as `DK041` |
| A decision is superseded | Superseded citations are not audited, so the entry is stale. `check` warns with `DK013` |
| The citation now names the sibling too | The sibling is not ranked against a decision cited in the same snippet, so the finding is gone and the entry is stale |
| The embedder or `--cite-margin` changes | No effect on matching. A finding that is no longer flagged leaves its entry stale |

### Commands

- `docket audit` reports open findings as today. Each summary line adds how many more were already reviewed, and the
  run says how many entries no longer match. It writes the file only when asked.
- `docket audit --review <path:line>` records the findings this run reported at that citation as reviewed. It is
  repeatable. `--note <why>` writes the reason above each new entry, and `--by <name>` names the reviewer (default
  `human`). An agent passes its own name, so a person can tell its reviews from theirs. A target where the run reported
  nothing fails the run, and nothing is written.
- `--review all` records every finding the run reported: the bulk "mark as read" for a first run on a large
  repository. A reviewer then deletes the entries for findings they want to see again.
- `--prune` removes stale entries. Without it they are counted and left in place, as with the baseline: two branches
  that each fix one copy of a finding must not leave a merge that reports a change nobody made.
- `--review` and `--prune` without `reviewed` in `.docket.json` exit 2.

With a hosted judge, `--review` records the findings the run printed: `cite` answers of `other`, and `drift` pairs not
called `agrees`.

An agent resolving a run's findings reads each flag's code and both decisions. It fixes a citation that names the
wrong decision. For one that is right, it runs `docket audit <file> --review <path:line> --by <agent> --note "<why>"`;
the path argument keeps that run to the one file.

The exit code does not change. `audit` stays advisory and exits 0 whatever it finds.

## Worklist

The `cite` and `drift` records cover only what a run reported. Drift is found by reading code against its decision,
and `docket audit --worklist` tells the reader what is left to read. It runs no model and judges nothing.

### Listing

A site is one citation of a live decision. Its entry has the check kind `site`:

```
# Retries once; the decision says three times.
site::src/Sync/Retry.cs::sync-adr/D4 code=b21e7740c3fa decision=5c0d19ae4b72 verdict=violates rev=<commit> by=agent
```

`code` and `decision` are hashed as for `drift`, over 15 lines before and 40 after. `verdict` is `complies`,
`violates` or `unsure`. `rev` is the commit the reviewer read. `rev` and `verdict` do not affect matching.

- A site no entry covers is **listed**, as `new`, `code changed`, `decision changed` or both changes.
- A covered `violates` or `unsure` site is **known**. It is shown with its verdict, note, reviewer and `rev`.
- A covered `complies` site is counted as reviewed and not shown.
- An entry that covers no site is **stale**.

Rows are grouped by decision. Paths narrow the list, and `--since <rev>` narrows it to citations whose source file or
decision doc changed. Matching always covers every site, so narrowing never makes an entry look stale.

### History

A listed site whose file and decision have a stale entry carries that entry's verdict, note, reviewer and `rev`. It
shows the `git diff` hunks since `rev` inside the code window when the code changed, and inside the decision's section
when the decision changed. When `rev` is not in the repository, the row says so and shows the whole window and
section. It also shows the whole of either when git has no hunk for it, as after a rename. A site with no entry shows
hunks since `--since`, when given.

### Output

The output opens with how to work the list, from `src/Docket/WorklistInstructions.txt`, built into docket. Each row
prints its own `--review` command. A summary counts listed, known, reviewed and stale. `--format json` writes JSON
lines: `{"instructions": ...}`, one object per listed site, one per known site with `"known": true`, then
`{"summary": ...}`. The exit code is 0.

### Recording

`--worklist --review <path:line> --verdict <v>` records a site entry for each decision cited on that line. The verdict
defaults to `complies`. `<path:line>@<decision>` records one of several. `--review all` records the listed sites only,
so it never overwrites a known violation. Recording again replaces the site's entry and its note.

Recording is refused when the tree has uncommitted changes other than the reviewed file, so `rev` names what was read.
A run with `--review` prints no list.

Entries are written sorted by check kind, path, then decision. Branches that review different, non-adjacent sites
merge without a conflict. On a conflict, keep both entries. A leftover one is stale and harmless.

A change outside the window, such as in a callee, does not relist a site.

## Limits

- An edit anywhere in the hashed window expires the review, including an edit that does not touch the cited
  behavior. A smaller window would expire less often and catch less. The window is the one the check already reads,
  so the review covers exactly what the reviewer was shown.
- The code hash is of text, not meaning. A rename of a local variable in the window brings the finding back.
- An agent's review is only as good as the agent. The note and `by` make each one checkable; nothing else verifies
  them.
- The hosted judge's answers are not recorded. A hosted run asks again about every finding nobody has reviewed.

## Not in scope

- Inline suppression markers beside the citation. They put tool state into code, and a stale marker is not reported.
- Reviews of `check` diagnostics. Those already have the baseline.
