---
id: spec
type: guide
---

# Docket specification

## Purpose

References between docs, and from code to docs, are usually made by path and by prose. Paths break when a file moves.
Prose is ambiguous: "the payments ADR, decision 3" can mean more than one document. Nothing checks either kind.

Docket gives every doc and every decision a stable ID, declares the relations between them in the files themselves,
and checks that every reference resolves. The files stay the source of truth. The graph is generated from them and can
be deleted and rebuilt.

## Document frontmatter

```yaml
---
id: payments-adr          # required. Lowercase kebab-case. Unique in the repo. Never changes, even on a move.
type: feature-adr         # required. See the type table.
status: accepted          # optional. Free text.
relations:                # optional. Each value is a list of IDs, or of decision IDs.
  supersedes: [adr-0019]
  implements: [payments]
  depends-on: [adr-0006]
  related: [billing]
issues: [620, 2307]       # optional. Issue numbers in this repo.
---
```

| `type` | Used for |
|---|---|
| `adr` | A cross-cutting decision record under `docs/adr/` |
| `feature-spec`, `feature-adr` | `docs/feature-specs/<slug>/spec.md` and `adr.md` |
| `service-spec`, `service-adr` | The same under `docs/service-specs/` |
| `exploration` | A pre-decision survey under `docs/explorations/` |
| `runbook` | Operator procedure |
| `guide` | Any other prose doc |
| `index` | `INDEX.md` and similar maps |
| `template` | `docs/templates/` |

These are the default types. A repo can declare its own instead (see Configuration). Of the defaults, only `adr`,
`feature-adr` and `service-adr` may hold decisions.

The relation names are `supersedes`, `implements`, `depends-on` and `related`. An unknown relation name is an error,
so a typo cannot create a relation nobody checks.

Frontmatter with neither `id` nor `type` belongs to another tool (a static-site generator, an agent skill) and counts
as none.

## IDs and types for existing files

`docket migrate` writes an `id` and a `type` onto each doc that has none. IDs match what people already type:

| File | ID |
|---|---|
| `docs/adr/0022-release-pipeline.md` | `adr-0022` |
| `docs/adr/order-lifecycle.md` (not yet numbered) | `order-lifecycle` |
| `docs/feature-specs/search/spec.md` | `search` |
| `docs/feature-specs/search/adr.md` | `search-adr` |
| `docs/feature-specs/search/notes.md` | `search-notes` |
| `deploy/README.md`, `docs/INDEX.md` | `deploy-readme`, `docs-index` (a README or INDEX takes its folder name) |
| Any other file | its path stem, kebab-cased |

When two files derive the same ID, the one whose type ranks higher keeps it: `adr`, then specs, then feature and
service ADRs, then runbooks and indexes, then guides, then explorations. The other takes its type as a suffix, so
`docs/explorations/rate-limiting.md` beside `docs/feature-specs/rate-limiting/spec.md` is
`rate-limiting-exploration`. The whole path, kebab-cased, is the last resort.

The `type` follows the folder: `docs/adr/` is `adr`; `spec.md` and `adr.md` in a feature or service folder are
`feature-spec`, `feature-adr`, `service-spec` and `service-adr`; `docs/explorations/` is `exploration`;
`docs/templates/` is `template`; `INDEX.md` is `index`; `deploy/` and `scripts/` are `runbook`. Everything else is
`guide`. A repository overrides this with `typeRules` in `.docket.json`.

Until a doc has frontmatter it carries the same ID provisionally, so references to it resolve before and after the
migration alike.

## Decision IDs

A heading of the form `Decision <N>` at levels 2 to 4 declares decision `<doc-id>/D<N>`, for example
`search-adr/D3`. `N` runs from 0 to 999999, in ASCII digits with no leading zero. The numbers already in the docs become the IDs, so no decision is
renumbered.

The number ends the heading or is followed by a separator: `—`, `–`, `-`, `:`, `.`, `,` or `(`. A heading such as
`Decision 23 is a layering inversion` is about a decision and declares none.

No other shape declares a decision. Two that read like one are reported as `DK033`:

- a numbered heading (`### 1. Title`, `### 1 — Title`) whose enclosing heading is `Decision` or `Decisions`;
- a section number in front of a decision number (`### §1 — Decision 17: Title`), under any heading.

