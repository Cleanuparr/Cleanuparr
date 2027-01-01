import { Component, ChangeDetectionStrategy, ElementRef, inject, signal, computed, effect, viewChild } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import type { Observable } from 'rxjs';
import { DatePipe } from '@angular/common';
import { NgIcon } from '@ng-icons/core';
import {
  CardComponent, BadgeComponent, ButtonComponent, SelectComponent,
  InputComponent, PaginatorComponent, EmptyStateComponent, TooltipComponent,
  DrawerComponent, FilterChipsComponent,
} from '@ui';
import type { SelectOption, FilterChip } from '@ui';
import { AnimatedCounterComponent } from '@ui/animated-counter/animated-counter.component';
import { SearchStatsApi, SearchEventsSortBy, SortDirection } from '@core/api/search-stats.api';
import type { SearchEventsQuery } from '@core/api/search-stats.api';
import type { SearchStatsSummary, SearchEvent, InstanceSearchStat } from '@core/models/search-stats.models';
import type { PaginatedResult } from '@core/models/pagination.model';
import { SeekerSearchType, SeekerSearchReason, SeekerContentKind, SearchCommandStatus } from '@core/models/search-stats.models';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import type { ApiError } from '@core/interceptors/error.interceptor';
import { PaginationService, PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { StickyAwareDirective } from '@core/directives/sticky-aware.directive';
import { instanceTypeSeverity } from '@shared/utils/instance-display.util';
import { createFilterDrawer, optionLabel } from '@shared/utils/filter-drawer.util';
import { createDebouncedSearch, createLoadErrorToast, keepPageInRange } from '@shared/utils/paged-list.util';
import {
  cycleProgress,
  formatCycleDuration,
  formatDurationBetween,
  formatGrabbedItems,
  formatSearchReason,
  funnelStages,
  instanceHealthWarning,
  searchReasonSeverity,
  searchStatusSeverity,
  searchTypeSeverity,
} from './search-display.util';
import { NewBadgeComponent } from '@ui/new-badge/new-badge.component';
import { SeekerPreviewDrawerComponent } from './seeker-preview-drawer/seeker-preview-drawer.component';

type CycleFilter = 'current' | 'all';
type TriState = 'any' | 'true' | 'false';

const DEFAULT_SORT_BY = SearchEventsSortBy.Timestamp;
const DEFAULT_SORT_DIRECTION = SortDirection.Desc;

interface AdvancedFilters extends Record<string, unknown> {
  instanceId: string;
  cycleFilter: CycleFilter;
  statuses: SearchCommandStatus[];
  searchType: SeekerSearchType | '';
  searchReason: SeekerSearchReason | '';
  contentKind: SeekerContentKind | '';
  grabbed: TriState;
}

const EMPTY_FILTERS: AdvancedFilters = {
  instanceId: '',
  cycleFilter: 'all',
  statuses: [],
  searchType: '',
  searchReason: '',
  contentKind: '',
  grabbed: 'any',
};

const STATUS_OPTIONS: readonly { value: SearchCommandStatus; label: string }[] = [
  { value: SearchCommandStatus.Started, label: 'Started' },
  { value: SearchCommandStatus.Completed, label: 'Completed' },
  { value: SearchCommandStatus.Failed, label: 'Failed' },
  { value: SearchCommandStatus.TimedOut, label: 'Timed Out' },
];

@Component({
  selector: 'app-searches-tab',
  standalone: true,
  imports: [
    DatePipe,
    NgIcon,
    CardComponent,
    BadgeComponent,
    ButtonComponent,
    SelectComponent,
    InputComponent,
    PaginatorComponent,
    EmptyStateComponent,
    AnimatedCounterComponent,
    TooltipComponent,
    DrawerComponent,
    FilterChipsComponent,
    StickyAwareDirective,
    NewBadgeComponent,
    SeekerPreviewDrawerComponent,
  ],
  templateUrl: './searches-tab.component.html',
  styleUrl: './searches-tab.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SearchesTabComponent {
  private readonly api = inject(SearchStatsApi);
  private readonly hub = inject(AppHubService);
  private readonly toast = inject(ToastService);
  private readonly confirmService = inject(ConfirmService);
  private readonly pagination = inject(PaginationService);
  private initialLoad = true;

  private readonly summaryResource = rxResource({
    stream: (): Observable<SearchStatsSummary | null> => this.api.getSummary(),
    defaultValue: null,
  });

  readonly summary = computed(() => this.summaryResource.hasValue() ? this.summaryResource.value() : null);

  readonly sortedInstanceStats = computed(() =>
    [...(this.summary()?.perInstanceStats ?? [])].sort((a, b) => {
      const typeCompare = a.instanceType.localeCompare(b.instanceType);
      return typeCompare !== 0 ? typeCompare : a.instanceName.localeCompare(b.instanceName);
    })
  );

  readonly selectedInstanceId = signal<string>('');
  readonly resettingIds = signal<ReadonlySet<string>>(new Set());
  readonly previewInstance = signal<InstanceSearchStat | null>(null);
  readonly previewOpen = signal(false);
  readonly instanceOptions = computed<SelectOption[]>(() => {
    return [
      { label: 'All Instances', value: '' },
      ...(this.summaryResource.hasValue() ? (this.summaryResource.value()?.perInstanceStats ?? []) : []).map((st) => ({ label: st.instanceName, value: st.instanceId })),
    ];
  });

  readonly sortBy = signal<SearchEventsSortBy>(DEFAULT_SORT_BY);
  readonly sortDirection = signal<SortDirection>(DEFAULT_SORT_DIRECTION);

  // Applied filters drive the query; draft lives inside the open drawer.
  private readonly filters = createFilterDrawer<AdvancedFilters>(EMPTY_FILTERS);
  readonly applied = this.filters.applied;
  readonly draft = this.filters.draft;
  readonly drawerOpen = this.filters.drawerOpen;
  private readonly filtersButton = viewChild<unknown, ElementRef<HTMLElement>>('filtersButton', { read: ElementRef });
  readonly focusFiltersButton = (): void => {
    this.filtersButton()?.nativeElement.querySelector<HTMLButtonElement>('button')?.focus();
  };

  readonly eventsPage = signal(1);
  readonly pageSize = signal(
    this.pagination.getPageSize(PAGE_SIZE_STORAGE_KEYS.seekerSearches, PaginationService.DEFAULT_PAGE_SIZE),
  );
  private readonly search = createDebouncedSearch(() => this.eventsPage.set(1));
  readonly searchQuery = this.search.query;
  private readonly appliedSearchQuery = this.search.applied;

  private readonly needsSummary = computed(() => {
    const a = this.applied();
    return a.cycleFilter === 'current' && !!this.selectedInstanceId();
  });

  readonly noActiveCycle = computed(() => {
    if (!this.needsSummary() || !this.summaryResource.hasValue()) {
      return false;
    }
    const instanceId = this.selectedInstanceId();
    const instance = this.summaryResource.value()?.perInstanceStats.find((s) => s.instanceId === instanceId);
    return !instance?.currentCycleId;
  });

  private readonly eventsParams = computed<SearchEventsQuery | undefined>(() => {
    const instanceId = this.selectedInstanceId() || undefined;
    const search = this.appliedSearchQuery() || undefined;
    const a = this.applied();

    let cycleId: string | undefined;
    if (this.needsSummary()) {
      if (!this.summaryResource.hasValue()) {
        return undefined;
      }
      const instance = this.summaryResource.value()?.perInstanceStats.find((s) => s.instanceId === instanceId);
      if (!instance?.currentCycleId) {
        return undefined;
      }
      cycleId = instance.currentCycleId;
    }

    const triToBool = (v: TriState): boolean | undefined => (v === 'any' ? undefined : v === 'true');

    return {
      page: this.eventsPage(),
      pageSize: this.pageSize(),
      instanceId,
      cycleId,
      search,
      sortBy: this.sortBy(),
      sortDirection: this.sortDirection(),
      searchStatus: a.statuses.length ? a.statuses : undefined,
      searchType: a.searchType || undefined,
      searchReason: a.searchReason || undefined,
      contentKind: a.contentKind || undefined,
      grabbed: triToBool(a.grabbed),
    };
  });

  private readonly eventsResource = rxResource({
    params: () => this.eventsParams(),
    stream: ({ params }) => this.api.getEvents(params),
    defaultValue: { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 } as PaginatedResult<SearchEvent>,
  });

  private readonly summaryErrorToast = createLoadErrorToast(
    this.summaryResource,
    (err) => this.toast.error(`Failed to load search stats: ${err.message}`),
  );

  private readonly eventsErrorToast = createLoadErrorToast(
    this.eventsResource,
    (err) => this.toast.error(`Failed to load search events: ${err.message}`),
  );

  readonly events = computed(() => this.eventsResource.hasValue() ? this.eventsResource.value().items : []);
  readonly eventsTotalRecords = computed(() => this.eventsResource.hasValue() ? this.eventsResource.value().totalCount : 0);
  readonly loadError = computed(() =>
    !!this.eventsResource.error() || (this.needsSummary() && !!this.summaryResource.error()));
  readonly loaded = computed(() => {
    const status = this.eventsResource.status();
    return status === 'resolved' || status === 'reloading';
  });

  readonly sortOptions: SelectOption[] = [
    { label: 'Timestamp', value: SearchEventsSortBy.Timestamp },
    { label: 'Title', value: SearchEventsSortBy.Title },
    { label: 'Status', value: SearchEventsSortBy.Status },
    { label: 'Type', value: SearchEventsSortBy.Type },
  ];

  readonly sortOrderOptions: SelectOption[] = [
    { label: 'Descending', value: SortDirection.Desc },
    { label: 'Ascending', value: SortDirection.Asc },
  ];

  readonly cycleFilterOptions: SelectOption[] = [
    { label: 'Current Cycle', value: 'current' },
    { label: 'All Time', value: 'all' },
  ];

  readonly searchTypeOptions: SelectOption[] = [
    { label: 'Any', value: '' },
    { label: 'Proactive', value: SeekerSearchType.Proactive },
    { label: 'Replacement', value: SeekerSearchType.Replacement },
  ];

  readonly searchReasonOptions: SelectOption[] = [
    { label: 'Any', value: '' },
    { label: 'Missing', value: SeekerSearchReason.Missing },
    { label: 'Cutoff Unmet', value: SeekerSearchReason.QualityCutoffNotMet },
    { label: 'CF Below Cutoff', value: SeekerSearchReason.CustomFormatScoreBelowCutoff },
    { label: 'Replacement', value: SeekerSearchReason.Replacement },
  ];

  readonly contentKindOptions: SelectOption[] = [
    { label: 'Any', value: '' },
    { label: 'Standard', value: SeekerContentKind.Standard },
    { label: 'Daily', value: SeekerContentKind.Daily },
    { label: 'Anime', value: SeekerContentKind.Anime },
    { label: 'Special', value: SeekerContentKind.Special },
  ];

  readonly triStateOptions: SelectOption[] = [
    { label: 'Any', value: 'any' },
    { label: 'Yes', value: 'true' },
    { label: 'No', value: 'false' },
  ];

  readonly statusOptions = STATUS_OPTIONS;

  readonly activeFilterCount = this.filters.activeCount;

  readonly filterChips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const chips: FilterChip[] = [];
    if (a.instanceId) {
      chips.push({ key: 'instanceId', name: 'Instance', value: optionLabel(this.instanceOptions(), a.instanceId) });
    }
    if (a.cycleFilter !== 'all') {
      chips.push({ key: 'cycleFilter', name: 'Cycle', value: optionLabel(this.cycleFilterOptions, a.cycleFilter) });
    }
    if (a.statuses.length > 0) {
      chips.push({
        key: 'statuses',
        name: 'Status',
        value: a.statuses.map((status) => optionLabel(this.statusOptions, status)).join(', '),
      });
    }
    if (a.searchType) {
      chips.push({ key: 'searchType', name: 'Search type', value: optionLabel(this.searchTypeOptions, a.searchType) });
    }
    if (a.searchReason) {
      chips.push({ key: 'searchReason', name: 'Search reason', value: optionLabel(this.searchReasonOptions, a.searchReason) });
    }
    if (a.contentKind) {
      chips.push({ key: 'contentKind', name: 'Content kind', value: optionLabel(this.contentKindOptions, a.contentKind) });
    }
    if (a.grabbed !== 'any') {
      chips.push({ key: 'grabbed', name: 'Grabbed', value: optionLabel(this.triStateOptions, a.grabbed) });
    }
    return chips;
  });

  constructor() {
    keepPageInRange(this.eventsResource, this.eventsPage);
    effect(() => {
      this.hub.searchStatsVersion();
      if (this.initialLoad) {
        this.initialLoad = false;
        return;
      }
      this.summaryResource.reload();
      this.eventsResource.reload();
    });
  }

  applySearch(): void {
    this.search.applyNow();
  }

  onEventsPageChange(page: number): void {
    this.eventsPage.set(page);
  }

  onSortByChange(value: SearchEventsSortBy): void {
    this.sortBy.set(value);
    this.eventsPage.set(1);
  }

  onSortOrderChange(value: SortDirection): void {
    this.sortDirection.set(value);
    this.eventsPage.set(1);
  }

  readonly onPageSizeChange = this.pagination.createPageSizeHandler(
    PAGE_SIZE_STORAGE_KEYS.seekerSearches,
    this.pageSize,
    this.eventsPage,
  );

  openFilters(): void {
    this.filters.open();
    this.filters.updateDraft('instanceId', this.selectedInstanceId());
  }

  resetFilters(): void {
    this.filters.reset();
  }

  applyFilters(): void {
    this.filters.apply();
    this.syncAfterFilters();
  }

  removeFilter(key: string): void {
    const field = key as keyof AdvancedFilters;
    this.filters.clearField(field);
    if (field === 'instanceId' && this.filters.applied().cycleFilter === 'current') {
      this.filters.clearField('cycleFilter');
    }
    this.syncAfterFilters();
  }

  clearAllFilters(): void {
    this.filters.clearAll();
    this.syncAfterFilters();
  }

  private syncAfterFilters(): void {
    this.selectedInstanceId.set(this.filters.applied().instanceId);
    this.eventsPage.set(1);
  }

  toggleStatus(value: SearchCommandStatus): void {
    this.filters.draft.update(d => {
      const has = d.statuses.includes(value);
      return { ...d, statuses: has ? d.statuses.filter(s => s !== value) : [...d.statuses, value] };
    });
  }

  isStatusDrafted(value: SearchCommandStatus): boolean {
    return this.draft().statuses.includes(value);
  }

  updateDraft<K extends keyof AdvancedFilters>(key: K, value: AdvancedFilters[K]): void {
    this.filters.draft.update(d => {
      const next = { ...d, [key]: value };
      // 'Current Cycle' only makes sense against a specific instance — clearing
      // the instance must fall the cycle filter back to 'All Time'.
      if (key === 'instanceId' && !value && next.cycleFilter === 'current') {
        next.cycleFilter = 'all';
      }
      return next;
    });
  }

  refresh(): void {
    this.summaryErrorToast.requestToast();
    this.eventsErrorToast.requestToast();
    this.summaryResource.reload();
    this.eventsResource.reload();
  }

  retry(): void {
    if (this.eventsResource.error()) {
      this.eventsErrorToast.requestToast();
      this.eventsResource.reload();
    }
    if (this.summaryResource.error()) {
      this.summaryErrorToast.requestToast();
      this.summaryResource.reload();
    }
  }

  private finishReset(instanceId: string): void {
    this.resettingIds.update((ids) => {
      const next = new Set(ids);
      next.delete(instanceId);
      return next;
    });
  }

  openPreview(inst: InstanceSearchStat): void {
    this.previewInstance.set(inst);
    this.previewOpen.set(true);
  }

  async resetCycle(inst: InstanceSearchStat): Promise<void> {
    const confirmed = await this.confirmService.confirm({
      title: 'Reset Cycle',
      message: `Start a new search cycle for "${inst.instanceName}"? Items searched in this cycle become eligible again, and the minimum cycle time is skipped once.`,
      confirmLabel: 'Reset',
      destructive: true,
    });
    if (!confirmed) {
      return;
    }

    this.resettingIds.update((ids) => new Set(ids).add(inst.instanceId));
    this.api.resetCycle(inst.instanceId).subscribe({
      next: () => {
        this.finishReset(inst.instanceId);
        this.toast.success(`Cycle reset for ${inst.instanceName}`);
        this.summaryResource.reload();
      },
      error: (err: ApiError) => {
        this.finishReset(inst.instanceId);
        this.toast.error(err.message);
      },
    });
  }

  readonly searchTypeSeverity = searchTypeSeverity;
  readonly instanceTypeSeverity = instanceTypeSeverity;
  readonly searchStatusSeverity = searchStatusSeverity;
  readonly formatGrabbedItems = formatGrabbedItems;
  readonly formatSearchReason = formatSearchReason;
  readonly searchReasonSeverity = searchReasonSeverity;
  readonly cycleProgress = cycleProgress;
  readonly instanceHealthWarning = instanceHealthWarning;
  readonly funnelStages = funnelStages;

  cycleDuration(inst: InstanceSearchStat): string {
    const { cycleStartedAt, cycleCompletedAt } = inst;
    if (!cycleStartedAt) {
      return '—';
    }
    return cycleCompletedAt
      ? formatDurationBetween(cycleStartedAt, cycleCompletedAt)
      : formatCycleDuration(cycleStartedAt);
  }

  lastCycleDuration(inst: InstanceSearchStat): string {
    const { lastCycleStartedAt, lastCycleCompletedAt } = inst;
    if (!lastCycleStartedAt || !lastCycleCompletedAt) {
      return '—';
    }
    return formatDurationBetween(lastCycleStartedAt, lastCycleCompletedAt);
  }
}
