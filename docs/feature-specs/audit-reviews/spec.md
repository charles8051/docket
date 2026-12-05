---
id: audit-reviews
type: feature-spec
status: proposed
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

Today nothing records that a person has read a finding. Every run reports the same findings again, so real new ones
are lost among known ones, and a hosted run asks the model the same questions again.

A recorded review has to expire on its own. A reviewer's judgement holds for the code and the decisions they read.
When the code around the citation changes, or either decision is rewritten, the judgement no longer applies and the
finding must come back. Moving code, renaming a file or reformatting must not bring it back.

The [prose drift audit](../../explorations/prose-drift-audit.md) left this open: "How should a finding be dismissed,
so the nightly sweep does not refile it?" This spec answers it with a file beside the baseline, not a marker in code.

## Behavior

### The reviewed file

`.docket.json` gains a `reviewed` key: the path of the reviewed file, relative to the repository root. Without the
key, `audit` behaves as it does today. A configured file that does not exist is empty.

The file holds one entry per line, with `#` comments allowed, in the same layout as the baseline. A run of `#` lines
directly above an entry is the reviewer's note for that entry and moves with it.

```
# This method only totals the invoice; D2 is the decision it carries out.
cite::src/Billing/Invoice.cs::billing-adr/D2::billing-adr/D1::code=3f9a0c71d2e4 cited=81c2b6e09a17 other=07de5f3a8c90 by=human
drift::src/Sync/Retry.cs::sync-adr/D4::code=b21e7740c3fa decision=5c0d19ae4b72 by=model:~openai/gpt-luna-latest verdict=agrees
```

An entry has two parts.

- **The identity** names what was reviewed: the check, the citing file, the cited decision, and for `cite` the
  sibling decision it lost to. It has no line number, so moving code does not change it.
- **The fingerprints** record what the reviewer read. Each is the first 12 hex digits of a SHA-256.
  - `code` hashes the window the check reads: for `cite`, the 3 lines before and 30 after the citation with citation
    markers removed; for `drift`, the 15 before and 40 after. Lines are trimmed and blank lines dropped before
    hashing, so reindenting or adding blank lines does not change it.
  - `cited`, `other` and `decision` hash the decision text the check sends: its heading to the next heading at the same
    or a higher level, or the next decision heading, with whitespace collapsed.
- **`by`** says who reviewed it: `human`, or `model:<id>` with the model's `verdict`.

### Matching

Matching is a pure function in the core. It takes the current findings with their fingerprints and the parsed file,
and returns three sets.

- **Reviewed:** a finding whose identity and fingerprints all equal an entry's. Identities compare as a multiset,
  like the baseline, so two citations of the same decision in one file need two entries.
- **New:** a finding with no matching entry. This includes a finding whose identity is listed but whose code or
  decision text has changed since.
- **Stale:** an entry that no finding matches. The citation was fixed, removed, now cites the sibling as well, or its
  fingerprints changed.

A human entry silences its finding. A model entry does not silence anything by itself. It stands in for the model's
answer: a hosted run uses the stored verdict instead of asking again, and reports the finding as that verdict
directs. A model entry made by one model is not used when a run asks a different model.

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

- `docket audit` reports new findings as today, and ends with a count of reviewed findings and stale entries. It
  never writes the file.
- `docket audit --review <path:line>...` records the findings at those citations as human reviews, keeping existing
  comments. Use it after reading a finding and deciding it stands as written.
- `docket audit --review all` records every current finding. It is the bulk "mark as read" for a first run on a
  large repository. A reviewer then deletes the entries for findings they want to see again.
- With `--hosted`, every model answer is written as a model entry, so the next hosted run asks only about new
  findings.
- `--prune` removes stale entries. Without it they are counted and left in place, as with the baseline: two branches
  that each fix one copy of a finding must not leave a merge that reports a change nobody made.

The exit code does not change. `audit` stays advisory and exits 0 whatever it finds.

## Limits

- An edit anywhere in the hashed window expires the review, including an edit that does not touch the cited
  behavior. A smaller window would expire less often and catch less. The window is the one the check already reads,
  so the review covers exactly what the reviewer was shown.
- The code hash is of text, not meaning. A rename of a local variable in the window brings the finding back.
- A model entry is only as good as the model. Recording it saves cost and repeats its errors; it never turns a model
  answer into a human review.

## Not in scope

- Inline suppression markers beside the citation. They put tool state into code, and a stale marker is not reported.
- Reviews of `check` diagnostics. Those already have the baseline.