Bullets and numbered lists are never decisions, and are not reported.

A decision is superseded when a line in its section starts `Superseded-by:` followed by a reference. The section runs
to the next heading at the same or a higher level, or to the next decision heading at any level. Lines in code blocks
do not count. A live decision
is never deleted. Once a decision is superseded on the base revision, a later change may delete it (see Decision
permanence).

Supersession is whole. docket has no way to mark part of a decision superseded, and every citation of a superseded
decision is a `DK013` warning. When a new decision changes only part of an old one, write a new decision that restates
the old one with the change folded in, and supersede the old one by it. Then check each citation and point it at the
new decision. A citation of the old decision may rest on the part that changed, so the warning stands until someone
checks it.

## References

| Form | Resolves to |
|---|---|
| `[[search-adr]]` | a document |
| `[[search-adr/D3]]` | a decision |
| `[text](../search/adr.md#decision-3)` | a file, and a heading in it |

A line anchor on a relative link to source (`Foo.cs#L54`) is an error (`DK023`). It never breaks, it drifts: when
lines above it change it still opens and points at different code, and nothing can detect that. Name the symbol in the
link text instead, which survives edits. Evidence that is meant to be frozen at a point in time, such as a review or an
incident write-up, uses a commit permalink (`https://github.com/<owner>/<repo>/blob/<sha>/Foo.cs#L54`), which is an
absolute URL and is not checked.

### Citations in code

A source file can cite the decision it follows with a reference in a comment:

```csharp
// Retries back off exponentially. [[payments-adr/D3]]
```

Only files under the paths in `citations` (see Configuration) are read, and never `.md` files, which are docs. A
citation is a `[[ref]]` after the first comment marker on its line (`//`, `/*`, `#`, `--`, `<!--`), or on a line that
starts with `*`, as inside a block comment. A marker inside a string quoted with `"`, `'` or a backtick does not
count. Text in brackets that is not shaped like a reference is ignored, and so is a file that contains a NUL byte.

The scanner reads one line at a time and knows no language's grammar. A string that spans lines, or text that only
looks like a comment, can still produce a false citation. Keep such files out of `citations`.

A citation is checked as a reference in prose is: `DK010` or `DK011` when it resolves to nothing, and `DK013` when it
names a superseded decision. The diagnostic is reported on the source file.

A decision number written after a citation without brackets, as in `[[payments-adr/D3]] + 7` or `[[payments-adr/D3]],
4 and 5`, is `DK014`, a warning, when the cited doc has a decision with that number. No tool can follow such a number:
`why`, `uncited` and permanence see only the bracketed citation. A number counts when it follows the citation's closing
brackets, joined by `,`, `+`, `&`, `/` or `and`, optionally written `D7`, is at most six digits (a decision number
is 0 to 999999, see `DK032`), and ends at the end of the comment, at a
comment closer (`*/`, `-->`), at one of `, ; . : ) ] } ! ?`, or at another joiner. A `.` or `:` followed by a digit continues the
number, so `+ 2.5` is not a decision. A citation that ends its line with only a joiner after it continues on the next
comment line. `and 2 others`, a date, and a number already cited in brackets on the same line are not reported. The
subject is the decision the number names. `--graph` lists every citation that
resolves, with its path and line. A citation records which decision the code means to follow. It does not show that
the code does so.

`docket why <path>...` prints each citation in the named files, or in every file under a named folder: the decision's
title, its doc and the doc's `status`, and for a superseded decision the live end of its `Superseded-by:` chain. It
reads the named files whether or not `citations` covers them, and exits 0 unless a path is outside the repository or
holds no source file.

In `--graph` output each doc and decision has `citedBy`: the citations that name it exactly. A citation of a doc is
not a citation of its decisions. `docket uncited` lists the live decisions with no citation, live meaning not
superseded and in a doc whose type may hold decisions. Each `--status` limits it to docs whose `status` matches,
ignoring case. It exits 0, or 2 when `citations` is not set, since then nothing could be cited. An uncited decision
is not a diagnostic: many decisions shape process or structure, and nothing in code names them.

