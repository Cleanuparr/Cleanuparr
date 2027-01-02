import { DestroyRef } from '@angular/core';
import { startVisiblePoll } from './visible-poll.util';

describe('startVisiblePoll', () => {
  let destroyCallbacks: (() => void)[] = [];

  afterEach(() => {
    destroyCallbacks.forEach((callback) => callback());
    destroyCallbacks = [];
    Reflect.deleteProperty(document, 'hidden');
    vi.useRealTimers();
  });

  function setHidden(hidden: boolean): void {
    Object.defineProperty(document, 'hidden', { value: hidden, configurable: true });
  }

  function createDestroyRef(): { destroyRef: DestroyRef; destroy: () => void } {
    const callbacks: (() => void)[] = [];
    const destroyRef = {
      onDestroy: (callback: () => void): (() => void) => {
        callbacks.push(callback);
        destroyCallbacks.push(callback);
        return () => undefined;
      },
    } as unknown as DestroyRef;
    return { destroyRef, destroy: () => callbacks.forEach((callback) => callback()) };
  }

  it('reloads on every interval while the tab is visible', () => {
    vi.useFakeTimers();
    const reload = vi.fn();
    const { destroyRef } = createDestroyRef();

    startVisiblePoll(reload, 10_000, destroyRef);
    vi.advanceTimersByTime(30_000);

    expect(reload).toHaveBeenCalledTimes(3);
  });

  it('skips the interval while the tab is hidden', () => {
    vi.useFakeTimers();
    setHidden(true);
    const reload = vi.fn();
    const { destroyRef } = createDestroyRef();

    startVisiblePoll(reload, 10_000, destroyRef);
    vi.advanceTimersByTime(30_000);

    expect(reload).not.toHaveBeenCalled();
  });

  it('reloads once when the tab becomes visible', () => {
    vi.useFakeTimers();
    setHidden(true);
    const reload = vi.fn();
    const { destroyRef } = createDestroyRef();

    startVisiblePoll(reload, 10_000, destroyRef);
    setHidden(false);
    document.dispatchEvent(new Event('visibilitychange'));

    expect(reload).toHaveBeenCalledTimes(1);
  });

  it('does not reload on a visibility change while the tab stays hidden', () => {
    vi.useFakeTimers();
    setHidden(true);
    const reload = vi.fn();
    const { destroyRef } = createDestroyRef();

    startVisiblePoll(reload, 10_000, destroyRef);
    document.dispatchEvent(new Event('visibilitychange'));

    expect(reload).not.toHaveBeenCalled();
  });

  it('stops the interval and the listener on destroy', () => {
    vi.useFakeTimers();
    const reload = vi.fn();
    const { destroyRef, destroy } = createDestroyRef();
    startVisiblePoll(reload, 10_000, destroyRef);

    destroy();
    vi.advanceTimersByTime(30_000);
    setHidden(true);
    setHidden(false);
    document.dispatchEvent(new Event('visibilitychange'));

    expect(reload).not.toHaveBeenCalled();
  });
});
