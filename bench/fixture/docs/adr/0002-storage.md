---
id: storage-adr
type: adr
status: accepted
---

# Storage

## Decision 1: Checkpoints are written to a temporary file, then renamed

`CheckpointStore.Save` writes to `<name>.checkpoint.tmp` and renames it over `<name>.checkpoint`.

A rename replaces the file in one step. A crash or an exception during the write leaves the previous checkpoint intact,
and a resumed export starts from it. Writing in place can leave a truncated checkpoint, and a resume from that loses or
repeats records.

## Decision 2: Record ids compare ordinally

Record ids are compared byte for byte, with case. `abc` and `ABC` are different records.

Ids come from the upstream system, which issues them as case-sensitive tokens. Two records whose ids differ only in case
exist in production data. A case-insensitive comparison merges them, and one of them is never exported.
