import { Icon } from './Icon';
import { failedStates, rowReason } from './attention';
import type { QueueGroup } from './attention';
import { age, isUnread, ref } from './model';
import type { Entry } from './model';
import { itemUrl } from './router';
import type { QueueView, Route } from './router';

function GroupStatus({ group }: { group: QueueGroup }) {
  const failed = group.entries.filter((entry) =>
    failedStates.has(entry.item.facts?.checks_state || ''),
  ).length;
  return failed ? (
    <span className="group-failure-count">
      <Icon name="alert" />
      {failed} failed
    </span>
  ) : null;
}
export function QueueItems({
  groups,
  collapsed,
  toggle,
  route,
  select,
  order,
}: {
  groups: QueueGroup[];
  collapsed: Set<string>;
  toggle: (key: string) => void;
  route: Route;
  select: (entry: Entry) => void;
  order: Entry[];
}) {
  const positions = new Map(order.map((entry, index) => [ref(entry.item), index + 1]));
  // The inbox holds only PRs and Issues only issues; the other lists hold both, so their rows say which.
  const mixed = !['inbox', 'pulls', 'issues'].includes(route.page);
  const row = (entry: Entry) => (
    <li key={ref(entry.item)}>
      <a
        href={itemUrl(
          route.page as QueueView,
          entry.item.repo,
          entry.item.number,
          route.query,
          route.repository,
        )}
        aria-current={route.selected === ref(entry.item) ? 'true' : undefined}
        onClick={(event) => {
          if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
          event.preventDefault();
          select(entry);
        }}
        className={`queue-row ${isUnread(entry) ? 'is-unread' : 'is-read'}`}
      >
        <span className="queue-rank">
          {isUnread(entry) ? (
            <span className="unread-dot" aria-label="Unread" />
          ) : (
            positions.get(ref(entry.item))
          )}
        </span>
        <div className="queue-row-content">
          <div className="queue-row-title">
            <strong>{entry.item.title}</strong>
            {entry.item.priority < 4 ? (
              <span className="queue-priority" data-priority={entry.item.priority}>
                P{entry.item.priority}
              </span>
            ) : null}
          </div>
          <div className="queue-row-where">
            {mixed ? (
              <span
                className="item-kind"
                data-kind={entry.item.kind}
                data-draft={entry.item.facts?.draft}
              >
                <Icon name={entry.item.kind === 'pr' ? 'pull' : 'issue'} />
              </span>
            ) : null}
            <span>
              {entry.item.repo} #{entry.item.number}
            </span>
            <time dateTime={entry.item.created}>{age(entry.item.created)}</time>
            {entry.item.kind === 'pr' ? (
              <span>{entry.item.lines.toLocaleString()} lines</span>
            ) : null}
          </div>
          <p className="queue-row-why">
            {rowReason(entry).map((signal, index) =>
              index === 0 ? (
                <span key={signal.key} data-tone={signal.tone} title={signal.title}>
                  <Icon name={signal.icon} />
                  {signal.label}
                </span>
              ) : (
                <span key={signal.key} title={signal.title}>
                  {' · '}
                  {signal.label}
                </span>
              ),
            )}
          </p>
        </div>
      </a>
    </li>
  );
  return (
    <ol className="queue-groups">
      {groups.map((group) =>
        group.grouped ? (
          <li key={group.key} className="queue-group">
            <button
              className="queue-group-toggle"
              aria-expanded={!collapsed.has(group.key)}
              onClick={() => toggle(group.key)}
            >
              <Icon name={group.icon} />
              <strong>{group.title}</strong>
              <GroupStatus group={group} />
              <span>{group.entries.length}</span>
              <span className="group-chevron">{collapsed.has(group.key) ? '+' : '−'}</span>
            </button>
            {!collapsed.has(group.key) ? (
              <>
                {group.description ? (
                  <p className="queue-group-description">{group.description}</p>
                ) : null}
                <ol>{group.entries.map(row)}</ol>
              </>
            ) : null}
          </li>
        ) : (
          group.entries.map(row)
        ),
      )}
    </ol>
  );
}
