# Chrome tab rules

Part of [Chrome tabs through UI Automation](chrome-tabs-uia.md): the PR and site rules that decide what a tab is.

## PR rules

The rules run per profile, across all of that profile's windows. A tab is
identified by its title (`… · Pull Request #n · owner/repo`), keyed as
lowercase `owner/repo#n`. `gh api graphql` resolves every PR, using one aliased
query per repo, and also fetches that repo's full open-PR list for chain
building.

| Rule | Action | Reason shown |
|---|---|---|
| Merged | every tab closes | `merged` |
| Closed without merging | every tab closes | `closed without merging` |
| Stack (X.base == open Y.head) | only the lowest member that has a tab keeps it | `superseded by #N (stack bottom)` |
| Queue: native `mergeQueueEntry` by position, or `locked-merging` then `automerge` by label time | only the front member that has a tab keeps it | `queued behind #N` |
| Duplicate | one tab kept: active, else loaded, else leftmost in the oldest window | `duplicate of tab i in window w` |
| Unknown state (resolver error) | report only; never closed, even as a duplicate | |

Pinned and audible tabs are never closed. They appear under the report heading
together with the rule that would have closed them. One exception: on macOS,
when Accessibility cannot read the tab strip (no permission, or Chrome on
another Space), every tab carries placeholder pinned and audible flags. A tab
of a merged or closed PR still closes then, if its address is that PR's page
and it is not its window's active tab. A tab that really is pinned can
therefore close while the strip is unreadable. If a repo's open-PR list
fails to load, the chain rules are skipped for that repo.

## Site rules

UIA exposes a tab's title but never its URL. So two non-PR tabs count as "the
same page" only when a rule says their titles name the same resource. The rules
were derived from Chrome history (September 2026) for the sites used daily.
They are matched against the title after Chrome's suffixes have been stripped.
Keys are compared per profile, across that profile's windows. The keeper
choice matches the PR duplicate rule: the active tab, else a loaded one, else
the leftmost in the oldest window.

Safety layers, applied in order:

1. **`NEVER`**: titles that name no specific resource are never keyed, and so
   are never closed. These include the claude.ai shells (`Claude`,
   `Claude Code`, `New chat - Claude`); sign-in, redirect and 404 pages; Google
   Meet (a tab may be a live call, and meeting names repeat daily); Gmail and
   Drive home pages; Google searches; app shells such as Vercel, Slack, Kibana,
   Asana and Miro; AWS list pages (the account is never in the title); Rights
   App pages (LIVE, clone-N and localhost share titles); locally generated
   `Datalake schema` reports; and tabs showing a URL or nothing.
2. **`exact_only`**: claude.ai titles an artifact either `X` or `X - Claude`.
   Both forms are keyed as `title:X`, but a tab closes only when its title
   exactly matches that of another tab. A cross-variant match appears under
   *title variant of a kept tab* instead. The reason is that a cowork session,
   and a login redirect partway through, can both borrow an artifact's name.
3. **Report-only rules** (`auto=False`): never closed, only listed.
4. **Different URLs**: where the platform reports each tab's URL (macOS does;
   UI Automation does not), a title match whose scheme, host or path differ is
   listed under *same title, different URL* and never closed. The query and
   fragment do not split a duplicate. If either URL is unknown, the title
   decides, as before.

| Rule | Title shape | Key |
|---|---|---|
| github-issue | `… · Issue #n · owner/repo` | `gh-issue:owner/repo#n` |
| github-file | `path at ref · owner/repo` | `gh-blob:owner/repo@ref:path` |
| github-list | `Pull requests · owner/repo` (Issues, Actions, Commits, Releases, Branches) | `gh-list:owner/repo:kind` |
| github-run | `… · owner/repo@sha`: report only, because re-runs share a title | `gh-run:…` |
| youtrack | `… : PROJ-123` | `youtrack:PROJ-123` |
| jira | `[RA-123] … - JIRA` | `jira:RA-123` |
| gmail | `Inbox (13) - me@x - … Mail`, unread count dropped | `gmail:me@x:Inbox` |
| google-calendar | `acct – Calendar - view` | `gcal:acct:view` |
| google-docs | `T - Google Docs` (Sheets, Slides, Forms) | `gdoc:kind:T` |
| google-drive | `T - Google Drive` | `gdrive:T` |
| asana | `● T - Asana`, unread dot dropped | `asana:T` |
| aws | `res - … Details \| service \| region` | `aws:region:service:res` |
| nuget | `NuGet Gallery \| Pkg 1.2.3` | `nuget:Pkg 1.2.3` |
| claude | `X - Claude` (`exact_only`) | `title:X` |
| title | any multi-word title, including a bare artifact title | `title:<title>` |
| title | a one-word title: report only | `title:<title>` |

The first matching rule wins. To add a site, put a rule in `SiteRules.Rules`
(`src/Rig.Core/Chrome/SiteRules.cs`) before the `title` fallbacks, or a pattern in
`SiteRules.Never`. Add real titles for the new site to
`tests/Rig.Core.Tests/Chrome/DedupeTests.cs`.
