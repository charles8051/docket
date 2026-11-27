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
- **Permanence.** With `--since <rev>`, a decision that existed there may not be deleted unless it was already
  superseded, and may not be renumbered. A doc's `id` may not change. Rewording is fine: git keeps the old text, so
  decision records do not have to be append-only.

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
      - uses: charles8051/docket@v0.2.0 # or the tag's commit SHA, so a moved tag cannot change what runs
```

The action runs `docket check` from its own source at the pinned tag, so CI needs no package feed. On a pull
request it also fetches the base branch and checks decision permanence against it (input `since`, default `auto`;
`none` turns it off). A private
repository using it must be owned by the same account, and this repository's Actions access must be set to allow
repositories owned by that user.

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
  ]
}
```

`types` is optional. Without it, docket uses its default list, in which only the ADR types may hold decisions.
Declaring it replaces that list, so a repo names exactly the kinds of document it has. A path ending in `/` is a
folder prefix. Anything else is an exact path. Every exemption needs a reason. An unknown key
is an error, so a typo cannot switch a check off.

With a baseline, `check` passes only when the current errors match the file exactly. A new error fails. So does a
fixed error that is still listed: run `docket baseline` in the same change, and the file stays true. Identities carry
no line numbers, so an unrelated edit does not churn it.

## Run it locally

From a clone:

```sh
dotnet run --project src/Docket -- check --repo <path-to-repo>
```

Or install the tool from this owner's GitHub Packages feed, with a token that can read packages:

```sh
dotnet tool install --global Docket --add-source https://nuget.pkg.github.com/charles8051/index.json
```

`docket check --graph graph.json` also writes the whole graph (docs, decisions, edges and diagnostics) as JSON.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | Clean, or matches the baseline |
| `1` | Errors, a baseline mismatch, or docs `migrate` had to skip |
| `2` | Usage error, a malformed `.docket.json`, or not a git repository |

## Design

`src/Docket/Core` is a pure function from documents and the repository's file list to a graph and diagnostics: no
IO, no clock. Every rule is tested on in-memory strings. `Program.cs` and `RepoFiles.cs` are the shell: `git
ls-files`, file reads and writes, output, and the exit code.
