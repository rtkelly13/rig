import type { Item } from './model';

/**
 * A PR's size as GitHub shows it: green additions, red deletions. Snapshots taken
 * before the split was recorded only know the total, so they keep showing that.
 * The detail pane renders it as a `span`: there, `small` is a caption the triage
 * page hides.
 */
export function LineDelta({ item, as: Tag = 'small' }: { item: Item; as?: 'small' | 'span' }) {
  if (item.additions == null || item.deletions == null)
    return <Tag className="line-delta">{item.lines.toLocaleString()} lines</Tag>;
  return (
    <Tag
      className="line-delta"
      aria-label={`${item.additions.toLocaleString()} lines added, ${item.deletions.toLocaleString()} lines deleted`}
    >
      <span className="line-delta-added">+{item.additions.toLocaleString()}</span>
      <span className="line-delta-deleted">−{item.deletions.toLocaleString()}</span>
    </Tag>
  );
}
