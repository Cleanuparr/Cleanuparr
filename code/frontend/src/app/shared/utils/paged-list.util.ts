import { DestroyRef, effect, inject, ResourceStatus, Signal, signal, untracked, WritableSignal } from '@angular/core';
import { PaginatedResult } from '@core/models/pagination.model';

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

/**
 * Moves the page back into the loaded range after a successful load: the last page
 * when the response is shorter than the current page, or page 1 when it has no rows.
 * Must be called from an injection context.
 */
export function keepPageInRange<T>(
  resource: {
    readonly status: Signal<ResourceStatus>;
    readonly value: Signal<PaginatedResult<T>>;
  },
  currentPage: WritableSignal<number>,
): void {
  effect(() => {
    if (resource.status() !== 'resolved') {
      return;
    }
    const { totalCount, pageSize } = resource.value();
    if (pageSize <= 0) {
      return;
    }
    const page = untracked(currentPage);
    let target: number | null = null;
    if (totalCount <= 0) {
      if (page !== 1) {
        target = 1;
      }
    } else {
      const lastPage = Math.ceil(totalCount / pageSize);
      if (page > lastPage) {
        target = lastPage;
      }
    }
    if (target !== null) {
      currentPage.set(target);
    }
  });
}

/** Result of {@link createLoadErrorToast}. */
export interface LoadErrorToast {
  /** Lets the next failed load toast again, for a reload the user asked for. */
  requestToast(): void;
}

/**
 * Toasts a failed load once until a load succeeds again.
 * Must be called from an injection context.
 */
export function createLoadErrorToast(
  resource: {
    readonly status: Signal<ResourceStatus>;
    readonly error: Signal<Error | undefined>;
  },
  show: (error: Error) => void,
): LoadErrorToast {
  let notified = false;

  effect(() => {
    const status = resource.status();
    const error = resource.error();
    if (status === 'resolved') {
      notified = false;
      return;
    }
    if (status === 'error' && error && !notified) {
      notified = true;
      show(error);
    }
  });

  return {
    requestToast: () => {
      notified = false;
    },
  };
}
