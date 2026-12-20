import { computed, Signal } from '@angular/core';

const NONE: ReadonlySet<never> = new Set<never>();

/**
 * Keys of rows that arrived since the last read, for a live list.
 * A wholesale replacement (initial load, page or filter change, bulk reload) is not fresh.
 */
export function freshRowKeys<T, K>(
  items: () => readonly T[],
  key: (item: T) => K,
  maxFresh = 5,
): Signal<ReadonlySet<K>> {
  let previous = new Set<K>();
  return computed(() => {
    const keys = items().map(key);
    const before = previous;
    previous = new Set(keys);
    const fresh = keys.filter((k) => !before.has(k));
    const replacedAll = fresh.length === keys.length;
    return before.size === 0 || replacedAll || fresh.length > maxFresh ? NONE : new Set(fresh);
  });
}
