# Docket

Stable IDs for markdown documents and the decisions inside them, a linter that checks every reference, and a CI
ratchet that fails on new breakage without making you fix the old breakage first.

The files stay the source of truth. The graph is generated from them on every run.

## What it checks

- **Links.** Every relative link and image points at a file or folder that exists, and every `#anchor` matches a
  heading in the target (GitHub's slug rule, including `-1` for a repeated heading). A line anchor on a link to source
  (`Foo.cs#L54`) is an error, because it drifts: name the symbol, or use a commit permalink. Links in code are ignored.
- **IDs.** Each doc declares an `id` and a `type` in frontmatter. IDs are lowercase kebab-case and unique.
- **Decisions.** A `## Decision 3` heading in doc `payments-adr` declares the decision `payments-adr/D3`.
  `Superseded-by: [[payments-adr/D7]]` under it marks it superseded.
- **References.** `[[payments-adr]]` and `[[payments-adr/D3]]` in prose must resolve. So must typed relations in
  frontmatter. Citing a superseded decision is a warning.
- **Citations in code.** With `citations` set in `.docket.json`, a `// [[payments-adr/D3]]` comment in source must
  resolve too, and citing a superseded decision is a warning. `--graph` lists every citation, so you can see which
  code cites which decision. A citation records intent. It does not prove the code does what the decision says. A
  decision number written after a citation without brackets, as in `[[payments-adr/D3]] + 7`, is a warning: write
  `[[payments-adr/D7]]` so the citation can be followed.
- **Permanence.** With `--since <rev>`, a decision that existed there may not be deleted unless it was already
  superseded, and may not be renumbered. A doc's `id` may not change. Rewording is fine: git keeps the old text, so
  decision records do not have to be append-only. A decision in a doc whose type may not hold decisions (`DK031`) is
  exempt, so it can be moved into a decision record.

```yaml
---
id: payments-adr
type: feature-adr
relations:
  supersedes: [adr-0004]
  implements: [payments]
issues: [120, 141]
---
```

The full schema, the ID and type conventions, and every diagnostic code are in [`docs/spec.md`](docs/spec.md).

## Use it in CI

```yaml
jobs:
  docs:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v6
      - uses: charles8051/docket@v0.12.0 # or the tag's commit SHA
```

The action downloads the release build for the pinned version: a tag, or the commit a release tag points at. It needs
no .NET on the runner and no package feed. Releases are immutable, so a published build cannot change after the
fact. Before running a build, the action verifies its build-provenance attestation, which needs `attestations: read`
when the job sets `permissions`. A ref that is not a release, a platform with no build, or a build that cannot be
verified falls back to building the action's source. It compares
with the revision the change lands on: the merge commit's first parent on a pull request, the previous tip on a push.
Only errors that revision does not have fail, so a red main does not fail unrelated pull requests, and decision ids
are checked for permanence against it (input `since`, default `auto`; `none` checks against the baseline alone).

## Adopt it in a repository

```sh
docket migrate            # print the id and type each doc would get
docket migrate --write    # write them
docket baseline           # record today's errors, so CI fails only on new ones
```

Then add `.docket.json` at the repository root:

```json
{
  "requireFrontmatter": true,
  "baseline": ".docket-baseline.txt",
  "frontmatterExempt": [
    { "path": "README.md", "reason": "The landing page." },
    { "path": "vendor/", "reason": "Third-party files." }
  ],
  "types": {
    "adr": { "decisions": true },
    "runbook": {},
    "guide": {}
  },
  "typeRules": [
    { "path": "handbook/", "type": "runbook" }
  ],
  "citations": ["src/", "tests/"]
}
```

`types` is optional. Without it, docket uses its default list, in which only the ADR types may hold decisions.
Declaring it replaces that list, so a repo names exactly the kinds of document it has. A path ending in `/` is a
folder prefix. Anything else is an exact path. Every exemption needs a reason. An unknown key
is an error, so a typo cannot switch a check off.

`check` fails only on an error that is not known. With `--since`, the known errors are that revision's, plus any
the baseline lists, so a change can record an error it means to add. Without it, they are the baseline's. A listed
error that is gone is reported but never fails, so a stale or mismerged baseline cannot turn a branch red; run
`docket baseline` to drop it. Identities carry no line numbers, so an unrelated edit does not churn the file.

A check prints only the errors that are new, and counts the known ones; `--verbose` prints those too. Under GitHub
Actions each new error is also an `::error` annotation, so it shows on the file in the pull request.

## When to cite

A comment says why the code is the way it is. The code already says what it does. A citation is a comment whose why
lives in a decision.

- **Cite where the code carries out a decision a reader might undo.** A retry limit, an ordering, a format, a check
  that looks redundant, or a feature that is left out on purpose. Put the citation on the line that does it.
- **Cite the decision, not the document.** Write `[[payments-adr/D3]]`, not `[[payments-adr]]`. A decision can be
  superseded, and docket warns on code that still cites the old one. A document-level citation cannot go stale in
  that way.
- **Do not cite on every class or function.** A citation nobody needs is noise, and it hides the ones that matter.
  Code with no decision behind it needs no citation.
- **A superseded citation is work.** Change the code to follow the new decision, then cite that decision.
  Re-pointing the citation alone makes it claim something the code does not do.

To give the same guidance to coding agents, add this to the repository's `AGENTS.md` or `CLAUDE.md`:

```markdown
Comments explain why, not what. When code carries out a documented decision that a reader might
reverse, cite it on that line, as `// [[<doc-id>/D<n>]]`. Cite decisions, not whole documents, and
do not add citations to code that has no decision behind it. Before changing cited code, run
`docket why <file>`. If a cited decision is superseded, update the code to the new decision before
re-citing it.
```

## Run it locally

Docket is the dotnet tool `Docket` on nuget.org. Install it as a local tool, so the version is recorded in the
repository and everyone runs the same one:

```sh
dotnet new tool-manifest          # once per repository
dotnet tool install Docket --version 0.12.0
dotnet docket check
```

The manifest is `dotnet-tools.json` at the repository root on the .NET 10 SDK, and `.config/dotnet-tools.json` on
older SDKs. The dotnet CLI finds either. Anyone else runs `dotnet tool restore` first. Keep the manifest's version
equal to the action's pin. Then `dotnet docket baseline` writes the baseline CI expects, and a newer local build
cannot write one CI rejects.

`docket check --graph graph.json` also writes the whole graph (docs, decisions, edges and diagnostics) as JSON.

`docket why src/Payments/` lists the decisions the files in a folder (or one file) cite, and for a superseded one, the
decision that replaced it. Run it from the repository root, or pass `--repo`:

```text
src/Payments/Retry.cs:12: payments-adr/D1 "Decision 1: Retry twice" (docs/payments/adr.md, accepted)
    superseded; now payments-adr/D3 "Decision 3: Jittered backoff"
```

`docket delta --since <rev>` prints, as Markdown, what a change did to the repository's reasoning: decisions added,
superseded, removed or retitled, relations changed, and the code in the change that cites a decision. A superseded
decision lists the code that still cites it, anywhere in the repository. When there is nothing to report it prints
nothing to stdout and exits 0. The report's first line is `<!-- docket:delta -->`, so a workflow can find the comment
it posted before and update it in place:

```yaml
  delta:
    if: github.event_name == 'pull_request'
    runs-on: ubuntu-latest
    permissions:
      contents: read
      pull-requests: write
    steps:
      - uses: actions/checkout@v6
        with:
          fetch-depth: 2
      - run: dotnet tool restore
      - run: dotnet docket delta --since HEAD^1 > delta.md
      - env:
          GH_TOKEN: ${{ github.token }}
          COMMENTS: repos/${{ github.repository }}/issues/${{ github.event.number }}/comments
        run: |
          id="$(gh api "$COMMENTS" --paginate \
            --jq '.[] | select(.user.login == "github-actions[bot]" and (.body | startswith("<!-- docket:delta -->"))) | .id' \
            | head -n 1)"
          if [ ! -s delta.md ]; then
            [ -z "$id" ] && exit 0
            printf '<!-- docket:delta -->\nNo decision changes.\n' > delta.md
          fi
          if [ -n "$id" ]; then
            gh api -X PATCH "repos/${{ github.repository }}/issues/comments/$id" -F body=@delta.md
          else
            gh api "$COMMENTS" -F body=@delta.md
          fi
```

On a pull request the checkout is the merge commit, so `HEAD^1` is the commit the change lands on. A pull request
whose report becomes empty keeps its comment, rewritten to say so.

`docket uncited` lists the live decisions that no code cites, and `--status accepted` narrows it to docs with that
`status`. Many decisions shape process rather than code, so an uncited decision is not an error. It needs `citations`
in `.docket.json`. In `--graph` output, each doc and decision lists the citations that name it under `citedBy`.

`docket audit` looks for citations that name the wrong decision. It runs embedding models in-process to rank each
cited decision against the others in its doc, and lists the citations whose code sits closer to another decision.
Nothing leaves the machine. It suits a nightly job better than a check on every pull request.

`--effort` sets how many models rank the citations:

| Effort | Models | Download on CPU | Download on GPU |
|---|---|---|---|
| `standard` (default) | EmbeddingGemma 2 | 346 MB | 1.12 GB |
| `extra` | adds gte-modernbert | 500 MB | 1.72 GB |
| `max` | adds CodeRankEmbed | 639 MB | 2.26 GB |

The first run needs `--download-model` to fetch the models into the per-user cache. On Windows with NVIDIA's
TensorRT-RTX provider installed through Windows ML, each model runs on the GPU with its fp32 export. `--install-gpu`
has Windows ML install that provider, machine-wide, on a machine that supports it. With `extra` or `max`, the
citations more models flag are listed first, with each model's margin. A citation several models flag is far more
often wrong than one only a single model flags. `--min-agree 2` lists only those.

Most flags are citations a reader would keep. Whoever runs the audit, usually an agent, reads each finding's code and
both decisions, fixes the wrong citations and records the rest: with `reviewed` set in `.docket.json`,
`docket audit <file> --review <path:line> --by <name> --note "<why>"` writes an entry that hides that finding until
its code or either decision changes. `--review all` marks every current finding as read, and `--prune` drops entries
that no longer match.

The ranking cannot tell whether code still does what its decision says. `docket audit --worklist` runs no model. It
lists every citation of a live decision that nobody has read since its code or decision last changed, with
instructions for whoever reads them. Each row prints its own `--review` command, which records `--verdict complies`,
`violates` or `unsure` in the reviewed file, from a clean tree. A citation that changed after a review shows the
earlier verdict and the diff since. `--since <rev>` and paths narrow the list, and `--format json` emits JSON lines.

A run keeps each embedding in the per-user cache, keyed by a hash of everything that shapes it. A later run embeds
only the citations whose code, decisions or model changed. Entries unused for 30 days are removed. `--no-cache`
bypasses the cache, and `DOCKET_AUDIT_CACHE` moves it.

`--hosted openrouter`, which asked a hosted model to judge the findings and ran the `drift` check, is deprecated and
will be removed, along with `--model`, `--limit`, `--check` and `--drift-only`.

From a clone of this repository, `dotnet run --project src/Docket -- check --repo <path-to-repo>` runs the source.

## Use it without CI

Install the local tool as above, adopt it, and run the check from a git hook. In `.git/hooks/pre-commit`:

```sh
#!/bin/sh
exec dotnet docket check --errors-only
```

Without `--since`, the hook fails only on errors the baseline does not list, so the decision-permanence rules do not
apply. To check them before pushing, run `dotnet docket check --since origin/main`.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | No errors that are not known |
| `1` | New errors, or docs `migrate` had to skip |
| `2` | Usage error, a malformed `.docket.json`, or not a git repository |

## Design

`src/Docket/Core` is a pure function from documents and the repository's file list to a graph and diagnostics: no
IO, no clock. Every rule is tested on in-memory strings. `Program.cs` and `RepoFiles.cs` are the shell: `git
ls-files`, file reads and writes, output, and the exit code.
