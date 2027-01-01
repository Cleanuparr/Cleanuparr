import { computed, Signal, signal, WritableSignal } from '@angular/core';

/** Result of {@link createFilterDrawer}. */
export interface FilterDrawer<T> {
  /** Filters currently driving the query. */
  readonly applied: Signal<T>;
  /** Filters being edited in the open drawer, discarded on close without apply. */
  readonly draft: WritableSignal<T>;
  /** Whether the drawer is open. Writable so the drawer can be dismissed via backdrop/Escape. */
  readonly drawerOpen: WritableSignal<boolean>;
  /** Seeds the draft from the current applied filters and opens the drawer. */
  open(): void;
  /** Resets the draft back to the empty filters (drawer stays open). */
  reset(): void;
  /** Commits the draft as the applied filters and closes the drawer. */
  apply(): void;
  /** Updates a single draft field. */
  updateDraft<K extends keyof T>(key: K, value: T[K]): void;
  /** Resets one applied field back to its empty value. */
  clearField<K extends keyof T>(key: K): void;
  /** Resets every applied field back to its empty value. */
  clearAll(): void;
  /** Count of applied filters that differ from the empty value. */
  readonly activeCount: Signal<number>;
}

/**
 * Applied/draft/drawer-open filter state shared by the seeker-stats tabs.
 * `activeCount` compares each field of `applied` against `empty` by strict equality, arrays by content.
 */
export function createFilterDrawer<T extends Record<string, unknown>>(empty: T): FilterDrawer<T> {
  const applied = signal<T>({ ...empty });
  const draft = signal<T>({ ...empty });
  const drawerOpen = signal(false);

  const activeCount = computed(() => {
    const a = applied();
    return (Object.keys(empty) as (keyof T)[]).filter((key) => !sameValue(a[key], empty[key])).length;
  });

  const open = (): void => {
    draft.set({ ...applied() });
    drawerOpen.set(true);
  };

  const reset = (): void => {
    draft.set({ ...empty });
  };

  const apply = (): void => {
    applied.set({ ...draft() });
    drawerOpen.set(false);
  };

  const updateDraft = <K extends keyof T>(key: K, value: T[K]): void => {
    draft.update((d) => ({ ...d, [key]: value }));
  };

  const clearField = <K extends keyof T>(key: K): void => {
    applied.update((a) => ({ ...a, [key]: empty[key] }));
  };

  const clearAll = (): void => {
    applied.set({ ...empty });
  };

  return {
    applied: applied.asReadonly(),
    draft,
    drawerOpen,
    open,
    reset,
    apply,
    updateDraft,
    clearField,
    clearAll,
    activeCount,
  };
}

/** Label of the option matching `value`, or the raw value when the list has no match. */
export function optionLabel(
  options: readonly { label: string; value: unknown }[],
  value: unknown,
): string {
  return options.find((option) => option.value === value)?.label ?? String(value);
}

function sameValue(a: unknown, b: unknown): boolean {
  if (Array.isArray(a) && Array.isArray(b)) {
    return a.length === b.length && a.every((item, i) => item === b[i]);
  }
  return a === b;
}
