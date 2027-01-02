import { Component, ChangeDetectionStrategy, inject, signal, computed, linkedSignal, viewChild, OnInit, OnDestroy } from '@angular/core';
import { rxResource, toSignal } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { NgIcon } from '@ng-icons/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import {
  CardComponent, BadgeComponent, ButtonComponent, SelectComponent,
  InputComponent, PaginatorComponent, EmptyStateComponent, type SelectOption,
} from '@ui';
import { EventsApi } from '@core/api/events.api';
import { ToastService } from '@core/services/toast.service';
import { PaginationService, PAGE_SIZE_STORAGE_KEYS } from '@core/services/pagination.service';
import { StickyAwareDirective } from '@core/directives/sticky-aware.directive';
import { RowToggleDirective } from '@core/directives/row-toggle.directive';
import { AnimatedCounterComponent } from '@ui/animated-counter/animated-counter.component';
import { AppEvent, EventFilter } from '@core/models/event.models';
import { PaginatedResult } from '@core/models/pagination.model';
import {
  eventSeverity,
  eventTypeSeverity,
  formatEventType,
} from '@shared/utils/event-display.util';
import { EventsStatsCardComponent } from './events-stats-card/events-stats-card.component';
import { freshRowKeys } from '@shared/utils/fresh-rows.util';
import { copyToClipboard } from '@shared/utils/clipboard.util';
import { createDebouncedSearch, createLoadErrorToast, keepPageInRange } from '@shared/utils/paged-list.util';
import { buildCsv } from '@shared/utils/csv.util';

const POLL_INTERVAL_MS = 10_000;

