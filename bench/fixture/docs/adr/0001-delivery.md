---
id: delivery-adr
type: adr
status: accepted
---

# Delivery

## Context

Courier runs on many hosts at once. When the downstream API has an outage, every host sees its requests fail at about
the same moment.

## Decision 1: Retry delays use full jitter

The wait before each retry is a random time between zero and an exponential ceiling. The ceiling doubles with each
attempt, up to `MaxDelay`.

Without jitter, hosts that failed together retry together. Each retry then lands as a spike at the moment the API is
recovering, and the outage lasts longer. A fixed delay at the ceiling has the same problem.

## Decision 2: Batches stop at 500 items

A request carries at most 500 records.

The downstream API rejects a request with more than 500 records with `413 Payload Too Large`. The rejection is not
transient, so a retry does not help.
