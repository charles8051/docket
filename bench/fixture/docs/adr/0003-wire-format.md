---
id: wire-adr
type: adr
status: accepted
---

# Wire format

## Decision 1: Timestamps on the wire are UTC

`exportedAt` is written with a zero offset.

The downstream API stores the value as sent and compares timestamps from many hosts in different time zones. A local
offset is valid ISO 8601, but reports downstream sort by the text of the timestamp.

## Decision 2: Keep writing `legacyId`

Every record document carries `legacyId` beside `id`.

Courier never reads it. Older downstream clients still look records up by `legacyId`, and they fail on a document without
it. Remove it only when the last of those clients is retired.
