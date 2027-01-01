import { DestroyRef, effect, inject, Signal, signal, untracked, WritableSignal } from '@angular/core';

const SEARCH_DEBOUNCE_MS = 300;

/** Result of {@link createDebouncedSearch}. */
export interface DebouncedSearch {
  /** Text bound to the search input. */
  readonly query: WritableSignal<string>;
  /** Text driving queries, updated 300 ms after the last change or at once on Enter. */
  readonly applied: Signal<string>;
  /** Applies the current text at once and cancels a pending wait. */
  applyNow(): void;
}

/**
 * Debounces search input for paged lists, reusing the input signal for the search field.
 * Must be called from an injection context.
 */
export function createDebouncedSearch(
  onApply: () => void,
  delayMs = SEARCH_DEBOUNCE_MS,
): DebouncedSearch {
  const destroyRef = inject(DestroyRef);
  const query = signal('');
  const applied = signal('');
  let timer: ReturnType<typeof setTimeout> | null = null;

  const clearTimer = (): void => {
    if (timer !== null) {
      clearTimeout(timer);
      timer = null;
    }
  };

  const commit = (): void => {
    clearTimer();
    const next = query();
    if (next === untracked(applied)) {
      return;
    }
    applied.set(next);
    onApply();
  };

  effect(() => {
    const next = query();
    clearTimer();
    if (next === untracked(applied)) {
      return;
    }
    timer = setTimeout(commit, delayMs);
  });

  destroyRef.onDestroy(clearTimer);

  return {
    query,
    applied: applied.asReadonly(),
    applyNow: commit,
  };
}