@Component({
  selector: 'app-events',
  standalone: true,
  imports: [
    DatePipe,
    FormsModule,
    RouterLink,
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
    EventsStatsCardComponent,
  ],
  templateUrl: './events.component.html',
  styleUrl: './events.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventsComponent implements OnInit, OnDestroy {

  private readonly eventsApi = inject(EventsApi);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly pagination = inject(PaginationService);
  private readonly statsCard = viewChild(EventsStatsCardComponent);
  private pollTimer: ReturnType<typeof setInterval> | null = null;

  readonly expandedId = signal<string | null>(null);
  readonly showExportMenu = signal(false);
  readonly selectedJobRunId = toSignal(
    this.route.queryParamMap.pipe(map((params) => params.get('jobRunId') || null)),
    { initialValue: this.route.snapshot.queryParamMap.get('jobRunId') || null },
  );

  readonly currentPage = linkedSignal(() => {
    this.selectedJobRunId();
    return 1;
  });
  readonly pageSize = signal(
    this.pagination.getPageSize(PAGE_SIZE_STORAGE_KEYS.events, PaginationService.DEFAULT_PAGE_SIZE),
  );
  readonly selectedSeverity = signal<unknown>('');
  readonly selectedType = signal<unknown>('');
  private readonly search = createDebouncedSearch(() => this.currentPage.set(1));
  readonly searchQuery = this.search.query;
  private readonly appliedSearchQuery = this.search.applied;
  readonly fromDate = signal('');
  readonly toDate = signal('');
  readonly timeRange = signal<unknown>('');
  readonly timeRangeOptions: SelectOption[] = [
    { label: 'Any time', value: '' },
    { label: 'Last 24 hours', value: '24' },
    { label: 'Last 7 days', value: '168' },
    { label: 'Last 30 days', value: '720' },
    { label: 'Custom range', value: 'custom' },
  ];

  private readonly eventFilter = computed<EventFilter>(() => {
    const filter: EventFilter = {
      page: this.currentPage(),
      pageSize: this.pageSize(),
    };
    const severity = this.selectedSeverity() as string;
    const type = this.selectedType() as string;
    const search = this.appliedSearchQuery();
    const from = this.fromDate();
    const to = this.toDate();
    const jobRunId = this.selectedJobRunId();

    if (severity) {
      filter.severity = severity;
    }
    if (type) {
      filter.eventType = type;
    }
    if (search) {
      filter.search = search;
    }
    if (from) {
      filter.fromDate = from;
    }
    if (to) {
      filter.toDate = to;
    }
    if (jobRunId) {
      filter.jobRunId = jobRunId;
    }
    return filter;
  });

  private readonly eventsResource = rxResource({
    params: () => ({ filter: this.eventFilter(), range: this.timeRange() as string }),
    stream: ({ params }) => this.eventsApi.getEvents(EventsComponent.resolveDates(params.filter, params.range)),
    defaultValue: { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 } as PaginatedResult<AppEvent>,
  });

  private readonly severitiesResource = rxResource({
    stream: () => this.eventsApi.getSeverities(),
    defaultValue: [] as string[],
  });

  private readonly eventTypesResource = rxResource({
    stream: () => this.eventsApi.getEventTypes(),
    defaultValue: [] as string[],
  });

  private readonly eventsErrorToast = createLoadErrorToast(
    this.eventsResource,
    (err) => this.toast.error(`Failed to load events: ${err.message}`),
  );

  readonly events = computed(() => this.eventsResource.hasValue() ? this.eventsResource.value().items : []);
  readonly totalRecords = computed(() => this.eventsResource.hasValue() ? this.eventsResource.value().totalCount : 0);
  readonly loadError = computed(() => !!this.eventsResource.error());
  readonly loaded = computed(() => {
    const status = this.eventsResource.status();
    return status === 'resolved' || status === 'reloading';
  });
  readonly hasFilters = computed(() => {
    const range = this.timeRange();
    return !!this.selectedSeverity()
      || !!this.selectedType()
      || (!!range && range !== 'custom')
      || !!this.appliedSearchQuery()
      || !!this.fromDate()
      || !!this.toDate()
      || !!this.selectedJobRunId();
  });
  readonly freshIds = freshRowKeys(
    () => (this.currentPage() === 1 ? this.events() : []),
    (event) => event.id,
  );
  readonly severityOptions = computed<SelectOption[]>(() => [
    { label: 'All Severities', value: '' },
    ...(this.severitiesResource.hasValue() ? this.severitiesResource.value() : []).map((s) => ({ label: s, value: s })),
  ]);
  readonly typeOptions = computed<SelectOption[]>(() => [
    { label: 'All Types', value: '' },
    ...(this.eventTypesResource.hasValue() ? this.eventTypesResource.value() : []).map((t) => ({ label: this.formatEventType(t), value: t })),
  ]);

  constructor() {
    keepPageInRange(this.eventsResource, this.currentPage);
  }

  ngOnInit(): void {
    this.pollTimer = setInterval(() => this.eventsResource.reload(), POLL_INTERVAL_MS);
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

  onTimeRangeChange(): void {
    if (this.timeRange() !== 'custom') {
      this.fromDate.set('');
      this.toDate.set('');
    }
    this.onFilterChange();
  }

  /**
   * Sends UTC instants so the server never reads browser-local times in its own zone.
   * Presets resolve on every request, so polling keeps the window at its labelled length.
   */
  private static resolveDates(filter: EventFilter, range: string): EventFilter {
    const resolved: EventFilter = { ...filter };
    if (range && range !== 'custom') {
      resolved.fromDate = new Date(Date.now() - Number(range) * 3_600_000).toISOString();
    } else if (filter.fromDate) {
      resolved.fromDate = new Date(filter.fromDate).toISOString();
    }
    if (filter.toDate) {
      resolved.toDate = new Date(filter.toDate).toISOString();
    }
    return resolved;
  }

  onPageChange(page: number): void {
    this.currentPage.set(page);
  }

  readonly onPageSizeChange = this.pagination.createPageSizeHandler(
    PAGE_SIZE_STORAGE_KEYS.events,
    this.pageSize,
    this.currentPage,
  );

  isExpandable(event: AppEvent): boolean {
    return this.eventDetails(event).length > 0
      || !!(event.trackingId || event.instanceType || event.downloadClientType || event.jobRunId);
  }

  toggleExpand(eventId: string): void {
    this.expandedId.update((current) => (current === eventId ? null : eventId));
  }

  copyEvent(event: AppEvent): void {
    const text = `[${event.timestamp}] [${event.severity}] ${event.eventType}: ${event.message}`;
    copyToClipboard(text).then(
      () => this.toast.success('Event copied'),
      () => this.toast.error('Failed to copy event'),
    );
  }

  refresh(): void {
    this.eventsErrorToast.requestToast();
    this.eventsResource.reload();
    this.statsCard()?.retry();
  }

  retry(): void {
    if (this.eventsResource.error()) {
      this.eventsErrorToast.requestToast();
      this.eventsResource.reload();
    }
    if (this.severitiesResource.error()) {
      this.severitiesResource.reload();
    }
    if (this.eventTypesResource.error()) {
      this.eventTypesResource.reload();
    }
  }

  filterByJobRunId(runId: string): Promise<boolean> {
    return this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { jobRunId: runId },
      queryParamsHandling: 'merge',
      preserveFragment: true,
    });
  }

  clearJobRunFilter(): Promise<boolean> {
    return this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { jobRunId: null },
      queryParamsHandling: 'merge',
      preserveFragment: true,
    });
  }

  exportEvents(format: 'json' | 'csv' | 'text'): void {
    this.showExportMenu.set(false);
    const events = this.events();
    let content: string;
    let mimeType: string;
    let ext: string;

    switch (format) {
      case 'json':
        content = JSON.stringify(events, null, 2);
        mimeType = 'application/json';
        ext = 'json';
        break;
      case 'csv': {
        content = buildCsv(
          ['Timestamp', 'Severity', 'EventType', 'Message', 'Item', 'Hash', 'TrackingId', 'JobRunId', 'InstanceType', 'InstanceUrl', 'DownloadClientType', 'DownloadClientName'],
          events.map((e) => [
            e.timestamp,
            e.severity,
            e.eventType,
            e.message,
            e.itemTitle,
            e.itemHash,
            e.trackingId,
            e.jobRunId,
            e.instanceType,
            e.instanceUrl,
            e.downloadClientType,
            e.downloadClientName,
          ]),
        );
        mimeType = 'text/csv';
        ext = 'csv';
        break;
      }
      case 'text':
        content = events
          .map((e) => `[${e.timestamp}] [${e.severity}] ${e.eventType}: ${e.message}`)
          .join('\n');
        mimeType = 'text/plain';
        ext = 'txt';
        break;
    }

    const blob = new Blob([content], { type: mimeType });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `cleanuparr-events.${ext}`;
    a.click();
    URL.revokeObjectURL(url);
    this.toast.success(`Events exported as ${format.toUpperCase()}`);
  }

  // Helpers
  readonly eventTypeSeverity = eventTypeSeverity;

  readonly eventSeverity = eventSeverity;

  readonly formatEventType = formatEventType;

  private readonly detailsCache = new WeakMap<AppEvent, { label: string; value: string }[]>();

  eventDetails(event: AppEvent): { label: string; value: string }[] {
    const cached = this.detailsCache.get(event);
    if (cached) {
      return cached;
    }
    const details: { label: string; value: string }[] = [];
    const add = (label: string, value: unknown): void => {
      if (value === null || value === undefined || value === '') {
        return;
      }
      if (Array.isArray(value)) {
        if (value.length === 0) {
          return;
        }
        details.push({ label, value: value.join(', ') });
        return;
      }
      details.push({ label, value: String(value) });
    };

    add('Item', event.itemTitle);
    add('Hash', event.itemHash);
    add('Strike count', event.strikeCount);
    add('Failed import reasons', event.failedImportReasons);
    add('Delete reason', event.deleteReason);
    add('Removed from client', event.removeFromClient);
    add('Clean reason', event.cleanReason);
    add('Category', event.cleanedCategory);
    add('Seed ratio', event.seedRatio);
    add('Seeding time (h)', event.seedingTimeHours);
    add('Old category', event.oldCategory);
    add('New category', event.newCategory);
    add('Tag', event.isCategoryTag);
    add('Search type', event.searchType);
    add('Search reason', event.searchReason);
    add('Grabbed items', event.grabbedItems);
    add('Source', event.orphanedSourcePath);
    add('Destination', event.orphanedDestinationPath);
    this.detailsCache.set(event, details);
    return details;
  }

}
