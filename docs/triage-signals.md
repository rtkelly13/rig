# Triage action signals

Part of the [triage guide](triage.md).

## Action signals and groups

The queue defaults to native PR stacks and explicitly labelled branch chains. Native membership/position comes from [GitHub's stack fields](https://docs.github.com/en/graphql/reference/pulls#pullrequeststack); a branch chain is inferred only from an unambiguous head/base match in one repository. Forks, ambiguous heads and cycles are not advertised as inferred stacks. A group occupies the rank of its first member; native members run bottom-to-top. Flat mode retains the original deterministic order. Repository and next-action grouping are selectable through the URL-backed Filters popover. Collapsed members are excluded from next/previous and j/k traversal, while the selected reading pane remains stable.

| Signal | Evidence and action |
| --- | --- |
| Failed/running/passed checks | Head commit rollup; individual job links load for the selected item. Failed checks use danger, pending uses info, confirmed success uses success. |
| Review requested / changes requested / approved | Viewer-specific review requests and aggregate review decision; local triage review still applies to the exact head. |
| Unresolved discussion | Review-thread resolution flags; imported human replies after a local decision/note return attention. Comment counts are counts, not claims that every comment needs a reply. |
| Draft / conflicts / dependencies | Draft and mergeability fields; native stack position, members and base branch. No group action merges or posts reviews. |
| Issues | Unassigned ownership, missing priority, discussion, labels, milestones, closing PR links and resolution reason. |
| Agent verdict | What the agent session on the PR's head branch last answered to [`estate wrapup`](estate/wrapup.md): **Agent: done** (success; quiet as *done, older commit* once the PR has commits after the answer), **Agent: &lt;what's left for you&gt;** (warning; the full text and worktree on hover), or **Agent asked, no reply** (quiet). Read from each managed repo's worktrees' `temp/.rig/wrapup.json`, matched by repo and branch, rescanned at most every 30 seconds. Fork PRs never match. The verdict always shows in the row, and each verdict is a *Needs action* filter. It reports the agent's view only: it never changes the ordering, and a done verdict does not authorize a merge. |

A row gives its reason in words: the most urgent signal with its icon and colour, then the agent's verdict or the next thing to do. With nothing to do it says how the item stands (approved, then checks). The count above the list is of the items with something to act on; an item whose signals were not fetched is not counted. The selected pane shows every signal.

The selected pane exposes stack members, job details, ownership and related work in expandable sections. Colour always accompanies an icon and a written label. Failed checks and merge state are separate facts; a clean merge state does not imply successful CI. Approved or passing badges do not authorize a merge. Missing metadata is shown as not fetched, never as success or confirmed missing ownership.

Bulk snapshots use small cursor-paginated pages and aggregate check state; selected-item checks load up to 100 jobs and 100 native stack members. Assignees/review requests, review threads and linked-work lists have explicit bounds. Partial lists and lower-bound unresolved counts are labelled; GitHub remains the complete detail source. Projects, due dates, reaction interpretation and branch-protection policy evaluation are not guessed from titles or labels.

The description is a separate collapsible card. The PR/issue feed presents discussion and reviews chronologically with authors, event labels and timestamps; local technical observations remain separately collapsed. Markdown destinations are sanitized and resolved against GitHub. Inbox chrome clips overflow and cannot scroll; only the queue and reading panels own vertical scroll, with contained overscroll.
