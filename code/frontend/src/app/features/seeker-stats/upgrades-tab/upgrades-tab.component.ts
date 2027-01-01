import { Component, ChangeDetectionStrategy, ElementRef, inject, signal, computed, effect, viewChild } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { NgIcon } from '@ng-icons/core';
import {
  CardComponent, BadgeComponent, ButtonComponent, SelectComponent,
  InputComponent, PaginatorComponent, EmptyStateComponent,
  DrawerComponent, FilterChipsComponent,
} from '@ui';
import type { SelectOption, FilterChip } from '@ui';
import { AnimatedCounterComponent } from '@ui/animated-counter/animated-counter.component';
import {
  CfScoreApi, CfScoreUpgradesResponse, CfScoreUpgradesQuery,
  CfScoreInstance, CfUpgradesSortBy, SortDirection,
} from '@core/api/cf-score.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { PaginationService, PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { StickyAwareDirective } from '@core/directives/sticky-aware.directive';
import { instanceTypeHighlight } from '@shared/utils/instance-display.util';
import { createFilterDrawer, optionLabel } from '@shared/utils/filter-drawer.util';
import { createDebouncedSearch, createLoadErrorToast, keepPageInRange } from '@shared/utils/paged-list.util';

const DEFAULT_SORT_BY = CfUpgradesSortBy.UpgradedAt;
const DEFAULT_SORT_DIRECTION = SortDirection.Desc;

interface AdvancedFilters extends Record<string, unknown> {
  instanceId: string;
  timeRange: string;
}

const EMPTY_FILTERS: AdvancedFilters = {
  instanceId: '',
  timeRange: '30',
};

