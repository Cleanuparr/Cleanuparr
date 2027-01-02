import { DestroyRef } from '@angular/core';

/** Hidden tabs skip polling; becoming visible forces one reload to catch up. */
export function startVisiblePoll(reload: () => void, intervalMs: number, destroyRef: DestroyRef): void {
  const reloadWhenVisible = (): void => {
    if (!document.hidden) {
      reload();
    }
  };
  const timer = setInterval(reloadWhenVisible, intervalMs);
  document.addEventListener('visibilitychange', reloadWhenVisible);
  destroyRef.onDestroy(() => {
    clearInterval(timer);
    document.removeEventListener('visibilitychange', reloadWhenVisible);
  });
}
