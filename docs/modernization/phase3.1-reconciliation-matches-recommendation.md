# Count of automatic matches in Asset Reconciliation: recommendation

Status: **deferred (proposal 7), 2027-01-01.** The reconciliation engine and the database were not changed for this.

## Question

The dashboards could show how many observations Zentriq matched to a known device by itself, and how sure it was.

## What exists today

- Each match overwrites `assets.identity` with the last decision: matched, new or ambiguous, the confidence, the reasons, the source and the time.
  So the **last** decision of every device is known. The number of decisions in a period is not.
- `asset_identity_reviews` holds only the cases that need a person. They are already on the dashboards as *Records to review*.
- `asset_changes` records merges, replacements and reinstallations, not normal matches.

## Options

| Option | Schema | Effect on the engine | Answers |
| --- | --- | --- | --- |
| A. Count devices by their last decision | none | none, only reads | "How were today's devices identified, and how surely?" |
| B. One counter for each day, source, result and confidence level | one small table | one more statement for each decision | "How many matches a day?" |
| C. A log of every decision | one large table | one more row for each decision | Everything, also which device |

Option C grows fast: agents report several times a day, so 20,000 devices give millions of rows a month.

## Recommendation

1. **Option A first,** as a read-only figure: devices by last result and confidence. It must be called "Last identification of the devices", **not** "Automatic
   matches", because it counts devices, not matches.
2. **Option B only if the number for each day is really needed.** Count in memory and write once a minute in a separate transaction. A failed counter must never stop or
   slow an inventory. A few counts can be lost when a service stops, and the figure must say so.
3. Option C is not recommended.

## Risks of B

- The decision is stored in the transaction of the inventory. A counter row in that transaction would make parallel inventories wait for each other.
- Repeated agent reports would dominate the number. Without the source in the table, the figure would say little.
- The figure has no device, so the data scope cannot limit it. Limited users must not see it.

## Decision needed later

Whether A is enough. It needs no schema change and can be built with the next dashboard work, after approval.