@Component({
  selector: 'app-upgrades-tab',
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
    DrawerComponent,
    FilterChipsComponent,
    StickyAwareDirective,
  ],
  templateUrl: './upgrades-tab.component.html',
  styleUrl: './upgrades-tab.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UpgradesTabComponent {
  private readonly api = inject(CfScoreApi);
  private readonly hub = inject(AppHubService);
  private readonly toast = inject(ToastService);
  private readonly pagination = inject(PaginationService);
  private initialLoad = true;

  readonly currentPage = signal(1);
  readonly pageSize = signal(
    this.pagination.getPageSize(PAGE_SIZE_STORAGE_KEYS.seekerUpgrades, PaginationService.DEFAULT_PAGE_SIZE),
  );

  private readonly search = createDebouncedSearch(() => this.currentPage.set(1));
  readonly searchQuery = this.search.query;
  private readonly appliedSearchQuery = this.search.applied;
  readonly selectedInstanceId = signal<string>('');

  readonly sortBy = signal<CfUpgradesSortBy>(DEFAULT_SORT_BY);
  readonly sortDirection = signal<SortDirection>(DEFAULT_SORT_DIRECTION);

  private readonly filters = createFilterDrawer<AdvancedFilters>(EMPTY_FILTERS);
  readonly applied = this.filters.applied;
  readonly draft = this.filters.draft;
  readonly drawerOpen = this.filters.drawerOpen;
  readonly activeFilterCount = this.filters.activeCount;
  private readonly filtersButton = viewChild<unknown, ElementRef<HTMLElement>>('filtersButton', { read: ElementRef });
  readonly focusFiltersButton = (): void => {
    this.filtersButton()?.nativeElement.querySelector<HTMLButtonElement>('button')?.focus();
  };

  private readonly upgradesParams = computed<CfScoreUpgradesQuery>(() => {
    const a = this.applied();
    const days = parseInt(a.timeRange, 10);
    return {
      page: this.currentPage(),
      pageSize: this.pageSize(),
      instanceId: this.selectedInstanceId() || undefined,
      days: Number.isFinite(days) ? days : undefined,
      search: this.appliedSearchQuery() || undefined,
      sortBy: this.sortBy(),
      sortDirection: this.sortDirection(),
    };
  });

  private readonly upgradesResource = rxResource({
    params: () => this.upgradesParams(),
    stream: ({ params }) => this.api.getRecentUpgrades(params),
    defaultValue: { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 } as CfScoreUpgradesResponse,
  });

  private readonly instancesResource = rxResource({
    stream: () => this.api.getInstances(),
    defaultValue: { instances: [] as CfScoreInstance[] },
  });

  private readonly upgradesErrorToast = createLoadErrorToast(
    this.upgradesResource,
    (err) => this.toast.error(`Failed to load upgrades: ${err.message}`),
  );

  private readonly instancesErrorToast = createLoadErrorToast(
    this.instancesResource,
    (err) => this.toast.error(`Failed to load instances: ${err.message}`),
  );

  readonly upgrades = computed(() => this.upgradesResource.hasValue() ? this.upgradesResource.value().items : []);
  readonly totalRecords = computed(() => this.upgradesResource.hasValue() ? this.upgradesResource.value().totalCount : 0);
  readonly loadError = computed(() => !!this.upgradesResource.error());
  readonly loaded = computed(() => {
    const status = this.upgradesResource.status();
    return status === 'resolved' || status === 'reloading';
  });
  readonly instanceOptions = computed<SelectOption[]>(() => [
    { label: 'All Instances', value: '' },
    ...(this.instancesResource.hasValue() ? this.instancesResource.value().instances : []).map((i) => ({ label: `${i.name} (${i.itemType})`, value: i.id })),
  ]);

  readonly sortOptions: SelectOption[] = [
    { label: 'Upgraded At', value: CfUpgradesSortBy.UpgradedAt },
    { label: 'Title', value: CfUpgradesSortBy.Title },
    { label: 'New Score', value: CfUpgradesSortBy.NewScore },
    { label: 'Previous Score', value: CfUpgradesSortBy.PreviousScore },
    { label: 'Score Delta', value: CfUpgradesSortBy.ScoreDelta },
    { label: 'Cutoff', value: CfUpgradesSortBy.CutoffScore },
  ];

  readonly sortOrderOptions: SelectOption[] = [
    { label: 'Descending', value: SortDirection.Desc },
    { label: 'Ascending', value: SortDirection.Asc },
  ];

  readonly timeRangeOptions: SelectOption[] = [
    { label: 'Last 7 Days', value: '7' },
    { label: 'Last 30 Days', value: '30' },
    { label: 'Last 90 Days', value: '90' },
    { label: 'All Time', value: '0' },
  ];

  readonly filterChips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const chips: FilterChip[] = [];
    if (a.instanceId) {
      chips.push({ key: 'instanceId', name: 'Instance', value: optionLabel(this.instanceOptions(), a.instanceId) });
    }
    if (a.timeRange !== EMPTY_FILTERS.timeRange) {
      chips.push({ key: 'timeRange', name: 'Time range', value: optionLabel(this.timeRangeOptions, a.timeRange) });
    }
    return chips;
  });

  constructor() {
    keepPageInRange(this.upgradesResource, this.currentPage);
    effect(() => {
      this.hub.cfScoresVersion();
      if (this.initialLoad) {
        this.initialLoad = false;
        return;
      }
      this.upgradesResource.reload();
    });
  }

  applySearch(): void {
    this.search.applyNow();
  }

  onSortByChange(value: CfUpgradesSortBy): void {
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
    PAGE_SIZE_STORAGE_KEYS.seekerUpgrades,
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

  updateDraft<K extends keyof AdvancedFilters>(key: K, value: AdvancedFilters[K]): void {
    this.filters.updateDraft(key, value);
  }

  refresh(): void {
    this.upgradesErrorToast.requestToast();
    this.instancesErrorToast.requestToast();
    this.upgradesResource.reload();
    this.instancesResource.reload();
  }

  retry(): void {
    if (this.upgradesResource.error()) {
      this.upgradesErrorToast.requestToast();
      this.upgradesResource.reload();
    }
    if (this.instancesResource.error()) {
      this.instancesErrorToast.requestToast();
      this.instancesResource.reload();
    }
  }

  readonly itemTypeSeverity = instanceTypeHighlight;
}