References and links inside code spans and fenced code blocks are not references. Absolute URLs are not checked. A
leading `/` in a link is relative to the repository root, as on GitHub.

## Diagnostics

| Code | Severity | Meaning |
|---|---|---|
| `DK001` | warning, error when frontmatter is required | A doc has no frontmatter |
| `DK002` | error | Frontmatter is not valid YAML, or a field has the wrong shape |
| `DK003` | error | An `id` or reference is not lowercase kebab-case, optionally followed by `/D<N>` |
| `DK004` | error | Two docs declare the same `id` |
| `DK005` | error | An unknown `type` or relation name |
| `DK010` | error | A `[[ref]]` names no document |
| `DK011` | error | A `[[ref/DN]]` names no decision in that document |
| `DK012` | error | A relation or `Superseded-by:` targets nothing that exists |
| `DK013` | warning | A reference or relation points at a superseded decision |
| `DK014` | warning | A number written after a citation in code names a decision of the cited doc but is not a citation |
| `DK020` | error | A relative link points at a file or folder that does not exist |
| `DK021` | error | A relative link's `#anchor` matches no heading in the target |
| `DK022` | warning | A relative link climbs above the repository root, so it cannot be checked |
| `DK023` | error | A relative link to a non-markdown file pins a line (`#L54`, `#L54-L60`) |
| `DK024` | warning | A fenced code block never closes, so it runs to the end of the file and hides every heading after it |
| `DK030` | error | Two `Decision <N>` headings in one doc share `N` |
| `DK031` | error | A doc declares decisions, but its type does not hold decisions. Reported once per doc |
| `DK032` | warning | A heading reads `Decision <N>`, but `N` is not 0 to 999999 in ASCII digits, so it is not a decision |
| `DK033` | warning | A heading is numbered like a decision but does not start `Decision <N>`, so it is not a decision (see Decision IDs) |
| `DK040` | error, with `--since` | A decision on the base revision, not superseded there, is gone |
| `DK041` | error, with `--since` | A decision's title now sits under a different number: it was renumbered |
| `DK042` | error, with `--since` | A doc at the same path declares a different `id` than on the base revision |
| `DK043` | warning, with `--since` | A doc's id on the base revision now belongs to a different doc, so references to it moved there |

A diagnostic's identity is `Code::Path::Subject`, where the subject is the thing it is about: the link as written, the
id, or `frontmatter`. Identities carry no line numbers.

## Decision permanence

A decision id is permanent. With `--since <rev>`, `check` compares the decisions at that revision with the decisions
now:

- **Deleting** a decision is an error (`DK040`) unless it was already superseded at the base revision. To retire one,
  mark it `Superseded-by:` and merge that. It can be deleted in a later change. Deleting a whole doc counts as deleting
  each of its live decisions.
- **A decision in a doc whose type may not hold decisions** (`DK031` at the base revision) is not permanent. Moving it
  into a decision record, or rewording a heading that only reads like a decision, is how `DK031` is fixed, so neither
  is `DK040` or `DK041`. The base is judged with the current `.docket.json`, so a change that sets a type's
  `decisions` to false releases that type's decisions in the same change; review such an edit as a deletion.
- **Renumbering** is an error (`DK041`). A decision is matched across revisions by its title, the heading text after
  `Decision <N>`, folded for case and spacing. A decision whose title now sits under another number was renumbered,
  unless that number already held the title at the base revision. A superseded decision and its successor may share
  a title, and rewording the successor later is not a renumbering.
- **Changing a doc's declared `id`** is an error (`DK042`), reported once. Its decisions are compared under the new id,
  so the same change is not reported again per decision. Giving a provisional doc its first declared id is not a
  change.
- **An id passing to another doc** is a warning (`DK043`). A doc without frontmatter holds its id provisionally, and a
  new doc that ranks higher can take it, which moves every reference without an error. Declaring the id in the
  older doc's frontmatter keeps it there.
- **Rewording** a decision, its title or its body, is allowed. Git keeps the old text, so decisions do not have to be
  append-only. Adding decisions and moving docs are allowed too.

A bare `## Decision 3` heading has no title to match by, so only its absence is checked.

