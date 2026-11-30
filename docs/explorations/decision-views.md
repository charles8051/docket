---
id: decision-views
type: exploration
status: open
relations:
  related: [spec]
issues: [26]
---

# Decision views

## Problem

Code is now written faster than the people who own it can absorb. The decisions behind it still get recorded in ADRs
and specs, and docket keeps the references between those docs intact. A reader cannot get from that record to an
understanding of the code without opening docs one by one and following links by hand.

The cost compounds. Code that nobody can explain is hard to change safely. Each change made without the reasoning in
view adds more code whose reasoning is unrecorded. This document surveys how docket could turn its graph into views a
person reads, and how the graph could reach into code. It feeds a later decision record.

## What exists

- Docs and decisions with stable IDs, and the relations `supersedes`, `implements`, `depends-on` and `related` between
  docs. See [[spec]].
- `Superseded-by:` lines, which give each decision a successor chain.
- `check --since <rev>`, which compares decisions with a base revision and reports deletions, renumbering and id moves.
- `check --graph graph.json`, which writes the whole graph as JSON. Nothing reads it yet.
- `status:` and `issues:` in frontmatter. Both are carried but not interpreted.

Nothing connects a decision to code. Links in code are ignored, and the spec lists decision citations in source code and
generated views under "Not yet".

## Linking code to decisions

The views below need to know which code follows which decision. Four ways to record that:

| Option | Where it lives | Granularity | How it drifts |
|---|---|---|---|
| Frontmatter-style header in each code file | Top of the file | Whole file | Silently. A file holds code for many decisions, and splits and merges leave the header behind |
| Sidecar map (`decisions.yml`: path glob to decision ids) | One central file | Folder or glob | Silently. Nobody editing the code sees the map |
| Citation comment at the symbol (`// [[payments-adr/D3]]`) | Next to the code it governs | Symbol or block | Visibly. The citation moves, is copied or is deleted with the code |
| Language attribute (`[Decision("payments-adr/D3")]`) | On the symbol | Symbol | Visibly, but per language, and it adds a runtime dependency |

### Recommendation

Use citation comments. They are the only option whose drift is visible in the diff that causes it, and they work in any
language that has comments. [docket#26](https://github.com/charles8051/docket/issues/26) tracks the check itself.

Citations record intent. They do not prove that the code does what the decision says. Every view below should say
"cites", never "implements".

## Views

A view is a pure function of the graph, plus inputs the shell supplies: a diff, or git history. Each one is judged by the
question it answers and the moment a person asks it.

### Whole-graph diagram

One diagram of every doc and decision. Past a few dozen nodes it is unreadable, and it answers no specific question.
It is useful only for a small repository or as a starting point to navigate from. It is not recommended as a primary
view.

### Why this code

`docket why <path>` lists the decisions a file cites. For each one it shows the doc, the title, the status, and the
successor if it was superseded. This answers "why is this like this?" while someone is reading code. It needs the
citation check.

Output is text, so an editor extension or an agent can use it as well as a person.

### Decision delta on a pull request

A summary for one change:

- decisions added, superseded or retired;
- code in the change that cites a decision;
- code in the change that cites a superseded decision;
- docs whose `implements` target changed.

This answers "what changed in our reasoning?" Review is the one point where every change gets read by someone, so it
gives the most signal for the least reading. `--since` already computes the decision side. The code side needs
citations and the list of changed files.

The output would be Markdown that a workflow posts as a pull-request comment. Docket itself would not call the GitHub
API.

### Doc pages

One generated page per doc: its decisions, each decision's supersession chain, the docs that relate to it, and the files
that cite each decision. This answers "what governs this area?" when someone joins a codebase or picks up an area they
have not touched. The spec already lists generated views and backlinks under "Not yet".

The output could be Markdown or static HTML. Markdown renders on GitHub without hosting.

### Supersession timeline

For one decision, the chain of decisions it replaced and the one that replaced it, with the commit that introduced
each. This answers "how did we get here?" It is a small part of a doc page and probably not a separate view.

### Changes without rationale

Files with high churn over a window and no citations. That is code which changes often and has no recorded reasoning,
which is where cognitive debt builds fastest. It needs git history from the shell, so the core receives a churn count
per path as input.

A decision with no citing code is the reverse case. Many decisions never get a citation because they shape process or
structure rather than a symbol, so a missing citation is a weak signal and should be opt-in, perhaps limited to docs
whose `status` is `accepted`.

## Recommendation

In order:

1. Citations in code ([docket#26](https://github.com/charles8051/docket/issues/26)). Every code-side view depends on them.
2. `docket why` and the pull-request decision delta. Both are small, both answer a question asked every day, and the
   delta reuses `--since`.
3. Doc pages and the changes-without-rationale report. These are larger and less certain. A trial on one real repository
   should decide whether people read them.

Do not build a whole-graph diagram as a primary view.

## Open questions

- How a citation names a symbol in the views. A line number drifts, which is why `DK023` exists. The enclosing symbol
  needs a parser per language. The citation's own line, shown as a snippet, may be enough.
- Whether the decision delta belongs in `check` (a `--report` flag) or in a separate verb.
- Whether `status:` should become an enumerated field, since the views would interpret it.
- Whether doc pages are committed to the repository or built in CI and published elsewhere. Committed pages show up in
  every diff. Published pages need hosting.
- What churn window and threshold make the changes-without-rationale report useful rather than noisy.
