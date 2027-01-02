import { Component, ChangeDetectionStrategy, ElementRef, OnDestroy, inject, signal, computed, effect, viewChild, untracked } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { Subscription } from 'rxjs';
import type { Observable } from 'rxjs';
import { DatePipe } from '@angular/common';
import { NgIcon } from '@ng-icons/core';
import {
  CardComponent, BadgeComponent, ButtonComponent, InputComponent,
  PaginatorComponent, EmptyStateComponent, SelectComponent,
  TooltipComponent, DrawerComponent, FilterChipsComponent,
} from '@ui';
import type { SelectOption, FilterChip } from '@ui';
import { AnimatedCounterComponent } from '@ui/animated-counter/animated-counter.component';
import {
  CfScoreApi, CfScoreEntry, CfScoreStats, CfScoreHistoryEntry, CfScoreInstance,
  CfScoreEntriesResponse, CfScoresQuery,
  CutoffFilter, MonitoredFilter, CfScoresSortBy, SortDirection,
} from '@core/api/cf-score.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { PaginationService, PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { StickyAwareDirective } from '@core/directives/sticky-aware.directive';
import { RowToggleDirective } from '@core/directives/row-toggle.directive';
import { instanceTypeHighlight } from '@shared/utils/instance-display.util';
import { createFilterDrawer, optionLabel } from '@shared/utils/filter-drawer.util';
import { createDebouncedSearch, createLoadErrorToast, keepPageInRange } from '@shared/utils/paged-list.util';

const DEFAULT_SORT_BY = CfScoresSortBy.Title;
const DEFAULT_SORT_DIRECTION = SortDirection.Asc;

interface AdvancedFilters extends Record<string, unknown> {
  instanceId: string;
  qualityProfile: string;
  cutoffFilter: CutoffFilter;
  monitoredFilter: MonitoredFilter;
}

const EMPTY_FILTERS: AdvancedFilters = {
  instanceId: '',
  qualityProfile: '',
  cutoffFilter: CutoffFilter.All,
  monitoredFilter: MonitoredFilter.All,
};

