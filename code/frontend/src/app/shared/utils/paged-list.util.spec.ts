import { TestBed } from '@angular/core/testing';
import { createDebouncedSearch, DebouncedSearch } from './paged-list.util';

describe('createDebouncedSearch', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  function setup(delayMs?: number) {
    vi.useFakeTimers();
    const onApply = vi.fn();
    let search!: DebouncedSearch;
    TestBed.runInInjectionContext(() => {
      search = createDebouncedSearch(onApply, delayMs);
    });
    TestBed.tick();
    return { search, onApply };
  }

  it('applies the query 300 ms after the last change and runs the page reset callback', () => {
    const { search, onApply } = setup();

    search.query.set('abc');
    TestBed.tick();
    vi.advanceTimersByTime(299);
    expect(search.applied()).toBe('');
    expect(onApply).not.toHaveBeenCalled();

    vi.advanceTimersByTime(1);
    expect(search.applied()).toBe('abc');
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('restarts the wait on every keystroke and applies once', () => {
    const { search, onApply } = setup();

    search.query.set('a');
    TestBed.tick();
    vi.advanceTimersByTime(100);
    search.query.set('ab');
    TestBed.tick();
    vi.advanceTimersByTime(100);
    search.query.set('abc');
    TestBed.tick();
    vi.advanceTimersByTime(299);
    expect(search.applied()).toBe('');
    expect(onApply).not.toHaveBeenCalled();

    vi.advanceTimersByTime(1);
    expect(search.applied()).toBe('abc');
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('applyNow applies at once and cancels the pending wait', () => {
    const { search, onApply } = setup();

    search.query.set('abc');
    TestBed.tick();
    search.applyNow();

    expect(search.applied()).toBe('abc');
    expect(onApply).toHaveBeenCalledTimes(1);

    vi.advanceTimersByTime(300);
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('cancels the wait when the text returns to the applied value', () => {
    const { search, onApply } = setup();
    search.query.set('abc');
    TestBed.tick();
    search.applyNow();

    search.query.set('abcd');
    TestBed.tick();
    search.query.set('abc');
    TestBed.tick();
    vi.advanceTimersByTime(300);

    expect(search.applied()).toBe('abc');
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('does not reapply unchanged text', () => {
    const { search, onApply } = setup();

    search.applyNow();
    vi.advanceTimersByTime(300);

    expect(onApply).not.toHaveBeenCalled();
  });

  it('cancels a pending wait when the injection context is destroyed', () => {
    const { search, onApply } = setup();

    search.query.set('abc');
    TestBed.tick();
    TestBed.resetTestingModule();
    vi.advanceTimersByTime(300);

    expect(search.applied()).toBe('');
    expect(onApply).not.toHaveBeenCalled();
  });
});
