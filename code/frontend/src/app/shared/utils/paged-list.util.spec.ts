import { ResourceStatus, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { PaginatedResult } from '@core/models/pagination.model';
import {
  createDebouncedSearch,
  createLoadErrorToast,
  DebouncedSearch,
  keepPageInRange,
  LoadErrorToast,
} from './paged-list.util';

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

  it('goes back to the first page on Enter with unchanged text', () => {
    const { search, onApply } = setup();
    search.query.set('abc');
    TestBed.tick();
    search.applyNow();

    search.applyNow();
    vi.advanceTimersByTime(300);

    expect(search.applied()).toBe('abc');
    expect(onApply).toHaveBeenCalledTimes(2);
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

describe('keepPageInRange', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  function setup(totalCount: number, pageSize: number, page: number, status: ResourceStatus = 'resolved') {
    const statusSignal = signal<ResourceStatus>(status);
    const value = signal<PaginatedResult<unknown>>({ items: [], page, pageSize, totalCount, totalPages: 0 });
    const currentPage = signal(page);
    TestBed.runInInjectionContext(() => {
      keepPageInRange({ status: statusSignal, value }, currentPage);
    });
    TestBed.tick();
    return { statusSignal, value, currentPage };
  }

  it('moves a page past the end to the last page', () => {
    const { currentPage } = setup(120, 50, 4);

    expect(currentPage()).toBe(3);
  });

  it('rounds the last page up', () => {
    const { currentPage } = setup(101, 50, 4);

    expect(currentPage()).toBe(3);
  });

  it('moves an empty list to page one', () => {
    const { currentPage } = setup(0, 50, 3);

    expect(currentPage()).toBe(1);
  });

  it('leaves a page inside the range alone', () => {
    const { currentPage } = setup(120, 50, 2);

    expect(currentPage()).toBe(2);
  });

  it('leaves page one of an empty list alone', () => {
    const { currentPage } = setup(0, 50, 1);

    expect(currentPage()).toBe(1);
  });

  it('does nothing while loading or after a failed load', () => {
    const loading = setup(120, 50, 4, 'loading');
    expect(loading.currentPage()).toBe(4);

    const failed = setup(120, 50, 4, 'error');
    expect(failed.currentPage()).toBe(4);
  });

  it('applies the clamp once the clamped page loads', () => {
    const { value, statusSignal, currentPage } = setup(120, 50, 4);
    expect(currentPage()).toBe(3);

    statusSignal.set('reloading');
    TestBed.tick();
    value.set({ items: [], page: 3, pageSize: 50, totalCount: 120, totalPages: 3 });
    statusSignal.set('resolved');
    TestBed.tick();

    expect(currentPage()).toBe(3);
  });
});

describe('createLoadErrorToast', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  function setup() {
    const status = signal<ResourceStatus>('loading');
    const error = signal<Error | undefined>(undefined);
    const show = vi.fn();
    let toast!: LoadErrorToast;
    TestBed.runInInjectionContext(() => {
      toast = createLoadErrorToast({ status, error }, show);
    });
    TestBed.tick();
    return { status, error, show, toast };
  }

  it('toasts once while repeated loads keep failing', () => {
    const { status, error, show } = setup();

    status.set('error');
    error.set(new Error('first'));
    TestBed.tick();
    expect(show).toHaveBeenCalledTimes(1);
    expect(show).toHaveBeenCalledWith(expect.objectContaining({ message: 'first' }));

    status.set('reloading');
    TestBed.tick();
    status.set('error');
    error.set(new Error('second'));
    TestBed.tick();
    expect(show).toHaveBeenCalledTimes(1);
  });

  it('toasts again after a successful load', () => {
    const { status, error, show } = setup();
    status.set('error');
    error.set(new Error('first'));
    TestBed.tick();

    status.set('resolved');
    error.set(undefined);
    TestBed.tick();
    status.set('error');
    error.set(new Error('second'));
    TestBed.tick();

    expect(show).toHaveBeenCalledTimes(2);
  });

  it('requestToast makes the next failure toast again', () => {
    const { status, error, show, toast } = setup();
    status.set('error');
    error.set(new Error('first'));
    TestBed.tick();

    toast.requestToast();
    status.set('reloading');
    TestBed.tick();
    status.set('error');
    error.set(new Error('second'));
    TestBed.tick();

    expect(show).toHaveBeenCalledTimes(2);
  });

  it('requestToast does not toast when the next load succeeds', () => {
    const { status, error, show, toast } = setup();
    status.set('error');
    error.set(new Error('first'));
    TestBed.tick();

    toast.requestToast();
    status.set('reloading');
    TestBed.tick();
    status.set('resolved');
    error.set(undefined);
    TestBed.tick();

    expect(show).toHaveBeenCalledTimes(1);
  });

  it('does not toast on a successful load', () => {
    const { status, show } = setup();

    status.set('resolved');
    TestBed.tick();

    expect(show).not.toHaveBeenCalled();
  });
});
