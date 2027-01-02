import { Component, ChangeDetectionStrategy, inject, computed, effect, linkedSignal, signal, untracked } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import type { Observable } from 'rxjs';
import { Router, RouterLink } from '@angular/router';
import { DatePipe } from '@angular/common';
import { NgIcon } from '@ng-icons/core';
import { OUTCOMES } from '@shared/utils/outcome.util';
import { CdkDragDrop, CdkDropList, CdkDrag, CdkDragHandle, moveItemInArray } from '@angular/cdk/drag-drop';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import { CardComponent, ButtonComponent, BadgeComponent, SpinnerComponent } from '@ui';
import { AppHubService } from '@core/realtime/app-hub.service';
import { EventsApi } from '@core/api/events.api';
import { JobsApi } from '@core/api/jobs.api';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { CfScoreApi, CfScoreStats, CfScoreUpgradesResponse } from '@core/api/cf-score.api';
import { SystemStatusService } from '@core/services/system-status.service';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { ManualEvent } from '@core/models/event.models';
import { JobType } from '@shared/models/enums';
import { StatsCardComponent } from './stats-card/stats-card.component';
import { mergeUnresolvedManualEvents } from './manual-events.util';
import {
  eventIcon,
  eventMarkerClass,
  eventSeverity,
  eventTypeSeverity,
  formatEventType,
  manualEventSeverityClass,
} from '@shared/utils/event-display.util';
import { logIcon, logLevelLabel, logSeverity } from '@shared/utils/log-display.util';
import { freshRowKeys } from '@shared/utils/fresh-rows.util';
import { jobDisplayName, jobStatusSeverity } from '@shared/utils/job-display.util';
import { formatStrikeType, strikeTypeSeverity } from '@shared/utils/strike-display.util';
import { instanceTypeSeverity } from '@shared/utils/instance-display.util';
import { ApiError } from '@core/interceptors/error.interceptor';

