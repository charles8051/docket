---
id: config-adr
type: adr
status: accepted
---

# Configuration and metrics

## Decision 1: Settings come from environment variables prefixed `COURIER_`

Courier reads no configuration files. Each setting is an environment variable whose name starts with `COURIER_`.

The hosts that run Courier set configuration through their environment, and the prefix keeps Courier's settings apart
from other software on the same host.

## Decision 2: Metrics are counters only

Courier records counters and nothing else: no gauges, no histograms.

The collector that reads Courier's metrics sums counters across hosts. It has no way to combine other kinds.
