---
id: audit-reviews
type: feature-spec
status: accepted
relations:
  related: [spec, prose-drift-audit]
---

# Audit

## Problem

`docket check` proves that a citation resolves. It cannot tell whether the code still does what the decision says.
Someone has to read one against the other, usually an agent. `docket audit` tells that reader what is left to read and
records what they found. It judges nothing.

A recorded review has to expire on its own. A reader's judgement holds for the code and the decision they read. When
either changes, the citation must come back. Moving code or reformatting must not bring it back.

## Behavior

### Listing

A site is one citation of a live decision.

- A site no entry covers is **listed**, as `new`, `code changed`, `decision changed` or both changes.
- A covered `violates` or `unsure` site is **known**. It is shown with its verdict, note, reviewer and `rev`.
- A covered `complies` site is counted as reviewed and not shown.
- An entry that covers no site is **stale**.

Rows are grouped by decision. Paths narrow the list, `--since <rev>` narrows it to citations whose source file or
decision doc changed, and `--decision <id>` to citations of that decision. An id that names no decision exits 2.
Matching always covers every site, so narrowing never makes an entry look stale. The command needs `citations` in
`.docket.json`.

A run shows the first 50 listed sites. `--limit <n>` changes that and `--limit all` removes it. The summary counts
every listed site and says how many were not shown. Known sites are not cut.

### The reviewed file

`.docket.json` names it with `reviewed`, a path relative to the repository root. The path may not be absolute or
contain `..`, and `audit` refuses a symbolic link or junction on the way to it. A configured file that does not exist
is empty. Without the key, every site is listed and nothing can be recorded.

The file holds one entry per line. A run of `#` lines directly above an entry is its note and moves with it.

```
# Retries once; the decision says three times.
site::src/Sync/Retry.cs::sync-adr/D4 code=b21e7740c3fa decision=5c0d19ae4b72 verdict=violates rev=<commit> by=agent
```

- The identity is the citing file and the cited decision. It has no line number. Spaces, colons, backslashes and
  control characters in the path are written as `\uXXXX`.
- `code` is the first 12 hex digits of a SHA-256 of the 15 lines before the citation and the 40 after. Citations are
  removed from it, lines are trimmed and blank lines dropped.
- `decision` is the same for the decision's text, with whitespace collapsed: its heading to the next heading at the
  same or a higher level, or the next decision heading.
- `verdict` is `complies`, `violates` or `unsure`. `rev` is the commit the reviewer read. `by` is who read it.

An entry covers a site when the identity, `code` and `decision` are equal. Entries match as a multiset, so two
citations of one decision in one file need two entries.

Lines that start with `cite::` or `drift::` were written by checks docket no longer has. They are skipped, and the
next write leaves them out with their notes.

### History

A listed site whose file and decision have a stale entry carries that entry's verdict, note, reviewer and `rev`. It
shows the `git diff` hunks since `rev` inside the code window when the code changed, and inside the decision's section
when the decision changed. When `rev` is not in the repository, the row says so and shows the whole window and
section. It also shows the whole of either when git has no hunk for it, as after a rename. A site with no entry shows
hunks since `--since`, when given.

### Output

The output opens with how to work the list, from `src/Docket/WorklistInstructions.txt`, built into docket, and one
`--review` command with `<target>` in it. Each row starts with its target. A summary counts listed, known, reviewed
and stale. `--format json` writes JSON lines: `{"instructions": ..., "review": ...}`, one object per shown site with
its `target`, one per known site with `"known": true`, then `{"summary": ...}`. The exit code is 0, or 2 on a usage or environment failure.

### Recording

`--review <path:line> --verdict <v>` records an entry for each decision cited on that line. The verdict defaults to
`complies`. `<path:line>@<decision>` records one of several. `--review all` records the listed sites the same options
would show, so it never records a site past the limit or overwrites a known violation. Recording again replaces the site's entry and its note. `--note <why>` writes the reason
above each entry and `--by <name>` names the reviewer (default `human`).

Recording is refused when the tree has uncommitted changes other than the reviewed file, so `rev` names what was read.
A run with `--review` prints no list. `--prune` removes stale entries.

Entries are written sorted by path, then decision. Branches that review different, non-adjacent sites merge without a
conflict. On a conflict, keep both entries. A leftover one is stale and harmless.

## Limits

- A change outside the window, such as in a callee, does not relist a site.
- The code hash is of text, not meaning. A rename of a local variable in the window relists the site.
- A review is only as good as the reader. The note and `by` make each one checkable.

## Not in scope

- Judging.
- Inline suppression markers beside the citation.
- Reviews of `check` diagnostics. Those have the baseline.
