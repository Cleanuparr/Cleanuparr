import { PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { signal, WritableSignal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
import {
  CfScoreApi, CutoffFilter, MonitoredFilter, CfScoresSortBy, SortDirection,
} from '@core/api/cf-score.api';
import type {
  CfScoreEntriesResponse, CfScoreEntry, CfScoreHistoryResponse, CfScoreInstance,
  CfScoreStats, CfScoresQuery,
} from '@core/api/cf-score.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { QualityTabComponent } from './quality-tab.component';
import { IntersectionObserverStub } from '../../../../testing/intersection-observer.stub';

const PAGE_SIZE_KEY = PAGE_SIZE_STORAGE_KEYS.seekerQuality;

const INSTANCES: CfScoreInstance[] = [
  { id: 'sonarr-1', name: 'Sonarr Main', itemType: 'Sonarr', qualityProfiles: ['HD-1080p', 'Standard'] },
  { id: 'radarr-1', name: 'Radarr Main', itemType: 'Radarr', qualityProfiles: ['Ultra-HD', 'Standard'] },
  { id: 'readarr-1', name: 'Readarr Main', itemType: 'Readarr' },
];

const STATS: CfScoreStats = {
  totalTracked: 100,
  belowCutoff: 30,
  atOrAboveCutoff: 70,
  monitored: 90,
  unmonitored: 10,
  recentUpgrades: 4,
  perInstanceStats: [
    {
      instanceId: 'sonarr-1',
      instanceName: 'Sonarr Main',
      instanceType: 'Sonarr',
      totalTracked: 60,
      belowCutoff: 20,
      atOrAboveCutoff: 40,
      monitored: 55,
      unmonitored: 5,
      recentUpgrades: 3,
    },
  ],
};

function entry(partial: Partial<CfScoreEntry> = {}): CfScoreEntry {
  return {
    id: 'entry-1',
    arrInstanceId: 'sonarr-1',
    externalItemId: 42,
    episodeId: 7,
    itemType: 'Sonarr',
    title: 'The Show',
    fileId: 1,
    currentScore: 100,
    cutoffScore: 200,
    qualityProfileName: 'HD-1080p',
    isBelowCutoff: true,
    isMonitored: true,
    lastSyncedAt: '2026-07-30T10:00:00Z',
    lastUpgradedAt: null,
    ...partial,
  };
}

const SCORES: CfScoreEntriesResponse = {
  items: [entry(), entry({ id: 'entry-2', externalItemId: 43, episodeId: 0, title: 'The Movie', itemType: 'Radarr', isBelowCutoff: false })],
  page: 1,
  pageSize: 50,
  totalCount: 2,
  totalPages: 1,
};

const HISTORY: CfScoreHistoryResponse = {
  entries: [
    { score: 50, cutoffScore: 200, recordedAt: '2026-07-01T10:00:00Z' },
    { score: 100, cutoffScore: 200, recordedAt: '2026-07-20T10:00:00Z' },
  ],
};

interface Harness {
  fixture: ComponentFixture<QualityTabComponent>;
  component: QualityTabComponent;
  queries: CfScoresQuery[];
  lastQuery: () => CfScoresQuery;
  historyCalls: [string, number, number][];
  toastError: ReturnType<typeof vi.fn>;
  statsCalls: () => number;
  instancesCalls: () => number;
  hubVersion: WritableSignal<number>;
}

describe('QualityTabComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
    localStorage.removeItem(PAGE_SIZE_KEY);
  });

  function setup(options: {
    historyFails?: boolean;
    scoresLoadFails?: boolean;
    statsLoadFails?: boolean;
    instancesLoadFails?: boolean;
    failLoad?: () => boolean;
    failStats?: () => boolean;
    failInstances?: () => boolean;
    getScoresResponse?: (call: number) => Observable<CfScoreEntriesResponse>;
    getInstancesResponse?: (call: number) => Observable<{ instances: CfScoreInstance[] }>;
    getHistoryResponse?: (call: number) => Observable<CfScoreHistoryResponse>;
  } = {}): Harness {
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);
    const queries: CfScoresQuery[] = [];
    const historyCalls: [string, number, number][] = [];
    const toastErrorSpy = vi.fn();
    const hubVersion = signal(0);
    let statsCalls = 0;
    let instancesCalls = 0;
    let scoresCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: CfScoreApi,
          useValue: {
            getStats: () => {
              statsCalls++;
              if (options.statsLoadFails || options.failStats?.()) {
                return throwError(() => new ApiError('stats unavailable'));
              }
              return of(STATS);
            },
            getInstances: () => {
              instancesCalls++;
              if (options.getInstancesResponse) {
                return options.getInstancesResponse(instancesCalls);
              }
              if (options.instancesLoadFails || options.failInstances?.()) {
                return throwError(() => new ApiError('instances unavailable'));
              }
              return of({ instances: INSTANCES });
            },
            getScores: (query: CfScoresQuery) => {
              queries.push(query);
              scoresCalls++;
              if (options.getScoresResponse) {
                return options.getScoresResponse(scoresCalls);
              }
              if (options.scoresLoadFails || options.failLoad?.()) {
                return throwError(() => new ApiError('scores unavailable'));
              }
              return of(SCORES);
            },
            getItemHistory: (instanceId: string, itemId: number, episodeId: number) => {
              historyCalls.push([instanceId, itemId, episodeId]);
              if (options.getHistoryResponse) {
                return options.getHistoryResponse(historyCalls.length);
              }
              if (options.historyFails) {
                return throwError(() => new Error('boom'));
              }
              return of(HISTORY);
            },
          },
        },
        {
          provide: AppHubService,
          useValue: { cfScoresVersion: hubVersion },
        },
        {
          provide: ToastService,
          useValue: { error: toastErrorSpy, success: vi.fn() },
        },
      ],
    });

    const fixture = TestBed.createComponent(QualityTabComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      queries,
      lastQuery: () => queries[queries.length - 1],
      historyCalls,
      toastError: toastErrorSpy,
      statsCalls: () => statsCalls,
      instancesCalls: () => instancesCalls,
      hubVersion,
    };
  }

  function renderedChips(fixture: ComponentFixture<QualityTabComponent>): { name: string; value: string }[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.filter-chip') as NodeListOf<HTMLElement>).map((chip) => ({
      name: chip.querySelector('.filter-chip__name')!.textContent!.trim().replace(/:$/, ''),
      value: chip.querySelector('.filter-chip__value')!.textContent!.trim(),
    }));
  }

  it('builds the instance options from the instances resource and starts with the default query', () => {
    const { component, lastQuery } = setup();

    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Sonarr Main (Sonarr)', value: 'sonarr-1' },
      { label: 'Radarr Main (Radarr)', value: 'radarr-1' },
      { label: 'Readarr Main (Readarr)', value: 'readarr-1' },
    ]);
    expect(component.activeFilterCount()).toBe(0);
    expect(lastQuery()).toEqual({
      page: 1,
      pageSize: 50,
      search: undefined,
      instanceId: undefined,
      sortBy: CfScoresSortBy.Title,
      sortDirection: SortDirection.Asc,
      qualityProfile: undefined,
      cutoffFilter: CutoffFilter.All,
      monitoredFilter: MonitoredFilter.All,
    });
  });

  it('shows the global stats until an instance is selected and null for an instance with no stats', () => {
    const { fixture, component } = setup();

    expect(component.displayStats()).toBe(STATS);

    component.selectedInstanceId.set('sonarr-1');
    fixture.detectChanges();
    expect(component.displayStats()).toEqual(STATS.perInstanceStats[0]);

    component.selectedInstanceId.set('radarr-1');
    fixture.detectChanges();
    expect(component.displayStats()).toBeNull();
  });

  it('offers the deduped union of quality profiles and narrows it to the drafted instance while the drawer is open', () => {
    const { fixture, component } = setup();

    expect(component.qualityProfileOptions()).toEqual([
      { label: 'All profiles', value: '' },
      { label: 'HD-1080p', value: 'HD-1080p' },
      { label: 'Standard', value: 'Standard' },
      { label: 'Ultra-HD', value: 'Ultra-HD' },
    ]);

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-1');
    fixture.detectChanges();

    expect(component.qualityProfileOptions()).toEqual([
      { label: 'All profiles', value: '' },
      { label: 'Standard', value: 'Standard' },
      { label: 'Ultra-HD', value: 'Ultra-HD' },
    ]);
  });

  it('drops a drafted quality profile that does not belong to the drafted instance', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('qualityProfile', 'HD-1080p');
    component.updateDraft('instanceId', 'radarr-1');
    component.applyFilters();
    fixture.detectChanges();

    expect(component.applied().qualityProfile).toBe('');
    expect(lastQuery()).toMatchObject({ instanceId: 'radarr-1', qualityProfile: undefined });

    component.openFilters();
    component.updateDraft('qualityProfile', 'Ultra-HD');
    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery()).toMatchObject({ instanceId: 'radarr-1', qualityProfile: 'Ultra-HD' });
  });

  it('feeds the applied cutoff and monitored filters into the query and counts them', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('show');
    component.applySearch();
    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-1');
    component.updateDraft('qualityProfile', 'HD-1080p');
    component.updateDraft('cutoffFilter', CutoffFilter.Below);
    component.updateDraft('monitoredFilter', MonitoredFilter.Unmonitored);
    component.applyFilters();
    fixture.detectChanges();

    expect(component.drawerOpen()).toBe(false);
    expect(component.activeFilterCount()).toBe(4);
    expect(lastQuery()).toMatchObject({
      page: 1,
      search: 'show',
      instanceId: 'sonarr-1',
      qualityProfile: 'HD-1080p',
      cutoffFilter: CutoffFilter.Below,
      monitoredFilter: MonitoredFilter.Unmonitored,
    });

    component.openFilters();
    component.resetFilters();
    component.applyFilters();
    fixture.detectChanges();

    expect(component.activeFilterCount()).toBe(0);
    expect(lastQuery()).toMatchObject({
      instanceId: undefined,
      qualityProfile: undefined,
      cutoffFilter: CutoffFilter.All,
      monitoredFilter: MonitoredFilter.All,
    });
  });

  it('sends every supported sort column and direction and returns to the first page', () => {
    const { fixture, component, lastQuery } = setup();

    for (const sortBy of [
      CfScoresSortBy.CurrentScore,
      CfScoresSortBy.CutoffScore,
      CfScoresSortBy.QualityProfile,
      CfScoresSortBy.LastSyncedAt,
      CfScoresSortBy.LastUpgradedAt,
      CfScoresSortBy.Title,
    ]) {
      component.onPageChange(5);
      component.onSortByChange(sortBy);
      fixture.detectChanges();

      expect(lastQuery()).toMatchObject({ sortBy, page: 1 });
    }

    component.onPageChange(5);
    component.onSortOrderChange(SortDirection.Desc);
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ sortDirection: SortDirection.Desc, page: 1 });
  });

  it('pages through results, resets to page one on a filter change and persists the page size', () => {
    const { fixture, component, lastQuery } = setup();

    component.onPageChange(3);
    fixture.detectChanges();
    expect(lastQuery().page).toBe(3);

    component.searchQuery.set('movie');
    component.applySearch();
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ page: 1, search: 'movie' });

    component.onPageChange(2);
    component.onPageSizeChange(10);
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ page: 1, pageSize: 10 });
    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('10');
  });

  it('moves to page one and sends one search request 300 ms after typing on a later page', () => {
    vi.useFakeTimers();
    try {
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getScoresResponse: () => of(bigScores) });

      component.onPageChange(3);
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
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getScoresResponse: () => of(bigScores) });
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
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getScoresResponse: () => of(bigScores) });
      component.onPageChange(3);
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
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getScoresResponse: () => of(bigScores) });
      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      component.onPageChange(2);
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
      const { fixture, component, queries, lastQuery } = setup();
      const beforeSearch = queries.length;

      component.searchQuery.set('abc');
      fixture.detectChanges();
      vi.advanceTimersByTime(300);
      fixture.detectChanges();

      expect(queries.length).toBe(beforeSearch + 1);
      expect(component.currentPage()).toBe(1);
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc' });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while a filter change runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, lastQuery } = setup({ getScoresResponse: () => of(bigScores) });
      component.onPageChange(2);
      fixture.detectChanges();

      component.searchQuery.set('abc');
      fixture.detectChanges();
      component.openFilters();
      component.updateDraft('cutoffFilter', CutoffFilter.Below);
      component.applyFilters();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastQuery()).toMatchObject({
        page: 1,
        search: undefined,
        cutoffFilter: CutoffFilter.Below,
      });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastQuery()).toMatchObject({
        page: 1,
        search: 'abc',
        cutoffFilter: CutoffFilter.Below,
      });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while Refresh runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, lastQuery } = setup({ getScoresResponse: () => of(bigScores) });
      component.onPageChange(2);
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
      const bigScores: CfScoreEntriesResponse = { ...SCORES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries } = setup({ getScoresResponse: () => of(bigScores) });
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
      getScoresResponse: (call) => of({
        items: call === 3 ? SCORES.items : [],
        page: call === 2 ? 4 : call === 3 ? 3 : 1,
        pageSize: 50,
        totalCount: 120,
        totalPages: 3,
      } as CfScoreEntriesResponse),
    });

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(3);
    expect(queries.map((q) => q.page)).toEqual([1, 4, 3]);
  });

  it('returns to page one when the list becomes empty', () => {
    const { fixture, component, queries } = setup({
      getScoresResponse: () => of({
        items: [],
        page: 1,
        pageSize: 50,
        totalCount: 0,
        totalPages: 0,
      } as CfScoreEntriesResponse),
    });

    component.onPageChange(2);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(1);
    expect(queries.map((q) => q.page)).toEqual([1, 2, 1]);
  });

  it('keeps a page inside the range after a reload (control)', () => {
    const { fixture, component, queries } = setup({
      getScoresResponse: () => of({ ...SCORES, totalCount: 120, totalPages: 3 }),
    });

    component.onPageChange(2);
    fixture.detectChanges();
    component.refresh();
    fixture.detectChanges();

    expect(component.currentPage()).toBe(2);
    expect(queries.map((q) => q.page)).toEqual([1, 2, 2]);
  });

  it('leaves the page alone while a load fails (control)', () => {
    const { fixture, component, queries } = setup({
      getScoresResponse: (call) => call === 1
        ? of({ ...SCORES, totalCount: 120, totalPages: 3 })
        : throwError(() => new ApiError('scores unavailable')),
    });

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(4);
    expect(queries.map((q) => q.page)).toEqual([1, 4]);
  });

  it('loads the score history when a row expands and clears it when the same row collapses', () => {
    const { fixture, component, historyCalls } = setup();

    component.toggleExpand(SCORES.items[0]);
    fixture.detectChanges();

    expect(historyCalls).toEqual([['sonarr-1', 42, 7]]);
    expect(component.expandedId()).toBe('entry-1');
    expect(component.historyLoading()).toBe(false);
    expect(component.historyEntries()).toEqual(HISTORY.entries);

    component.toggleExpand(SCORES.items[0]);
    fixture.detectChanges();

    expect(component.expandedId()).toBeNull();
    expect(component.historyEntries()).toEqual([]);
    expect(historyCalls).toHaveLength(1);
  });

  it('prevents Space scrolling and repeated toggles on both row regions', () => {
    const { fixture, component } = setup();
    const main = fixture.nativeElement.querySelector('.score-row__main') as HTMLElement;
    const title = fixture.nativeElement.querySelector('.score-row__title') as HTMLElement;
    const press = (target: HTMLElement, key: string, repeat = false): KeyboardEvent => {
      const event = new KeyboardEvent('keydown', { key, repeat, bubbles: true, cancelable: true });
      target.dispatchEvent(event);
      fixture.detectChanges();
      return event;
    };

    const opened = press(main, ' ');
    expect(opened.defaultPrevented).toBe(true);
    expect(component.expandedId()).toBe('entry-1');

    const held = press(main, ' ', true);
    expect(held.defaultPrevented).toBe(true);
    expect(component.expandedId()).toBe('entry-1');

    const repeatEnter = press(main, 'Enter', true);
    expect(component.expandedId()).toBe('entry-1');
    expect(repeatEnter.defaultPrevented).toBe(false);

    const collapsed = press(title, ' ');
    expect(collapsed.defaultPrevented).toBe(true);
    expect(component.expandedId()).toBeNull();
  });

  it('reloads the open row history when cfScoresVersion goes up', () => {
    const { fixture, historyCalls, hubVersion } = setup();

    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();
    expect(historyCalls).toEqual([['sonarr-1', 42, 7]]);

    hubVersion.set(1);
    fixture.detectChanges();

    expect(historyCalls).toEqual([
      ['sonarr-1', 42, 7],
      ['sonarr-1', 42, 7],
    ]);
  });

  it('reloads the open row history when Refresh is clicked', () => {
    const updated: CfScoreHistoryResponse = {
      entries: [{ score: 99, cutoffScore: 200, recordedAt: '2026-07-30T10:00:00Z' }],
    };
    const { fixture, historyCalls } = setup({
      getHistoryResponse: (call) => of(call === 1 ? HISTORY : updated),
    });
    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    const refresh = Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button')).find(
      (el) => el.textContent!.trim() === 'Refresh',
    )!;
    refresh.click();
    fixture.detectChanges();

    expect(historyCalls).toHaveLength(2);
    const scores: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.history-table__score'));
    expect(scores.map((score) => score.textContent!.trim())).toEqual(['99']);
  });

  it('keeps the open row history and shows the error when Refresh cannot reload it', () => {
    const { fixture, component, toastError } = setup({
      getHistoryResponse: (call) => (call === 1 ? of(HISTORY) : throwError(() => new Error('boom'))),
    });
    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    component.refresh();
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('Failed to load score history');
    expect(component.historyEntries()).toEqual(HISTORY.entries);
  });

  it('shows the error when a reload replaces a pending history request and fails', () => {
    const { fixture, toastError, hubVersion, historyCalls } = setup({
      getHistoryResponse: (call) =>
        (call === 1 ? new Subject<CfScoreHistoryResponse>() : throwError(() => new Error('boom'))),
    });
    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    hubVersion.set(1);
    fixture.detectChanges();

    expect(historyCalls).toHaveLength(2);
    expect(toastError).toHaveBeenCalledWith('Failed to load score history');
  });

  it('closes the open row and stops loading its history when the row leaves the list', () => {
    const { fixture, component, historyCalls, hubVersion } = setup({
      getScoresResponse: (call) => of(call === 1 ? SCORES : { ...SCORES, items: [SCORES.items[1]] }),
    });
    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();
    expect(historyCalls).toHaveLength(1);

    component.onPageChange(2);
    fixture.detectChanges();
    hubVersion.set(1);
    fixture.detectChanges();
    component.refresh();
    fixture.detectChanges();

    expect(component.expandedId()).toBeNull();
    expect(component.historyEntries()).toEqual([]);
    expect(historyCalls).toHaveLength(1);
  });

  it('shows no error when a history request fails after its row left the list', () => {
    const history = new Subject<CfScoreHistoryResponse>();
    const { fixture, component, toastError } = setup({
      getScoresResponse: (call) => of(call === 1 ? SCORES : { ...SCORES, items: [SCORES.items[1]] }),
      getHistoryResponse: () => history,
    });
    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    component.onPageChange(2);
    fixture.detectChanges();
    history.error(new Error('boom'));
    fixture.detectChanges();

    expect(component.historyLoading()).toBe(false);
    expect(toastError).not.toHaveBeenCalled();
  });

  it('keeps the row open when the list fails to load and comes back with it', async () => {
    const retried = new Subject<CfScoreEntriesResponse>();
    const { fixture, component } = setup({
      getScoresResponse: (call) => {
        if (call === 2) {
          return throwError(() => new ApiError('scores unavailable'));
        }
        return call === 1 ? of(SCORES) : retried;
      },
    });
    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    component.refresh();
    fixture.detectChanges();
    expect(component.loadError()).toBe(true);

    component.retry();
    fixture.detectChanges();
    expect(component.expandedId()).toBe('entry-1');

    retried.next(SCORES);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.expandedId()).toBe('entry-1');
    expect(fixture.nativeElement.querySelectorAll('.history-table__score')).toHaveLength(2);
  });

  it('requests no history on a version bump when no row is open (control)', () => {
    const { fixture, historyCalls, hubVersion } = setup();

    hubVersion.set(1);
    fixture.detectChanges();

    expect(historyCalls).toEqual([]);
  });

  it('keeps the open row history visible while a background reload is pending', () => {
    const reloaded = new Subject<CfScoreHistoryResponse>();
    const { fixture, component, hubVersion, historyCalls } = setup({
      getHistoryResponse: (call) => (call === 1 ? of(HISTORY) : reloaded),
    });

    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    hubVersion.set(1);
    fixture.detectChanges();

    expect(historyCalls).toHaveLength(2);
    expect(component.historyLoading()).toBe(false);
    expect(component.historyEntries()).toEqual(HISTORY.entries);
    expect(fixture.nativeElement.textContent).not.toContain('Loading...');
    expect(fixture.nativeElement.querySelectorAll('.history-table__score')).toHaveLength(2);

    const updated: CfScoreHistoryResponse = {
      entries: [{ score: 90, cutoffScore: 200, recordedAt: '2026-07-30T10:00:00Z' }],
    };
    reloaded.next(updated);
    fixture.detectChanges();

    expect(component.historyEntries()).toEqual(updated.entries);
    expect(component.historyLoading()).toBe(false);
  });

  it('keeps the open row history and shows no toast when a background reload fails', () => {
    const { fixture, component, toastError, hubVersion, historyCalls } = setup({
      getHistoryResponse: (call) => (call === 1 ? of(HISTORY) : throwError(() => new Error('boom'))),
    });

    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();

    hubVersion.set(1);
    fixture.detectChanges();

    expect(historyCalls).toHaveLength(2);
    expect(component.historyEntries()).toEqual(HISTORY.entries);
    expect(component.historyLoading()).toBe(false);
    expect(toastError).not.toHaveBeenCalled();
  });

  it('ignores a late background history answer after another row opens', () => {
    const background = new Subject<CfScoreHistoryResponse>();
    const second = new Subject<CfScoreHistoryResponse>();
    const secondHistory: CfScoreHistoryResponse = {
      entries: [{ score: 20, cutoffScore: 200, recordedAt: '2026-07-03T10:00:00Z' }],
    };
    const { fixture, component, historyCalls, hubVersion } = setup({
      getHistoryResponse: (call) => (call === 1 ? of(HISTORY) : call === 2 ? background : second),
    });

    (fixture.nativeElement.querySelector('.score-row__title') as HTMLElement).click();
    fixture.detectChanges();
    hubVersion.set(1);
    fixture.detectChanges();
    expect(historyCalls).toHaveLength(2);

    const secondRow = fixture.nativeElement.querySelectorAll('.score-row__title')[1] as HTMLElement;
    secondRow.click();
    fixture.detectChanges();
    expect(historyCalls).toHaveLength(3);

    background.next({ entries: [{ score: 5, cutoffScore: 200, recordedAt: '2026-07-01T10:00:00Z' }] });
    fixture.detectChanges();
    expect(component.historyEntries()).toEqual([]);
    expect(component.historyLoading()).toBe(true);

    second.next(secondHistory);
    fixture.detectChanges();
    expect(component.historyEntries()).toEqual(secondHistory.entries);
    expect(component.historyLoading()).toBe(false);
  });

  it('stops the history spinner when the history request fails', () => {
    const { fixture, component } = setup({ historyFails: true });

    component.toggleExpand(SCORES.items[0]);
    fixture.detectChanges();

    expect(component.historyLoading()).toBe(false);
    expect(component.historyEntries()).toEqual([]);
  });

  it('shows the history of the last opened row when answers arrive in reverse order', () => {
    const first = new Subject<CfScoreHistoryResponse>();
    const second = new Subject<CfScoreHistoryResponse>();
    const firstHistory: CfScoreHistoryResponse = {
      entries: [{ score: 10, cutoffScore: 200, recordedAt: '2026-07-02T10:00:00Z' }],
    };
    const secondHistory: CfScoreHistoryResponse = {
      entries: [{ score: 20, cutoffScore: 200, recordedAt: '2026-07-03T10:00:00Z' }],
    };
    const { fixture, component, historyCalls } = setup({ getHistoryResponse: (call) => (call === 1 ? first : second) });

    const rows = fixture.nativeElement.querySelectorAll('.score-row__main') as NodeListOf<HTMLElement>;
    rows[0].click();
    rows[1].click();
    fixture.detectChanges();
    expect(historyCalls).toEqual([['sonarr-1', 42, 7], ['sonarr-1', 43, 0]]);

    const expectHistoryUnderSecondRow = (): void => {
      const items = fixture.nativeElement.querySelectorAll('.score-row') as NodeListOf<HTMLElement>;
      const scores = Array.from(items[1].querySelectorAll('.history-table__score')).map((el) => el.textContent);
      expect(items[0].querySelector('.score-row__details')).toBeNull();
      expect(scores).toEqual(['20']);
    };

    second.next(secondHistory);
    fixture.detectChanges();
    expect(component.historyEntries()).toEqual(secondHistory.entries);
    expect(component.historyLoading()).toBe(false);
    expectHistoryUnderSecondRow();

    first.next(firstHistory);
    fixture.detectChanges();
    expect(component.historyEntries()).toEqual(secondHistory.entries);
    expect(component.historyLoading()).toBe(false);
    expectHistoryUnderSecondRow();
  });

  it('ignores the error of a row that is no longer open', () => {
    const first = new Subject<CfScoreHistoryResponse>();
    const second = new Subject<CfScoreHistoryResponse>();
    const secondHistory: CfScoreHistoryResponse = {
      entries: [{ score: 20, cutoffScore: 200, recordedAt: '2026-07-03T10:00:00Z' }],
    };
    const { fixture, component, toastError } = setup({ getHistoryResponse: (call) => (call === 1 ? first : second) });

    component.toggleExpand(SCORES.items[0]);
    component.toggleExpand(SCORES.items[1]);
    fixture.detectChanges();

    first.error(new Error('stale'));
    fixture.detectChanges();
    expect(component.historyLoading()).toBe(true);
    expect(component.historyEntries()).toEqual([]);
    expect(toastError).not.toHaveBeenCalled();

    second.next(secondHistory);
    fixture.detectChanges();
    expect(component.historyLoading()).toBe(false);
    expect(component.historyEntries()).toEqual(secondHistory.entries);
  });

  it('shows one correct history list after closing and reopening the same row', () => {
    const first = new Subject<CfScoreHistoryResponse>();
    const second = new Subject<CfScoreHistoryResponse>();
    const oldHistory: CfScoreHistoryResponse = {
      entries: [{ score: 10, cutoffScore: 200, recordedAt: '2026-07-02T10:00:00Z' }],
    };
    const newHistory: CfScoreHistoryResponse = {
      entries: [{ score: 30, cutoffScore: 200, recordedAt: '2026-07-04T10:00:00Z' }],
    };
    const { fixture, component, historyCalls } = setup({ getHistoryResponse: (call) => (call === 1 ? first : second) });

    component.toggleExpand(SCORES.items[0]);
    component.toggleExpand(SCORES.items[0]);
    component.toggleExpand(SCORES.items[0]);
    fixture.detectChanges();
    expect(historyCalls).toHaveLength(2);

    first.next(oldHistory);
    fixture.detectChanges();
    expect(component.historyEntries()).toEqual([]);
    expect(component.historyLoading()).toBe(true);

    second.next(newHistory);
    fixture.detectChanges();
    expect(component.historyEntries()).toEqual(newHistory.entries);
    expect(component.historyLoading()).toBe(false);
  });

  it('ignores a late history answer after the component is destroyed', () => {
    const pending = new Subject<CfScoreHistoryResponse>();
    const { fixture, component, toastError } = setup({ getHistoryResponse: () => pending });

    component.toggleExpand(SCORES.items[0]);
    fixture.destroy();

    pending.next(HISTORY);
    pending.error(new Error('late'));
    expect(component.historyEntries()).toEqual([]);
    expect(component.historyLoading()).toBe(true);
    expect(toastError).not.toHaveBeenCalled();
  });

  it('renders a row per score with its status and monitored labels', () => {
    const { fixture, component } = setup();

    expect(component.totalRecords()).toBe(2);
    const titles = Array.from(fixture.nativeElement.querySelectorAll('.score-row__title')).map((row) =>
      (row as HTMLElement).textContent!.trim(),
    );
    expect(titles).toEqual(['The Show', 'The Movie']);

    expect(component.statusLabel(true)).toBe('Below Cutoff');
    expect(component.statusLabel(false)).toBe('Met');
    expect(component.statusSeverity(true)).toBe('warning');
    expect(component.statusSeverity(false)).toBe('success');
    expect(component.itemTypeSeverity('Sonarr')).toBe('info');
    expect(component.itemTypeSeverity('Radarr')).toBe('info');
    expect(component.itemTypeSeverity('Readarr')).toBe('default');
  });

  it('toasts a generic message when loading score history fails', () => {
    const { fixture, component, toastError } = setup({ historyFails: true });

    component.toggleExpand(SCORES.items[0]);
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('Failed to load score history');
  });

  it('keeps the stats bar hidden when loading CF score stats fails', () => {
    const { fixture } = setup({ statsLoadFails: true });

    expect(fixture.nativeElement.querySelector('.stats-bar')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Tracked');
  });

  it('shows the empty state when no scores have been tracked', () => {
    const { fixture } = setup({
      getScoresResponse: () => of({ items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 }),
    });

    expect(fixture.nativeElement.textContent).toContain('No scores tracked');
    expect(fixture.nativeElement.textContent).toContain("Enable 'Use Custom Format Score' in Seeker settings to start tracking.");
  });

  it('shows no empty state while the score list is still loading', () => {
    const pending = new Subject<CfScoreEntriesResponse>();
    const { fixture } = setup({ getScoresResponse: () => pending });

    expect(fixture.nativeElement.querySelector('app-empty-state')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('No scores tracked');
  });

  it('shows a load error state with Retry instead of the empty state and hides the paginator', () => {
    const { fixture } = setup({ scoresLoadFails: true });
    const element: HTMLElement = fixture.nativeElement;

    expect(element.textContent).toContain('Could not load quality scores');
    expect(element.textContent).toContain('The server returned an error. Check the connection and try again.');
    expect(element.querySelector('app-empty-state button')?.textContent?.trim()).toBe('Retry');
    expect(element.textContent).not.toContain('No scores tracked');
    expect(element.querySelector('app-paginator')).toBeNull();
  });

  it('reloads the quality scores and clears the error when Retry is clicked', () => {
    let fail = true;
    const { fixture, queries } = setup({ failLoad: () => fail });
    const before = queries.length;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;

    fail = false;
    retry.click();
    fixture.detectChanges();

    expect(queries.length).toBe(before + 1);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load quality scores');
    expect(fixture.nativeElement.textContent).toContain('The Show');
  });

  it('reloads the failed stats and instances when Retry recovers the page', () => {
    let fail = true;
    const { fixture, component, statsCalls, instancesCalls } = setup({
      failLoad: () => fail,
      failStats: () => fail,
      failInstances: () => fail,
    });

    expect(statsCalls()).toBe(1);
    expect(instancesCalls()).toBe(1);
    expect(component.stats()).toBeNull();
    expect(component.instanceOptions()).toEqual([{ label: 'All Instances', value: '' }]);

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(statsCalls()).toBe(2);
    expect(instancesCalls()).toBe(2);
    expect(component.stats()).toEqual(STATS);
    expect(fixture.nativeElement.querySelector('.stats-bar')).not.toBeNull();
    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Sonarr Main (Sonarr)', value: 'sonarr-1' },
      { label: 'Radarr Main (Radarr)', value: 'radarr-1' },
      { label: 'Readarr Main (Readarr)', value: 'readarr-1' },
    ]);
  });

  it('keeps loaded stats and instances without refetching them when Retry reloads the scores', () => {
    let fail = true;
    const { fixture, statsCalls, instancesCalls } = setup({ failLoad: () => fail });
    const statsBefore = statsCalls();
    const instancesBefore = instancesCalls();

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(statsCalls()).toBe(statsBefore);
    expect(instancesCalls()).toBe(instancesBefore);
  });

  it('toasts once per resource when hub refreshes keep failing', () => {
    const { fixture, toastError, hubVersion } = setup({
      scoresLoadFails: true,
      statsLoadFails: true,
      instancesLoadFails: true,
    });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;
    const scoresMessage = 'Failed to load CF scores: scores unavailable';
    const statsMessage = 'Failed to load CF score stats: stats unavailable';
    const instancesMessage = 'Failed to load instances: instances unavailable';
    expect(count(scoresMessage)).toBe(1);
    expect(count(statsMessage)).toBe(1);
    expect(count(instancesMessage)).toBe(1);

    hubVersion.set(1);
    fixture.detectChanges();
    hubVersion.set(2);
    fixture.detectChanges();

    expect(count(scoresMessage)).toBe(1);
    expect(count(statsMessage)).toBe(1);
    expect(count(instancesMessage)).toBe(1);
  });

  it('toasts again on the second failure after a successful hub refresh (control)', () => {
    let fail = false;
    const { fixture, toastError, hubVersion } = setup({ failLoad: () => fail, failStats: () => fail });
    const count = (): number => toastError.mock.calls
      .filter(([m]) => m === 'Failed to load CF scores: scores unavailable').length;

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
    const { fixture, toastError } = setup({
      scoresLoadFails: true,
      statsLoadFails: true,
      instancesLoadFails: true,
    });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;

    fixture.componentInstance.refresh();
    fixture.detectChanges();

    expect(count('Failed to load CF scores: scores unavailable')).toBe(2);
    expect(count('Failed to load CF score stats: stats unavailable')).toBe(2);
    expect(count('Failed to load instances: instances unavailable')).toBe(2);
  });

  it('toasts again when Retry fails again (control)', () => {
    const { fixture, toastError } = setup({
      scoresLoadFails: true,
      statsLoadFails: true,
      instancesLoadFails: true,
    });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;

    fixture.componentInstance.retry();
    fixture.detectChanges();

    expect(count('Failed to load CF scores: scores unavailable')).toBe(2);
    expect(count('Failed to load CF score stats: stats unavailable')).toBe(2);
    expect(count('Failed to load instances: instances unavailable')).toBe(2);
  });

  it('toasts the error message when loading CF scores fails', () => {
    const { fixture, toastError } = setup({ scoresLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load CF scores: scores unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('toasts the error message when loading CF score stats fails', () => {
    const { fixture, toastError } = setup({ statsLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load CF score stats: stats unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('renders one chip per applied filter with drawer labels and matches the Filters badge count', () => {
    const { fixture, component } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-1');
    component.updateDraft('qualityProfile', 'HD-1080p');
    component.updateDraft('cutoffFilter', CutoffFilter.Below);
    component.updateDraft('monitoredFilter', MonitoredFilter.Unmonitored);
    component.applyFilters();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([
      { name: 'Instance', value: 'Sonarr Main (Sonarr)' },
      { name: 'Quality profile', value: 'HD-1080p' },
      { name: 'Cutoff status', value: 'Below cutoff' },
      { name: 'Monitored', value: 'Unmonitored only' },
    ]);
    expect(component.activeFilterCount()).toBe(4);
    expect(fixture.nativeElement.querySelector('ul[aria-label="Active filters"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.toolbar__actions app-badge').textContent.trim()).toBe('4');
  });

  it('shows the raw instance value on the chip while the instance name is not loaded', () => {
    const { fixture, component } = setup({ instancesLoadFails: true });

    component.openFilters();
    component.updateDraft('instanceId', 'missing-instance');
    component.applyFilters();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([{ name: 'Instance', value: 'missing-instance' }]);
  });

  it('removes only the chosen filter, updates the query and returns to page one', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('movie');
    component.applySearch();
    component.onPageSizeChange(10);
    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-1');
    component.updateDraft('qualityProfile', 'HD-1080p');
    component.updateDraft('cutoffFilter', CutoffFilter.Below);
    component.applyFilters();
    fixture.detectChanges();
    component.onPageChange(3);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('button[aria-label^="Remove filter: Cutoff status"]') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([
      { name: 'Instance', value: 'Sonarr Main (Sonarr)' },
      { name: 'Quality profile', value: 'HD-1080p' },
    ]);
    expect(component.activeFilterCount()).toBe(2);
    expect(component.selectedInstanceId()).toBe('sonarr-1');
    expect(lastQuery()).toMatchObject({
      page: 1,
      pageSize: 10,
      search: 'movie',
      instanceId: 'sonarr-1',
      qualityProfile: 'HD-1080p',
      cutoffFilter: CutoffFilter.All,
      monitoredFilter: MonitoredFilter.All,
    });
  });

  it('clears every filter but keeps search text, sort and page size', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('movie');
    component.applySearch();
    component.onSortByChange(CfScoresSortBy.CurrentScore);
    component.onPageSizeChange(10);
    component.openFilters();
    component.updateDraft('instanceId', 'sonarr-1');
    component.updateDraft('qualityProfile', 'HD-1080p');
    component.applyFilters();
    fixture.detectChanges();
    component.onPageChange(3);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('.filter-chips__clear button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(document.activeElement).toBe(fixture.nativeElement.querySelector('.toolbar__actions button'));

    expect(renderedChips(fixture)).toEqual([]);
    expect(fixture.nativeElement.querySelector('ul[aria-label="Active filters"]')).toBeNull();
    expect(component.activeFilterCount()).toBe(0);
    expect(component.selectedInstanceId()).toBe('');
    expect(component.searchQuery()).toBe('movie');
    expect(component.sortBy()).toBe(CfScoresSortBy.CurrentScore);
    expect(component.pageSize()).toBe(10);
    expect(lastQuery()).toMatchObject({
      page: 1,
      pageSize: 10,
      search: 'movie',
      instanceId: undefined,
      qualityProfile: undefined,
      cutoffFilter: CutoffFilter.All,
      monitoredFilter: MonitoredFilter.All,
      sortBy: CfScoresSortBy.CurrentScore,
    });
  });

  it('reloads the instances that feed the instance filter on Refresh', () => {
    const { fixture, component, instancesCalls } = setup();
    expect(instancesCalls()).toBe(1);

    component.refresh();
    fixture.detectChanges();

    expect(instancesCalls()).toBe(2);
  });

  it('keeps the selected instance when Refresh removes it from the instance list', () => {
    const { fixture, component, instancesCalls, lastQuery } = setup({
      getInstancesResponse: (call) => of({
        instances: call === 1 ? INSTANCES : INSTANCES.filter((instance) => instance.id !== 'radarr-1'),
      }),
    });
    component.openFilters();
    component.updateDraft('instanceId', 'radarr-1');
    component.applyFilters();
    fixture.detectChanges();
    expect(component.instanceOptions()).toContainEqual({ label: 'Radarr Main (Radarr)', value: 'radarr-1' });

    component.refresh();
    fixture.detectChanges();

    expect(instancesCalls()).toBe(2);
    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Sonarr Main (Sonarr)', value: 'sonarr-1' },
      { label: 'Readarr Main (Readarr)', value: 'readarr-1' },
    ]);
    expect(component.selectedInstanceId()).toBe('radarr-1');
    expect(renderedChips(fixture)).toEqual([{ name: 'Instance', value: 'radarr-1' }]);
    expect(lastQuery().instanceId).toBe('radarr-1');
  });

  it('keeps the quality profile filter when filters are applied after the instances failed to reload', () => {
    const { fixture, component, lastQuery } = setup({
      getInstancesResponse: (call) => call === 1
        ? of({ instances: INSTANCES })
        : throwError(() => new ApiError('instances unavailable')),
    });
    const profile = INSTANCES[0].qualityProfiles![0];
    component.openFilters();
    component.updateDraft('qualityProfile', profile);
    component.applyFilters();
    fixture.detectChanges();
    expect(lastQuery().qualityProfile).toBe(profile);

    component.refresh();
    fixture.detectChanges();
    component.openFilters();
    component.updateDraft('monitoredFilter', MonitoredFilter.Monitored);
    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery()).toMatchObject({ qualityProfile: profile, monitoredFilter: MonitoredFilter.Monitored });
  });

  it('clears the quality profile filter when the reloaded instance list is empty (control)', () => {
    const { fixture, component, lastQuery } = setup({
      getInstancesResponse: (call) => of({ instances: call === 1 ? INSTANCES : [] }),
    });
    component.openFilters();
    component.updateDraft('qualityProfile', INSTANCES[0].qualityProfiles![0]);
    component.applyFilters();
    component.refresh();
    fixture.detectChanges();

    component.applyFilters();
    fixture.detectChanges();

    expect(lastQuery().qualityProfile).toBeUndefined();
  });

  it('toasts the error message when loading instances fails', () => {
    const { fixture, toastError } = setup({ instancesLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load instances: instances unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });
});
