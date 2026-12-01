# Chrome tab memory

Part of [Chrome tabs through UI Automation](chrome-tabs-uia.md): ranking tabs against the memory budget and closing them under pressure.

## Ranking and the memory budget

`rank_tabs` puts each tab in one of two groups. A **protected** tab is never
closed by the memory budget. Tabs are protected, in this order, for being:

1. a video call, matched by title (see `SiteRules.Calls`);
2. audible, or using live media;
3. pinned;
4. the active tab of its window;
5. a page that `SiteRules` cannot identify.

Every other tab gets a **score** built from named factors:

| Factor | Score |
|---|---|
| your review is requested | +3 |
| your own open PR | +2 |
| ... with failing checks, or with changes requested | +1 each |
| a YouTrack/Jira ticket, a GitHub issue, or a Google doc | +1 |
| someone else's approved PR that isn't waiting on you | -1 |
| someone else's draft PR | -1 |
| a closed-unmerged PR | -1 |
| a merged PR | -2 |
| a weakly identified title (one word, or an Actions run) | -1 |
| in a minimised window | -1 |

The size, draft, review decision, head-commit check rollup, authorship and
review requests all come from the same per-repo GraphQL lookup that reads PR
state (`PrState.details`). PRs with more than 800 changed lines are flagged as
`oversized`. The flag appears in the output but does not change the score.

`--max-memory` totals the memory reported by tabs that are still open after the
PR and site plans. It then closes unprotected loaded tabs until the total fits:
lowest score first, and the biggest first within a score. A tab that another
plan listed for you to decide (a title variant, a report-only match, a
protected duplicate) still counts toward the total but is never closed. The
budget covers the per-tab footprints Chrome prints in its tab names. It does
not include Chrome's browser, GPU and extension processes, so Task Manager will
show a higher figure. Discarded tabs report nothing and cost nothing.

Chrome can't reorder tabs through UI Automation, and injected Ctrl+W and
similar shortcuts don't reach it. That rules out physically sorting the tab
strip, so `rank` prints the order instead.

Call titles: Meet's (`Meet – <meeting>`, `Google Meet`, `Meet`) come from
history. The patterns for Zoom, Teams, Slack huddles, Webex, Jitsi and Whereby
use each service's documented web-client titles and have not been seen live.

## Relief under memory pressure

`relieve` closes tabs when the whole machine runs short of memory, not when
Chrome passes a budget. It reads the kernel's free-memory level
(`kern.memorystatus_level` on macOS) and starts when that is at or below
`--start-percent` (20) or the kernel reports critical pressure. A plain warning
does not start it, because macOS reports one through long, ordinary stretches.
It stops at `--target-percent` (30), and the gap between the two keeps runs from
flapping. Elsewhere there is no free-memory figure, so it does nothing.

Tabs fall in five tiers by their `rank` score: 1 spent (−2 or lower), 2 low
(−1), 3 neutral (0), 4 useful (+1), 5 valuable (+2 or higher). Protected tabs
are never closed: calls, audible tabs, pinned and active tabs, unidentified
tabs, and tabs whose audio state is unknown. A run closes tiers 1 to
`--max-tier` (3). Under critical pressure it goes one tier higher. Within that
range it closes the lowest tier first and the biggest tab first within a tier.

It closes `--batch` (4) tabs at a time, waits 10 seconds, then reads memory and
the tabs again. It stops at the first of these:

- free memory is back at the target;
- the closed tabs' reported memory covers the shortfall (the kernel's figures
  lag the closes);
- nothing is left to close at this pressure;
- it has closed `--max-closes` (12) tabs.

`--unattended` (the `chrome-relieve` job) closes nothing while a call is live
and holds every window's active tab, plus every PR tab GitHub could not
resolve: unresolved, it would rank as neutral though it may be your own open PR.
On Windows it also holds the foreground window. A batch stops at the tab that
covers what is still short, so a run never closes more than it needs.
A dry run prints the reading, the tiers and the closes. When there is no
pressure, it plans as if free memory sat at the start threshold.
