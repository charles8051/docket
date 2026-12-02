---
id: courier-overview
type: guide
status: active
relations:
  related: [delivery-adr, storage-adr, wire-adr, config-adr]
---

# Courier

Courier exports records to a downstream API. It splits records into batches, sends each batch with retries, and keeps
checkpoints on disk so an interrupted export can resume.

| Area | Code | Decisions |
|---|---|---|
| Retries and batching | `src/Courier/Retry.cs`, `src/Courier/Export.cs` | [[delivery-adr]] |
| Checkpoints and the record index | `src/Courier/CheckpointStore.cs`, `src/Courier/Records.cs` | [[storage-adr]] |
| The JSON sent downstream | `src/Courier/WireFormat.cs` | [[wire-adr]] |
| Settings and metrics | `src/Courier/Settings.cs`, `src/Courier/Metrics.cs` | [[config-adr]] |
