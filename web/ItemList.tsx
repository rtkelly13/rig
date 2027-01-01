import { CheckCircleIcon, ErrorIcon, InfoIcon, WarningIcon } from '@rtkelly-labs/design-system';
import type { ReactNode } from 'react';
import type { Tone } from './attention';

const STATE_ICONS = { danger: ErrorIcon, warning: WarningIcon, info: InfoIcon, success: CheckCircleIcon };

/** The shape that goes with a state's colour, for somebody who cannot tell the colours apart. `quiet` has no colour. */
export function StateIcon({ tone }: { tone: Tone }) {
  if (tone === 'quiet') return null;
  const Shape = STATE_ICONS[tone];
  return <Shape className="state-icon" />;
}

/**
 * A list of things that each have a name and a state. Use it where a table would hold one fact between its columns:
 * jobs, sources, worktrees. Use a DataTable where people compare values down a column, sort or select.
 *
 * Nothing here knows about rig, so it can move to the design system as it is.
 */
export function ItemList({ children }: { children: ReactNode }) {
  return <div className="item-list">{children}</div>;
}

/** Rows that share a state, under a heading that counts them. */
export function ItemGroup({ title, count, children }: { title: string; count: number; children: ReactNode }) {
  return (
    <section className="item-group" aria-label={title}>
      <h2 className="type-group text-content-secondary">
        {title} <span className="text-content-muted">{count}</span>
      </h2>
      <ul>{children}</ul>
    </section>
  );
}

export interface ItemRowProps {
  name: ReactNode;
  /** What is wrong, or what the row is waiting for. Leave it out when the row needs nobody: it is then drawn quieter. */
  state?: { tone: Tone; label: string };
  /** One sentence on what the thing is. A narrow screen leaves it out. */
  about?: ReactNode;
  /** Up to two short facts, such as how often and when last. */
  facts?: readonly [ReactNode, ReactNode?];
  actions?: ReactNode;
}

export function ItemRow({ name, state, about, facts, actions }: ItemRowProps) {
  return (
    <li className="item-row" data-tone={state?.tone}>
      <div className="item-row-name">{name}</div>
      <div className="item-row-about">
        {state ? (
          <strong>
            <StateIcon tone={state.tone} />
            {state.label}
          </strong>
        ) : null}
        <span>{about}</span>
      </div>
      <div className="item-row-fact">{facts?.[0]}</div>
      <div className="item-row-fact">{facts?.[1]}</div>
      <div className="item-row-actions">{actions}</div>
    </li>
  );
}