The base revision is read from git (`git ls-tree` and `git cat-file`), not from the working tree. The action passes the
merge commit's first parent on a pull request or merge queue, and the previous tip (`github.event.before`) on a push.
The base branch's current tip would be wrong: it moves, and a re-run would read decisions added since as deleted.

## Decision delta

`docket delta --since <rev>` compares the graph at that revision with the graph now, as `check --since` does, and
prints a Markdown report with these sections, each left out when empty:

- **Added**: decisions whose id is new.
- **Superseded**: decisions live at the base that now have `Superseded-by:`, each with every citation in the
  repository that still names it.
- **Removed**: decisions at the base whose id is gone.
- **Retitled**: decisions whose title changed, compared as `DK041` compares them, folded for case and spacing.
- **Relations**: docs that gained or lost a relation in frontmatter.
- **Code in this change that cites a superseded decision**, and **code in this change that cites a decision**: the
  citations in source files that are new or whose text differs from the base, with line endings compared as git
  stores them. Only files under `citations` are read.

Paths and ids are code spans and titles are escaped, since a pull-request comment does not resolve relative links. A
report starts with the line `<!-- docket:delta -->`. With nothing to report, stdout is empty. The exit code is 0, or 2
when `--since` is missing or names no commit. The report judges nothing: errors are `check`'s job.

## Prose drift audit

`docket audit` is experimental. It audits each citation of a live decision with two checks. A citation of a whole
doc, of nothing, or of a superseded decision is not audited.

- **`drift`** pairs the citation with the decision's text (its heading to the next heading at the same or a higher
  level, or the next decision heading) and the 15 lines before and 40 after the citing line. The model answers
  agrees, drifted or unsure, with a confidence and a sentence of explanation.
- **`cite`** finds citations that name the wrong decision. An embedding model embeds every live decision in the
  cited docs and the 3 lines before and 30 after each citation, with the citation markers removed. For each citation,
  the cited decision is ranked against the other live decisions in its doc by cosine similarity. A decision cited
  inside the same snippet is not ranked against it. A citation is flagged when another decision beats the cited one
  by more than `--cite-margin`. Each catalogued model has its own default: 0.015 for `embeddinggemma-2`, 0.025 for `gte-modernbert`, 0.05 for
  `coderankembed` and for models behind an embeddings API. Without `--hosted`, every flagged citation is reported, closest
  sibling first by margin, as `CLOSER (+margin) cited -> sibling "title"`. With `--hosted`, the model is shown the
  code and both decisions and asked which one the code carries out: cited, other, both or neither. Only an answer of
  `other` is reported, as `CITE` with the cited decision and the one that backs the statement. The embedder judges topic,
  not agreement, so it cannot find drift, and drifted code still ranks its own decision first.

`--check drift` and `--check cite` choose the checks. By default `cite` runs, and `drift` too with `--hosted`.
`--embed` picks the embedder: `onnx` (the default), `local` or `openrouter`. `--embed-model` picks the model.

`--embed-model` also takes several models, comma-separated, such as `--embed-model coderankembed,gte-modernbert`.
Each embeds every decision and citation in turn, with its own prefixes, and flags citations at its own catalogued
margin. A citation's votes are the number of models that flag it. Models that rank alike still flag mostly different
citations, and a citation several flag is far more often wrong, or worth citing as both, than one only a single model
flags. With several models:

- Every model is named before any embeds. A catalogued model that is missing or fails its hashes stops the run before
  the first one embeds. A name given twice counts once.
- `--min-agree <n>` reports only the citations at least `n` models flag (default 1). It exits 2 when `n` is more than
  the models named. With `--hosted`, only those citations are put to the model, so `--min-agree 2` spends the budget
  on the citations most likely wrong.
- Citations come most votes first. Among equal votes, the greater mean strength comes first, where a flag's strength
  is its margin divided by its model's cite margin. Then the lead's greater margin. Ties keep
  the order the citations were found in.
- The lead is the first model, in the order named, that flags the citation. Its closer sibling is the one reported,
  put to the hosted model, and recorded by `--review`. Changing the order of the models can change the lead, and with
  it the sibling a reviewed entry names.
- Each citation is reported as `CLOSER votes of models (model +margin, ...) cited -> sibling "title"`, with a line
  for each flagging model whose closer sibling differs from the lead's. The summary line adds how many citations each
  number of models flags.
