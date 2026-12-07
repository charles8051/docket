---
id: agreement-training-data
type: exploration
status: open
relations:
  related: [spec]
issues: [65]
---

# Training data for comment and code agreement

## Problem

Issue #65 proposes a check that reads a code comment and the code under it and says whether they still agree:
`agrees`, `disagrees`, or `vague` when the comment says too little to check. The plan there is a small
cross-encoder that docket can run in process. This document is about where its training and test data come from.
The model is trained outside docket, which takes only the exported classifier.

Labels are the hard part. A synthetic change to code contradicts a comment only if it changes something the comment
states, so a mutation alone is not a label. A teacher model can label pairs, but teachers miss subtle contradictions.
On 40 hand-labeled pairs from docket's own source (14 contradictions), a reasoning model with its reasoning on caught
10 of the 14 contradictions with one false alarm. With reasoning off it caught 6, and a 35B-A3B open model caught 5.
Labels from a teacher carry its misses into the classifier.

## Sources

| Source | What it gives | Use |
|---|---|---|
| Real stale comments: just-in-time inconsistency sets (Java), comment-update sets, and commits that changed code under an unchanged comment that a later commit fixed | The real failure, with its real distribution | Test set. Scarce, so never spent on training |
| Hand-labeled pairs from repos that use docket | The target domain | Test set and teacher evaluation |
| Large permissive code corpora (The Stack, CodeSearchNet) | Many languages, styles and algorithms | Raw code for generated pairs |
| Comments written by a strong model, with claims tied to code spans | Pairs whose label is known by construction | Main training source |
| Comments written by weak models | Realistic vague, overclaiming and wrong comments | Training, labeled by a teacher |

Licenses and availability of each corpus need checking before use.

## Labels by construction

A strong model writes a specific comment for a function and lists its claims, each tied to the lines that implement
it, such as "retries 3 times: line 4". Code mutations (flipped comparisons, changed constants, negated conditions,
swapped operators, deleted statements) then give labeled pairs without a teacher:

- A mutation inside a claimed span contradicts that claim: `disagrees`.
- A mutation outside every claimed span leaves the comment true: `agrees`.
- The unmutated pair: `agrees`.

The second kind matters as much as the first. Mutations leave traces, such as `!(...)` wrappers and odd constants.
Without control pairs that carry the same traces and the label `agrees`, a classifier learns to spot mutated code
and never reads the comment.

A claim span can be wrong, and a mutation inside a span can leave the claim true (a changed constant the claim does
not mention). A teacher checks a sample of constructed labels, and disagreement between the two is measured, not
assumed away.

## Weak comments

Small models asked to comment code write the comments people write: vague, overclaiming, sometimes wrong. These give
`vague` examples and natural contradictions that mutation cannot produce. Their labels come from the teacher.

## Generalization

The backbone saw a lot of code, so reading operators, constants and control flow should carry across languages.
Comment conventions carry less well: docstrings, doc comments, inline comments. This is measured rather than
assumed: train on a mix of languages, hold one language out entirely, and compare its score with the others.

## Order

1. A test set of real stale comments and hand-labeled pairs.
2. A pilot of claim-targeted pairs on a small set of functions, checking how often constructed labels match a
   careful teacher.
3. Scale out across languages only if the pilot holds up, with one language held out.