@Component({
  selector: 'app-quality-tab',
  standalone: true,
  imports: [
    DatePipe,
    NgIcon,
    CardComponent,
    BadgeComponent,
    ButtonComponent,
    InputComponent,
    SelectComponent,
    PaginatorComponent,
    EmptyStateComponent,
    AnimatedCounterComponent,
    TooltipComponent,
    DrawerComponent,
    FilterChipsComponent,
    StickyAwareDirective,
    RowToggleDirective,
  ],
  templateUrl: './quality-tab.component.html',
  styleUrl: './quality-tab.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QualityTabComponent implements OnDestroy {
  private readonly api = inject(CfScoreApi);
  private readonly hub = inject(AppHubService);
  private readonly toast = inject(ToastService);
  private readonly pagination = inject(PaginationService);
  private initialLoad = true;
  private historySubscription?: Subscription;
  private expandedItem: CfScoreEntry | null = null;

  readonly currentPage = signal(1);
  readonly pageSize = signal(
    this.pagination.getPageSize(PAGE_SIZE_STORAGE_KEYS.seekerQuality, PaginationService.DEFAULT_PAGE_SIZE),
  );
  private readonly search = createDebouncedSearch(() => this.currentPage.set(1));
  readonly searchQuery = this.search.query;
  private readonly appliedSearchQuery = this.search.applied;
  readonly selectedInstanceId = signal<string>('');

  readonly sortBy = signal<CfScoresSortBy>(DEFAULT_SORT_BY);
  readonly sortDirection = signal<SortDirection>(DEFAULT_SORT_DIRECTION);

  readonly sortOptions: SelectOption[] = [
    { label: 'Title', value: CfScoresSortBy.Title },
    { label: 'Current Score', value: CfScoresSortBy.CurrentScore },
    { label: 'Cutoff', value: CfScoresSortBy.CutoffScore },
    { label: 'Quality Profile', value: CfScoresSortBy.QualityProfile },
    { label: 'Last Synced', value: CfScoresSortBy.LastSyncedAt },
    { label: 'Last Upgraded', value: CfScoresSortBy.LastUpgradedAt },
  ];

  readonly sortOrderOptions: SelectOption[] = [
    { label: 'Ascending', value: SortDirection.Asc },
    { label: 'Descending', value: SortDirection.Desc },
  ];

  private readonly filters = createFilterDrawer<AdvancedFilters>(EMPTY_FILTERS);
  readonly applied = this.filters.applied;
  readonly draft = this.filters.draft;
  readonly drawerOpen = this.filters.drawerOpen;
  readonly activeFilterCount = this.filters.activeCount;
  private readonly filtersButton = viewChild<unknown, ElementRef<HTMLElement>>('filtersButton', { read: ElementRef });
  readonly focusFiltersButton = (): void => {
    this.filtersButton()?.nativeElement.querySelector<HTMLButtonElement>('button')?.focus();
  };

  private readonly scoresParams = computed<CfScoresQuery>(() => {
    const a = this.applied();
    return {
      page: this.currentPage(),
      pageSize: this.pageSize(),
      search: this.appliedSearchQuery() || undefined,
      instanceId: this.selectedInstanceId() || undefined,
      sortBy: this.sortBy(),
      sortDirection: this.sortDirection(),
      qualityProfile: a.qualityProfile || undefined,
      cutoffFilter: a.cutoffFilter,
      monitoredFilter: a.monitoredFilter,
    };
  });

  private readonly scoresResource = rxResource({
    params: () => this.scoresParams(),
    stream: ({ params }) => this.api.getScores(params),
    defaultValue: { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 } as CfScoreEntriesResponse,
  });

  private readonly statsResource = rxResource({
    stream: (): Observable<CfScoreStats | null> => this.api.getStats(),
    defaultValue: null,
  });

  private readonly instancesResource = rxResource({
    stream: () => this.api.getInstances(),
    defaultValue: { instances: [] as CfScoreInstance[] },
  });

  private readonly scoresErrorToast = createLoadErrorToast(
    this.scoresResource,
    (err) => this.toast.error(`Failed to load CF scores: ${err.message}`),
  );

  private readonly statsErrorToast = createLoadErrorToast(
    this.statsResource,
    (err) => this.toast.error(`Failed to load CF score stats: ${err.message}`),
  );

  private readonly instancesErrorToast = createLoadErrorToast(
    this.instancesResource,
    (err) => this.toast.error(`Failed to load instances: ${err.message}`),
  );

  readonly items = computed(() => this.scoresResource.hasValue() ? this.scoresResource.value().items : []);
  readonly totalRecords = computed(() => this.scoresResource.hasValue() ? this.scoresResource.value().totalCount : 0);
  readonly loadError = computed(() => !!this.scoresResource.error());
  readonly loaded = computed(() => {
    const status = this.scoresResource.status();
    return status === 'resolved' || status === 'reloading';
  });
  readonly stats = computed(() => this.statsResource.hasValue() ? this.statsResource.value() : null);
  readonly instances = computed(() => this.instancesResource.hasValue() ? this.instancesResource.value().instances : []);
  readonly instanceOptions = computed<SelectOption[]>(() => [
    { label: 'All Instances', value: '' },
    ...(this.instancesResource.hasValue() ? this.instancesResource.value().instances : []).map((i) => ({ label: `${i.name} (${i.itemType})`, value: i.id })),
  ]);

  readonly displayStats = computed(() => {
    const s = this.stats();
    if (!s) return null;
    const instanceId = this.selectedInstanceId();
    if (instanceId) {
      return s.perInstanceStats.find(i => i.instanceId === instanceId) ?? null;
    }
    return s;
  });

  readonly expandedId = signal<string | null>(null);
  readonly historyEntries = signal<CfScoreHistoryEntry[]>([]);
  readonly historyLoading = signal(false);

  readonly cutoffOptions: SelectOption[] = [
    { label: 'Any', value: CutoffFilter.All },
    { label: 'Below cutoff', value: CutoffFilter.Below },
    { label: 'Met cutoff', value: CutoffFilter.Met },
  ];

  readonly monitoredOptions: SelectOption[] = [
    { label: 'Any', value: MonitoredFilter.All },
    { label: 'Monitored only', value: MonitoredFilter.Monitored },
    { label: 'Unmonitored only', value: MonitoredFilter.Unmonitored },
  ];

  readonly qualityProfileOptions = computed<SelectOption[]>(() => {
    // Narrow to the drafted instance while the drawer is open so the profile
    // list stays consistent with the instance the user is composing.
    const instanceId = this.drawerOpen() ? this.draft().instanceId : this.selectedInstanceId();
    const profiles = new Set<string>();
    for (const inst of this.instances()) {
      if (instanceId && inst.id !== instanceId) continue;
      for (const p of inst.qualityProfiles ?? []) {
        profiles.add(p);
      }
    }
    const sorted = [...profiles].sort((a, b) => a.localeCompare(b));
    return [
      { label: 'All profiles', value: '' },
      ...sorted.map(p => ({ label: p, value: p })),
    ];
  });

  readonly filterChips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const chips: FilterChip[] = [];
    if (a.instanceId) {
      chips.push({ key: 'instanceId', name: 'Instance', value: optionLabel(this.instanceOptions(), a.instanceId) });
    }
    if (a.qualityProfile) {
      chips.push({
        key: 'qualityProfile',
        name: 'Quality profile',
        value: optionLabel(this.qualityProfileOptions(), a.qualityProfile),
      });
    }
    if (a.cutoffFilter !== CutoffFilter.All) {
      chips.push({ key: 'cutoffFilter', name: 'Cutoff status', value: optionLabel(this.cutoffOptions, a.cutoffFilter) });
    }
    if (a.monitoredFilter !== MonitoredFilter.All) {
      chips.push({ key: 'monitoredFilter', name: 'Monitored', value: optionLabel(this.monitoredOptions, a.monitoredFilter) });
    }
    return chips;
  });

  constructor() {
    keepPageInRange(this.scoresResource, this.currentPage);
    effect(() => {
      this.hub.cfScoresVersion();
      if (this.initialLoad) {
        this.initialLoad = false;
        return;
      }
      this.scoresResource.reload();
      this.statsResource.reload();
      this.reloadHistory(false);
    });
    effect(() => {
      const id = this.expandedId();
      // Reloading after a failed load reads as an empty list until the answer arrives.
      if (id && this.scoresResource.status() === 'resolved' && !this.items().some((item) => item.id === id)) {
        this.collapseRow();
      }
    });
  }

  applySearch(): void {
    this.search.applyNow();
  }

  onSortByChange(value: CfScoresSortBy): void {
    this.sortBy.set(value);
    this.currentPage.set(1);
  }

  onSortOrderChange(value: SortDirection): void {
    this.sortDirection.set(value);
    this.currentPage.set(1);
  }

  onPageChange(page: number): void {
    this.currentPage.set(page);
  }

  readonly onPageSizeChange = this.pagination.createPageSizeHandler(
    PAGE_SIZE_STORAGE_KEYS.seekerQuality,
    this.pageSize,
    this.currentPage,
  );

  openFilters(): void {
    this.filters.open();
    this.filters.updateDraft('instanceId', this.selectedInstanceId());
  }

  resetFilters(): void {
    this.filters.reset();
  }

  applyFilters(): void {
    const draft = { ...this.filters.draft() };
    // Quality profile options narrow to the chosen instance — clear any stale
    // selection that no longer belongs to the drafted instance's profiles.
    // After a failed load the list says nothing about the selection.
    if (draft.qualityProfile && !this.instancesResource.error()) {
      const profiles = this.collectProfilesFor(draft.instanceId);
      if (!profiles.has(draft.qualityProfile)) {
        draft.qualityProfile = '';
      }
    }
    this.filters.draft.set(draft);
    this.filters.apply();
    this.syncAfterFilters();
  }

  removeFilter(key: string): void {
    this.filters.clearField(key as keyof AdvancedFilters);
    this.syncAfterFilters();
  }

  clearAllFilters(): void {
    this.filters.clearAll();
    this.syncAfterFilters();
  }

  private syncAfterFilters(): void {
    this.selectedInstanceId.set(this.filters.applied().instanceId);
    this.currentPage.set(1);
  }

  private collectProfilesFor(instanceId: string): Set<string> {
    const profiles = new Set<string>();
    for (const inst of this.instances()) {
      if (instanceId && inst.id !== instanceId) continue;
      for (const p of inst.qualityProfiles ?? []) {
        profiles.add(p);
      }
    }
    return profiles;
  }

  updateDraft<K extends keyof AdvancedFilters>(key: K, value: AdvancedFilters[K]): void {
    this.filters.updateDraft(key, value);
  }

  refresh(): void {
    this.scoresErrorToast.requestToast();
    this.statsErrorToast.requestToast();
    this.instancesErrorToast.requestToast();
    this.scoresResource.reload();
    this.statsResource.reload();
    this.instancesResource.reload();
    this.reloadHistory(true);
  }

  retry(): void {
    if (this.scoresResource.error()) {
      this.scoresErrorToast.requestToast();
      this.scoresResource.reload();
    }
    if (this.statsResource.error()) {
      this.statsErrorToast.requestToast();
      this.statsResource.reload();
    }
    if (this.instancesResource.error()) {
      this.instancesErrorToast.requestToast();
      this.instancesResource.reload();
    }
  }

  toggleExpand(item: CfScoreEntry): void {
    const id = item.id;
    if (this.expandedId() === id) {
      this.collapseRow();
      return;
    }

    this.expandedId.set(id);
    this.expandedItem = item;
    this.loadHistory(item, false, true);
  }

  private collapseRow(): void {
    this.historySubscription?.unsubscribe();
    this.expandedId.set(null);
    this.expandedItem = null;
    this.historyEntries.set([]);
    this.historyLoading.set(false);
  }

  private reloadHistory(reportError: boolean): void {
    if (this.expandedItem) {
      const pending = untracked(this.historyLoading);
      this.loadHistory(this.expandedItem, !pending, reportError || pending);
    }
  }

  private loadHistory(item: CfScoreEntry, keepEntries: boolean, reportError: boolean): void {
    this.historySubscription?.unsubscribe();
    if (!keepEntries) {
      this.historyLoading.set(true);
      this.historyEntries.set([]);
    }
    this.historySubscription = this.api.getItemHistory(item.arrInstanceId, item.externalItemId, item.episodeId).subscribe({
      next: (res) => {
        this.historyEntries.set(res.entries);
        this.historyLoading.set(false);
      },
      error: () => {
        this.historyLoading.set(false);
        if (reportError) {
          this.toast.error('Failed to load score history');
        }
      },
    });
  }

  ngOnDestroy(): void {
    this.historySubscription?.unsubscribe();
  }

  statusSeverity(isBelowCutoff: boolean): 'warning' | 'success' {
    return isBelowCutoff ? 'warning' : 'success';
  }

  statusLabel(isBelowCutoff: boolean): string {
    return isBelowCutoff ? 'Below Cutoff' : 'Met';
  }

  readonly itemTypeSeverity = instanceTypeHighlight;
}