const DASHBOARD_ROW_ORDER_KEY = 'dashboard-row-order';
const DEFAULT_ROW_ORDER = ['strikes', 'logs-events', 'cf-scores', 'jobs'] as const;
type DashboardRowId = typeof DEFAULT_ROW_ORDER[number];

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [
    RouterLink,
    DatePipe,
    NgIcon,
    PageHeaderComponent,
    CardComponent,
    ButtonComponent,
    BadgeComponent,
    SpinnerComponent,
    CdkDropList,
    CdkDrag,
    CdkDragHandle,
    StatsCardComponent,
  ],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DashboardComponent {
  readonly JobType = JobType;

  private readonly hub = inject(AppHubService);
  private readonly eventsApi = inject(EventsApi);
  private readonly jobsApi = inject(JobsApi);
  private readonly generalConfigApi = inject(GeneralConfigApi);
  private readonly cfScoreApi = inject(CfScoreApi);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly router = inject(Router);
  private readonly systemStatus = inject(SystemStatusService);

  private static readonly MANUAL_PAGE_SIZE = 20;
  private static readonly MANUAL_REFILL_THRESHOLD = 3;
  // Endpoint maximum, so a reload includes events loaded from later slices.
  private static readonly MANUAL_RELOAD_PAGE_SIZE = 500;

  private initialCfScoresLoad = true;

  constructor() {
    this.loadManualEvents(true);
    let connectedBefore = false;
    let connectionLost = false;
    effect(() => {
      if (!this.hub.isConnected()) {
        if (connectedBefore) {
          connectionLost = true;
        }
        return;
      }
      untracked(() => {
        const shouldReload = connectionLost || (!connectedBefore && this.backlogUnavailable());
        connectionLost = false;
        connectedBefore = true;
        if (shouldReload) {
          this.reloadManualEvents();
        }
      });
    });
    effect(() => {
      this.hub.cfScoresVersion();
      if (this.initialCfScoresLoad) {
        this.initialCfScoresLoad = false;
        return;
      }
      this.cfScoreStatsResource.reload();
      this.cfScoreUpgradesResource.reload();
    });
  }

  readonly connected = this.hub.isConnected;
  readonly jobs = this.hub.jobs;

  private readonly generalConfigResource = rxResource({
    stream: () => this.generalConfigApi.get(),
  });
  private readonly cfScoreStatsResource = rxResource({
    stream: (): Observable<CfScoreStats | null> => this.cfScoreApi.getStats(),
    defaultValue: null,
  });
  private readonly cfScoreUpgradesResource = rxResource({
    stream: () => this.cfScoreApi.getRecentUpgrades({ page: 1, pageSize: 5 }),
    defaultValue: { items: [], page: 1, pageSize: 5, totalCount: 0, totalPages: 0 } as CfScoreUpgradesResponse,
  });

  readonly showSupportSection = computed(() =>
    this.generalConfigResource.hasValue() ? this.generalConfigResource.value().displaySupportBanner : false,
  );
  // Keep the last loaded values so the card survives a pending or failed reload.
  private readonly cfScoreStatsState = linkedSignal<CfScoreStats | null, CfScoreStats | null>({
    source: () => this.cfScoreStatsResource.hasValue() ? this.cfScoreStatsResource.value() : null,
    computation: (loaded, previous) => loaded ?? previous?.value ?? null,
  });
  private readonly cfScoreUpgradesState = linkedSignal<CfScoreUpgradesResponse | null, CfScoreUpgradesResponse | null>({
    source: () => this.cfScoreUpgradesResource.hasValue() ? this.cfScoreUpgradesResource.value() : null,
    computation: (loaded, previous) => loaded ?? previous?.value ?? null,
  });
  readonly cfScoreStats = computed(() => this.cfScoreStatsState());
  readonly cfScoreUpgrades = computed(() => this.cfScoreUpgradesState()?.items ?? []);

  readonly rowOrder = signal<DashboardRowId[]>(this.loadOrder());
  readonly visibleRowOrder = computed(() => {
    const order = this.rowOrder();
    return this.cfScoreStats() ? order : order.filter((id) => id !== 'cf-scores');
  });

  readonly recentStrikes = computed(() => this.hub.strikes().slice(0, 5));
  readonly recentLogs = computed(() => this.hub.logs().slice(0, 5));
  readonly recentEvents = computed(() => this.hub.events().slice(0, 5));
  readonly freshLogs = freshRowKeys(() => this.recentLogs(), (log) => log);
  readonly freshEventIds = freshRowKeys(() => this.recentEvents(), (event) => event.id);

  // Keyset-paged backlog of unresolved manual events (cursored by timestamp, loaded 20 at a time)
  private readonly loadedManualEvents = signal<ManualEvent[]>([]);
  private readonly totalUnresolvedManualEvents = signal(0);
  readonly hasMoreBacklog = signal(true);
  readonly loadingMoreManualEvents = signal(false);
  private readonly backlogUnavailable = signal(false);
  private readonly backlogLoaded = signal(false);
  private backlogGeneration = 0;
  private reloadingManualEvents = false;
  private readonly dismissedManualEventIds = new Set<string>();

  // Merge live-pushed hub events with the keyset-paged backlog, newest first
  readonly unresolvedManualEvents = computed(() =>
    mergeUnresolvedManualEvents(this.hub.manualEvents(), this.loadedManualEvents())
  );

  private readonly shownManualEventId = linkedSignal<ManualEvent[], string | null>({
    source: () => this.unresolvedManualEvents(),
    computation: (events, previous) => {
      if (events.length === 0) {
        return null;
      }
      const previousId = previous?.value ?? null;
      if (previousId !== null && events.some((event) => event.id === previousId)) {
        return previousId;
      }
      if (!previous || previous.source.length === 0) {
        return events[0].id;
      }
      const previousIndex = previous.source.findIndex((event) => event.id === previousId);
      const targetIndex = Math.min(Math.max(previousIndex, 0), events.length - 1);
      return events[targetIndex].id;
    },
  });

  readonly manualEventIndex = computed(() => {
    const events = this.unresolvedManualEvents();
    const shownId = this.shownManualEventId();
    if (shownId === null) {
      return 0;
    }
    const index = events.findIndex((event) => event.id === shownId);
    return index < 0 ? 0 : index;
  });

  // True unresolved count; live pushes may exceed the last known server total
  readonly manualEventCount = computed(() =>
    Math.max(this.totalUnresolvedManualEvents(), this.unresolvedManualEvents().length)
  );

  /** One sentence answering "is it protecting me?"; names the attention state instead of hiding it. */
  readonly statusLine = computed(() => {
    if (!this.connected()) {
      return { tone: 'neutral', icon: 'tablerRefresh', text: 'Connecting to Cleanuparr...', link: null };
    }
    const count = this.manualEventCount();
    if (count > 0) {
      return {
        tone: 'attention',
        icon: 'tablerAlertTriangle',
        text: count === 1 ? '1 action needs you.' : `${count} actions need you.`,
        link: null,
      };
    }
    if (this.backlogUnavailable()) {
      return { tone: 'attention', icon: 'tablerAlertTriangle', text: 'Could not load pending actions.', link: null };
    }
    if (!this.backlogLoaded()) {
      return { tone: 'neutral', icon: 'tablerRefresh', text: 'Checking pending actions...', link: null };
    }
    const cleaning = this.systemStatus.cleaningEnabled();
    if (cleaning === null) {
      return { tone: 'neutral', icon: 'tablerRefresh', text: 'Checking cleaner status...', link: null };
    }
    if (cleaning === false) {
      return { tone: 'attention', icon: 'tablerAlertTriangle', text: 'No cleaning jobs are enabled. Nothing is being checked.', link: { route: '/settings/queue-cleaner', label: 'Set up Queue Cleaner' } };
    }
    const dryRun = this.systemStatus.dryRun();
    if (dryRun === null) {
      return { tone: 'neutral', icon: 'tablerRefresh', text: 'Checking dry run status...', link: null };
    }
    if (dryRun) {
      return { tone: 'neutral', icon: 'tablerFlask', text: 'Dry run is on. Cleanuparr is watching but deleting nothing.', link: null };
    }
    return { tone: 'good', icon: OUTCOMES.kept.icon, text: 'Cleanuparr is protecting your library. Nothing needs you.', link: null };
  });

  readonly unhealthyNames = computed(() => {
    const { clients, arrs } = this.hub.health();
    return [
      ...Object.values(arrs).filter((a) => !a.isHealthy).map((a) => a.instanceName),
      ...Object.values(clients).filter((c) => !c.isHealthy).map((c) => c.clientName),
    ];
  });

  readonly currentManualEvent = computed(() => {
    const shownId = this.shownManualEventId();
    if (shownId === null) {
      return null;
    }
    return this.unresolvedManualEvents().find((event) => event.id === shownId) ?? null;
  });

  readonly canNavigatePrev = computed(() => this.manualEventIndex() > 0);
  readonly canNavigateNext = computed(() =>
    this.manualEventIndex() < this.unresolvedManualEvents().length - 1 || this.hasMoreBacklog()
  );

  // Manual event navigation
  prevManualEvent(): void {
    if (!this.canNavigatePrev()) {
      return;
    }
    const target = this.unresolvedManualEvents()[this.manualEventIndex() - 1];
    if (target) {
      this.shownManualEventId.set(target.id);
    }
  }

  nextManualEvent(): void {
    if (!this.canNavigateNext()) {
      return;
    }
    const events = this.unresolvedManualEvents();
    const nextIdx = this.manualEventIndex() + 1;
    if (nextIdx >= events.length) {
      // Reached the end of what's loaded — fetch the next keyset slice first
      this.loadManualEvents(false, () => {
        const loaded = this.unresolvedManualEvents();
        const currentIdx = loaded.findIndex((event) => event.id === this.shownManualEventId());
        const targetIdx = Math.min(currentIdx < 0 ? nextIdx : currentIdx + 1, loaded.length - 1);
        const target = loaded[targetIdx];
        if (target) {
          this.shownManualEventId.set(target.id);
        }
      });
      return;
    }
    this.shownManualEventId.set(events[nextIdx].id);
  }

  // Keyset pagination: cursor on the oldest loaded event's timestamp (via the endpoint's
  // `toDate` filter) so resolving events never shifts offsets and drops the tail.
  private loadManualEvents(initial: boolean, after?: () => void): void {
    if (this.loadingMoreManualEvents()) {
      return;
    }
    const generation = this.backlogGeneration;
    this.loadingMoreManualEvents.set(true);
    const cursor = initial ? undefined : this.loadedManualEvents().at(-1)?.timestamp;
    this.eventsApi
      .getManualEvents({
        pageSize: DashboardComponent.MANUAL_PAGE_SIZE,
        isResolved: false,
        toDate: cursor ? String(cursor) : undefined,
      })
      .subscribe({
        next: (res) => {
          if (generation !== this.backlogGeneration) {
            return;
          }
          const seen = new Set(this.loadedManualEvents().map((e) => e.id));
          const newItems = res.items.filter((e) => !seen.has(e.id) && !this.dismissedManualEventIds.has(e.id));
          this.loadedManualEvents.update((cur) => [...cur, ...newItems]);
          if (initial) {
            const dismissedCount = res.items.length - newItems.length;
            this.totalUnresolvedManualEvents.set(res.totalCount - dismissedCount);
            this.backlogUnavailable.set(false);
            this.backlogLoaded.set(true);
          }
          this.hasMoreBacklog.set(res.items.length === DashboardComponent.MANUAL_PAGE_SIZE && newItems.length > 0);
          this.loadingMoreManualEvents.set(false);
          after?.();
        },
        error: (err: ApiError) => {
          if (generation !== this.backlogGeneration) {
            return;
          }
          this.loadingMoreManualEvents.set(false);
          if (initial) {
            this.backlogUnavailable.set(true);
            this.backlogLoaded.set(true);
          }
          this.toast.error(`Failed to load more events: ${err.message}`);
        },
      });
  }

  private reloadManualEvents(): void {
    this.backlogGeneration += 1;
    const generation = this.backlogGeneration;
    this.reloadingManualEvents = true;
    this.loadingMoreManualEvents.set(true);
    const hubIdsBefore = new Set(this.hub.manualEvents().map((event) => event.id));
    const pageSize = DashboardComponent.MANUAL_RELOAD_PAGE_SIZE;
    this.eventsApi
      .getManualEvents({
        pageSize,
        isResolved: false,
        toDate: undefined,
      })
      .subscribe({
        next: (res) => {
          if (generation !== this.backlogGeneration) {
            return;
          }
          this.reloadingManualEvents = false;
          const responseIds = new Set(res.items.map((event) => event.id));
          for (const id of hubIdsBefore) {
            if (!responseIds.has(id)) {
              this.hub.removeManualEvent(id);
            }
          }
          this.loadedManualEvents.set(res.items);
          this.totalUnresolvedManualEvents.set(res.totalCount);
          this.hasMoreBacklog.set(res.items.length === pageSize);
          this.backlogUnavailable.set(false);
          this.backlogLoaded.set(true);
          this.loadingMoreManualEvents.set(false);
        },
        error: (err: ApiError) => {
          if (generation !== this.backlogGeneration) {
            return;
          }
          this.reloadingManualEvents = false;
          this.loadingMoreManualEvents.set(false);
          this.backlogUnavailable.set(true);
          this.backlogLoaded.set(true);
          this.toast.error(`Failed to load more events: ${err.message}`);
        },
      });
  }

  // The answer of a running reload may still hold events dismissed since it started.
  private restartRunningReload(): void {
    if (this.reloadingManualEvents) {
      this.reloadManualEvents();
    }
  }

  private discardRunningSlice(): void {
    this.backlogGeneration += 1;
    this.loadingMoreManualEvents.set(false);
    this.backlogLoaded.set(true);
  }

  private readonly dismissingManualEventIds = signal<ReadonlySet<string>>(new Set());

  isDismissingManualEvent(eventId: string): boolean {
    return this.dismissingManualEventIds().has(eventId);
  }

  private setDismissingManualEvent(eventId: string, dismissing: boolean): void {
    this.dismissingManualEventIds.update((ids) => {
      const next = new Set(ids);
      if (dismissing) {
        next.add(eventId);
      } else {
        next.delete(eventId);
      }
      return next;
    });
  }

  dismissManualEvent(event: ManualEvent): void {
    if (this.isDismissingManualEvent(event.id)) {
      return;
    }
    this.setDismissingManualEvent(event.id, true);
    this.eventsApi.resolveManualEvent(event.id).subscribe({
      next: () => {
        this.setDismissingManualEvent(event.id, false);
        this.dismissedManualEventIds.add(event.id);
        this.hub.removeManualEvent(event.id);
        this.loadedManualEvents.update((cur) => cur.filter((e) => e.id !== event.id));
        this.totalUnresolvedManualEvents.update((t) => Math.max(0, t - 1));
        this.restartRunningReload();
        // Top up from the next keyset slice before the buffer runs dry
        if (this.unresolvedManualEvents().length <= DashboardComponent.MANUAL_REFILL_THRESHOLD && this.hasMoreBacklog()) {
          this.loadManualEvents(false);
        }
        this.toast.success('Event dismissed');
      },
      error: (err: ApiError) => {
        this.setDismissingManualEvent(event.id, false);
        this.toast.error(err.message);
      },
    });
  }

  async dismissAllManualEvents(): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: 'Dismiss all events',
      message: `Dismiss all ${this.manualEventCount()} action required events? This marks them all as resolved.`,
      confirmLabel: 'Dismiss all',
    });
    if (!confirmed) {
      return;
    }
    this.eventsApi.resolveAllManualEvents().subscribe({
      next: (res) => {
        this.hub.clearManualEvents();
        this.loadedManualEvents.set([]);
        this.totalUnresolvedManualEvents.set(0);
        this.hasMoreBacklog.set(false);
        if (!this.reloadingManualEvents) {
          this.discardRunningSlice();
        }
        this.restartRunningReload();
        this.toast.success(`Dismissed ${res.resolvedCount} events`);
      },
      error: (err: ApiError) => this.toast.error(err.message),
    });
  }

  triggerJob(jobType: string): void {
    this.jobsApi.trigger(jobType as JobType).subscribe({
      next: () => this.toast.success(`${this.jobDisplayName(jobType)} triggered`),
      error: (err: ApiError) => this.toast.error(err.message),
    });
  }

  // Log helpers
  readonly logSeverity = logSeverity;

  readonly logLevelLabel = logLevelLabel;

  // Event helpers
  readonly eventMarkerClass = eventMarkerClass;

  readonly eventTypeSeverity = eventTypeSeverity;

  readonly eventSeverity = eventSeverity;

  readonly formatEventType = formatEventType;

  getDownloadName(event: { itemTitle?: string }): string | null {
    return event.itemTitle || null;
  }

  truncate(text: string, max = 80): string {
    return text.length > max ? text.substring(0, max) + '...' : text;
  }

  // Timeline icon helpers
  readonly logIcon = logIcon;

  readonly eventIcon = eventIcon;

  // Job helpers
  readonly jobDisplayName = jobDisplayName;

  readonly jobStatusSeverity = jobStatusSeverity;

  readonly manualEventSeverityClass = manualEventSeverityClass;

  processManualEventMessage(message: string): string {
    if (!message) return '';
    // Escape HTML to prevent XSS
    let processed = message
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#039;');
    // Convert newlines to <br> tags
    processed = processed.replace(/\\n/g, '<br>').replace(/\n/g, '<br>');
    // Convert URLs to clickable links
    const urlRegex = /(https?:\/\/[^\s<]+)/g;
    processed = processed.replace(urlRegex, '<a href="$1" target="_blank" rel="noopener noreferrer" class="manual-event-link">$1</a>');
    return processed;
  }

  manualEventDetails(event: ManualEvent): { label: string; value: string }[] {
    const details: { label: string; value: string }[] = [];
    if (event.itemTitle) {
      details.push({ label: 'Item', value: event.itemTitle });
    }
    if (event.itemHash) {
      details.push({ label: 'Hash', value: event.itemHash });
    }
    if (event.strikeCount !== null && event.strikeCount !== undefined) {
      details.push({ label: 'Strike count', value: String(event.strikeCount) });
    }
    return details;
  }

  private loadOrder(): DashboardRowId[] {
    try {
      const saved = localStorage.getItem(DASHBOARD_ROW_ORDER_KEY);
      if (saved) {
        const parsed: unknown[] = JSON.parse(saved);
        const valid = parsed.filter((id): id is DashboardRowId =>
          (DEFAULT_ROW_ORDER as readonly unknown[]).includes(id)
        );
        // Ensure any newly added rows (future-proofing) are appended
        for (const id of DEFAULT_ROW_ORDER) {
          if (!valid.includes(id)) valid.push(id);
        }
        return valid;
      }
    } catch { /* ignore */ }
    return [...DEFAULT_ROW_ORDER];
  }

  onDrop(event: CdkDragDrop<DashboardRowId[]>): void {
    const visible = [...this.visibleRowOrder()];
    moveItemInArray(visible, event.previousIndex, event.currentIndex);
    const hidden = this.rowOrder().filter((id) => !visible.includes(id));
    const newOrder = [...visible, ...hidden];
    this.rowOrder.set(newOrder);
    localStorage.setItem(DASHBOARD_ROW_ORDER_KEY, JSON.stringify(newOrder));
  }

  // Strike helpers
  readonly strikeTypeSeverity = strikeTypeSeverity;

  readonly formatStrikeType = formatStrikeType;

  readonly instanceTypeSeverity = instanceTypeSeverity;
}
