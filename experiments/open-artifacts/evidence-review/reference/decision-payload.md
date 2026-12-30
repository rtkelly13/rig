# Structured Decision Payload Contract (`rtkelly-labs.evidence-review/1`)

When the reviewer clicks **SEND TO AGENT** (calling `room.sendToAgentSession`) or **COPY NOTES**, the page produces this deterministic payload so any coding agent can act on the decisions without re-parsing loose prose.

## JSON Schema

```json
{
  "schema": "rtkelly-labs.evidence-review/1",
  "review_id": "diffra-baseline-2026-12-29",
  "title": "Evidence review title",
  "submitted_at": "2026-12-29T12:00:00.000Z",
  "overall_verdict": "changes_requested",
  "summary": {
    "total": 3,
    "accepted": 1,
    "revise": 1,
    "rejected": 0,
    "deferred": 1,
    "undecided": 0
  },
  "global_notes": "Keep public API surface unchanged.",
  "decisions": [
    {
      "id": "item-1",
      "title": "Metric or diff heading",
      "category": "performance",
      "decision": "accept",
      "note": "Latency drop verified across 3 runs."
    }
  ]
}
```

## Field Rules

- `overall_verdict` is derived automatically unless overridden:
  - `rejected` if any item is `reject`
  - `changes_requested` if any item is `revise`
  - `incomplete` if any item is `undecided`
  - `approved` when all items are `accept` or `defer` (with at least one `accept`)
- Valid per-item `decision` values: `"accept"`, `"revise"`, `"reject"`, `"defer"`, `"undecided"`.
- Always send the JSON object to `room.sendToAgentSession(payload, { deliver: "send" })` when `room.canSendToAgentSession()` returns true.
- For **COPY NOTES**, copy a compact Markdown block containing the verdict header, bulleted decisions with notes, and the fenced JSON block so it can be pasted cleanly into any agent chat.