- `--cite-margin` sets one margin for one model, and exits 2 with several. With `--embed openrouter` the token
  estimate is multiplied by the number of models.

One model reports exactly what it did before: the same citations, in the same order, in the same format.

- **`onnx`** runs a catalogued model inside docket with ONNX Runtime. The default is `coderankembed`,
  nomic-ai's CodeRankEmbed (MIT): an int8 export of 139 MB, or `coderankembed-fp32` at 548 MB. `gte-modernbert`,
  Alibaba-NLP's gte-modernbert-base (Apache-2.0), is also catalogued: an int8 export of 150 MB, or
  `gte-modernbert-fp32` at 596 MB. `embeddinggemma-2` is the text model of Google's EmbeddingGemma 2 (Apache-2.0),
  exported by onnx-community: fp16 at 542 MB, `embeddinggemma-2-int8` at 314 MB, or `embeddinggemma-2-fp32` at
  1.08 GB. Its vision and audio encoders are separate files that docket does not fetch. The int8 export runs on the
  CPU only, so the plain name is fp16. A model ships a BERT `vocab.txt`, or a `tokenizer.json` holding byte-level BPE
  of the GPT-2 kind or BPE converted from SentencePiece, as Gemma's is; docket reads these and refuses a
  `tokenizer.json` of any other shape. A graph whose `com.microsoft.RotaryEmbedding` nodes leave out `num_heads` and
  pass a position offset of zero, as Gemma's export does, is rewritten before it opens: each node gets its head count
  and explicit positions, which TensorRT-RTX needs to import it, and the vectors do not change. The rewritten graph
  is written beside the export as `model.rotary.onnx`. Each
  catalog entry pins a repository revision and the SHA-256 of every file. The model lives in the per-user cache
  (`%LOCALAPPDATA%\docket\models` on Windows, `$XDG_CACHE_HOME/docket/models` or `~/.cache/docket/models`
  elsewhere; `DOCKET_MODEL_CACHE` overrides both). Every run hashes the cached files before loading them. A file
  that is missing or does not match is fetched only with `--download-model`; without it the run exits 2 and names
  the size and source. A downloaded file whose hash differs is deleted and the run exits 2. The session asks ONNX Runtime
  to prefer a GPU, and ONNX Runtime picks among the execution providers the shipped package carries. On Windows,
  docket also registers the GPU providers Windows ML has installed on the machine: NVIDIA's TensorRT-RTX, found by
  its package family. `--install-gpu` asks Windows ML to install every GPU provider it certifies for the machine,
  through `docket-winml`, a helper that ships beside docket in the tool package. Windows installs a missing one
  machine-wide; NVIDIA's takes about 270 MB. docket cannot reference Windows ML itself, because a dotnet tool cannot
  target the Windows-only framework it needs. The single-file release builds do not carry the helper. With one registered, the
  default model is `coderankembed-fp32`, because TensorRT-RTX cannot run the int8 export's quantized operators. The
  output names the providers ONNX Runtime could choose from, since it does not report its pick. A session that cannot open under that policy opens on
  the CPU, and the output says so. Nothing embedded leaves the machine. CodeRankEmbed ranks less sharply than codestral-embed, so more of
  the model budget goes to citations that are right. gte-modernbert's flags at its margin are about as often right as
  CodeRankEmbed's at 0.05, but the two flag different citations. A citation both flag is far more often wrong than one
  only a single model flags.
- **`local`** is an OpenAI-compatible server on this machine at `--embed-endpoint` (default
  `http://localhost:1234/v1`, a loopback address only).
- **`openrouter`** embeds through OpenRouter (default `mistralai/codestral-embed-2505`).

Each model gets the input prefixes it was trained with. gte-modernbert takes none. EmbeddingGemma 2 takes
`task: code retrieval | query: ` on the decision and `title: none | text: ` on the code. CodeRankEmbed takes its query prefix on the decision and none
on the code. Nomic's text embedders take `search_document:` on the decision and `search_query:` on the code.

