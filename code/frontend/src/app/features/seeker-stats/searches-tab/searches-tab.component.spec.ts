import { PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { signal, WritableSignal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, Subject, throwError } from 'rxjs';
import type { Observable } from 'rxjs';
import { SearchStatsApi, SearchEventsSortBy, SortDirection } from '@core/api/search-stats.api';
import type { SearchEventsQuery } from '@core/api/search-stats.api';
import { SeekerSearchType, SeekerSearchReason, SeekerContentKind, SearchCommandStatus } from '@core/models/search-stats.models';
import type { InstanceFunnel, InstanceSearchStat, SearchEvent, SearchStatsSummary } from '@core/models/search-stats.models';
import type { PaginatedResult } from '@core/models/pagination.model';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { SearchesTabComponent } from './searches-tab.component';
import { IntersectionObserverStub } from '../../../../testing/intersection-observer.stub';

const PAGE_SIZE_KEY = PAGE_SIZE_STORAGE_KEYS.seekerSearches;

function instance(partial: Partial<InstanceSearchStat> = {}): InstanceSearchStat {
  return {
    instanceId: 'instance-1',
    instanceName: 'Instance',
    instanceType: 'Sonarr',
    instanceVersion: 0,
    itemsTracked: 10,
    totalSearchCount: 5,
    lastSearchedAt: '2026-07-30T10:00:00Z',
    lastProcessedAt: '2026-07-30T10:00:00Z',
    currentCycleId: 'cycle-aaaaaaaa-1111',
    cycleItemsSearched: 3,
    cycleItemsTotal: 8,
    cycleStartedAt: '2026-07-29T09:00:00Z',
    cycleItemsRemaining: 5,
    cycleCompletedAt: null,
    lastCycleStartedAt: '2026-07-27T09:00:00Z',
    lastCycleCompletedAt: '2026-07-28T13:00:00Z',
    funnel: null,
    ...partial,
  };
}

const SONARR_BETA = instance({ instanceId: 'sonarr-beta', instanceName: 'Beta', instanceType: 'Sonarr' });
const RADARR_ZULU = instance({
  instanceId: 'radarr-zulu',
  instanceName: 'Zulu',
  instanceType: 'Radarr',
  currentCycleId: 'cycle-zulu-9999',
});
const RADARR_ALPHA = instance({
  instanceId: 'radarr-alpha',
  instanceName: 'Alpha',
  instanceType: 'Radarr',
  lastSearchedAt: null,
  totalSearchCount: 0,
  currentCycleId: null,
  cycleStartedAt: null,
  cycleItemsSearched: 0,
  cycleItemsTotal: 0,
});

const SUMMARY: SearchStatsSummary = {
  totalSearchesAllTime: 120,
  searchesLast7Days: 12,
  searchesLast30Days: 40,
  uniqueItemsSearched: 77,
  pendingReplacementSearches: 2,
  enabledInstances: 3,
  perInstanceStats: [SONARR_BETA, RADARR_ZULU, RADARR_ALPHA],
};

const EVENTS: PaginatedResult<SearchEvent> = {
  items: [
    {
      id: 'event-1',
      timestamp: '2026-07-30T10:00:00Z',
      arrInstanceId: 'sonarr-beta',
      instanceType: 'Sonarr',
      itemTitle: 'The Show S01E01',
      searchType: SeekerSearchType.Proactive,
      searchReason: SeekerSearchReason.QualityCutoffNotMet,
      searchStatus: 'Completed',
      completedAt: '2026-07-30T10:05:00Z',
      grabbedItems: ['Release.One', 'Release.Two'],
      cycleId: 'cycle-aaaaaaaa-1111',
      isDryRun: false,
      contentKind: SeekerContentKind.Special,
    },
    {
      id: 'event-2',
      timestamp: '2026-07-30T09:00:00Z',
      arrInstanceId: 'radarr-zulu',
      instanceType: 'Radarr',
      itemTitle: '',
      searchType: SeekerSearchType.Replacement,
      searchReason: null,
      searchStatus: null,
      completedAt: null,
      grabbedItems: null,
      cycleId: null,
      isDryRun: true,
      contentKind: null,
    },
  ],
  page: 1,
  pageSize: 50,
  totalCount: 2,
  totalPages: 1,
};

interface Harness {
  fixture: ComponentFixture<SearchesTabComponent>;
  component: SearchesTabComponent;
  queries: SearchEventsQuery[];
  lastQuery: () => SearchEventsQuery;
  toastError: ReturnType<typeof vi.fn>;
  toastSuccess: ReturnType<typeof vi.fn>;
  resetCycle: ReturnType<typeof vi.fn>;
  getPreview: ReturnType<typeof vi.fn>;
  summaryCalls: () => number;
  confirm: ConfirmService;
  hubVersion: WritableSignal<number>;
}

describe('SearchesTabComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
    localStorage.removeItem(PAGE_SIZE_KEY);
  });

  function setup(options: {
    summary?: SearchStatsSummary;
    summaryLoadFails?: boolean;
    eventsLoadFails?: boolean;
    failLoad?: () => boolean;
    failSummary?: () => boolean;
    events?: PaginatedResult<SearchEvent>;
    getEventsResponse?: (query: SearchEventsQuery) => Observable<PaginatedResult<SearchEvent>>;
  } = {}): Harness {
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);
    const queries: SearchEventsQuery[] = [];
    const toastErrorSpy = vi.fn();
    const toastSuccessSpy = vi.fn();
    const resetCycleSpy = vi.fn(() => of(null));
    const getPreviewSpy = vi.fn<(instanceId: string) => Observable<null>>(() => of(null));
    const hubVersion = signal(0);
    let summaryCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: SearchStatsApi,
          useValue: {
            getSummary: () => {
              summaryCalls++;
              if (options.summaryLoadFails || options.failSummary?.()) {
                return throwError(() => new ApiError('summary unavailable'));
              }
              return of(options.summary ?? SUMMARY);
            },
            getEvents: (query: SearchEventsQuery) => {
              queries.push(query);
              if (options.getEventsResponse) {
                return options.getEventsResponse(query);
              }
              if (options.eventsLoadFails || options.failLoad?.()) {
                return throwError(() => new ApiError('events unavailable'));
              }
              return of(options.events ?? EVENTS);
            },
            resetCycle: resetCycleSpy,
            getPreview: getPreviewSpy,
          },
        },
        {
          provide: AppHubService,
          useValue: { searchStatsVersion: hubVersion },
        },
        {
          provide: ToastService,
          useValue: { error: toastErrorSpy, success: toastSuccessSpy },
        },
      ],
    });

    const fixture = TestBed.createComponent(SearchesTabComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      queries,
      lastQuery: () => queries[queries.length - 1],
      toastError: toastErrorSpy,
      toastSuccess: toastSuccessSpy,
      resetCycle: resetCycleSpy,
      getPreview: getPreviewSpy,
      summaryCalls: () => summaryCalls,
      confirm: TestBed.inject(ConfirmService),
      hubVersion,
    };
  }

  function rowTitles(fixture: ComponentFixture<SearchesTabComponent>): string[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.list-row__title')).map((row) =>
      (row as HTMLElement).textContent!.trim(),
    );
  }

  function renderedChips(fixture: ComponentFixture<SearchesTabComponent>): { name: string; value: string }[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.filter-chip') as NodeListOf<HTMLElement>).map((chip) => ({
      name: chip.querySelector('.filter-chip__name')!.textContent!.trim().replace(/:$/, ''),
      value: chip.querySelector('.filter-chip__value')!.textContent!.trim(),
    }));
  }

  it('opens the preview drawer and requests the preview for the clicked instance', () => {
    const { fixture, component, getPreview } = setup();

    const buttons = Array.from(
      fixture.nativeElement.querySelectorAll('.instance-card__actions button'),
    ) as HTMLButtonElement[];
    const previewButton = buttons.find((button) => button.textContent!.includes('Preview'))!;
    previewButton.click();
    fixture.detectChanges();

    expect(component.previewOpen()).toBe(true);
    expect(component.previewInstance()?.instanceId).toBe(component.sortedInstanceStats()[0].instanceId);
    expect(getPreview).toHaveBeenCalledWith(component.sortedInstanceStats()[0].instanceId);
  });

  it('closes the preview drawer from its close control', () => {
    const { fixture, component } = setup();
    const previewButton = (
      Array.from(fixture.nativeElement.querySelectorAll('.instance-card__actions button')) as HTMLButtonElement[]
    ).find((button) => button.textContent!.includes('Preview'))!;
    previewButton.click();
    fixture.detectChanges();
    fixture.detectChanges();

    (document.body.querySelector('.drawer__close') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(component.previewOpen()).toBe(false);
  });

  it('sorts the instance cards by type then name while leaving the filter options in API order', () => {
    const { component } = setup();

    expect(component.sortedInstanceStats().map((stat) => stat.instanceName)).toEqual(['Alpha', 'Zulu', 'Beta']);
    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Beta', value: 'sonarr-beta' },
      { label: 'Zulu', value: 'radarr-zulu' },
      { label: 'Alpha', value: 'radarr-alpha' },
    ]);
  });

  it('starts with the default query and no active filters', () => {
    const { component, lastQuery } = setup();

    expect(component.activeFilterCount()).toBe(0);
    expect(lastQuery()).toEqual({
      page: 1,
      pageSize: 50,
      instanceId: undefined,
      cycleId: undefined,
      search: undefined,
      sortBy: SearchEventsSortBy.Timestamp,
      sortDirection: SortDirection.Desc,
      searchStatus: undefined,
      searchType: undefined,
      searchReason: undefined,
      contentKind: undefined,
      grabbed: undefined,
    });
  });

  it('feeds every applied filter into the events query and counts them', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('show');
    component.applySearch();
    component.openFilters();
    component.updateDraft('instanceId', 'radarr-zulu');
    component.toggleStatus(SearchCommandStatus.Completed);
    component.toggleStatus(SearchCommandStatus.Failed);
    component.toggleStatus(SearchCommandStatus.Completed);
    component.updateDraft('searchType', SeekerSearchType.Replacement);
    component.updateDraft('searchReason', SeekerSearchReason.Missing);
    component.updateDraft('contentKind', SeekerContentKind.Anime);
    component.updateDraft('grabbed', 'false');
    component.applyFilters();
    fixture.detectChanges();

    expect(component.drawerOpen()).toBe(false);
    expect(component.selectedInstanceId()).toBe('radarr-zulu');
    expect(component.activeFilterCount()).toBe(6);
    expect(lastQuery()).toMatchObject({
      instanceId: 'radarr-zulu',
      search: 'show',
      searchStatus: [SearchCommandStatus.Failed],
      searchType: SeekerSearchType.Replacement,
      searchReason: SeekerSearchReason.Missing,
      contentKind: SeekerContentKind.Anime,
      grabbed: false,
      cycleId: undefined,
    });
  });

  it('sends the chosen content kind in the events query', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('contentKind', SeekerContentKind.Special);
    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery().contentKind).toBe(SeekerContentKind.Special);
  });

  it('resolves the current cycle id only for the selected instance and drops it when the instance is cleared', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-zulu');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery().cycleId).toBe('cycle-zulu-9999');
    expect(component.activeFilterCount()).toBe(2);

    component.openFilters();
    component.updateDraft('instanceId', '');
    expect(component.draft().cycleFilter).toBe('all');

    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery().cycleId).toBeUndefined();
    expect(lastQuery().instanceId).toBeUndefined();
    expect(component.activeFilterCount()).toBe(0);
  });

  it('maps a grabbed tri-state of any to undefined and yes to true', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('grabbed', 'true');
    component.applyFilters();
    fixture.detectChanges();
    expect(lastQuery().grabbed).toBe(true);

    component.openFilters();
    component.resetFilters();
    component.applyFilters();
    fixture.detectChanges();
    expect(lastQuery().grabbed).toBeUndefined();
  });

  it('sends every supported sort column and direction and returns to the first page', () => {
    const { fixture, component, lastQuery } = setup();

    for (const sortBy of [
      SearchEventsSortBy.Title,
      SearchEventsSortBy.Status,
      SearchEventsSortBy.Type,
      SearchEventsSortBy.Timestamp,
    ]) {
      component.onEventsPageChange(4);
      component.onSortByChange(sortBy);
      fixture.detectChanges();

      expect(lastQuery().sortBy).toBe(sortBy);
      expect(lastQuery().page).toBe(1);
    }

    component.onEventsPageChange(4);
    component.onSortOrderChange(SortDirection.Asc);
    fixture.detectChanges();
    expect(lastQuery().sortDirection).toBe(SortDirection.Asc);
    expect(lastQuery().page).toBe(1);

    component.onSortOrderChange(SortDirection.Desc);
    fixture.detectChanges();
    expect(lastQuery().sortDirection).toBe(SortDirection.Desc);
  });

  it('pages through results, resets to page one on a filter change and persists the page size', () => {
    const { fixture, component, lastQuery } = setup();

    component.onEventsPageChange(3);
    fixture.detectChanges();
    expect(lastQuery().page).toBe(3);

    component.searchQuery.set('stranger');
    component.applySearch();
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ page: 1, search: 'stranger' });

    component.onEventsPageChange(2);
    component.onPageSizeChange(25);
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ page: 1, pageSize: 25 });
    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('25');

    component.onPageSizeChange(0);
    fixture.detectChanges();
    expect(component.pageSize()).toBe(25);
  });

  it('moves to page one and sends one search request 300 ms after typing on a later page', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ events });

      component.onEventsPageChange(3);
      fixture.detectChanges();
      expect(lastQuery().page).toBe(3);
      const beforeSearch = queries.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch);

      vi.advanceTimersByTime(299);
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch);

      vi.advanceTimersByTime(1);
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch + 1);
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('collapses several keystrokes into one search request 300 ms after the last change', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ events });
      const beforeSearch = queries.length;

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
      expect(queries.length).toBe(beforeSearch);

      vi.advanceTimersByTime(1);
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch + 1);
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('applies the search at once on Enter and cancels the pending wait', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ events });
      component.onEventsPageChange(3);
      fixture.detectChanges();
      const beforeSearch = queries.length;

      const input: HTMLInputElement = fixture.nativeElement.querySelector('input[type="search"]');
      input.value = 'abc';
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch);

      input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch + 1);
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc' });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(queries.length).toBe(beforeSearch + 1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('clears the search on page one after 300 ms and returns to page one', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ events });
      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      component.onEventsPageChange(2);
      fixture.detectChanges();
      const beforeClear = queries.length;

      component.searchQuery.set('');
      fixture.detectChanges();
      expect(queries.length).toBe(beforeClear);

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(queries.length).toBe(beforeClear + 1);
      expect(lastQuery()).toMatchObject({ page: 1, search: undefined });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps page one when searching from page one (control)', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ events });
      const beforeSearch = queries.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(300);
      fixture.detectChanges();

      expect(queries.length).toBe(beforeSearch + 1);
      expect(component.eventsPage()).toBe(1);
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while a filter change runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, lastQuery } = setup({ events });
      component.onEventsPageChange(2);
      fixture.detectChanges();

      component.searchQuery.set('abc');
      fixture.detectChanges();
      component.openFilters();
      component.updateDraft('instanceId', 'radarr-zulu');
      component.applyFilters();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastQuery()).toMatchObject({ page: 1, search: undefined, instanceId: 'radarr-zulu' });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc', instanceId: 'radarr-zulu' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while Refresh runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, lastQuery } = setup({ events });
      component.onEventsPageChange(2);
      fixture.detectChanges();

      component.searchQuery.set('abc');
      fixture.detectChanges();
      component.refresh();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastQuery()).toMatchObject({ page: 2, search: undefined });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('drops a pending search when the component is destroyed', () => {
    vi.useFakeTimers();
    try {
      const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries } = setup({ events });
      const beforeSearch = queries.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      fixture.destroy();
      vi.advanceTimersByTime(300);

      expect(queries.length).toBe(beforeSearch);
    } finally {
      vi.useRealTimers();
    }
  });

  it('moves to the last page when the current page is past the end', () => {
    const { fixture, component, queries } = setup({
      getEventsResponse: (query) => of({
        items: query.page === 3 ? EVENTS.items : [],
        page: query.page ?? 1,
        pageSize: 50,
        totalCount: 120,
        totalPages: 3,
      }),
    });

    component.onEventsPageChange(4);
    fixture.detectChanges();

    expect(component.eventsPage()).toBe(3);
    expect(queries.map((q) => q.page)).toEqual([1, 4, 3]);
  });

  it('returns to page one when the list becomes empty', () => {
    const { fixture, component, queries } = setup({
      getEventsResponse: (query) => of({
        items: [],
        page: query.page ?? 1,
        pageSize: 50,
        totalCount: 0,
        totalPages: 0,
      }),
    });

    component.onEventsPageChange(2);
    fixture.detectChanges();

    expect(component.eventsPage()).toBe(1);
    expect(queries.map((q) => q.page)).toEqual([1, 2, 1]);
  });

  it('keeps a page inside the range after a reload (control)', () => {
    const events: PaginatedResult<SearchEvent> = { ...EVENTS, totalCount: 120, totalPages: 3 };
    const { fixture, component, queries } = setup({ events });

    component.onEventsPageChange(2);
    fixture.detectChanges();
    component.refresh();
    fixture.detectChanges();

    expect(component.eventsPage()).toBe(2);
    expect(queries.map((q) => q.page)).toEqual([1, 2, 2]);
  });

  it('leaves the page alone while a load fails (control)', () => {
    const { fixture, component, queries } = setup({
      getEventsResponse: (query) => query.page === 1
        ? of({ ...EVENTS, totalCount: 120, totalPages: 3 })
        : throwError(() => new ApiError('events unavailable')),
    });

    component.onEventsPageChange(4);
    fixture.detectChanges();

    expect(component.eventsPage()).toBe(4);
    expect(queries.map((q) => q.page)).toEqual([1, 4]);
  });

  it('renders a row per event with a fallback title and the truncated cycle id', () => {
    const { fixture, component } = setup();

    expect(component.eventsTotalRecords()).toBe(2);
    expect(rowTitles(fixture)).toEqual(['The Show S01E01', 'Search triggered']);
    expect(fixture.nativeElement.querySelector('.list-row__cycle').textContent.trim()).toBe('cycle-aa');
    expect(fixture.nativeElement.querySelector('.list-row__detail-text').textContent).toContain(
      'Grabbed: Release.One, Release.Two',
    );
  });

  it('shows a content kind badge only for an event that has one', () => {
    const { fixture } = setup();

    const rows = fixture.nativeElement.querySelectorAll('.list-row');
    expect((rows[0] as HTMLElement).textContent).toContain('Special');
    expect((rows[1] as HTMLElement).textContent).not.toContain('Special');
  });

  it('shows how many items remain in the cycle progress row', () => {
    const { fixture } = setup();

    const remaining = Array.from(fixture.nativeElement.querySelectorAll('.instance-card__progress-remaining')).map(
      (el) => (el as HTMLElement).textContent!.trim(),
    );
    expect(remaining).toContain('5 left');
  });

  it('shows the eligibility funnel only for an instance with counted stages', () => {
    const funnel: InstanceFunnel = {
      libraryItems: 412,
      releasedItems: 380,
      monitoredItems: 350,
      tagFilteredItems: 340,
      eligibleUnits: 37,
      queuedUnits: 3,
      recentlyGrabbedUnits: 1,
      restingUnits: 0,
      searchedUnits: 20,
      remainingUnits: 13,
      countedAt: '2026-07-30T10:00:00Z',
    };
    const { fixture } = setup({
      summary: {
        ...SUMMARY,
        perInstanceStats: [SONARR_BETA, instance({ instanceId: 'counted', instanceName: 'Counted', instanceType: 'Radarr', funnel })],
      },
    });

    const funnels = fixture.nativeElement.querySelectorAll('.instance-card__funnel');
    expect(funnels.length).toBe(1);
    const stages = Array.from((funnels[0] as HTMLElement).querySelectorAll('.instance-card__funnel-stage')).map(
      (el) => (el as HTMLElement).textContent!.trim(),
    );
    expect(stages).toEqual([
      '412 movies', '380 released', '350 monitored', '340 tag filtered', '37 need search',
      '3 in queue', '1 grabbed', '20 searched', '13 left',
    ]);
  });

  it('shows the completed status only for an instance whose cycle has finished', () => {
    const { fixture } = setup({
      summary: {
        ...SUMMARY,
        perInstanceStats: [SONARR_BETA, instance({ instanceId: 'done', instanceName: 'Done', cycleCompletedAt: '2026-07-31T10:00:00Z' })],
      },
    });

    const completeLabels = Array.from(fixture.nativeElement.querySelectorAll('.instance-card__progress-complete'));
    expect(completeLabels.length).toBe(1);
    expect((completeLabels[0] as HTMLElement).textContent!.trim()).toBe('Complete, waiting for min cycle time');
  });

  it('shows the last cycle duration, falling back to an em dash when either timestamp is missing', () => {
    const { component } = setup();

    expect(component.lastCycleDuration(SONARR_BETA)).toBe('1d 4h');
    expect(component.lastCycleDuration(instance({ lastCycleStartedAt: null }))).toBe('—');
    expect(component.lastCycleDuration(instance({ lastCycleCompletedAt: null }))).toBe('—');
  });

  it('derives cycle progress, health warnings and badge severities from the instance stats', () => {
    const { component } = setup();

    expect(component.cycleProgress(SONARR_BETA)).toBe(38);
    expect(component.cycleProgress(RADARR_ALPHA)).toBe(0);
    expect(component.cycleProgress(instance({ cycleItemsSearched: 12, cycleItemsTotal: 8 }))).toBe(100);

    expect(component.instanceHealthWarning(RADARR_ALPHA)).toBe('Never searched');
    expect(component.instanceHealthWarning(SONARR_BETA)).toBeNull();

    expect(component.instanceTypeSeverity('Radarr')).toBe('warning');
    expect(component.instanceTypeSeverity('Sonarr')).toBe('info');
    expect(component.instanceTypeSeverity('Lidarr')).toBe('lidarr');

    expect(component.searchTypeSeverity(SeekerSearchType.Replacement)).toBe('warning');
    expect(component.searchTypeSeverity(SeekerSearchType.Proactive)).toBe('info');

    expect(component.searchStatusSeverity('Completed')).toBe('success');
    expect(component.searchStatusSeverity('Failed')).toBe('error');
    expect(component.searchStatusSeverity('TimedOut')).toBe('warning');
    expect(component.searchStatusSeverity('Started')).toBe('info');
    expect(component.searchStatusSeverity('Pending')).toBe('default');
  });

  it('labels every known search reason and passes unknown ones through', () => {
    const { component } = setup();

    expect(component.formatSearchReason(SeekerSearchReason.Missing)).toBe('Missing');
    expect(component.formatSearchReason(SeekerSearchReason.QualityCutoffNotMet)).toBe('Cutoff Unmet');
    expect(component.formatSearchReason(SeekerSearchReason.CustomFormatScoreBelowCutoff)).toBe('CF Below Cutoff');
    expect(component.formatSearchReason(SeekerSearchReason.Replacement)).toBe('Replacement');
    expect(component.formatSearchReason('Whatever')).toBe('Whatever');

    expect(component.searchReasonSeverity(SeekerSearchReason.Missing)).toBe('error');
    expect(component.searchReasonSeverity(SeekerSearchReason.QualityCutoffNotMet)).toBe('warning');
    expect(component.searchReasonSeverity(SeekerSearchReason.CustomFormatScoreBelowCutoff)).toBe('warning');
    expect(component.searchReasonSeverity(SeekerSearchReason.Replacement)).toBe('info');
    expect(component.searchReasonSeverity('Whatever')).toBe('default');
  });

  it('measures a running cycle until now and a completed cycle until its completion', () => {
    const { component } = setup();

    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-07-31T12:00:00Z'));

    expect(component.cycleDuration(instance({ cycleStartedAt: '2026-07-29T09:00:00Z' }))).toBe('2d 3h');
    expect(component.cycleDuration(instance({ cycleStartedAt: '2026-07-31T11:30:00Z' }))).toBe('30m');
    expect(component.cycleDuration(instance({
      cycleStartedAt: '2026-07-29T09:00:00Z',
      cycleCompletedAt: '2026-07-29T09:20:00Z',
    }))).toBe('20m');
    expect(component.cycleDuration(instance({ cycleStartedAt: null }))).toBe('—');
  });

  it('toasts once per resource when hub refreshes keep failing', () => {
    const { fixture, toastError, hubVersion } = setup({ summaryLoadFails: true, eventsLoadFails: true });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;
    const summaryMessage = 'Failed to load search stats: summary unavailable';
    const eventsMessage = 'Failed to load search events: events unavailable';
    expect(count(summaryMessage)).toBe(1);
    expect(count(eventsMessage)).toBe(1);

    hubVersion.set(1);
    fixture.detectChanges();
    hubVersion.set(2);
    fixture.detectChanges();

    expect(count(summaryMessage)).toBe(1);
    expect(count(eventsMessage)).toBe(1);
  });

  it('toasts again on the second failure after a successful hub refresh (control)', () => {
    let fail = false;
    const { fixture, toastError, hubVersion } = setup({ failSummary: () => fail, failLoad: () => fail });
    const count = (): number => toastError.mock.calls
      .filter(([m]) => m === 'Failed to load search events: events unavailable').length;

    fail = true;
    hubVersion.set(1);
    fixture.detectChanges();
    expect(count()).toBe(1);

    fail = false;
    hubVersion.set(2);
    fixture.detectChanges();
    expect(count()).toBe(1);

    fail = true;
    hubVersion.set(3);
    fixture.detectChanges();
    expect(count()).toBe(2);
  });

  it('toasts again when Refresh fails after a failed load (control)', () => {
    const { fixture, toastError } = setup({ summaryLoadFails: true, eventsLoadFails: true });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;
    const summaryMessage = 'Failed to load search stats: summary unavailable';
    const eventsMessage = 'Failed to load search events: events unavailable';

    fixture.componentInstance.refresh();
    fixture.detectChanges();

    expect(count(summaryMessage)).toBe(2);
    expect(count(eventsMessage)).toBe(2);
  });

  it('toasts again when Retry fails again (control)', () => {
    const { fixture, toastError } = setup({ summaryLoadFails: true, eventsLoadFails: true });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;
    const summaryMessage = 'Failed to load search stats: summary unavailable';
    const eventsMessage = 'Failed to load search events: events unavailable';

    fixture.componentInstance.retry();
    fixture.detectChanges();

    expect(count(summaryMessage)).toBe(2);
    expect(count(eventsMessage)).toBe(2);
  });

  it('toasts the error message when loading search stats fails', () => {
    const { fixture, toastError } = setup({ summaryLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load search stats: summary unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('keeps the summary bar hidden when loading search stats fails', () => {
    const { fixture } = setup({ summaryLoadFails: true });

    expect(fixture.nativeElement.querySelector('.stats-bar')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Total Searches');
  });

  it('shows a load error state with Retry instead of the empty state and hides the paginator', () => {
    const { fixture } = setup({ eventsLoadFails: true });
    const element: HTMLElement = fixture.nativeElement;

    expect(element.textContent).toContain('Could not load searches');
    expect(element.textContent).toContain('The server returned an error. Check the connection and try again.');
    expect(element.querySelector('app-empty-state button')?.textContent?.trim()).toBe('Retry');
    expect(element.textContent).not.toContain('No search events');
    expect(element.querySelector('app-paginator')).toBeNull();
  });

  it('reloads the search events and clears the error when Retry is clicked', () => {
    let fail = true;
    const { fixture, queries } = setup({ failLoad: () => fail });
    const before = queries.length;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;

    fail = false;
    retry.click();
    fixture.detectChanges();

    expect(queries.length).toBe(before + 1);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load searches');
    expect(fixture.nativeElement.textContent).toContain('The Show S01E01');
  });

  it('reloads the failed summary when Retry recovers the search page', () => {
    let fail = true;
    const { fixture, component, summaryCalls } = setup({
      failLoad: () => fail,
      failSummary: () => fail,
    });

    expect(summaryCalls()).toBe(1);
    expect(component.summary()).toBeNull();
    expect(component.instanceOptions()).toEqual([{ label: 'All Instances', value: '' }]);
    expect(fixture.nativeElement.textContent).toContain('Could not load searches');

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(summaryCalls()).toBe(2);
    expect(component.summary()).toEqual(SUMMARY);
    expect(fixture.nativeElement.querySelector('.stats-bar')).not.toBeNull();
    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Beta', value: 'sonarr-beta' },
      { label: 'Zulu', value: 'radarr-zulu' },
      { label: 'Alpha', value: 'radarr-alpha' },
    ]);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load searches');
    expect(fixture.nativeElement.textContent).toContain('The Show S01E01');
  });

  it('keeps the loaded summary without refetching it when Retry reloads the events', () => {
    let fail = true;
    const { fixture, summaryCalls } = setup({ failLoad: () => fail });
    const summaryBefore = summaryCalls();

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(summaryCalls()).toBe(summaryBefore);
  });

  it('toasts the error message when loading search events fails', () => {
    const { fixture, toastError } = setup({ eventsLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load search events: events unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('passes currentCycleId to getEvents when current cycle filter is applied with an instance that has a currentCycleId', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-beta');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery().cycleId).toBe('cycle-aaaaaaaa-1111');
    expect(lastQuery().instanceId).toBe('sonarr-beta');
  });

  it('does not request events when current cycle filter is applied with an instance lacking currentCycleId', () => {
    const { fixture, component, queries } = setup();
    const initialQueryCount = queries.length;

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-alpha');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();

    expect(queries.length).toBe(initialQueryCount);
  });

  it('shows the empty state with a no active cycle description when the instance has no current cycle', () => {
    const { fixture, component } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-alpha');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();

    const emptyState: HTMLElement = fixture.nativeElement.querySelector('app-empty-state');
    expect(emptyState).not.toBeNull();
    expect(emptyState.querySelector('.empty-state__heading')?.textContent?.trim()).toBe('No search events');
    expect(emptyState.querySelector('.empty-state__description')?.textContent?.trim()).toBe(
      'This instance has no active cycle.',
    );
  });

  it('does not request events when current cycle filter is applied but summary load fails', () => {
    const { fixture, component, queries } = setup({ summaryLoadFails: true });
    const initialQueryCount = queries.length;

    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-beta');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();

    expect(queries.length).toBe(initialQueryCount);
  });

  it('renders one chip per applied filter with drawer labels and matches the Filters badge count', () => {
    const { fixture, component } = setup();

    component.searchQuery.set('show');
    component.applySearch();
    component.openFilters();
    component.updateDraft('instanceId', 'radarr-zulu');
    component.updateDraft('cycleFilter', 'current');
    component.toggleStatus(SearchCommandStatus.Completed);
    component.toggleStatus(SearchCommandStatus.Failed);
    component.updateDraft('searchType', SeekerSearchType.Replacement);
    component.updateDraft('searchReason', SeekerSearchReason.Missing);
    component.updateDraft('contentKind', SeekerContentKind.Anime);
    component.updateDraft('grabbed', 'false');
    component.applyFilters();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([
      { name: 'Instance', value: 'Zulu' },
      { name: 'Cycle', value: 'Current Cycle' },
      { name: 'Status', value: 'Completed, Failed' },
      { name: 'Search type', value: 'Replacement' },
      { name: 'Search reason', value: 'Missing' },
      { name: 'Content kind', value: 'Anime' },
      { name: 'Grabbed', value: 'No' },
    ]);
    expect(component.activeFilterCount()).toBe(7);
    expect(fixture.nativeElement.querySelector('ul[aria-label="Active filters"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.filter-chip').length).toBe(7);
    expect(fixture.nativeElement.querySelector('.toolbar__actions app-badge').textContent.trim()).toBe('7');
  });

  it('shows the raw instance value on the chip while the instance name is not loaded', () => {
    const { fixture, component } = setup({ summaryLoadFails: true });

    component.openFilters();
    component.updateDraft('instanceId', 'missing-instance');
    component.applyFilters();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([{ name: 'Instance', value: 'missing-instance' }]);
  });

  it('removes only the chosen filter, updates the query and returns to page one', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('show');
    component.applySearch();
    component.onSortByChange(SearchEventsSortBy.Title);
    component.openFilters();
    component.updateDraft('instanceId', 'radarr-zulu');
    component.toggleStatus(SearchCommandStatus.Completed);
    component.applyFilters();
    fixture.detectChanges();
    component.onEventsPageChange(3);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('button[aria-label^="Remove filter: Instance"]') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([{ name: 'Status', value: 'Completed' }]);
    expect(component.activeFilterCount()).toBe(1);
    expect(component.selectedInstanceId()).toBe('');
    expect(lastQuery()).toMatchObject({
      page: 1,
      instanceId: undefined,
      search: 'show',
      searchStatus: [SearchCommandStatus.Completed],
      sortBy: SearchEventsSortBy.Title,
    });
    expect(lastQuery().cycleId).toBeUndefined();
  });

  it('drops the Current cycle filter when the Instance chip is removed', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-zulu');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();
    expect(renderedChips(fixture)).toEqual([
      { name: 'Instance', value: 'Zulu' },
      { name: 'Cycle', value: 'Current Cycle' },
    ]);
    component.onEventsPageChange(2);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('button[aria-label^="Remove filter: Instance"]') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(component.applied().cycleFilter).toBe('all');
    expect(renderedChips(fixture)).toEqual([]);
    expect(component.activeFilterCount()).toBe(0);
    expect(component.selectedInstanceId()).toBe('');
    expect(lastQuery()).toMatchObject({ page: 1, instanceId: undefined, cycleId: undefined });
  });

  it('clears every filter but keeps search text, sort and page size', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('show');
    component.applySearch();
    component.onSortOrderChange(SortDirection.Asc);
    component.onPageSizeChange(25);
    component.openFilters();
    component.updateDraft('instanceId', 'radarr-zulu');
    component.toggleStatus(SearchCommandStatus.Completed);
    component.applyFilters();
    fixture.detectChanges();
    component.onEventsPageChange(3);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('.filter-chips__clear button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(document.activeElement).toBe(fixture.nativeElement.querySelector('.toolbar__actions button'));

    expect(renderedChips(fixture)).toEqual([]);
    expect(fixture.nativeElement.querySelector('ul[aria-label="Active filters"]')).toBeNull();
    expect(component.activeFilterCount()).toBe(0);
    expect(component.selectedInstanceId()).toBe('');
    expect(component.searchQuery()).toBe('show');
    expect(component.sortDirection()).toBe(SortDirection.Asc);
    expect(component.pageSize()).toBe(25);
    expect(lastQuery()).toMatchObject({
      page: 1,
      pageSize: 25,
      instanceId: undefined,
      search: 'show',
      searchStatus: undefined,
      sortDirection: SortDirection.Asc,
    });
  });

  it('keeps the applied chips unchanged while the drawer draft changes', () => {
    const { fixture, component } = setup();

    component.openFilters();
    component.toggleStatus(SearchCommandStatus.Completed);
    component.applyFilters();
    fixture.detectChanges();

    component.openFilters();
    component.toggleStatus(SearchCommandStatus.Failed);
    component.resetFilters();
    component.drawerOpen.set(false);
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([{ name: 'Status', value: 'Completed' }]);
  });

  it('shows the load error with Retry when the summary fails and the current cycle filter needs it', () => {
    let fail = true;
    const { fixture, component, queries, summaryCalls } = setup({ failSummary: () => fail });

    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-beta');
    component.updateDraft('cycleFilter', 'current');
    component.applyFilters();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Could not load searches');
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    expect(retry.textContent?.trim()).toBe('Retry');

    fail = false;
    retry.click();
    fixture.detectChanges();

    expect(summaryCalls()).toBe(2);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load searches');
    expect(queries[queries.length - 1].cycleId).toBe('cycle-aaaaaaaa-1111');
    expect(fixture.nativeElement.textContent).toContain('The Show S01E01');
  });

  it('keeps the events list visible when the summary fails and no current cycle filter needs it', () => {
    const { fixture } = setup({ summaryLoadFails: true });

    expect(fixture.nativeElement.textContent).not.toContain('Could not load searches');
    expect(fixture.nativeElement.textContent).toContain('The Show S01E01');
  });

  describe('reset cycle', () => {
    function resetButton(fixture: ComponentFixture<SearchesTabComponent>, instanceName: string): HTMLButtonElement {
      const card = Array.from(fixture.nativeElement.querySelectorAll('.instance-card') as NodeListOf<HTMLElement>)
        .find((el) => el.querySelector('.instance-card__name')!.textContent!.trim() === instanceName)!;
      return card.querySelector('.instance-card__reset button') as HTMLButtonElement;
    }

    it('disables the button until the cycle has searched something', () => {
      const { fixture } = setup();

      expect(resetButton(fixture, 'Alpha').disabled).toBe(true);
      expect(resetButton(fixture, 'Zulu').disabled).toBe(false);
    });

    it('resets the cycle and reloads the summary once the confirmation is accepted', async () => {
      const { fixture, component, confirm, resetCycle, toastSuccess, summaryCalls } = setup();
      const before = summaryCalls();

      const accepted = component.resetCycle(RADARR_ZULU);
      expect(confirm.state()).toMatchObject({ title: 'Reset Cycle', confirmLabel: 'Reset', destructive: true });
      expect(confirm.state()!.message).toContain('Zulu');
      confirm.accept();
      await accepted;
      fixture.detectChanges();

      expect(resetCycle).toHaveBeenCalledWith('radarr-zulu');
      expect(toastSuccess).toHaveBeenCalledWith('Cycle reset for Zulu');
      expect(summaryCalls()).toBe(before + 1);
    });

    it('leaves the cycle alone when the confirmation is cancelled', async () => {
      const { component, confirm, resetCycle } = setup();

      const cancelled = component.resetCycle(RADARR_ZULU);
      confirm.cancel();
      await cancelled;

      expect(resetCycle).not.toHaveBeenCalled();
    });

    it('disables the button while the reset is in flight', async () => {
      const { fixture, component, confirm, resetCycle } = setup();
      const inFlight = new Subject<null>();
      resetCycle.mockReturnValueOnce(inFlight);

      const accepted = component.resetCycle(RADARR_ZULU);
      confirm.accept();
      await accepted;
      fixture.detectChanges();

      expect(resetButton(fixture, 'Zulu').disabled).toBe(true);
      resetButton(fixture, 'Zulu').click();
      fixture.detectChanges();
      expect(confirm.state()).toBeNull();
      expect(resetCycle).toHaveBeenCalledTimes(1);

      inFlight.next(null);
      inFlight.complete();
      fixture.detectChanges();

      expect(resetButton(fixture, 'Zulu').disabled).toBe(false);
    });

    it('keeps a reset in progress when another instance finishes meanwhile', async () => {
      const { fixture, component, confirm, resetCycle } = setup();
      const zulu = new Subject<null>();
      const beta = new Subject<null>();
      resetCycle.mockImplementation((id: string) => (id === 'radarr-zulu' ? zulu : beta));

      const zuluAccepted = component.resetCycle(RADARR_ZULU);
      confirm.accept();
      await zuluAccepted;
      fixture.detectChanges();
      const betaAccepted = component.resetCycle(SONARR_BETA);
      confirm.accept();
      await betaAccepted;
      fixture.detectChanges();

      beta.next(null);
      beta.complete();
      fixture.detectChanges();

      expect(resetButton(fixture, 'Beta').disabled).toBe(false);
      expect(resetButton(fixture, 'Zulu').disabled).toBe(true);
      expect(resetButton(fixture, 'Zulu').classList).toContain('btn--loading');

      zulu.next(null);
      zulu.complete();
      fixture.detectChanges();

      expect(resetButton(fixture, 'Zulu').disabled).toBe(false);
      expect(resetButton(fixture, 'Zulu').classList).not.toContain('btn--loading');
    });

    it('starts a reset when the button is clicked', async () => {
      const { fixture, confirm, resetCycle } = setup();

      resetButton(fixture, 'Zulu').click();
      fixture.detectChanges();
      expect(confirm.state()).not.toBeNull();
      confirm.accept();
      await fixture.whenStable();

      expect(resetCycle).toHaveBeenCalledWith('radarr-zulu');
    });

    it('re-enables the button when the reset fails', async () => {
      const { fixture, component, confirm, resetCycle } = setup();
      const inFlight = new Subject<null>();
      resetCycle.mockReturnValueOnce(inFlight);

      const accepted = component.resetCycle(RADARR_ZULU);
      confirm.accept();
      await accepted;
      inFlight.error(new ApiError('boom'));
      fixture.detectChanges();

      expect(resetButton(fixture, 'Zulu').disabled).toBe(false);
    });

    it('shows the error when the reset fails', async () => {
      const { component, confirm, resetCycle, toastError } = setup();
      resetCycle.mockReturnValueOnce(throwError(() => new ApiError('nothing searched yet')));

      const accepted = component.resetCycle(RADARR_ZULU);
      confirm.accept();
      await accepted;

      expect(toastError).toHaveBeenCalledWith('nothing searched yet');
    });
  });

  it('labels every filter select and the status chip group for assistive tech', () => {
    const { fixture, component } = setup();

    component.openFilters();
    fixture.detectChanges();
    fixture.detectChanges();

    const drawer = document.body.querySelector('.drawer') as HTMLElement;
    expect(drawer).not.toBeNull();
    const selects = Array.from(drawer.querySelectorAll('app-select'));
    expect(selects).toHaveLength(6);

    for (const select of selects) {
      const trigger = select.querySelector('button[role="combobox"]') as HTMLButtonElement | null;
      expect(trigger).not.toBeNull();
      const label = select.querySelector(`label[for="${trigger!.id}"]`) as HTMLLabelElement | null;
      expect(label).not.toBeNull();
      expect(label!.textContent!.trim().length).toBeGreaterThan(0);
    }

    const statusLabel = drawer.querySelector('#searches-status-label') as HTMLElement | null;
    const statusGroup = drawer.querySelector('.chip-group') as HTMLElement | null;
    expect(statusLabel?.textContent).toContain('Status');
    expect(statusGroup?.getAttribute('role')).toBe('group');
    expect(statusGroup?.getAttribute('aria-labelledby')).toBe('searches-status-label');
  });
});
