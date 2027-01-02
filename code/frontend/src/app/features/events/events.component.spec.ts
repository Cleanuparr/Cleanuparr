vi.mock('@unovis/angular', async () => (await import('../../../testing/unovis.stub')).createUnovisStub());

import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Location } from '@angular/common';
import { SpyLocation, provideLocationMocks } from '@angular/common/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
import { EventsApi } from '@core/api/events.api';
import { ToastService } from '@core/services/toast.service';
import { AppEvent, EventFilter, EventTypeTimelineResponse } from '@core/models/event.models';
import { PaginatedResult } from '@core/models/pagination.model';
import { PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { EventsComponent } from './events.component';
import { IntersectionObserverStub } from '../../../testing/intersection-observer.stub';
import { parseCsv } from '../../../testing/csv-parser';

const PAGE_SIZE_KEY = PAGE_SIZE_STORAGE_KEYS.events;

const EMPTY_TIMELINE: EventTypeTimelineResponse = { types: [], buckets: [] };

function appEvent(overrides: Partial<AppEvent> & { id: string }): AppEvent {
  return {
    timestamp: new Date('2026-07-30T12:00:00Z'),
    eventType: 'StalledStrike',
    message: 'Download stalled',
    severity: 'Warning',
    isDryRun: false,
    ...overrides,
  };
}

const EVENTS: AppEvent[] = [
  appEvent({
    id: 'event-1',
    itemTitle: 'Some "quoted" release',
    strikeCount: 2,
    failedImportReasons: ['no files', 'unpack failed'],
    jobRunId: 'run-a',
  }),
  appEvent({
    id: 'event-2',
    eventType: 'QueueItemDeleted',
    severity: 'Error',
    message: 'Removed from queue',
  }),
];

const RUN_EVENTS: AppEvent[] = [
  appEvent({ id: 'event-a', message: 'Run A event', jobRunId: 'run-a' }),
  appEvent({ id: 'event-b', message: 'Run B event', eventType: 'QueueItemDeleted', severity: 'Error', jobRunId: 'run-b' }),
];

interface Harness {
  fixture: ComponentFixture<EventsComponent>;
  filters: EventFilter[];
  toastError: ReturnType<typeof vi.fn>;
  toastSuccess: ReturnType<typeof vi.fn>;
  severitiesCalls: () => number;
  typeCalls: () => number;
  timelineCalls: () => number;
}

describe('EventsComponent', () => {
  afterEach(() => {
    Reflect.deleteProperty(document, 'hidden');
    vi.unstubAllGlobals();
    vi.useRealTimers();
    vi.restoreAllMocks();
    delete (navigator as { clipboard?: Clipboard }).clipboard;
    localStorage.clear();
  });

  function stubClipboard(writeText: () => Promise<void>): void {
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText },
      configurable: true,
    });
  }

  function setup(options: {
    storedPageSize?: string;
    totalCount?: number;
    eventsLoadFails?: boolean;
    failLoad?: () => boolean;
    severitiesLoadFails?: boolean;
    typesLoadFails?: boolean;
    failSeverities?: () => boolean;
    failTypes?: () => boolean;
    events?: AppEvent[];
    getEventsResponse?: (call: number) => Observable<PaginatedResult<AppEvent>>;
  } = {}): Harness {
    localStorage.clear();
    if (options.storedPageSize !== undefined) {
      localStorage.setItem(PAGE_SIZE_KEY, options.storedPageSize);
    }
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);
    vi.stubGlobal('matchMedia', () => ({ matches: false }));

    const filters: EventFilter[] = [];
    const toastErrorSpy = vi.fn();
    const toastSuccessSpy = vi.fn();
    let severitiesCalls = 0;
    let typeCalls = 0;
    let timelineCalls = 0;
    let eventsCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: EventsApi,
          useValue: {
            getEvents: (filter: EventFilter) => {
              filters.push(filter);
              eventsCalls++;
              if (options.getEventsResponse) {
                return options.getEventsResponse(eventsCalls);
              }
              if (options.eventsLoadFails || options.failLoad?.()) {
                return throwError(() => new ApiError('failed to fetch events'));
              }
              return of({
                items: options.events ?? EVENTS,
                page: filter.page ?? 1,
                pageSize: filter.pageSize ?? 50,
                totalCount: options.totalCount ?? (options.events ?? EVENTS).length,
                totalPages: 1,
              } as PaginatedResult<AppEvent>);
            },
            getSeverities: () => {
              severitiesCalls++;
              if (options.severitiesLoadFails || options.failSeverities?.()) {
                return throwError(() => new ApiError('severities error'));
              }
              return of(['Information', 'Warning', 'Error']);
            },
            getEventTypes: () => {
              typeCalls++;
              if (options.typesLoadFails || options.failTypes?.()) {
                return throwError(() => new ApiError('types error'));
              }
              return of(['StalledStrike', 'QueueItemDeleted']);
            },
            getEventTypeTimeline: () => {
              timelineCalls++;
              return of(EMPTY_TIMELINE);
            },
          },
        },
        {
          provide: ToastService,
          useValue: { error: toastErrorSpy, success: toastSuccessSpy },
        },
      ],
    });

    const fixture = TestBed.createComponent(EventsComponent);
    fixture.detectChanges();
    return {
      fixture,
      filters,
      toastError: toastErrorSpy,
      toastSuccess: toastSuccessSpy,
      severitiesCalls: () => severitiesCalls,
      typeCalls: () => typeCalls,
      timelineCalls: () => timelineCalls,
    };
  }

  interface RoutedHarness {
    harness: RouterTestingHarness;
    component: EventsComponent;
    router: Router;
    location: SpyLocation;
    filters: EventFilter[];
  }

  async function setupRouted(events: AppEvent[] = RUN_EVENTS, initialUrl = '/events'): Promise<RoutedHarness> {
    const filters: EventFilter[] = [];
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);
    vi.stubGlobal('matchMedia', () => ({ matches: false }));

    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'events', component: EventsComponent }]),
        provideLocationMocks(),
        {
          provide: EventsApi,
          useValue: {
            getEvents: (filter: EventFilter) => {
              filters.push({ ...filter });
              const matching = events.filter((event) =>
                (!filter.jobRunId || event.jobRunId === filter.jobRunId) &&
                (!filter.severity || event.severity === filter.severity),
              );
              return of({
                items: matching,
                page: filter.page ?? 1,
                pageSize: filter.pageSize ?? 50,
                totalCount: matching.length,
                totalPages: 1,
              } as PaginatedResult<AppEvent>);
            },
            getSeverities: () => of(['Information', 'Warning', 'Error']),
            getEventTypes: () => of(['StalledStrike', 'QueueItemDeleted']),
            getEventTypeTimeline: () => of(EMPTY_TIMELINE),
          },
        },
        {
          provide: ToastService,
          useValue: { error: vi.fn(), success: vi.fn() },
        },
      ],
    });

    const harness = await RouterTestingHarness.create(initialUrl);
    const component = harness.routeDebugElement!.componentInstance as EventsComponent;
    const router = TestBed.inject(Router);
    router.initialNavigation();
    const location = TestBed.inject(Location) as unknown as SpyLocation;
    return { harness, component, router, location, filters };
  }

  function lastFilter(filters: EventFilter[]): EventFilter {
    return filters[filters.length - 1];
  }

  function messagesOf(component: EventsComponent): string[] {
    return component.events().map((event) => event.message);
  }

  it('sends only the populated filters to the api', () => {
    const { fixture, filters } = setup();
    const component = fixture.componentInstance;

    expect(filters).toEqual([{ page: 1, pageSize: 50 }]);

    component.selectedSeverity.set('Error');
    component.selectedType.set('QueueItemDeleted');
    component.searchQuery.set('stalled');
    component.applySearch();
    component.fromDate.set('2026-07-01T00:00');
    component.toDate.set('2026-07-31T00:00');
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({
      page: 1,
      pageSize: 50,
      severity: 'Error',
      eventType: 'QueueItemDeleted',
      search: 'stalled',
      fromDate: new Date(2026, 6, 1, 0, 0).toISOString(),
      toDate: new Date(2026, 6, 31, 0, 0).toISOString(),
    });

    component.selectedSeverity.set('');
    component.selectedType.set('');
    component.searchQuery.set('');
    component.applySearch();
    component.fromDate.set('');
    component.toDate.set('');
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50 });
  });

  it('turns a preset time range into a UTC from date and clears it for any time', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date(Date.UTC(2026, 6, 31, 12, 0)));
    try {
      const { fixture, filters } = setup();
      const component = fixture.componentInstance;

      component.timeRange.set('24');
      component.onTimeRangeChange();
      fixture.detectChanges();

      expect(lastFilter(filters).fromDate).toBe('2026-07-30T12:00:00.000Z');
      expect(lastFilter(filters).toDate).toBeUndefined();
      expect(fixture.nativeElement.querySelector('input[type="datetime-local"]')).toBeNull();

      component.timeRange.set('');
      component.onTimeRangeChange();
      fixture.detectChanges();

      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50 });
    } finally {
      vi.useRealTimers();
    }
  });

  it('moves a preset window forward when the page polls', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date(Date.UTC(2026, 6, 31, 12, 0)));
    try {
      const { fixture, filters } = setup();
      const component = fixture.componentInstance;

      component.timeRange.set('24');
      component.onTimeRangeChange();
      fixture.detectChanges();
      component.refresh();
      vi.setSystemTime(new Date(Date.UTC(2026, 6, 31, 13, 0)));
      component.refresh();
      fixture.detectChanges();

      expect(lastFilter(filters).fromDate).toBe('2026-07-30T13:00:00.000Z');
    } finally {
      vi.useRealTimers();
    }
  });

  it('shows the date inputs only for a custom range and keeps typed dates', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const dateInputs = (): number => fixture.nativeElement.querySelectorAll('input[type="datetime-local"]').length;

    expect(dateInputs()).toBe(0);

    component.fromDate.set('2026-07-01T00:00');
    component.timeRange.set('custom');
    component.onTimeRangeChange();
    fixture.detectChanges();

    expect(dateInputs()).toBe(2);
    expect(component.fromDate()).toBe('2026-07-01T00:00');
  });

  it('returns to the first page when a filter changes after paging', () => {
    const { fixture, filters } = setup({ totalCount: 500 });
    const component = fixture.componentInstance;

    component.onPageChange(4);
    fixture.detectChanges();
    expect(lastFilter(filters).page).toBe(4);

    component.selectedSeverity.set('Error');
    component.onFilterChange();
    fixture.detectChanges();

    expect(component.currentPage()).toBe(1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, severity: 'Error' });
  });

  it('moves to page one and sends one search request 300 ms after typing on a later page', () => {
    vi.useFakeTimers();
    try {
      const { fixture, filters } = setup({ totalCount: 500 });
      const component = fixture.componentInstance;

      component.onPageChange(3);
      fixture.detectChanges();
      expect(lastFilter(filters).page).toBe(3);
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
      component.selectedSeverity.set('Error');
      component.onFilterChange();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, severity: 'Error' });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, severity: 'Error', search: 'abc' });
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

  it('counts only the applied search as an active filter', () => {
    vi.useFakeTimers();
    try {
      const { fixture } = setup({ events: [] });
      const component = fixture.componentInstance;

      expect(component.hasFilters()).toBe(false);

      component.searchQuery.set('stalled');
      fixture.detectChanges();
      expect(component.hasFilters()).toBe(false);

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(component.hasFilters()).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });

  it('filters by a job run and drops the filter again, resetting the page each time', async () => {
    const { fixture, filters } = setup({ totalCount: 500 });
    const component = fixture.componentInstance;

    component.onPageChange(2);
    fixture.detectChanges();

    await component.filterByJobRunId('run-a');
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, jobRunId: 'run-a' });
    expect(fixture.nativeElement.querySelector('.active-filter')).not.toBeNull();

    component.onPageChange(2);
    fixture.detectChanges();
    await component.clearJobRunFilter();
    fixture.detectChanges();

    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50 });
    expect(fixture.nativeElement.querySelector('.active-filter')).toBeNull();
  });

  it('moves to the last page when the current page is past the end', () => {
    const { fixture, filters } = setup({
      getEventsResponse: (call) => of({
        items: call === 3 ? EVENTS : [],
        page: call === 2 ? 4 : call === 3 ? 3 : 1,
        pageSize: 50,
        totalCount: 120,
        totalPages: 3,
      } as PaginatedResult<AppEvent>),
    });
    const component = fixture.componentInstance;

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(3);
    expect(filters.map((f) => f.page)).toEqual([1, 4, 3]);
  });

  it('returns to page one when the list becomes empty', () => {
    const { fixture, filters } = setup({
      getEventsResponse: (call) => of({
        items: [],
        page: call === 2 ? 2 : 1,
        pageSize: 50,
        totalCount: call === 1 ? 120 : 0,
        totalPages: call === 1 ? 3 : 0,
      } as PaginatedResult<AppEvent>),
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

  it('reloads the activity chart when Refresh is clicked', () => {
    const { fixture, timelineCalls } = setup();
    expect(timelineCalls()).toBe(1);

    const refresh = Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button')).find(
      (el) => el.textContent!.trim() === 'Refresh',
    )!;
    refresh.click();
    fixture.detectChanges();

    expect(timelineCalls()).toBe(2);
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

  it('does not reload the activity chart on the poll (control)', () => {
    vi.useFakeTimers();
    try {
      const { fixture, timelineCalls, filters } = setup();
      const before = filters.length;

      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();

      expect(filters.length).toBe(before + 1);
      expect(timelineCalls()).toBe(1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('leaves the page alone while a load fails (control)', () => {
    const { fixture, filters } = setup({
      getEventsResponse: (call) => call === 1
        ? of({ items: [], page: 1, pageSize: 50, totalCount: 120, totalPages: 3 } as PaginatedResult<AppEvent>)
        : throwError(() => new ApiError('failed to fetch events')),
    });
    const component = fixture.componentInstance;

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(4);
    expect(filters.map((f) => f.page)).toEqual([1, 4]);
  });

  it('loads the filtered list once from a job run parameter on start', async () => {
    const { harness, component, filters, location } = await setupRouted(RUN_EVENTS, '/events?jobRunId=run-a');
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(component.selectedJobRunId()).toBe('run-a');
    expect(filters).toEqual([{ page: 1, pageSize: 50, jobRunId: 'run-a' }]);
    expect(messagesOf(component)).toEqual(['Run A event']);
    expect(component.freshIds().size).toBe(0);
    expect(location.path()).toBe('/events?jobRunId=run-a');
    expect(harness.fixture.nativeElement.querySelector('.active-filter')).not.toBeNull();
  });

  it('sends one page one list request when a run id is clicked and keeps other parameters and the fragment', async () => {
    const { harness, component, filters, location } = await setupRouted(RUN_EVENTS, '/events?other=keep#section');
    component.onPageChange(2);
    harness.detectChanges();
    await harness.fixture.whenStable();
    component.toggleExpand('event-a');
    harness.detectChanges();
    const before = filters.length;

    (harness.fixture.nativeElement.querySelector('.event-row__run-id') as HTMLButtonElement).click();

    await vi.waitFor(() => {
      expect(location.path()).toBe('/events?other=keep&jobRunId=run-a#section');
    });
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(filters).toHaveLength(before + 1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, jobRunId: 'run-a' });
    expect(component.currentPage()).toBe(1);
    expect(component.freshIds().size).toBe(0);
    expect(messagesOf(component)).toEqual(['Run A event']);
    expect(harness.fixture.nativeElement.textContent).toContain('Run A event');
  });

  it('sends one page one list request when the job run filter is cleared and keeps other parameters and the fragment', async () => {
    const { harness, component, filters, location } = await setupRouted(RUN_EVENTS, '/events?jobRunId=run-a&other=keep#section');
    component.onPageChange(2);
    harness.detectChanges();
    await harness.fixture.whenStable();
    const before = filters.length;

    (harness.fixture.nativeElement.querySelector('.active-filter button') as HTMLButtonElement).click();

    await vi.waitFor(() => {
      expect(location.path()).toBe('/events?other=keep#section');
    });
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(filters).toHaveLength(before + 1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50 });
    expect(component.selectedJobRunId()).toBeNull();
    expect(component.currentPage()).toBe(1);
    expect(messagesOf(component)).toEqual(['Run A event', 'Run B event']);
    expect(harness.fixture.nativeElement.querySelector('.active-filter')).toBeNull();
  });

  it('changes the filter and loads the list once on Back and Forward', async () => {
    const { harness, component, filters, location } = await setupRouted(RUN_EVENTS, '/events?jobRunId=run-a');
    await component.filterByJobRunId('run-b');
    harness.detectChanges();
    await harness.fixture.whenStable();
    component.onPageChange(2);
    harness.detectChanges();
    await harness.fixture.whenStable();
    const beforeBack = filters.length;

    location.back();
    await vi.waitFor(() => {
      expect(component.selectedJobRunId()).toBe('run-a');
    });
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(filters).toHaveLength(beforeBack + 1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, jobRunId: 'run-a' });
    expect(messagesOf(component)).toEqual(['Run A event']);

    location.forward();
    await vi.waitFor(() => {
      expect(component.selectedJobRunId()).toBe('run-b');
    });
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(filters).toHaveLength(beforeBack + 2);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, jobRunId: 'run-b' });
    expect(messagesOf(component)).toEqual(['Run B event']);
  });

  it('adds no history entry and sends no request when the same job run filter is applied again', async () => {
    const { harness, component, filters, location } = await setupRouted(RUN_EVENTS, '/events?jobRunId=run-a');
    harness.detectChanges();
    await harness.fixture.whenStable();
    const changes = location.urlChanges.length;
    const requests = filters.length;

    await component.filterByJobRunId('run-a');
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(location.urlChanges.length).toBe(changes);
    expect(location.path()).toBe('/events?jobRunId=run-a');
    expect(filters.length).toBe(requests);
  });

  it('keeps the other filters, the page size, the scroll position and the expanded row when the address changes', async () => {
    const { harness, component, filters, location } = await setupRouted(RUN_EVENTS, '/events');
    component.selectedSeverity.set('Warning');
    component.onFilterChange();
    harness.detectChanges();
    await harness.fixture.whenStable();
    component.onPageSizeChange(25);
    harness.detectChanges();
    await harness.fixture.whenStable();
    component.toggleExpand('event-a');
    harness.detectChanges();
    const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => undefined);
    const before = filters.length;

    (harness.fixture.nativeElement.querySelector('.event-row__run-id') as HTMLButtonElement).click();

    await vi.waitFor(() => {
      expect(location.path()).toBe('/events?jobRunId=run-a');
    });
    harness.detectChanges();
    await harness.fixture.whenStable();

    expect(filters).toHaveLength(before + 1);
    expect(lastFilter(filters)).toEqual({
      page: 1,
      pageSize: 25,
      severity: 'Warning',
      jobRunId: 'run-a',
    });
    expect(component.selectedSeverity()).toBe('Warning');
    expect(component.pageSize()).toBe(25);
    expect(harness.routeDebugElement!.componentInstance).toBe(component);
    expect(scrollTo).not.toHaveBeenCalled();
    expect(component.expandedId()).toBe('event-a');
    expect(harness.fixture.nativeElement.querySelectorAll('.event-row--expanded')).toHaveLength(1);
  });

  it('polls the list with the current job run filter', async () => {
    vi.useFakeTimers();
    try {
      const { harness, component, filters } = await setupRouted(RUN_EVENTS, '/events');
      await component.filterByJobRunId('run-a');
      harness.detectChanges();
      await harness.fixture.whenStable();
      const before = filters.length;

      vi.advanceTimersByTime(10_000);
      harness.detectChanges();

      expect(filters).toHaveLength(before + 1);
      expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 50, jobRunId: 'run-a' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the View Logs link pointing at the logs page with the job run id', async () => {
    const { harness, component } = await setupRouted(RUN_EVENTS, '/events');
    component.toggleExpand('event-a');
    harness.detectChanges();

    const link = harness.fixture.nativeElement.querySelector('.event-row__run-id-link') as HTMLAnchorElement;
    expect(link.getAttribute('href')).toBe('/logs?jobRunId=run-a');
  });

  it('persists a valid page size and ignores an invalid one', () => {
    const { fixture, filters } = setup({ totalCount: 500 });
    const component = fixture.componentInstance;

    component.onPageChange(3);
    fixture.detectChanges();

    component.onPageSizeChange(25);
    fixture.detectChanges();

    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('25');
    expect(component.currentPage()).toBe(1);
    expect(lastFilter(filters)).toEqual({ page: 1, pageSize: 25 });

    component.onPageSizeChange(-5);
    fixture.detectChanges();
    expect(component.pageSize()).toBe(25);
    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('25');
  });

  it('starts from the page size stored for this page', () => {
    const { fixture, filters } = setup({ storedPageSize: '25' });

    expect(fixture.componentInstance.pageSize()).toBe(25);
    expect(filters[0].pageSize).toBe(25);
  });

  it('prepends the all entries to the severity and type options and spaces out the type names', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    expect(component.severityOptions()).toEqual([
      { label: 'All Severities', value: '' },
      { label: 'Information', value: 'Information' },
      { label: 'Warning', value: 'Warning' },
      { label: 'Error', value: 'Error' },
    ]);
    expect(component.typeOptions()).toEqual([
      { label: 'All Types', value: '' },
      { label: 'Stalled Strike', value: 'StalledStrike' },
      { label: 'Queue Item Deleted', value: 'QueueItemDeleted' },
    ]);
  });

  it('builds the event details, skipping absent values, joining lists and caching the result', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    const details = component.eventDetails(EVENTS[0]);
    expect(details).toEqual([
      { label: 'Item', value: 'Some "quoted" release' },
      { label: 'Strike count', value: '2' },
      { label: 'Failed import reasons', value: 'no files, unpack failed' },
    ]);
    expect(component.eventDetails(EVENTS[0])).toBe(details);

    expect(component.eventDetails(EVENTS[1])).toEqual([]);
    const orphaned = appEvent({
      id: 'event-4',
      eventType: 'OrphanedFileMoved',
      orphanedSourcePath: '/downloads/leftover',
      orphanedDestinationPath: '/downloads/orphaned/leftover',
    });
    expect(component.eventDetails(orphaned)).toEqual([
      { label: 'Source', value: '/downloads/leftover' },
      { label: 'Destination', value: '/downloads/orphaned/leftover' },
    ]);
    expect(component.isExpandable(EVENTS[0])).toBe(true);
    expect(component.isExpandable(EVENTS[1])).toBe(false);
    expect(component.isExpandable(appEvent({ id: 'event-3', instanceType: 'Sonarr' }))).toBe(true);
  });

  it('expands one row at a time and renders its details', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.toggleExpand('event-1');
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('.event-row--expanded')).toHaveLength(1);
    const values = Array.from(fixture.nativeElement.querySelectorAll('.event-row__data-value')).map((el) =>
      (el as HTMLElement).textContent!.trim(),
    );
    expect(values).toEqual(['Some "quoted" release', '2', 'no files, unpack failed']);

    component.toggleExpand('event-1');
    fixture.detectChanges();
    expect(component.expandedId()).toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.event-row--expanded')).toHaveLength(0);
  });

  it('exports the loaded events as csv with escaped quotes and closes the export menu', async () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const blobs: Blob[] = [];
    const originalCreate = URL.createObjectURL;
    const originalRevoke = URL.revokeObjectURL;
    URL.createObjectURL = (obj: Blob | MediaSource): string => {
      blobs.push(obj as Blob);
      return 'blob:stub';
    };
    URL.revokeObjectURL = (): void => undefined;
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);

    try {
      component.showExportMenu.set(true);
      component.exportEvents('csv');
      fixture.detectChanges();

      expect(component.showExportMenu()).toBe(false);
      expect(blobs).toHaveLength(1);
      const lines = (await blobs[0].text()).split('\n');
      expect(lines[0].startsWith('"Timestamp","Severity","EventType","Message","Item"')).toBe(true);
      expect(lines[1]).toContain('"Download stalled","Some ""quoted"" release"');
      expect(lines[2]).toContain('"QueueItemDeleted","Removed from queue",""');
    } finally {
      URL.createObjectURL = originalCreate;
      URL.revokeObjectURL = originalRevoke;
    }
  });

  it('keeps commas, quotes and line breaks inside their csv columns', async () => {
    const event = appEvent({
      id: 'event-csv',
      timestamp: new Date('2026-07-30T12:00:00Z'),
      severity: 'Warning',
      eventType: 'StalledStrike',
      message: 'line one\nline two, "check"',
      itemTitle: 'Some "quoted", release',
      itemHash: 'hash-1',
      trackingId: 'track-1',
      jobRunId: 'run-csv',
      instanceType: 'Sonarr',
      instanceUrl: 'http://sonarr.local:8989/, "main"',
      downloadClientType: 'qBittorrent',
      downloadClientName: 'Seed, "box"',
    });
    const { fixture } = setup({ events: [event] });
    const blobs: Blob[] = [];
    const originalCreate = URL.createObjectURL;
    const originalRevoke = URL.revokeObjectURL;
    URL.createObjectURL = (obj: Blob | MediaSource): string => {
      blobs.push(obj as Blob);
      return 'blob:stub';
    };
    URL.revokeObjectURL = (): void => undefined;
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);

    try {
      fixture.componentInstance.exportEvents('csv');
      fixture.detectChanges();

      const rows = parseCsv(await blobs[0].text());
      expect(rows).toHaveLength(2);
      expect(rows[0]).toEqual([
        'Timestamp',
        'Severity',
        'EventType',
        'Message',
        'Item',
        'Hash',
        'TrackingId',
        'JobRunId',
        'InstanceType',
        'InstanceUrl',
        'DownloadClientType',
        'DownloadClientName',
      ]);
      expect(rows[1]).toEqual([
        String(event.timestamp),
        'Warning',
        'StalledStrike',
        'line one\nline two, "check"',
        'Some "quoted", release',
        'hash-1',
        'track-1',
        'run-csv',
        'Sonarr',
        'http://sonarr.local:8989/, "main"',
        'qBittorrent',
        'Seed, "box"',
      ]);
    } finally {
      URL.createObjectURL = originalCreate;
      URL.revokeObjectURL = originalRevoke;
    }
  });

  it('prefixes a formula-like item title with a quote so spreadsheets treat it as text', async () => {
    const formula = '=HYPERLINK("http://example.com","x")';
    const event = appEvent({ id: 'event-formula', itemTitle: formula });
    const { fixture } = setup({ events: [event] });
    const blobs: Blob[] = [];
    const originalCreate = URL.createObjectURL;
    const originalRevoke = URL.revokeObjectURL;
    URL.createObjectURL = (obj: Blob | MediaSource): string => {
      blobs.push(obj as Blob);
      return 'blob:stub';
    };
    URL.revokeObjectURL = (): void => undefined;
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);

    try {
      fixture.componentInstance.exportEvents('csv');
      fixture.detectChanges();

      const rows = parseCsv(await blobs[0].text());
      expect(rows[1][4]).toBe(`'${formula}`);
    } finally {
      URL.createObjectURL = originalCreate;
      URL.revokeObjectURL = originalRevoke;
    }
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

  it('toasts once while repeated polls keep failing', () => {
    vi.useFakeTimers();
    try {
      const { fixture, toastError } = setup({ failLoad: () => true });

      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();
      vi.advanceTimersByTime(10_000);
      fixture.detectChanges();

      expect(toastError).toHaveBeenCalledTimes(1);
      expect(toastError).toHaveBeenCalledWith('Failed to load events: failed to fetch events');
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

  it('toasts the error message when loading events fails', () => {
    const { fixture, toastError } = setup({ eventsLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load events: failed to fetch events');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('renders without throwing when events load fails and exposes empty array', () => {
    const { fixture } = setup({ eventsLoadFails: true });
    const component = fixture.componentInstance;

    expect(component.events()).toEqual([]);
    expect(component.totalRecords()).toBe(0);
    expect(fixture.nativeElement).toBeDefined();
  });

  it('renders without throwing when severity options load fails and shows all severities entry', () => {
    const { fixture } = setup({ severitiesLoadFails: true });

    expect(fixture.componentInstance.severityOptions()).toEqual([{ label: 'All Severities', value: '' }]);
  });

  it('renders without throwing when event type options load fails and shows all types entry', () => {
    const { fixture } = setup({ typesLoadFails: true });

    expect(fixture.componentInstance.typeOptions()).toEqual([{ label: 'All Types', value: '' }]);
  });

  it('copies the event to clipboard and shows success toast', async () => {
    const { fixture, toastSuccess } = setup();
    const writeTextSpy = vi.fn(() => Promise.resolve());
    stubClipboard(writeTextSpy);

    const event = EVENTS[0];
    fixture.componentInstance.copyEvent(event);
    await Promise.resolve();

    expect(writeTextSpy).toHaveBeenCalledWith(`[${event.timestamp}] [${event.severity}] ${event.eventType}: ${event.message}`);
    expect(toastSuccess).toHaveBeenCalledWith('Event copied');
  });

  it('shows error toast when copying event to clipboard fails', async () => {
    const { fixture, toastError } = setup();
    stubClipboard(vi.fn(() => Promise.reject(new Error('copy failed'))));

    fixture.componentInstance.copyEvent(EVENTS[0]);
    await Promise.resolve();

    expect(toastError).toHaveBeenCalledWith('Failed to copy event');
  });
  it('refetches from the first page when a custom date input loses focus', () => {
    const { fixture, filters } = setup({ totalCount: 500 });
    const component = fixture.componentInstance;
    component.timeRange.set('custom');
    fixture.detectChanges();

    const inputs: HTMLInputElement[] = Array.from(fixture.nativeElement.querySelectorAll('input[type="datetime-local"]'));
    expect(inputs).toHaveLength(2);

    for (const input of inputs) {
      component.onPageChange(3);
      fixture.detectChanges();
      const calls = filters.length;

      input.dispatchEvent(new Event('blur'));
      fixture.detectChanges();

      expect(component.currentPage()).toBe(1);
      expect(filters.length).toBe(calls + 1);
      expect(lastFilter(filters).page).toBe(1);
    }
  });

  it('toggles an expandable row with Enter and Space on its main area', () => {
    const { fixture } = setup();
    const main: HTMLElement = fixture.nativeElement.querySelector('.event-row__main--expandable');

    main.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();
    expect(fixture.componentInstance.expandedId()).toBe('event-1');

    main.dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }));
    fixture.detectChanges();
    expect(fixture.componentInstance.expandedId()).toBeNull();
  });

  it('leaves a row without details inert', () => {
    const { fixture } = setup();
    const main: HTMLElement = fixture.nativeElement.querySelectorAll('.event-row__main')[1];

    expect(main.getAttribute('role')).toBeNull();
    expect(main.getAttribute('tabindex')).toBeNull();

    main.click();
    main.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    main.dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }));
    fixture.detectChanges();

    expect(fixture.componentInstance.expandedId()).toBeNull();
  });

  it('prevents Space scrolling and repeated toggles on an expandable row', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const main = fixture.nativeElement.querySelector('.event-row__main--expandable') as HTMLElement;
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
    expect(component.expandedId()).toBe('event-1');

    const held = press(' ', true);
    expect(held.defaultPrevented).toBe(true);
    expect(component.expandedId()).toBe('event-1');

    press('Enter', true);
    expect(component.expandedId()).toBe('event-1');

    press(' ');
    expect(component.expandedId()).toBeNull();
  });

  it('leaves a row that cannot expand with the browser default', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const main = fixture.nativeElement.querySelectorAll('.event-row__main')[1] as HTMLElement;

    for (const key of [' ', 'Enter']) {
      const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
      main.dispatchEvent(event);
      fixture.detectChanges();
      expect(event.defaultPrevented).toBe(false);
    }
    expect(component.expandedId()).toBeNull();
  });

  it('keeps the copy button working and outside the row toggle', async () => {
    const { fixture, toastSuccess } = setup();
    const component = fixture.componentInstance;
    const writeText = vi.fn(() => Promise.resolve());
    stubClipboard(writeText);
    const main = fixture.nativeElement.querySelector('.event-row__main--expandable') as HTMLElement;
    const button = main.querySelector('.event-row__copy') as HTMLButtonElement;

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

    expect(writeText).toHaveBeenCalled();
    expect(toastSuccess).toHaveBeenCalledWith('Event copied');
    expect(component.expandedId()).toBeNull();
  });

  it('shows the dry run badge and tracking id only for events that have them', () => {
    const { fixture } = setup({
      events: [
        appEvent({ id: 'dry', isDryRun: true, trackingId: 'track-123' }),
        appEvent({ id: 'plain' }),
      ],
    });
    const rows: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.event-row'));

    expect(rows[0].textContent).toContain('Dry Run');
    expect(rows[0].querySelector('.event-row__tracking')!.textContent).toContain('track-123');
    expect(rows[1].textContent).not.toContain('Dry Run');
    expect(rows[1].querySelector('.event-row__tracking')).toBeNull();
  });

  it('applies a time range chosen through the select', () => {
    const { fixture, filters } = setup({ totalCount: 500 });
    const component = fixture.componentInstance;
    component.fromDate.set('2026-07-01T00:00');
    component.onPageChange(3);
    fixture.detectChanges();

    const trigger: HTMLElement = fixture.nativeElement.querySelectorAll('.select-trigger')[2];
    trigger.click();
    fixture.detectChanges();
    const option = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.select-option')).find(
      (el) => el.textContent!.trim() === 'Last 24 hours',
    )!;
    option.click();
    fixture.detectChanges();

    expect(component.timeRange()).toBe('24');
    expect(component.fromDate()).toBe('');
    expect(component.currentPage()).toBe(1);
    expect(lastFilter(filters).fromDate).toBeDefined();
  });

  it('shows a load error state with Retry instead of the empty state and hides the count and paginator', () => {
    const { fixture } = setup({ eventsLoadFails: true });
    const element: HTMLElement = fixture.nativeElement;

    expect(element.textContent).toContain('Could not load events');
    expect(element.textContent).toContain('The server returned an error. Check the connection and try again.');
    expect(element.querySelector('app-empty-state button')?.textContent?.trim()).toBe('Retry');
    expect(element.textContent).not.toContain('No events match your current filters.');
    expect(element.textContent).not.toContain('No events yet');
    expect(element.querySelector('.event-count')).toBeNull();
    expect(element.querySelector('app-paginator')).toBeNull();
  });

  it('reloads the events and clears the error when Retry is clicked', () => {
    let fail = true;
    const { fixture, filters } = setup({ failLoad: () => fail });
    const before = filters.length;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;

    fail = false;
    retry.click();
    fixture.detectChanges();

    expect(filters.length).toBe(before + 1);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load events');
    expect(fixture.nativeElement.textContent).toContain('Download stalled');
    expect(fixture.nativeElement.querySelector('.event-count')).not.toBeNull();
  });

  it('reloads the failed severity and event type options when Retry recovers the page', () => {
    let fail = true;
    const { fixture, severitiesCalls, typeCalls } = setup({
      failLoad: () => fail,
      failSeverities: () => fail,
      failTypes: () => fail,
    });

    expect(severitiesCalls()).toBe(1);
    expect(typeCalls()).toBe(1);

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(severitiesCalls()).toBe(2);
    expect(typeCalls()).toBe(2);
    expect(fixture.componentInstance.severityOptions()).toEqual([
      { label: 'All Severities', value: '' },
      { label: 'Information', value: 'Information' },
      { label: 'Warning', value: 'Warning' },
      { label: 'Error', value: 'Error' },
    ]);
    expect(fixture.componentInstance.typeOptions()).toEqual([
      { label: 'All Types', value: '' },
      { label: 'Stalled Strike', value: 'StalledStrike' },
      { label: 'Queue Item Deleted', value: 'QueueItemDeleted' },
    ]);
  });

  it('keeps loaded severity and event type options without refetching them when Retry reloads the events', () => {
    let fail = true;
    const { fixture, severitiesCalls, typeCalls } = setup({ failLoad: () => fail });
    const severitiesBefore = severitiesCalls();
    const typesBefore = typeCalls();

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(severitiesCalls()).toBe(severitiesBefore);
    expect(typeCalls()).toBe(typesBefore);
  });

  it('shows the error state instead of the empty state when a poll fails after a successful load', () => {
    vi.useFakeTimers();
    let fail = false;
    const { fixture } = setup({ failLoad: () => fail });

    expect(fixture.nativeElement.textContent).toContain('Download stalled');

    fail = true;
    vi.advanceTimersByTime(10_000);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Could not load events');
    expect(fixture.nativeElement.textContent).not.toContain('No events match your current filters.');
    expect(fixture.nativeElement.textContent).not.toContain('No events yet');
    expect(fixture.nativeElement.querySelector('.event-count')).toBeNull();
  });

  it('shows no empty state while the first load is still pending', () => {
    const pending = new Subject<PaginatedResult<AppEvent>>();
    const { fixture } = setup({ getEventsResponse: () => pending });

    expect(fixture.nativeElement.querySelector('app-empty-state')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('No events yet');
  });

  it('shows the unfiltered empty state when no filters are set', () => {
    const { fixture } = setup({ events: [] });

    expect(fixture.nativeElement.textContent).toContain('No events yet');
    expect(fixture.nativeElement.textContent).toContain('Events show up here once a job does something.');
    expect(fixture.nativeElement.textContent).not.toContain('No events match your current filters.');
  });

  const FILTER_CASES: { name: string; apply: (component: EventsComponent) => void | Promise<boolean> }[] = [
    { name: 'severity', apply: (c) => c.selectedSeverity.set('Error') },
    { name: 'type', apply: (c) => c.selectedType.set('QueueItemDeleted') },
    { name: 'time range', apply: (c) => c.timeRange.set('24') },
    { name: 'from date', apply: (c) => c.fromDate.set('2026-07-01T00:00') },
    { name: 'to date', apply: (c) => c.toDate.set('2026-07-31T00:00') },
    {
      name: 'search',
      apply: (c) => {
        c.searchQuery.set('stalled');
        c.applySearch();
      },
    },
    { name: 'job run', apply: (c) => c.filterByJobRunId('run-a') },
  ];

  it.each(FILTER_CASES)('keeps the filtered empty state when the $name filter is set', async ({ apply }) => {
    const { fixture } = setup({ events: [] });
    const component: EventsComponent = fixture.componentInstance;
    expect(fixture.nativeElement.textContent).toContain('No events yet');

    await apply(component);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('No events match your current filters.');
    expect(fixture.nativeElement.textContent).not.toContain('No events yet');
  });

  it('returns to the unfiltered empty state once the filter is cleared', () => {
    const { fixture } = setup({ events: [] });
    const component: EventsComponent = fixture.componentInstance;

    component.selectedSeverity.set('Error');
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('No events match your current filters.');

    component.selectedSeverity.set('');
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('No events yet');
  });

  it('does not count a custom range without dates as an active filter', () => {
    const { fixture } = setup({ events: [] });
    const component: EventsComponent = fixture.componentInstance;

    component.timeRange.set('custom');
    fixture.detectChanges();

    expect(component.hasFilters()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('No events yet');
    expect(fixture.nativeElement.textContent).not.toContain('No events match your current filters.');

    component.fromDate.set('2026-07-01T00:00');
    fixture.detectChanges();

    expect(component.hasFilters()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('No events match your current filters.');
  });

  it('shows the filtered empty state when the current page no longer exists', () => {
    const { fixture } = setup({ events: [], totalCount: 50 });
    const component: EventsComponent = fixture.componentInstance;

    component.onPageChange(2);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.empty-state__heading').textContent.trim()).toBe('No events');
    expect(fixture.nativeElement.textContent).toContain('No events match your current filters.');
    expect(fixture.nativeElement.textContent).not.toContain('No events yet');
  });
});
