import { Component, ChangeDetectionStrategy, inject, signal, computed, OnInit, OnDestroy } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { NgIcon } from '@ng-icons/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import {
  CardComponent, BadgeComponent, ButtonComponent, SelectComponent,
  InputComponent, PaginatorComponent, EmptyStateComponent, type SelectOption,
} from '@ui';
import { AnimatedCounterComponent } from '@ui/animated-counter/animated-counter.component';
import { StrikesApi } from '@core/api/strikes.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { AppHubService } from '@core/realtime/app-hub.service';
import { PaginationService, PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { StickyAwareDirective } from '@core/directives/sticky-aware.directive';
import { RowToggleDirective } from '@core/directives/row-toggle.directive';
import { DownloadItemStrikes, StrikeFilter } from '@core/models/strike.models';
import { PaginatedResult } from '@core/models/pagination.model';
import { formatStrikeType, strikeTypeSeverity } from '@shared/utils/strike-display.util';
import { createDebouncedSearch, createLoadErrorToast, keepPageInRange } from '@shared/utils/paged-list.util';

const POLL_INTERVAL_MS = 10_000;

@Component({
  selector: 'app-strikes',
  standalone: true,
  imports: [
    DatePipe,
    NgIcon,
    PageHeaderComponent,
    CardComponent,
    BadgeComponent,
    ButtonComponent,
    SelectComponent,
    InputComponent,
    PaginatorComponent,
    EmptyStateComponent,
    AnimatedCounterComponent,
    StickyAwareDirective,
    RowToggleDirective,
  ],
  templateUrl: './strikes.component.html',
  styleUrl: './strikes.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class StrikesComponent implements OnInit, OnDestroy {

  private readonly strikesApi = inject(StrikesApi);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly hub = inject(AppHubService);
  private readonly pagination = inject(PaginationService);
  private pollTimer: ReturnType<typeof setInterval> | null = null;

  readonly expandedId = signal<string | null>(null);

  readonly currentPage = signal(1);
  readonly pageSize = signal(
    this.pagination.getPageSize(PAGE_SIZE_STORAGE_KEYS.strikes, PaginationService.DEFAULT_PAGE_SIZE),
  );
  readonly selectedType = signal<unknown>('');
  private readonly search = createDebouncedSearch(() => this.currentPage.set(1));
  readonly searchQuery = this.search.query;
  private readonly appliedSearchQuery = this.search.applied;

  private readonly strikeFilter = computed<StrikeFilter>(() => {
    const filter: StrikeFilter = {
      page: this.currentPage(),
      pageSize: this.pageSize(),
    };
    const type = this.selectedType() as string;
    const search = this.appliedSearchQuery();
    if (type) {
      filter.type = type;
    }
    if (search) {
      filter.search = search;
    }
    return filter;
  });

  private readonly strikesResource = rxResource({
    params: () => this.strikeFilter(),
    stream: ({ params }) => this.strikesApi.getStrikes(params),
    defaultValue: { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 } as PaginatedResult<DownloadItemStrikes>,
  });

  private readonly strikeTypesResource = rxResource({
    stream: () => this.strikesApi.getStrikeTypes(),
    defaultValue: [] as string[],
  });

  private readonly strikesErrorToast = createLoadErrorToast(
    this.strikesResource,
    (err) => this.toast.error(`Failed to load strikes: ${err.message}`),
  );

  readonly items = computed(() => this.strikesResource.hasValue() ? this.strikesResource.value().items : []);
  readonly totalRecords = computed(() => this.strikesResource.hasValue() ? this.strikesResource.value().totalCount : 0);
  readonly loadError = computed(() => !!this.strikesResource.error());
  readonly loaded = computed(() => {
    const status = this.strikesResource.status();
    return status === 'resolved' || status === 'reloading';
  });
  readonly typeOptions = computed<SelectOption[]>(() => [
    { label: 'All Types', value: '' },
    ...(this.strikeTypesResource.hasValue() ? this.strikeTypesResource.value() : []).map((t) => ({ label: this.formatStrikeType(t), value: t })),
  ]);

  constructor() {
    keepPageInRange(this.strikesResource, this.currentPage);
  }

  ngOnInit(): void {
    this.pollTimer = setInterval(() => this.strikesResource.reload(), POLL_INTERVAL_MS);
  }

  ngOnDestroy(): void {
    if (this.pollTimer) {
      clearInterval(this.pollTimer);
    }
  }

  onFilterChange(): void {
    this.currentPage.set(1);
  }

  applySearch(): void {
    this.search.applyNow();
  }

  onPageChange(page: number): void {
    this.currentPage.set(page);
  }

  readonly onPageSizeChange = this.pagination.createPageSizeHandler(
    PAGE_SIZE_STORAGE_KEYS.strikes,
    this.pageSize,
    this.currentPage,
  );

  toggleExpand(itemId: string): void {
    this.expandedId.update((current) => (current === itemId ? null : itemId));
  }

  async deleteItemStrikes(item: DownloadItemStrikes): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: 'Delete Strikes',
      message: `Delete all ${item.totalStrikes} strike(s) for "${item.title}"? This action cannot be undone.`,
      confirmLabel: 'Delete',
      destructive: true,
    });

    if (!confirmed) return;

    this.strikesApi.deleteStrikesForItem(item.downloadItemId).subscribe({
      next: () => {
        this.toast.success(`Strikes deleted for "${item.title}"`);
        this.hub.requestRecentStrikes();
        this.strikesResource.reload();
      },
      error: (err: ApiError) => this.toast.error(err.message),
    });
  }

  refresh(): void {
    this.strikesErrorToast.requestToast();
    this.strikesResource.reload();
  }

  retry(): void {
    if (this.strikesResource.error()) {
      this.strikesErrorToast.requestToast();
      this.strikesResource.reload();
    }
    if (this.strikeTypesResource.error()) {
      this.strikeTypesResource.reload();
    }
  }

  // Helpers
  readonly strikeTypeSeverity = strikeTypeSeverity;

  readonly formatStrikeType = formatStrikeType;

  formatBytes(bytes: number | null): string {
    if (bytes === null || bytes === undefined) return '-';
    if (bytes === 0) return '0 B';
    const k = 1024;
    const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(1)) + ' ' + sizes[i];
  }

  strikeTypeEntries(strikesByType: Record<string, number>): { type: string; count: number }[] {
    return Object.entries(strikesByType).map(([type, count]) => ({ type, count }));
  }

}
