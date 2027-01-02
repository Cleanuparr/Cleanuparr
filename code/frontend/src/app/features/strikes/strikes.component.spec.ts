import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
import { StrikesApi } from '@core/api/strikes.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { DownloadItemStrikes, StrikeFilter } from '@core/models/strike.models';
import { PaginatedResult } from '@core/models/pagination.model';
import { PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { StrikesComponent } from './strikes.component';
import { IntersectionObserverStub } from '../../../testing/intersection-observer.stub';

const PAGE_SIZE_KEY = PAGE_SIZE_STORAGE_KEYS.strikes;

const ITEMS: DownloadItemStrikes[] = [
  {
    downloadItemId: 'item-1',
    downloadId: 'hash-1',
    title: 'Some Release 1080p',
    isMarkedForRemoval: false,
    isRemoved: false,
    isReturning: false,
    hasDryRunStrikes: false,
    totalStrikes: 3,
    strikesByType: { Stalled: 2, SlowSpeed: 1 },
    latestStrikeAt: '2026-07-30T12:00:00Z',
    firstStrikeAt: '2026-07-30T10:00:00Z',
    strikes: [
      {
        id: 'strike-1',
        type: 'SlowSpeed',
        createdAt: '2026-07-30T12:00:00Z',
        lastDownloadedBytes: 1536,
        jobRunId: 'run-a',
        isDryRun: false,
      },
    ],
  },
  {
    downloadItemId: 'item-2',
    downloadId: 'hash-2',
    title: 'Another Release',
    isMarkedForRemoval: true,
    isRemoved: false,
    isReturning: false,
    hasDryRunStrikes: false,
    totalStrikes: 1,
    strikesByType: { FailedImport: 1 },
    latestStrikeAt: '2026-07-30T11:00:00Z',
    firstStrikeAt: '2026-07-30T11:00:00Z',
    strikes: [
      {
        id: 'strike-2',
        type: 'FailedImport',
        createdAt: '2026-07-30T11:00:00Z',
        lastDownloadedBytes: null,
        jobRunId: 'run-b',
        isDryRun: true,
      },
    ],
  },
];

interface Harness {
  fixture: ComponentFixture<StrikesComponent>;
  filters: StrikeFilter[];
  deleted: string[];
  toastError: ReturnType<typeof vi.fn>;
  strikeTypesCalls: () => number;
  hub: { requestRecentStrikes: ReturnType<typeof vi.fn> };
}

describe('StrikesComponent', () => {
  afterEach(() => {
    Reflect.deleteProperty(document, 'hidden');
    vi.unstubAllGlobals();
    vi.useRealTimers();
    localStorage.clear();
  });

  function setup(options: {
    confirmed?: boolean;
    storedPageSize?: string;
    totalCount?: number;
    strikesLoadFails?: boolean;
    failLoad?: () => boolean;
    failStrikeTypes?: () => boolean;
    getStrikesResponse?: (call: number) => Observable<PaginatedResult<DownloadItemStrikes>>;
    deleteStrikesFails?: boolean;
    firstRemoved?: boolean;
  } = {}): Harness {
    localStorage.clear();
    if (options.storedPageSize !== undefined) {
      localStorage.setItem(PAGE_SIZE_KEY, options.storedPageSize);
    }
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);

    const filters: StrikeFilter[] = [];
    const deleted: string[] = [];
    const toastErrorSpy = vi.fn();
    const hub = { requestRecentStrikes: vi.fn() };
    let listCalls = 0;
    let strikeTypesCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: AppHubService,
          useValue: hub,
        },
        {
          provide: StrikesApi,
          useValue: {
            getStrikes: (filter: StrikeFilter) => {
              filters.push(filter);
              listCalls++;
              if (options.getStrikesResponse) {
                return options.getStrikesResponse(listCalls);
              }
              if (options.strikesLoadFails || options.failLoad?.()) {
                return throwError(() => new ApiError('failed to fetch strikes'));
              }
              return of({
                items: options.firstRemoved ? [{ ...ITEMS[0], isRemoved: true }, ITEMS[1]] : ITEMS,
                page: filter.page ?? 1,
                pageSize: filter.pageSize ?? 50,
                totalCount: options.totalCount ?? ITEMS.length,
                totalPages: 1,
              } as PaginatedResult<DownloadItemStrikes>);
            },
            getStrikeTypes: () => {
              strikeTypesCalls++;
              if (options.failStrikeTypes?.()) {
                return throwError(() => new ApiError('strike types unavailable'));
              }
              return of(['FailedImport', 'SlowSpeed', 'Stalled']);
            },
            deleteStrikesForItem: (id: string) => {
              deleted.push(id);
              if (options.deleteStrikesFails) {
                return throwError(() => new ApiError('delete failed'));
              }
              return of(undefined);
            },
          },
        },
        {
          provide: ToastService,
          useValue: { error: toastErrorSpy, success: vi.fn() },
        },
        {
          provide: ConfirmService,
          useValue: { confirm: () => Promise.resolve(options.confirmed ?? true) },
        },
      ],
    });

    const fixture = TestBed.createComponent(StrikesComponent);
    fixture.detectChanges();
    return {
      fixture,
      filters,
      deleted,
      toastError: toastErrorSpy,
      strikeTypesCalls: () => strikeTypesCalls,
      hub,
    };
  }

  function lastFilter(filters: StrikeFilter[]): StrikeFilter {
    return filters[filters.length - 1];
  }

  it('shows the Removed badge only on removed items', () => {
    const { fixture } = setup({ firstRemoved: true });
    const rows: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.strike-row__title'));
    const badges = Array.from(fixture.nativeElement.querySelectorAll('app-badge')).map((b) => (b as HTMLElement).textContent!.trim());

    expect(rows).toHaveLength(2);
    expect(badges.filter((b) => b === 'Removed')).toHaveLength(1);
  });

  it('shows no Removed badge for items still present', () => {
    const { fixture } = setup();
    const badges = Array.from(fixture.nativeElement.querySelectorAll('app-badge')).map((b) => (b as HTMLElement).textContent!.trim());

    expect(badges).not.toContain('Removed');
  });

  it('sends only the populated filters to the api', () => {
    const { fixture, filters } = setup();
    const component = fixture.componentInstance;

    expect(filters).toEqual([{ page: 1, pageSize: 50 }]);

    component.selectedType.set('Stalled');
    component.searchQuery.set('release');
    component.applySearch();
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, type: 'Stalled', search: 'release' });

    component.selectedType.set('');
    component.searchQuery.set('');
    component.applySearch();
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50 });
  });

  it('returns to the first page when a filter changes after paging', () => {
    const { fixture, filters } = setup({ totalCount: 120 });
    const component = fixture.componentInstance;

    component.onPageChange(3);
    fixture.detectChanges();
    expect(lastFilter(filters).page).toBe(3);

    component.selectedType.set('Stalled');
    component.onFilterChange();
    fixture.detectChanges();

    expect(component.currentPage()).toBe(1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, type: 'Stalled' });
  });

  it('moves to page one and sends one search request 300 ms after typing on a later page', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;

      component.onPageChange(3);
      fixture.detectChanges();
      const beforeSearch = filters.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch);

      vi.advanceTimersByTime(299);
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch);

      vi.advanceTimersByTime(1);
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch + 1);
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('collapses several keystrokes into one search request 300 ms after the last change', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      const beforeSearch = filters.length;

      component.searchQuery.set('a');
      fixture.detectChanges();
      vi.advanceTimersByTime(100);
      component.searchQuery.set('ab');
      fixture.detectChanges();
      vi.advanceTimersByTime(100);
      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(299);
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch);

      vi.advanceTimersByTime(1);
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch + 1);
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('goes back to page 1 on Enter with unchanged search text', () => {
    const { fixture, filters } = setup({ totalCount: 500 });
    const input: HTMLInputElement = fixture.nativeElement.querySelector('input[type="search"]');
    input.value = 'abc';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();
    fixture.componentInstance.onPageChange(3);
    fixture.detectChanges();
    expect(lastFilter(filters)).toEqual({ page: 3, pageSize: 50, search: 'abc' });

    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, search: 'abc' });
  });

  it('applies the search at once on Enter and cancels the pending wait', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      component.onPageChange(3);
      fixture.detectChanges();
      const beforeSearch = filters.length;

      const input: HTMLInputElement = fixture.nativeElement.querySelector('input[type="search"]');
      input.value = 'abc';
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch);

      input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch + 1);
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, search: 'abc' });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(filters.length).toBe(beforeSearch + 1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('clears the search on page one after 300 ms and returns to page one', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      component.onPageChange(2);
      fixture.detectChanges();
      const beforeClear = filters.length;

      component.searchQuery.set('');
      fixture.detectChanges();
      expect(filters.length).toBe(beforeClear);

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(filters.length).toBe(beforeClear + 1);
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50 });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps page one when searching from page one (control)', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      const beforeSearch = filters.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(300);
      fixture.detectChanges();

      expect(filters.length).toBe(beforeSearch + 1);
      expect(component.currentPage()).toBe(1);
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while a filter change runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      component.onPageChange(2);
      fixture.detectChanges();

      component.searchQuery.set('abc');
      fixture.detectChanges();
      component.selectedType.set('Stalled');
      component.onFilterChange();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, type: 'Stalled' });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, type: 'Stalled', search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while Refresh runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      component.onPageChange(2);
      fixture.detectChanges();

      component.searchQuery.set('abc');
      fixture.detectChanges();
      component.refresh();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastFilter(filters)).toEqual({ page: 2, pageSize: 50 });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('drops a pending search when the component is destroyed', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;
      const beforeSearch = filters.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      fixture.destroy();
      vi.advanceTimersByTime(300);

      expect(filters.length).toBe(beforeSearch);
    } finally {
      vi.useRealTimers();
    }
  });

  it('moves to the last page when the current page is past the end', () => {
    const { fixture, filters } = setup({
      getStrikesResponse: (call) => of({
        items: call === 3 ? ITEMS : [],
        page: call === 2 ? 4 : call === 3 ? 3 : 1,
        pageSize: 50,
        totalCount: 120,
        totalPages: 3,
      } as PaginatedResult<DownloadItemStrikes>),
    });
    const component = fixture.componentInstance;

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(3);
    expect(filters.map((f) => f.page)).toEqual([1, 4, 3]);
  });

  it('returns to page one when the list becomes empty', () => {
    const { fixture, filters } = setup({
      getStrikesResponse: (call) => of({
        items: [],
        page: call === 2 ? 2 : 1,
        pageSize: 50,
        totalCount: call === 1 ? 120 : 0,
        totalPages: call === 1 ? 3 : 0,
      } as PaginatedResult<DownloadItemStrikes>),
    });
    const component = fixture.componentInstance;

    component.onPageChange(2);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(1);
    expect(filters.map((f) => f.page)).toEqual([1, 2, 1]);
  });

  it('keeps a page inside the range after a reload (control)', () => {
    const { fixture, filters } = setup({ totalCount: 120 });
    const component = fixture.componentInstance;

    component.onPageChange(2);
    fixture.detectChanges();
    component.refresh();
    fixture.detectChanges();

    expect(component.currentPage()).toBe(2);
    expect(filters.map((f) => f.page)).toEqual([1, 2, 2]);
  });

  it('leaves the page alone while a load fails (control)', () => {
    const { fixture, filters } = setup({
      getStrikesResponse: (call) => call === 1
        ? of({ items: [], page: 1, pageSize: 50, totalCount: 120, totalPages: 3 } as PaginatedResult<DownloadItemStrikes>)
        : throwError(() => new ApiError('failed to fetch strikes')),
    });
    const component = fixture.componentInstance;

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(4);
    expect(filters.map((f) => f.page)).toEqual([1, 4]);
  });

  it('persists a valid page size and ignores an invalid one', () => {
    const { fixture, filters } = setup({ totalCount: 120 });
    const component = fixture.componentInstance;

    component.onPageChange(3);
    fixture.detectChanges();

    component.onPageSizeChange(25);
    fixture.detectChanges();

    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('25');
    expect(component.pageSize()).toBe(25);
    expect(component.currentPage()).toBe(1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 25 });

    component.onPageSizeChange(0);
    fixture.detectChanges();

    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('25');
    expect(component.pageSize()).toBe(25);
  });

  it('starts from the page size stored for this page', () => {
    const { fixture, filters } = setup({ storedPageSize: '10' });

    expect(fixture.componentInstance.pageSize()).toBe(10);
    expect(filters[0].pageSize).toBe(10);
  });

  it('prepends an all-types entry and spaces out the type names', () => {
    const { fixture } = setup();

    expect(fixture.componentInstance.typeOptions()).toEqual([
      { label: 'All Types', value: '' },
      { label: 'Failed Import', value: 'FailedImport' },
      { label: 'Slow Speed', value: 'SlowSpeed' },
      { label: 'Stalled', value: 'Stalled' },
    ]);
  });

  it('expands a single row at a time and renders its formatted byte count', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.toggleExpand('item-1');
    fixture.detectChanges();

    expect(component.expandedId()).toBe('item-1');
    expect(fixture.nativeElement.querySelectorAll('.strike-row--expanded')).toHaveLength(1);
    expect(
      (fixture.nativeElement.querySelector('.strike-table__bytes') as HTMLElement).textContent!.trim(),
    ).toBe('1.5 KB');

    component.toggleExpand('item-2');
    fixture.detectChanges();
    expect(component.expandedId()).toBe('item-2');
    expect(
      (fixture.nativeElement.querySelector('.strike-table__bytes') as HTMLElement).textContent!.trim(),
    ).toBe('-');

    component.toggleExpand('item-2');
    fixture.detectChanges();
    expect(component.expandedId()).toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.strike-row--expanded')).toHaveLength(0);
  });

  it('prevents Space scrolling and repeated toggles on the row', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const main = fixture.nativeElement.querySelector('.strike-row__main') as HTMLElement;
    const press = (key: string, repeat = false): KeyboardEvent => {
      const event = new KeyboardEvent('keydown', { key, repeat, bubbles: true, cancelable: true });
      main.dispatchEvent(event);
      fixture.detectChanges();
      return event;
    };

    const repeatEnter = press('Enter', true);
    expect(repeatEnter.defaultPrevented).toBe(false);
    expect(component.expandedId()).toBeNull();

    const opened = press(' ');
    expect(opened.defaultPrevented).toBe(true);
    expect(component.expandedId()).toBe('item-1');

    const held = press(' ', true);
    expect(held.defaultPrevented).toBe(true);
    expect(component.expandedId()).toBe('item-1');

    press('Enter', true);
    expect(component.expandedId()).toBe('item-1');
  });

  it('keeps the delete button working and outside the row toggle', async () => {
    const { fixture, deleted } = setup({ confirmed: true });
    const component = fixture.componentInstance;
    const button = fixture.nativeElement.querySelector('.strike-row__delete') as HTMLButtonElement;

    for (const key of [' ', 'Enter']) {
      const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
      button.dispatchEvent(event);
      fixture.detectChanges();
      expect(event.defaultPrevented).toBe(false);
    }
    expect(component.expandedId()).toBeNull();

    button.click();
    await Promise.resolve();
    fixture.detectChanges();

    expect(deleted).toEqual(['item-1']);
    expect(component.expandedId()).toBeNull();
  });

  it('deletes the strikes of an item and reloads the list once confirmed', async () => {
    const { fixture, filters, deleted } = setup({ confirmed: true });
    const before = filters.length;

    await fixture.componentInstance.deleteItemStrikes(ITEMS[0]);
    fixture.detectChanges();

    expect(deleted).toEqual(['item-1']);
    expect(filters.length).toBe(before + 1);
  });

  it('asks the hub for recent strikes after deleting an item\'s strikes', async () => {
    const { fixture, hub } = setup({ confirmed: true });

    await fixture.componentInstance.deleteItemStrikes(ITEMS[0]);
    fixture.detectChanges();

    expect(hub.requestRecentStrikes).toHaveBeenCalledExactlyOnceWith();
  });

  it('asks the hub for no recent strikes when the delete fails (control)', async () => {
    const { fixture, hub } = setup({ deleteStrikesFails: true });

    await fixture.componentInstance.deleteItemStrikes(ITEMS[0]);
    fixture.detectChanges();

    expect(hub.requestRecentStrikes).not.toHaveBeenCalled();
  });

  it('deletes nothing when the confirmation is dismissed', async () => {
    const { fixture, filters, deleted } = setup({ confirmed: false });
    const before = filters.length;

    await fixture.componentInstance.deleteItemStrikes(ITEMS[0]);
    fixture.detectChanges();

    expect(deleted).toEqual([]);
    expect(filters.length).toBe(before);
  });

  it('polls the list while alive and stops polling once destroyed', () => {
    vi.useFakeTimers();
    const { fixture, filters } = setup();
    const afterInit = filters.length;

    vi.advanceTimersByTime(10_000);
    fixture.detectChanges();
    expect(filters.length).toBe(afterInit + 1);

    fixture.destroy();
    vi.advanceTimersByTime(30_000);

    expect(filters.length).toBe(afterInit + 1);
  });

  it('sends no poll request while the document is hidden', () => {
    vi.useFakeTimers();
    Object.defineProperty(document, 'hidden', { value: true, configurable: true });
    try {
      const { fixture, filters } = setup();
      const before = filters.length;

      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();

      expect(filters.length).toBe(before);
    } finally {
      Reflect.deleteProperty(document, 'hidden');
      vi.useRealTimers();
    }
  });

  it('reloads once when the tab becomes visible again', () => {
    vi.useFakeTimers();
    Object.defineProperty(document, 'hidden', { value: true, configurable: true });
    try {
      const { fixture, filters } = setup();
      const before = filters.length;
      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();
      expect(filters.length).toBe(before);

      Object.defineProperty(document, 'hidden', { value: false, configurable: true });
      document.dispatchEvent(new Event('visibilitychange'));
      fixture.detectChanges();

      expect(filters.length).toBe(before + 1);
    } finally {
      Reflect.deleteProperty(document, 'hidden');
      vi.useRealTimers();
    }
  });

  it('toasts the backend message when deleting strikes fails', async () => {
    const { fixture, toastError } = setup({ deleteStrikesFails: true });
    const component = fixture.componentInstance;

    await component.deleteItemStrikes(ITEMS[0]);
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('delete failed');
  });

  it('toasts once while repeated polls keep failing', () => {
    vi.useFakeTimers();
    try {
      const { fixture, toastError } = setup({ failLoad: () => true });

      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();
      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();

      expect(toastError).toHaveBeenCalledTimes(1);
      expect(toastError).toHaveBeenCalledWith('Failed to load strikes: failed to fetch strikes');
    } finally {
      vi.useRealTimers();
    }
  });

  it('toasts again on the second failure after a successful load (control)', () => {
    vi.useFakeTimers();
    try {
      let fail = false;
      const { fixture, toastError } = setup({ failLoad: () => fail });

      fail = true;
      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();
      expect(toastError).toHaveBeenCalledTimes(1);

      fail = false;
      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();
      expect(toastError).toHaveBeenCalledTimes(1);

      fail = true;
      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();
      expect(toastError).toHaveBeenCalledTimes(2);
    } finally {
      vi.useRealTimers();
    }
  });

  it('toasts again when Refresh fails after a failed load (control)', () => {
    const { fixture, toastError } = setup({ failLoad: () => true });
    expect(toastError).toHaveBeenCalledTimes(1);

    fixture.componentInstance.refresh();
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledTimes(2);
  });

  it('toasts again when Retry fails again (control)', () => {
    const { fixture, toastError } = setup({ failLoad: () => true });
    expect(toastError).toHaveBeenCalledTimes(1);

    fixture.componentInstance.retry();
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledTimes(2);
  });

  it('toasts the error message when loading strikes fails', () => {
    const { fixture, toastError } = setup({ strikesLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load strikes: failed to fetch strikes');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('shows no empty state while the first load is still pending', () => {
    const pending = new Subject<PaginatedResult<DownloadItemStrikes>>();
    const { fixture } = setup({ getStrikesResponse: () => pending });

    expect(fixture.nativeElement.querySelector('app-empty-state')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('No strikes');
  });

  it('shows the empty state after an empty strike list loads', () => {
    const { fixture } = setup({
      getStrikesResponse: () => of({ items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 1 }),
    });

    expect(fixture.nativeElement.textContent).toContain('No strikes');
    expect(fixture.nativeElement.textContent).toContain('No download items have active strikes.');
  });

  it('shows a load error state instead of the empty state and hides the count and paginator', () => {
    const { fixture } = setup({ strikesLoadFails: true });
    const element: HTMLElement = fixture.nativeElement;

    expect(element.textContent).toContain('Could not load strikes');
    expect(element.textContent).toContain('The server returned an error. Check the connection and try again.');
    expect(element.querySelector('app-empty-state button')?.textContent?.trim()).toBe('Retry');
    expect(element.textContent).not.toContain('No strikes');
    expect(element.querySelector('.strike-count')).toBeNull();
    expect(element.querySelector('app-paginator')).toBeNull();
  });

  it('reloads the strikes and clears the error when Retry is clicked', () => {
    let fail = true;
    const { fixture, filters } = setup({ failLoad: () => fail });
    const before = filters.length;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;

    fail = false;
    retry.click();
    fixture.detectChanges();

    expect(filters.length).toBe(before + 1);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load strikes');
    expect(fixture.nativeElement.textContent).toContain('Some Release 1080p');
    expect(fixture.nativeElement.querySelector('.strike-count')).not.toBeNull();
  });

  it('reloads the failed strike types when Retry recovers the list', () => {
    let fail = true;
    const { fixture, strikeTypesCalls } = setup({
      failLoad: () => fail,
      failStrikeTypes: () => fail,
    });
    const component = fixture.componentInstance;

    expect(strikeTypesCalls()).toBe(1);
    expect(component.typeOptions()).toEqual([{ label: 'All Types', value: '' }]);

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(strikeTypesCalls()).toBe(2);
    expect(component.typeOptions()).toEqual([
      { label: 'All Types', value: '' },
      { label: 'Failed Import', value: 'FailedImport' },
      { label: 'Slow Speed', value: 'SlowSpeed' },
      { label: 'Stalled', value: 'Stalled' },
    ]);
  });

  it('keeps loaded strike types without refetching them when Retry reloads the list', () => {
    let fail = true;
    const { fixture, strikeTypesCalls } = setup({ failLoad: () => fail });
    const typesBefore = strikeTypesCalls();

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(strikeTypesCalls()).toBe(typesBefore);
  });

  it('keeps the error state shown while a poll is still pending after a failed load', async () => {
    vi.useFakeTimers();
    const pending = new Subject<PaginatedResult<DownloadItemStrikes>>();
    const { fixture, filters } = setup({
      getStrikesResponse: (call) => (call === 1 ? throwError(() => new ApiError('failed to fetch strikes')) : pending),
    });
    const before = filters.length;

    expect(fixture.nativeElement.textContent).toContain('Could not load strikes');

    vi.advanceTimersByTime(10_000);
    fixture.detectChanges();

    expect(filters.length).toBe(before + 1);
    expect(fixture.nativeElement.textContent).toContain('Could not load strikes');
    expect(fixture.nativeElement.textContent).not.toContain('No strikes');
    expect(fixture.nativeElement.querySelector('.strike-count')).toBeNull();

    pending.next({ items: ITEMS, page: 1, pageSize: 50, totalCount: 2, totalPages: 1 });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).not.toContain('Could not load strikes');
    expect(fixture.nativeElement.textContent).toContain('Some Release 1080p');
  });

  it('shows the error state instead of the empty state when a poll fails after a successful load', () => {
    vi.useFakeTimers();
    const { fixture } = setup({
      getStrikesResponse: (call) => (call === 1
        ? of({ items: ITEMS, page: 1, pageSize: 50, totalCount: 2, totalPages: 1 })
        : throwError(() => new ApiError('failed to fetch strikes'))),
    });

    expect(fixture.nativeElement.textContent).toContain('Some Release 1080p');

    vi.advanceTimersByTime(10_000);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Could not load strikes');
    expect(fixture.nativeElement.textContent).not.toContain('No strikes');
    expect(fixture.nativeElement.querySelector('.strike-count')).toBeNull();
    expect(fixture.nativeElement.querySelector('app-paginator')).toBeNull();
  });
});
