---
name: docket-audit
description: Audit whether code still does what the docket decisions it cites require. Use when asked to run a docket audit, check for drift between code and decisions or ADRs, review the citations a change touched, or run the weekly drift check. The agent reads each citing site against its decision and judges it; no embedder or other model is involved.
---

# Docket audit

You read code against the decisions it cites, `// [[doc-id/DN]]`, and say whether it still does what each decision
requires. docket lists the sites and records the reviews. You do the judging.

## 1. Get the worklist

Once `docket audit --worklist` exists (charles8051/docket#67), use it:

```sh
dotnet docket audit --worklist --since <rev> --format json
```

Each row is a citation whose code or decision changed since its last review, grouped by decision, with the reason it
is listed and the diff hunks inside its window.

Until then, build the list by hand from the last audited revision (a tag, a commit, or `origin/main~N`):

- `dotnet docket delta --since <rev>` lists the code in the change that cites a decision.
- For each decision doc the change edited (`git diff --name-only <rev> -- '*.md'`), find every site that cites one of
  its edited decisions: `git grep -n "\[\[<doc-id>/D<n>\]\]"`.
- `dotnet docket why <file>` names each citation's decision, its doc and whether it is superseded. A superseded
  decision is not audited: update the code to the new decision instead.

## 2. Judge each site

Work one decision at a time, so you read its text once.

1. Read the decision's whole section in its doc: the heading down to the next heading at the same or a higher level.
2. For each site that cites it, read the code under the citation at HEAD. Use the diff only to see what moved; judge
   the code as it stands.
3. Follow a caller, callee or test only when the site's behaviour depends on it. Two or three reads per site is
   usually enough. Build or run a test only when reading cannot settle it.
4. Judge only what the decision requires. Comments may be stale, so trust what the code does over what a comment says
   it does.

Give each site one verdict:

- **complies**: the code does what the decision requires.
- **violates**: name the mechanism, with the line: an inverted guard, a check that is skipped, a hash taken over the
  wrong bytes, a value the decision fixes that changed.
- **unsure**: say what evidence is missing and where it would be.

Keep two things apart. A change can break code without breaking the decision it cites: a test that now fails, a
caller that no longer compiles, a tuning value the decision never fixed. Report that as a defect, and judge the
decision on its own terms. A citation that names the wrong decision is a third thing: fix the citation.

## 3. Act on the verdicts

- **violates**: fix the code to follow the decision, or, if the decision is what should change, say so and leave the
  code. Do not edit a decision to match drifted code without the owner's say.
- **complies**: record it so the next audit skips it until the code or the decision changes. With `--worklist`:
  `dotnet docket audit <file> --worklist --review <path:line> --by <your-name> --note "<one line on why it complies>"`.
  Before #67 there is no review for a citation the embedder did not flag; list the complying sites in your report.
- **unsure**: leave it listed and put the question in your report.

## 4. Report

One table, violations first:

| Site | Decision | Verdict | Evidence |
|---|---|---|---|

Then the defects outside any decision, and the count of sites that comply.

## Scaling up

- A long worklist splits by decision group. Give each subagent its own detached worktree at HEAD, its groups, and this
  skill. Collect the tables.
- For a weekly run, audit since the previous run's revision. Recorded reviews keep each run to what changed.