By default nothing leaves the machine: `cite` embeds in-process and no model is asked. Hosted submission is opt-in
per run with `--hosted openrouter`; `drift` and `--embed openrouter` exit 2 without it. The key comes from
`OPENROUTER_API_KEY`, and requests ask for providers that do not train on submissions. Model requests share one cap,
spent on `cite` first: by default 25, and the output reports how many were skipped. `--limit <n>` changes the cap and
`--limit all` removes it. `--limit` does not cap embedding: every selected citation is embedded, or read from the
cache. With
`--embed openrouter` the run estimates the tokens to embed (four characters to a token), counting only the texts the
cache lacks, before sending anything, and
exits 2 when the estimate is over `--embed-limit` (default 1000000; `all` removes it). Paths and `--since` shrink the
selection. Paths narrow the audit to those files, and
`--since <rev>` to citations whose source file or decision doc changed. The output ends with the requests sent, the
tokens used and the cost OpenRouter reported, when a hosted model was used. The exit code is 0 whatever the
verdicts, or 2 when `citations` is not set, the key is missing, a hosted check ran without `--hosted`, the embedding
estimate is over
`--embed-limit`, the onnx model is missing or fails its hash, or the embedder fails.
See [[prose-drift-audit]] for the design.

A finding someone has read and kept can be recorded as reviewed, so later runs do not report it. `reviewed` in
`.docket.json` names the file. `--review <path:line>` (or `all`) records the findings the run reported at that citation,
with `--note` as the reason and `--by` as the reviewer. Each entry names the finding without a line number and hashes
the code window and the decision text the check read, so it stops matching when either changes. `--prune` removes
entries that no longer match. See [[audit-reviews]].

### The audit cache

A run keeps what it computed, so a later run does work only for citations whose inputs changed.

- **Embeddings.** Each vector is stored under a SHA-256 of an embedding version, where the embedder runs (`onnx`,
  `openrouter`, or the local endpoint), the model's name, its catalogued revision for an onnx model, and the exact text
  embedded, prefix included. The version changes when docket changes how it turns text into a vector. Each vector is stored with its length and a
  checksum, so a truncated or altered entry is a miss on every run. A cached vector with a value that is not finite is
  a miss. So is one of another length than the vectors the embedder produces in
  this run, or, when every text is cached, than most of the model's cached vectors. A run
  embeds only the texts the cache lacks, each once. A model whose every text is cached is neither
  hash-checked nor loaded. The `--embed-limit` estimate counts only the texts to embed.
- **Judge replies.** For `cite` and `drift`, each reply is stored under a SHA-256 of the check, the hosted model's id, a
  prompt version, and the system and user prompts. The user prompt holds the code window and the text of each decision
  it names, with the path and line, so a change to any of them asks again. A cached reply is read as a fresh one would
  be. It costs nothing and does not count against `--limit`. Only a reply that holds the JSON object asked for, with a
  known answer and a confidence, is kept, and only such a reply is read back. A failed request or any other reply is
  asked again next run.
- **Same findings.** A run with a warm cache reports what a run without one reports, as long as the embedder and judge
  answer the same input the same way. Under a `--limit` that skips questions, a warm run answers at least the questions a
  cold run answers.
- **Where.** `audit-cache` in docket's per-user cache directory, beside `models` (`%LOCALAPPDATA%\docket` on Windows,
  `$XDG_CACHE_HOME/docket` or `~/.cache/docket` elsewhere). `DOCKET_AUDIT_CACHE` overrides it. Nothing is written to
  the repository. One file per entry, written to a staging file and renamed into place, so concurrent runs share the
  cache. Before the first read or write, docket makes the cache root private: owner-only on Unix, whatever
  the umask, with each directory and file under it created owner-only too; on Windows, an ACL that grants only the
  current user and inherits nothing, which the entries inherit. This holds for a `DOCKET_AUDIT_CACHE` root as well.
  A root that cannot be made private turns the cache off for the run, with a warning.
- **Eviction.** A hit records its use at most once a day. At most once a day, a run deletes the entries unused for 30
  days. Since every key hashes its inputs, a changed input never reuses an entry; an unused entry only waits to age out.
- **Bypass.** `--no-cache` neither reads nor writes the cache.
- **Output.** The run's stderr ends with how many embeddings were reused and computed, and with `--hosted`, how many
  judge replies were reused and asked. Its stdout does not mention the cache.
