/** What Cleanuparr decided about a download. One vocabulary for every screen that reports it. */
export type Outcome = 'kept' | 'struck' | 'removed' | 'recovered' | 'blocked';

export interface OutcomeMeta {
  label: string;
  /** Registered ng-icon name; the shape carries the meaning when color alone cannot. */
  icon: string;
  /** CSS custom property holding the text-safe tone, defined in styles/_tokens.scss. */
  color: string;
}

export const OUTCOMES: Record<Outcome, OutcomeMeta> = {
  kept: { label: 'Kept', icon: 'tablerCheck', color: 'var(--outcome-kept)' },
  struck: { label: 'Struck', icon: 'tablerBolt', color: 'var(--outcome-struck)' },
  removed: { label: 'Removed', icon: 'tablerTrash', color: 'var(--outcome-removed)' },
  recovered: { label: 'Recovered', icon: 'tablerRefresh', color: 'var(--outcome-recovered)' },
  blocked: { label: 'Blocked', icon: 'tablerShieldLock', color: 'var(--outcome-blocked)' },
};
