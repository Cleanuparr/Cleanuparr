import { computed, Signal, signal } from '@angular/core';

/** How long the "saved" flash stays true after a successful save, shared by every settings page. */
export const SAVED_FLASH_MS = 1500;

/** Result of {@link createDirtyTracker}. */
export interface DirtyTracker<T> {
  /** JSON snapshot of the model as of the last `markSaved()` call, or `''` before the first one. */
  readonly snapshot: Signal<string>;
  /** The value captured by the last `markSaved()` call, or `undefined` before the first one. */
  readonly lastSaved: Signal<T | undefined>;
  /** `true` once the model's current JSON differs from the last saved snapshot. */
  readonly dirty: Signal<boolean>;
  /** Captures `value`, or the model's current value, as the new saved snapshot. */
  markSaved(value?: T): void;
}

/** Takes the saved value of every field that was not edited since the save started. */
export function mergeSaved<T extends object>(current: T, typed: T, saved: T): T {
  const merged = { ...current };
  for (const key of Object.keys(saved) as (keyof T)[]) {
    if (JSON.stringify(current[key]) === JSON.stringify(typed[key])) {
      merged[key] = saved[key];
    }
  }
  return merged;
}

/**
 * JSON-snapshot-comparison dirty tracking, shared by every settings component.
 * Signal Forms' own `dirty()` means "touched", not "differs from saved",
 * so `hasPendingChanges()` guards must use this instead.
 */
export function createDirtyTracker<T>(
  model: Signal<T>,
  toSnapshot: (value: T) => unknown = (value) => value,
): DirtyTracker<T> {
  const snapshot = signal('');
  const lastSaved = signal<T | undefined>(undefined);

  const dirty = computed(() => {
    const saved = snapshot();
    return saved !== '' && saved !== JSON.stringify(toSnapshot(model()));
  });

  const markSaved = (value?: T): void => {
    const next = value ?? model();
    lastSaved.set(next);
    snapshot.set(JSON.stringify(toSnapshot(next)));
  };

  return { snapshot: snapshot.asReadonly(), lastSaved: lastSaved.asReadonly(), dirty, markSaved };
}
