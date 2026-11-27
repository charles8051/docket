---
id: spec
type: guide
---

# DocGraph specification

## Purpose

References between docs, and from code to docs, are usually made by path and by prose. Paths break when a file moves.
Prose is ambiguous: "the payments ADR, decision 3" can mean more than one document. Nothing checks either kind.

DocGraph gives every doc and every decision a stable ID, declares the relations between them in the files themselves,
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

The relation names are `supersedes`, `implements`, `depends-on` and `related`. An unknown relation name is an error,
so a typo cannot create a relation nobody checks.

Frontmatter with neither `id` nor `type` belongs to another tool (a static-site generator, an agent skill) and counts
as none.

## IDs and types for existing files

`docgraph migrate` writes an `id` and a `type` onto each doc that has none. IDs match what people already type:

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
`guide`. A repository overrides this with `typeRules` in `.docgraph.json`.

Until a doc has frontmatter it carries the same ID provisionally, so references to it resolve before and after the
migration alike.

## Decision IDs

A heading of the form `Decision <N>` at levels 2 to 4 declares decision `<doc-id>/D<N>`, for example
`search-adr/D3`. `N` runs from 1 to 999999. The numbers already in the docs become the IDs, so no decision is
renumbered.

A decision is superseded when a line in its section starts `Superseded-by:` followed by a reference. A superseded
decision is never deleted.

## References

| Form | Resolves to |
|---|---|
| `[[search-adr]]` | a document |
| `[[search-adr/D3]]` | a decision |
| `[text](../search/adr.md#decision-3)` | a file, and a heading in it |

References and links inside code spans and fenced code blocks are not references. Absolute URLs are not checked. A
leading `/` in a link is relative to the repository root, as on GitHub.

## Diagnostics

| Code | Severity | Meaning |
|---|---|---|
| `DG001` | warning, error when frontmatter is required | A doc has no frontmatter |
| `DG002` | error | Frontmatter is not valid YAML, or a field has the wrong shape |
| `DG003` | error | An `id` or reference is not lowercase kebab-case, optionally followed by `/D<N>` |
| `DG004` | error | Two docs declare the same `id` |
| `DG005` | error | An unknown `type` or relation name |
| `DG010` | error | A `[[ref]]` names no document |
| `DG011` | error | A `[[ref/DN]]` names no decision in that document |
| `DG012` | error | A relation or `Superseded-by:` targets nothing that exists |
| `DG013` | warning | A reference or relation points at a superseded decision |
| `DG020` | error | A relative link points at a file or folder that does not exist |
| `DG021` | error | A relative link's `#anchor` matches no heading in the target |
| `DG022` | warning | A relative link climbs above the repository root, so it cannot be checked |
| `DG030` | error | Two `Decision <N>` headings in one doc share `N` |

A diagnostic's identity is `Code::Path::Subject`, where the subject is the thing it is about: the link as written, the
id, or `frontmatter`. Identities carry no line numbers.

## Configuration

`.docgraph.json` at the repository root. Every field is optional, and an unknown key is an error.

| Field | Meaning |
|---|---|
| `requireFrontmatter` | `DG001` is an error. The `--require-frontmatter` flag can turn this on, never off. |
| `baseline` | The baseline file `check` compares against, relative to the repository root |
| `frontmatterExempt` | `{ "path", "reason" }` entries. These docs need no frontmatter. They are still parsed and their links still checked. |
| `typeRules` | `{ "path", "type" }` entries, tried in order before the default type convention |

A `path` ending in `/` is a folder prefix. Anything else is an exact path.

## The baseline

The baseline lists known errors by identity, one per line, with `#` comments allowed. With a baseline, `check` passes
only when the current errors match it as a multiset. A new error fails. A fixed error still listed fails too, so the
list only shrinks and stays true. One error becoming two is a change.

A configured baseline file that does not exist is an empty baseline, so the gate fails closed rather than switching
itself off.

`docgraph baseline` rewrites the file from the current errors.

## Design

The core is a pure function from documents and the repository's file list to a graph and diagnostics: no IO, no
clock. Markdig parses markdown and YamlDotNet parses frontmatter. The shell lists files with `git ls-files` (tracked,
plus untracked files that are not ignored), reads them, calls the core, prints the result and sets the exit code.

## Not yet

- Checking decision citations in source code (`[[search-adr/D3]]` in a comment).
- Generated views: an index, backlinks and an HTML wiki built from the graph.
- Images, PDFs and other binary files as graph nodes. Today they are only checked as link targets.
- References across repositories.