- **Failures.** An entry that cannot be read is a miss. An entry that cannot be written is dropped, with one warning.

## Stability

Consumers pin a release, so an upgrade should not turn a green repository red:

- **A new rule ships as a warning.** It becomes an error only in a later minor release, which says so in its release
  notes, so each repository can fix or baseline the findings before taking it.
- **The schema is frozen.** The frontmatter fields, the relation names, `issues`, `.docket.json`'s keys, the default
  types and `typeRules`, the ID convention and its collision ranking, and the diagnostic codes do not change. A new
  field or key needs a consumer that needs it, and is added, never renamed.
- **A diagnostic's identity does not change**, so a baseline written by one release is read the same by the next.

## Configuration

`.docket.json` at the repository root. Every field is optional, and an unknown key is an error.

| Field | Meaning |
|---|---|
| `requireFrontmatter` | `DK001` is an error. The `--require-frontmatter` flag can turn this on, never off. |
| `baseline` | The baseline file `check` compares against, relative to the repository root |
| `frontmatterExempt` | `{ "path", "reason" }` entries. These docs need no frontmatter. They are still parsed and their links still checked. |
| `typeRules` | `{ "path", "type" }` entries, tried in order before the default type convention. Each type must be one the repo has |
| `types` | The repo's document types, as `{ "name": { "decisions": true } }`. Declaring them replaces the default list. `decisions` defaults to `false` |
| `citations` | Paths whose source files are read for citations of decisions (see Citations in code). Without it, none are |
| `reviewed` | The file of reviewed audit findings, relative to the repository root (see Prose drift audit) |

A `path` ending in `/` is a folder prefix. Anything else is an exact path.

## Document types

docket bakes in no taxonomy. It has one concept, a type's capability to hold decisions, and a default list of types
for repos that declare none. A repo with RFCs and postmortems declares exactly those:

```json
"types": {
  "rfc": { "decisions": true },
  "postmortem": {},
  "guide": {}
}
```

A doc whose `type` is not declared is `DK005`. A doc that declares decisions in a type without the capability is
`DK031`. Its decisions still get ids, so references to them keep resolving while it is fixed. Decisions are
permanent, so this keeps them in the documents meant to hold them, and leaves living documents such as specs free to
be rewritten.

## The baseline

The baseline lists known errors by identity, one per line, with `#` comments allowed. Errors compare as a multiset,
so one error becoming two is a new error.

`check` fails only on an error that is not known. With `--since <rev>`, the known errors are, per identity, the higher
of that revision's count and the baseline's. A change inherits its base's errors, so a red main does not fail
unrelated pull requests, and it can still record an error it means to add. Without `--since`, the known errors are
the baseline's.

A listed error that is gone is reported and never fails the check. Two branches that each fix one copy of a repeated
error merge cleanly to a baseline with one copy too many. Failing on that would turn main red for a change nobody
made. The cost is slack: a fixed error could come back unnoticed while its stale entry stays, so the check prints
how many entries are gone.

A configured baseline file that does not exist is an empty baseline, so the gate fails closed rather than switching
itself off.

`docket baseline` rewrites the file from the current errors. It takes `--require-frontmatter` as `check` does, so it can
write the baseline a check with that flag expects. A run of `#` lines directly above an entry explains that entry: it
stays with the entry while the error remains and goes with it when the error is fixed. Comments before the first
entry, set off from it by a blank line, describe the file and stay at the top. Any other comment is dropped.

In an identity, each control character in the path or the subject, and any whitespace at the end of the subject, is
written as `\uXXXX`, so every identity can be written to the file and read back. An identity that needs no escape is
unchanged.

## Design

The core is a pure function from documents and the repository's file list to a graph and diagnostics: no IO, no
clock. Markdig parses markdown and YamlDotNet parses frontmatter. The shell lists files with `git ls-files` (tracked,
plus untracked files that are not ignored), reads the markdown and the cited source files, calls the core, prints the
result and sets the exit code.

## Not yet

- Generated views: an index, backlinks and an HTML wiki built from the graph.
- Images, PDFs and other binary files as graph nodes. Today they are only checked as link targets.
- References across repositories.
