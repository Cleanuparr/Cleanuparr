import { PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { signal, WritableSignal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
import { CfScoreApi, CfUpgradesSortBy, SortDirection } from '@core/api/cf-score.api';
import type { CfScoreInstance, CfScoreUpgradesQuery, CfScoreUpgradesResponse } from '@core/api/cf-score.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { UpgradesTabComponent } from './upgrades-tab.component';
import { IntersectionObserverStub } from '../../../../testing/intersection-observer.stub';

const PAGE_SIZE_KEY = PAGE_SIZE_STORAGE_KEYS.seekerUpgrades;

const INSTANCES: CfScoreInstance[] = [
  { id: 'sonarr-1', name: 'Sonarr Main', itemType: 'Sonarr' },
  { id: 'radarr-1', name: 'Radarr Main', itemType: 'Radarr' },
];

const UPGRADES: CfScoreUpgradesResponse = {
  items: [
    {
      arrInstanceId: 'sonarr-1',
      externalItemId: 1,
      episodeId: 3,
      itemType: 'Sonarr',
      title: 'The Show',
      previousScore: 10,
      newScore: 120,
      cutoffScore: 100,
      upgradedAt: '2026-07-30T10:00:00Z',
    },
    {
      arrInstanceId: 'radarr-1',
      externalItemId: 2,
      episodeId: 0,
      itemType: 'Radarr',
      title: 'The Movie',
      previousScore: 0,
      newScore: 50,
      cutoffScore: 100,
      upgradedAt: '2026-07-29T10:00:00Z',
    },
  ],
  page: 1,
  pageSize: 50,
  totalCount: 2,
  totalPages: 1,
};

interface Harness {
  fixture: ComponentFixture<UpgradesTabComponent>;
  component: UpgradesTabComponent;
  queries: CfScoreUpgradesQuery[];
  lastQuery: () => CfScoreUpgradesQuery;
  toastError: ReturnType<typeof vi.fn>;
  instancesCalls: () => number;
  hubVersion: WritableSignal<number>;
}

describe('UpgradesTabComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
    localStorage.removeItem(PAGE_SIZE_KEY);
  });

  function setup(options: {
    upgradesLoadFails?: boolean;
    instancesLoadFails?: boolean;
    failLoad?: () => boolean;
    failInstances?: () => boolean;
    getUpgradesResponse?: (call: number) => Observable<CfScoreUpgradesResponse>;
    getInstancesResponse?: (call: number) => Observable<{ instances: CfScoreInstance[] }>;
  } = {}): Harness {
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);
    const queries: CfScoreUpgradesQuery[] = [];
    const toastErrorSpy = vi.fn();
    const hubVersion = signal(0);
    let instancesCalls = 0;
    let upgradesCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: CfScoreApi,
          useValue: {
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
            getRecentUpgrades: (query: CfScoreUpgradesQuery) => {
              queries.push(query);
              upgradesCalls++;
              if (options.getUpgradesResponse) {
                return options.getUpgradesResponse(upgradesCalls);
              }
              if (options.upgradesLoadFails || options.failLoad?.()) {
                return throwError(() => new ApiError('upgrades unavailable'));
              }
              return of(UPGRADES);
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

    const fixture = TestBed.createComponent(UpgradesTabComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      queries,
      lastQuery: () => queries[queries.length - 1],
      toastError: toastErrorSpy,
      instancesCalls: () => instancesCalls,
      hubVersion,
    };
  }

  function renderedChips(fixture: ComponentFixture<UpgradesTabComponent>): { name: string; value: string }[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.filter-chip') as NodeListOf<HTMLElement>).map((chip) => ({
      name: chip.querySelector('.filter-chip__name')!.textContent!.trim().replace(/:$/, ''),
      value: chip.querySelector('.filter-chip__value')!.textContent!.trim(),
    }));
  }

  it('starts on the last thirty days with no active filters', () => {
    const { component, lastQuery } = setup();

    expect(component.activeFilterCount()).toBe(0);
    expect(lastQuery()).toEqual({
      page: 1,
      pageSize: 50,
      instanceId: undefined,
      days: 30,
      search: undefined,
      sortBy: CfUpgradesSortBy.UpgradedAt,
      sortDirection: SortDirection.Desc,
    });
  });

  it('builds the instance options from the instances resource', () => {
    const { component } = setup();

    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Sonarr Main (Sonarr)', value: 'sonarr-1' },
      { label: 'Radarr Main (Radarr)', value: 'radarr-1' },
    ]);
  });

  it('applies the instance and time range from the drawer and counts them as active filters', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-1');
    component.updateDraft('timeRange', '7');
    component.applyFilters();
    fixture.detectChanges();

    expect(component.drawerOpen()).toBe(false);
    expect(component.selectedInstanceId()).toBe('radarr-1');
    expect(component.activeFilterCount()).toBe(2);
    expect(lastQuery()).toMatchObject({ instanceId: 'radarr-1', days: 7, page: 1 });

    component.openFilters();
    component.resetFilters();
    component.applyFilters();
    fixture.detectChanges();

    expect(component.activeFilterCount()).toBe(0);
    expect(lastQuery()).toMatchObject({ instanceId: undefined, days: 30 });
  });

  it('sends zero days for all time and omits the day count when the range is not a number', () => {
    const { fixture, component, lastQuery } = setup();

    component.openFilters();
    component.updateDraft('timeRange', '0');
    component.applyFilters();
    fixture.detectChanges();
    expect(lastQuery().days).toBe(0);
    expect(component.activeFilterCount()).toBe(1);

    component.openFilters();
    component.updateDraft('timeRange', '');
    component.applyFilters();
    fixture.detectChanges();
    expect(lastQuery().days).toBeUndefined();
  });

  it('sends every supported sort column and direction and returns to the first page', () => {
    const { fixture, component, lastQuery } = setup();

    for (const sortBy of [
      CfUpgradesSortBy.Title,
      CfUpgradesSortBy.NewScore,
      CfUpgradesSortBy.PreviousScore,
      CfUpgradesSortBy.ScoreDelta,
      CfUpgradesSortBy.CutoffScore,
      CfUpgradesSortBy.UpgradedAt,
    ]) {
      component.onPageChange(6);
      component.onSortByChange(sortBy);
      fixture.detectChanges();

      expect(lastQuery()).toMatchObject({ sortBy, page: 1 });
    }

    component.onPageChange(6);
    component.onSortOrderChange(SortDirection.Asc);
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ sortDirection: SortDirection.Asc, page: 1 });
  });

  it('pages through results, resets to page one on a search change and persists the page size', () => {
    const { fixture, component, lastQuery } = setup();

    component.onPageChange(4);
    fixture.detectChanges();
    expect(lastQuery().page).toBe(4);

    component.searchQuery.set('movie');
    component.applySearch();
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ page: 1, search: 'movie' });

    component.onPageChange(2);
    component.onPageSizeChange(20);
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ page: 1, pageSize: 20 });
    expect(localStorage.getItem(PAGE_SIZE_KEY)).toBe('20');

    component.onPageSizeChange(-5);
    fixture.detectChanges();
    expect(component.pageSize()).toBe(20);
  });

  it('moves to page one and sends one search request 300 ms after typing on a later page', () => {
    vi.useFakeTimers();
    try {
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getUpgradesResponse: () => of(bigUpgrades) });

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
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getUpgradesResponse: () => of(bigUpgrades) });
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
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getUpgradesResponse: () => of(bigUpgrades) });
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
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries, lastQuery } = setup({ getUpgradesResponse: () => of(bigUpgrades) });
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
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, lastQuery } = setup({ getUpgradesResponse: () => of(bigUpgrades) });
      component.onPageChange(2);
      fixture.detectChanges();

      component.searchQuery.set('abc');
      fixture.detectChanges();
      component.openFilters();
      component.updateDraft('timeRange', '7');
      component.applyFilters();
      fixture.detectChanges();

      expect(component.searchQuery()).toBe('abc');
      expect(lastQuery()).toMatchObject({ page: 1, search: undefined, days: 7 });

      vi.advanceTimersByTime(300);
      fixture.detectChanges();
      expect(lastQuery()).toMatchObject({ page: 1, search: 'abc', days: 7 });
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the typed text while Refresh runs during the search wait', () => {
    vi.useFakeTimers();
    try {
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, lastQuery } = setup({ getUpgradesResponse: () => of(bigUpgrades) });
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
      const bigUpgrades: CfScoreUpgradesResponse = { ...UPGRADES, totalCount: 500, totalPages: 10 };
      const { fixture, component, queries } = setup({ getUpgradesResponse: () => of(bigUpgrades) });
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
      getUpgradesResponse: (call) => of({
        items: call === 3 ? UPGRADES.items : [],
        page: call === 2 ? 4 : call === 3 ? 3 : 1,
        pageSize: 50,
        totalCount: 120,
        totalPages: 3,
      } as CfScoreUpgradesResponse),
    });

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(3);
    expect(queries.map((q) => q.page)).toEqual([1, 4, 3]);
  });

  it('returns to page one when the list becomes empty', () => {
    const { fixture, component, queries } = setup({
      getUpgradesResponse: () => of({
        items: [],
        page: 1,
        pageSize: 50,
        totalCount: 0,
        totalPages: 0,
      } as CfScoreUpgradesResponse),
    });

    component.onPageChange(2);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(1);
    expect(queries.map((q) => q.page)).toEqual([1, 2, 1]);
  });

  it('keeps a page inside the range after a reload (control)', () => {
    const { fixture, component, queries } = setup({
      getUpgradesResponse: () => of({ ...UPGRADES, totalCount: 120, totalPages: 3 }),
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
      getUpgradesResponse: (call) => call === 1
        ? of({ ...UPGRADES, totalCount: 120, totalPages: 3 })
        : throwError(() => new ApiError('upgrades unavailable')),
    });

    component.onPageChange(4);
    fixture.detectChanges();

    expect(component.currentPage()).toBe(4);
    expect(queries.map((q) => q.page)).toEqual([1, 4]);
  });

  it('renders a row per upgrade and reports the total from the response', () => {
    const { fixture, component } = setup();

    expect(component.totalRecords()).toBe(2);
    const titles = Array.from(fixture.nativeElement.querySelectorAll('.upgrade-row__title')).map((row) =>
      (row as HTMLElement).textContent!.trim(),
    );
    expect(titles).toEqual(['The Show', 'The Movie']);

    expect(component.itemTypeSeverity('Sonarr')).toBe('info');
    expect(component.itemTypeSeverity('Radarr')).toBe('info');
    expect(component.itemTypeSeverity('Whisparr')).toBe('info');
    expect(component.itemTypeSeverity('Lidarr')).toBe('info');
  });

  it('renders one chip per applied filter with drawer labels and matches the Filters badge count', () => {
    const { fixture, component } = setup();

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-1');
    component.updateDraft('timeRange', '7');
    component.applyFilters();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([
      { name: 'Instance', value: 'Radarr Main (Radarr)' },
      { name: 'Time range', value: 'Last 7 Days' },
    ]);
    expect(component.activeFilterCount()).toBe(2);
    expect(fixture.nativeElement.querySelector('ul[aria-label="Active filters"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.toolbar__actions app-badge').textContent.trim()).toBe('2');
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

    component.openFilters();
    component.updateDraft('instanceId', 'radarr-1');
    component.updateDraft('timeRange', '7');
    component.applyFilters();
    fixture.detectChanges();
    component.onPageChange(4);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('button[aria-label^="Remove filter: Instance"]') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(renderedChips(fixture)).toEqual([{ name: 'Time range', value: 'Last 7 Days' }]);
    expect(component.activeFilterCount()).toBe(1);
    expect(component.selectedInstanceId()).toBe('');
    expect(lastQuery()).toMatchObject({ page: 1, instanceId: undefined, days: 7 });
  });

  it('clears every filter but keeps search text, sort and page size', () => {
    const { fixture, component, lastQuery } = setup();

    component.searchQuery.set('movie');
    component.applySearch();
    component.onSortByChange(CfUpgradesSortBy.Title);
    component.onPageSizeChange(20);
    component.openFilters();
    component.updateDraft('instanceId', 'radarr-1');
    component.updateDraft('timeRange', '7');
    component.applyFilters();
    fixture.detectChanges();
    component.onPageChange(4);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('.filter-chips__clear button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(document.activeElement).toBe(fixture.nativeElement.querySelector('.toolbar__actions button'));

    expect(renderedChips(fixture)).toEqual([]);
    expect(fixture.nativeElement.querySelector('ul[aria-label="Active filters"]')).toBeNull();
    expect(component.activeFilterCount()).toBe(0);
    expect(component.selectedInstanceId()).toBe('');
    expect(component.searchQuery()).toBe('movie');
    expect(component.sortBy()).toBe(CfUpgradesSortBy.Title);
    expect(component.pageSize()).toBe(20);
    expect(lastQuery()).toMatchObject({
      page: 1,
      pageSize: 20,
      search: 'movie',
      instanceId: undefined,
      days: 30,
      sortBy: CfUpgradesSortBy.Title,
    });
  });

  it('shows the empty state when no upgrades exist', () => {
    const { fixture } = setup({
      getUpgradesResponse: () => of({ items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 }),
    });

    expect(fixture.nativeElement.textContent).toContain('No upgrades found');
    expect(fixture.nativeElement.textContent).toContain('Score upgrades will appear here when items improve their custom format scores.');
  });

  it('shows no empty state while the upgrade list is still loading', () => {
    const pending = new Subject<CfScoreUpgradesResponse>();
    const { fixture } = setup({ getUpgradesResponse: () => pending });

    expect(fixture.nativeElement.querySelector('app-empty-state')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('No upgrades found');
  });

  it('shows a load error state with Retry instead of the empty state and hides the total and paginator', () => {
    const { fixture } = setup({ upgradesLoadFails: true });
    const element: HTMLElement = fixture.nativeElement;

    expect(element.textContent).toContain('Could not load upgrades');
    expect(element.textContent).toContain('The server returned an error. Check the connection and try again.');
    expect(element.querySelector('app-empty-state button')?.textContent?.trim()).toBe('Retry');
    expect(element.textContent).not.toContain('No upgrades found');
    expect(element.textContent).not.toContain('Total Upgrades');
    expect(element.querySelector('app-paginator')).toBeNull();
  });

  it('reloads the upgrades and clears the error when Retry is clicked', () => {
    let fail = true;
    const { fixture, queries } = setup({ failLoad: () => fail });
    const before = queries.length;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;

    fail = false;
    retry.click();
    fixture.detectChanges();

    expect(queries.length).toBe(before + 1);
    expect(fixture.nativeElement.textContent).not.toContain('Could not load upgrades');
    expect(fixture.nativeElement.textContent).toContain('The Show');
    expect(fixture.nativeElement.textContent).toContain('Total Upgrades');
  });

  it('reloads the failed instances when Retry recovers the page', () => {
    let fail = true;
    const { fixture, component, instancesCalls } = setup({
      failLoad: () => fail,
      failInstances: () => fail,
    });

    expect(instancesCalls()).toBe(1);
    expect(component.instanceOptions()).toEqual([{ label: 'All Instances', value: '' }]);

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(instancesCalls()).toBe(2);
    expect(component.instanceOptions()).toEqual([
      { label: 'All Instances', value: '' },
      { label: 'Sonarr Main (Sonarr)', value: 'sonarr-1' },
      { label: 'Radarr Main (Radarr)', value: 'radarr-1' },
    ]);
  });

  it('keeps loaded instances without refetching them when Retry reloads the upgrades', () => {
    let fail = true;
    const { fixture, instancesCalls } = setup({ failLoad: () => fail });
    const instancesBefore = instancesCalls();

    fail = false;
    const retry = fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(instancesCalls()).toBe(instancesBefore);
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
    ]);
    expect(component.selectedInstanceId()).toBe('radarr-1');
    expect(renderedChips(fixture)).toEqual([{ name: 'Instance', value: 'radarr-1' }]);
    expect(lastQuery().instanceId).toBe('radarr-1');
  });

  it('toasts once per resource when hub refreshes keep failing', () => {
    const { fixture, toastError, hubVersion } = setup({
      upgradesLoadFails: true,
      instancesLoadFails: true,
    });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;
    const upgradesMessage = 'Failed to load upgrades: upgrades unavailable';
    const instancesMessage = 'Failed to load instances: instances unavailable';
    expect(count(upgradesMessage)).toBe(1);
    expect(count(instancesMessage)).toBe(1);

    hubVersion.set(1);
    fixture.detectChanges();
    hubVersion.set(2);
    fixture.detectChanges();

    expect(count(upgradesMessage)).toBe(1);
    expect(count(instancesMessage)).toBe(1);
  });

  it('toasts again on the second failure after a successful hub refresh (control)', () => {
    let fail = false;
    const { fixture, toastError, hubVersion } = setup({ failLoad: () => fail });
    const count = (): number => toastError.mock.calls
      .filter(([m]) => m === 'Failed to load upgrades: upgrades unavailable').length;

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
      upgradesLoadFails: true,
      instancesLoadFails: true,
    });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;

    fixture.componentInstance.refresh();
    fixture.detectChanges();

    expect(count('Failed to load upgrades: upgrades unavailable')).toBe(2);
    expect(count('Failed to load instances: instances unavailable')).toBe(2);
  });

  it('toasts again when Retry fails again (control)', () => {
    const { fixture, toastError } = setup({
      upgradesLoadFails: true,
      instancesLoadFails: true,
    });
    const count = (message: string): number => toastError.mock.calls.filter(([m]) => m === message).length;

    fixture.componentInstance.retry();
    fixture.detectChanges();

    expect(count('Failed to load upgrades: upgrades unavailable')).toBe(2);
    expect(count('Failed to load instances: instances unavailable')).toBe(2);
  });

  it('toasts the error message when loading upgrades fails', () => {
    const { fixture, toastError } = setup({ upgradesLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load upgrades: upgrades unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('toasts the error message when loading instances fails', () => {
    const { fixture, toastError } = setup({ instancesLoadFails: true });

    expect(toastError).toHaveBeenCalledWith('Failed to load instances: instances unavailable');
    expect(fixture.nativeElement).toBeDefined();
  });

  it('labels every filter select for assistive tech', () => {
    const { fixture, component } = setup();

    component.openFilters();
    fixture.detectChanges();
    fixture.detectChanges();

    const drawer = document.body.querySelector('.drawer') as HTMLElement;
    expect(drawer).not.toBeNull();
    const selects = Array.from(drawer.querySelectorAll('app-select'));
    expect(selects).toHaveLength(2);

    for (const select of selects) {
      const trigger = select.querySelector('button[role="combobox"]') as HTMLButtonElement | null;
      expect(trigger).not.toBeNull();
      const label = select.querySelector(`label[for="${trigger!.id}"]`) as HTMLLabelElement | null;
      expect(label).not.toBeNull();
      expect(label!.textContent!.trim().length).toBeGreaterThan(0);
    }
  });
});
