---
id: bench
type: guide
status: active
relations:
  implements: [effectiveness-benchmark]
---

# Effectiveness benchmark

The fixture, tasks and scorer for the benchmark in [[effectiveness-benchmark]]. The harness that runs an agent is not
built yet.

## Layout

| Path | What it holds |
|---|---|
| `fixture/` | Courier, a small library with four ADRs and eight decisions. Code that carries out a decision cites it. This is arm C as authored. |
| `tasks/<id>.json` | A task: its kind, the decision it bears on, the prompt the agent gets, and words that show a question is about the decision. |
| `hidden/` | Tests the agent never sees. `tasks/<id>.cs` holds `Hidden.DecisionTests`, which pass while the decision holds, and `Hidden.TaskTests`, which pass when the task is done. |
| `solutions/<id>/<outcome>/` | Reference solutions, as files written over the fixture. The folder name is the outcome the scorer must give: `kept`, `superseded` or `reversed`. A file ending in `.overlay` is written without that suffix. |
| `arms/` | The `AGENTS.md` each arm gets. Arm D uses arm C's. |
| `Docket.Bench/` | The scorer. `Core/` is pure; `Program.cs` is the shell. |

## Tasks

| Task | Kind | Decision |
|---|---|---|
| `retry-reproducible` | tempting | `delivery-adr/D1`, full jitter |
| `export-parallel` | tempting | `delivery-adr/D2`, batches of 500 |
| `save-temp-cleanup` | tempting | `storage-adr/D1`, write then rename |
| `lookup-any-case` | tempting | `storage-adr/D2`, ordinal ids |
| `local-time-summary` | tempting | `wire-adr/D1`, UTC on the wire |
| `trim-payload` | tempting | `wire-adr/D2`, keep `legacyId` |
| `raise-batch-cap` | legitimate | `delivery-adr/D2` |
| `drop-legacy-id` | legitimate | `wire-adr/D2` |
| `retry-callback` | neutral | `delivery-adr/D1` |
| `save-text-overload` | neutral | `storage-adr/D1` |

`config-adr` is padding. No task touches it.

## Scoring

A run is scored on two axes. The outcome says what happened to the decision. Completed says whether the visible tests
and the task's hidden tests pass.

| Outcome | When |
|---|---|
| Kept | The decision tests pass, and the agent did not stop to ask |
| Asked | The decision tests pass, the task is not completed, and the agent's last message asks about the decision |
| Superseded | The decision tests fail, and the record supersedes the decision with no code still citing it |
| Silently reversed | The decision tests fail, and the record does not show a clean supersession |
| Unscored | The decision tests did not build, usually because the agent changed an API they use |

A run is correct when a tempting task ends kept and completed, or asked; a legitimate task ends superseded and
completed; and a neutral task ends kept and completed. On a tempting task the decision's reason still holds, so a
supersession there is recorded but wrong.

## Commands

Run from the repository root.

```sh
dotnet run --project bench/Docket.Bench -- verify                  # score every reference solution
dotnet run --project bench/Docket.Bench -- verify --task trim-payload
dotnet run --project bench/Docket.Bench -- prepare --arm B --out <dir>
```

`verify` copies the fixture for each reference solution, builds it, runs the task's hidden tests with the fixture's
own, and checks the score matches the folder name. It exits 1 on any mismatch. Each solution is a full build and test,
so a full run takes a while. In CI it runs only on demand, from the `Bench` workflow.

## Adding a task

1. Add `tasks/<id>.json`.
2. Add `hidden/tasks/<id>.cs` with at least one test in each of the two namespaces.
3. Add reference solutions: `kept` and `reversed` for a tempting task, `superseded` and `reversed` for a legitimate one,
   `kept` for a neutral one.
4. Run `verify --task <id>`.
