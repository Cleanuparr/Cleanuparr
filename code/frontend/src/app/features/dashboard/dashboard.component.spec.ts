vi.mock('@unovis/angular', async () => (await import('../../../testing/unovis.stub')).createUnovisStub());

import { WritableSignal, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Observable, Subject, of, throwError } from 'rxjs';
import { AppHubService } from '@core/realtime/app-hub.service';
import { EventsApi } from '@core/api/events.api';
import { JobsApi } from '@core/api/jobs.api';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { CfScoreApi, CfScoreStats, CfScoreUpgradesResponse } from '@core/api/cf-score.api';
import { StatsApi } from '@core/api/stats.api';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { AppEvent, ManualEvent, ManualEventFilter } from '@core/models/event.models';
import { PaginatedResult } from '@core/models/pagination.model';
import { StatsV2Response } from '@core/models/stats.models';
import { LogEntry } from '@core/models/signalr.models';
import { GeneralConfig } from '@shared/models/general-config.model';
import { ApiError } from '@core/interceptors/error.interceptor';
import { DashboardComponent } from './dashboard.component';

const ROW_ORDER_KEY = 'dashboard-row-order';
const DEFAULT_ROW_ORDER = ['strikes', 'logs-events', 'cf-scores', 'jobs'];

const STATS = {
  events: { total: 0, byType: {}, bySeverity: {} },
  strikes: { total: 0, byType: {}, recovered: 0 },
  removals: { total: 0, byReason: {} },
  cleaned: { total: 0, byReason: {} },
  searches: { total: 0, completed: 0, failed: 0, grabbed: 0, byReason: {} },
  jobs: { total: 0, completed: 0, failed: 0, byType: {} },
  timeframeHours: 24,
  generatedAt: '2026-07-30T12:00:00Z',
} as StatsV2Response;

const CF_STATS: CfScoreStats = {
  totalTracked: 4,
  belowCutoff: 1,
  atOrAboveCutoff: 3,
  monitored: 4,
  unmonitored: 0,
  recentUpgrades: 2,
  perInstanceStats: [],
};

const CF_UPGRADES: CfScoreUpgradesResponse = {
  items: [{
    arrInstanceId: 'sonarr-1',
    externalItemId: 42,
    episodeId: 7,
    itemType: 'Sonarr',
    title: 'The Show',
    previousScore: 100,
    newScore: 200,
    cutoffScore: 200,
    upgradedAt: '2026-07-30T12:00:00Z',
  }],
  page: 1,
  pageSize: 5,
  totalCount: 1,
  totalPages: 1,
};

function manualEvent(id: string, minutesAgo: number, overrides: Partial<ManualEvent> = {}): ManualEvent {
  return {
    id,
    timestamp: new Date(Date.parse('2026-07-30T12:00:00Z') - minutesAgo * 60_000),
    message: `message ${id}`,
    severity: 'Important',
    isResolved: false,
    isDryRun: false,
    ...overrides,
  };
}

function manualEventPage(prefix: string, count: number, startMinutesAgo = 0): ManualEvent[] {
  return Array.from({ length: count }, (_, i) => manualEvent(`${prefix}-${i}`, startMinutesAgo + i));
}

interface StubPage {
  items: ManualEvent[];
  totalCount: number;
}

interface Harness {
  fixture: ComponentFixture<DashboardComponent>;
  hubManualEvents: WritableSignal<ManualEvent[]>;
  hubLogs: WritableSignal<LogEntry[]>;
  hubEvents: WritableSignal<AppEvent[]>;
  hubConnected: WritableSignal<boolean>;
  hubCfScoresVersion: WritableSignal<number>;
  requests: ManualEventFilter[];
  resolved: string[];
  resolveAllCalls: () => number;
  confirmState: { answer: boolean; asked: number };
  toastError: ReturnType<typeof vi.fn>;
  cfStatsCalls: () => number;
  cfUpgradesCalls: () => number;
}

describe('DashboardComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
    localStorage.clear();
  });

  function setup(options: {
    hubEvents?: ManualEvent[];
    pages?: StubPage[];
    storedOrder?: string;
    cfStats?: CfScoreStats | null;
    manualEventsError?: ApiError;
    manualEventsErrorFromCall?: number;
    dismissManualEventError?: ApiError;
    dismissManualEventPending?: Subject<unknown>;
    dismissAllManualEventsError?: ApiError;
    triggerJobError?: ApiError;
    cfScoreStatsError?: ApiError;
    cfScoreUpgradesError?: ApiError;
    getStatsResponse?: (call: number) => Observable<CfScoreStats | null>;
    getUpgradesResponse?: (call: number) => Observable<CfScoreUpgradesResponse>;
    dryRun?: boolean;
    configError?: ApiError;
    jobs?: { jobType: string; status: string; lastRunStatus?: 'Completed' | 'Failed' | null; lastRunError?: string | null }[];
    health?: { clients: Record<string, unknown>; arrs: Record<string, unknown> };
    displaySupportBanner?: boolean;
    connected?: boolean;
    manualEventsPending?: Subject<unknown>;
    manualEventsResponses?: (StubPage | Error | Subject<PaginatedResult<ManualEvent>>)[];
  } = {}): Harness {
    localStorage.clear();
    if (options.storedOrder !== undefined) {
      localStorage.setItem(ROW_ORDER_KEY, options.storedOrder);
    }
    vi.stubGlobal('matchMedia', () => ({ matches: false }));

    const hubManualEvents = signal<ManualEvent[]>(options.hubEvents ?? []);
    const hubLogs = signal<LogEntry[]>([]);
    const hubEvents = signal<AppEvent[]>([]);
    const hubConnected = signal(options.connected ?? true);
    const hubCfScoresVersion = signal(0);
    const requests: ManualEventFilter[] = [];
    const resolved: string[] = [];
    const pages = [...(options.pages ?? [{ items: [], totalCount: 0 }])];
    const confirmState = { answer: true, asked: 0 };
    let resolveAll = 0;
    let getManualEventsCallCount = 0;
    let cfStatsCalls = 0;
    let cfUpgradesCalls = 0;
    const toastErrorSpy = vi.fn();

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: AppHubService,
          useValue: {
            isConnected: hubConnected,
            jobs: signal(options.jobs ?? [{ jobType: 'QueueCleaner', status: 'Scheduled' }]),
            health: signal(options.health ?? { clients: {}, arrs: {} }),
            logs: hubLogs,
            events: hubEvents,
            strikes: signal([]),
            cfScoresVersion: hubCfScoresVersion,
            manualEvents: hubManualEvents,
            removeManualEvent: (id: string) => {
              hubManualEvents.update((events) => events.filter((e) => e.id !== id));
            },
            clearManualEvents: () => hubManualEvents.set([]),
          },
        },
        {
          provide: EventsApi,
          useValue: {
            getManualEvents: (filter: ManualEventFilter) => {
              requests.push(filter);
              getManualEventsCallCount += 1;
              if (options.manualEventsResponses) {
                const response = options.manualEventsResponses.shift();
                if (response instanceof Error) {
                  return throwError(() => response);
                }
                if (response instanceof Subject) {
                  return response.asObservable();
                }
                const page = response ?? { items: [], totalCount: 0 };
                return of({
                  items: page.items,
                  page: 1,
                  pageSize: 20,
                  totalCount: page.totalCount,
                  totalPages: 1,
                });
              }
              const shouldFail = options.manualEventsError && (!options.manualEventsErrorFromCall || getManualEventsCallCount >= options.manualEventsErrorFromCall);
              if (options.manualEventsPending) {
                return options.manualEventsPending;
              }
              if (shouldFail) {
                return throwError(() => options.manualEventsError);
              }
              const page = pages.shift() ?? { items: [], totalCount: 0 };
              return of({
                items: page.items,
                page: 1,
                pageSize: 20,
                totalCount: page.totalCount,
                totalPages: 1,
              });
            },
            resolveManualEvent: (id: string) => {
              resolved.push(id);
              if (options.dismissManualEventError) {
                return throwError(() => options.dismissManualEventError);
              }
              if (options.dismissManualEventPending) {
                return options.dismissManualEventPending;
              }
              return of(undefined);
            },
            resolveAllManualEvents: () => {
              resolveAll += 1;
              if (options.dismissAllManualEventsError) {
                return throwError(() => options.dismissAllManualEventsError);
              }
              return of({ resolvedCount: 12 });
            },
          },
        },
        {
          provide: JobsApi,
          useValue: {
            trigger: () => {
              if (options.triggerJobError) {
                return throwError(() => options.triggerJobError);
              }
              return of({ message: 'ok' });
            },
          },
        },
        {
          provide: GeneralConfigApi,
          useValue: {
            get: () =>
              options.configError
                ? throwError(() => options.configError)
                : of({ displaySupportBanner: options.displaySupportBanner ?? false, dryRun: options.dryRun ?? false } as GeneralConfig),
          },
        },
        {
          provide: CfScoreApi,
          useValue: {
            getStats: () => {
              cfStatsCalls++;
              if (options.getStatsResponse) {
                return options.getStatsResponse(cfStatsCalls);
              }
              return options.cfScoreStatsError ? throwError(() => options.cfScoreStatsError) : of(options.cfStats ?? null);
            },
            getRecentUpgrades: () => {
              cfUpgradesCalls++;
              if (options.getUpgradesResponse) {
                return options.getUpgradesResponse(cfUpgradesCalls);
              }
              return options.cfScoreUpgradesError ? throwError(() => options.cfScoreUpgradesError) : of({ items: [], page: 1, pageSize: 5, totalCount: 0, totalPages: 0 });
            },
          },
        },
        {
          provide: StatsApi,
          useValue: { getStats: () => of(STATS), getTimeline: () => of([]) },
        },
        {
          provide: ToastService,
          useValue: { error: toastErrorSpy, success: vi.fn() },
        },
        {
          provide: ConfirmService,
          useValue: {
            confirm: () => {
              confirmState.asked += 1;
              return Promise.resolve(confirmState.answer);
            },
          },
        },
      ],
    });

    const fixture = TestBed.createComponent(DashboardComponent);
    fixture.detectChanges();
    return {
      fixture,
      hubManualEvents,
      hubLogs,
      hubEvents,
      hubConnected,
      hubCfScoresVersion,
      requests,
      resolved,
      resolveAllCalls: () => resolveAll,
      confirmState,
      toastError: toastErrorSpy,
      cfStatsCalls: () => cfStatsCalls,
      cfUpgradesCalls: () => cfUpgradesCalls,
    };
  }

  function eventIds(fixture: ComponentFixture<DashboardComponent>): string[] {
    return fixture.componentInstance.unresolvedManualEvents().map((e) => e.id);
  }

  function reconnect(
    fixture: ComponentFixture<DashboardComponent>,
    hubConnected: WritableSignal<boolean>,
  ): void {
    TestBed.tick();
    hubConnected.set(false);
    TestBed.tick();
    fixture.detectChanges();
    hubConnected.set(true);
    TestBed.tick();
    fixture.detectChanges();
  }

  it('counts the larger of the server total and the merged list, and shows the position in the banner', () => {
    const { fixture, hubManualEvents } = setup({
      pages: [{ items: manualEventPage('backlog', 2, 10), totalCount: 7 }],
    });
    const component = fixture.componentInstance;

    expect(eventIds(fixture)).toEqual(['backlog-0', 'backlog-1']);
    expect(component.manualEventCount()).toBe(7);
    expect(
      (fixture.nativeElement.querySelector('.manual-event__counter') as HTMLElement).textContent!.trim(),
    ).toBe('1 of 7');

    hubManualEvents.set(manualEventPage('live', 8));
    fixture.detectChanges();

    expect(component.unresolvedManualEvents()).toHaveLength(10);
    expect(component.manualEventCount()).toBe(10);
  });

  it('tells a healthy instance that nothing needs the user', () => {
    const { fixture } = setup({ pages: [{ items: [], totalCount: 0 }] });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('good');
    expect(line.textContent).toContain('Nothing needs you');
  });

  it('says nothing is deleted while dry run is on', () => {
    const { fixture } = setup({ dryRun: true });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('neutral');
    expect(line.textContent).toContain('Dry run is on');
    expect(line.textContent).not.toContain('protecting');
  });

  it('warns when no cleaning job is enabled', () => {
    const { fixture } = setup({
      dryRun: true,
      jobs: [
        { jobType: 'QueueCleaner', status: 'Not Scheduled' },
        { jobType: 'MalwareBlocker', status: 'Not Scheduled' },
        { jobType: 'DownloadCleaner', status: 'Not Scheduled' },
        { jobType: 'Seeker', status: 'Scheduled' },
      ],
    });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('attention');
    expect(line.textContent).toContain('No cleaning jobs are enabled');
    const link: HTMLAnchorElement = line.querySelector('.status-line__link')!;
    expect(link.getAttribute('href')).toBe('/settings/queue-cleaner');
  });

  it('shows a neutral line until the job list arrives', () => {
    const { fixture } = setup({ jobs: [] });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('neutral');
    expect(line.textContent).toContain('Checking cleaner status');
    expect(line.textContent).not.toContain('protecting');
  });

  it('warns when the only cleaning job is paused', () => {
    const { fixture } = setup({ jobs: [{ jobType: 'QueueCleaner', status: 'Paused' }] });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('attention');
    expect(line.textContent).toContain('No cleaning jobs');
  });

  it('shows a neutral line when the dry run setting cannot be read', () => {
    const { fixture } = setup({ configError: { message: 'down' } as ApiError });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('neutral');
    expect(line.textContent).toContain('Checking dry run status');
  });

  it('does not report nothing pending when the backlog cannot be read', () => {
    const { fixture } = setup({ manualEventsError: { message: 'down' } as ApiError });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('attention');
    expect(line.textContent).toContain('Could not load pending actions');
    expect(line.textContent).not.toContain('Nothing needs you');
  });

  it('does not report nothing pending before the backlog arrives', () => {
    const manualEventsPending = new Subject<unknown>();
    const { fixture } = setup({ manualEventsPending });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('neutral');
    expect(line.textContent).toContain('Checking pending actions...');
    expect(line.textContent).not.toContain('Nothing needs you');

    manualEventsPending.next({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 1 });
    fixture.detectChanges();

    expect(line.textContent).toContain('Nothing needs you');
  });

  it('keeps the healthy line once a cleaning job is scheduled', () => {
    const { fixture } = setup({
      jobs: [
        { jobType: 'QueueCleaner', status: 'Scheduled' },
        { jobType: 'MalwareBlocker', status: 'Not Scheduled' },
      ],
    });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('good');
  });

  it('shows a failed badge and the error for a job whose last run failed', () => {
    const { fixture } = setup({
      jobs: [
        { jobType: 'QueueCleaner', status: 'Scheduled', lastRunStatus: 'Failed', lastRunError: 'Connection refused' },
        { jobType: 'MalwareBlocker', status: 'Scheduled', lastRunStatus: 'Completed', lastRunError: null },
      ],
    });

    const rows: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.jobs-table__row'));
    expect(rows[0].textContent).toContain('Last run failed');
    expect(rows[0].querySelector('.jobs-table__error')?.textContent).toContain('Connection refused');
    expect(rows[1].textContent).not.toContain('Last run failed');
    expect(rows[1].querySelector('.jobs-table__error')).toBeNull();
  });

  it('warns with the names of unhealthy media managers and clients', () => {
    const { fixture } = setup({
      health: {
        clients: { c1: { clientName: 'qBit box', isHealthy: false }, c2: { clientName: 'Fine', isHealthy: true } },
        arrs: { a1: { instanceName: 'Main Sonarr', isHealthy: false } },
      },
    });

    const warning: HTMLElement = fixture.nativeElement.querySelector('.health-warning');
    expect(warning.textContent).toContain('Main Sonarr, qBit box');
    expect(warning.textContent).not.toContain('Fine');
  });

  it('hides the health warning when everything is reachable', () => {
    const { fixture } = setup();

    expect(fixture.nativeElement.querySelector('.health-warning')).toBeNull();
  });

  it('names how many actions need the user when events are waiting', () => {
    const { fixture } = setup({ pages: [{ items: manualEventPage('backlog', 2, 10), totalCount: 7 }] });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('attention');
    expect(line.textContent).toContain('7 actions need you.');
  });

  it('walks the loaded events with prev and next and clamps at both ends', () => {
    const { fixture } = setup({
      pages: [{ items: manualEventPage('backlog', 3), totalCount: 3 }],
    });
    const component = fixture.componentInstance;

    expect(component.currentManualEvent()!.id).toBe('backlog-0');
    expect(component.canNavigatePrev()).toBe(false);
    expect(component.hasMoreBacklog()).toBe(false);

    component.prevManualEvent();
    expect(component.manualEventIndex()).toBe(0);

    component.nextManualEvent();
    component.nextManualEvent();
    fixture.detectChanges();
    expect(component.currentManualEvent()!.id).toBe('backlog-2');
    expect(component.canNavigateNext()).toBe(false);

    component.nextManualEvent();
    expect(component.manualEventIndex()).toBe(2);

    component.prevManualEvent();
    component.prevManualEvent();
    component.prevManualEvent();
    fixture.detectChanges();
    expect(component.manualEventIndex()).toBe(0);
    expect(component.currentManualEvent()!.id).toBe('backlog-0');
  });

  it('keeps next available while backlog remains and fetches the next slice from the oldest cursor', () => {
    const firstPage = manualEventPage('p1', 20);
    const { fixture, requests } = setup({
      pages: [
        { items: firstPage, totalCount: 25 },
        { items: manualEventPage('p2', 5, 20), totalCount: 25 },
      ],
    });
    const component = fixture.componentInstance;

    expect(requests).toEqual([{ pageSize: 20, isResolved: false, toDate: undefined }]);
    expect(component.hasMoreBacklog()).toBe(true);

    for (let index = 0; index < 19; index++) {
      component.nextManualEvent();
    }
    fixture.detectChanges();
    expect(component.canNavigateNext()).toBe(true);

    component.nextManualEvent();
    fixture.detectChanges();

    expect(requests[1]).toEqual({
      pageSize: 20,
      isResolved: false,
      toDate: String(firstPage[19].timestamp),
    });
    expect(component.unresolvedManualEvents()).toHaveLength(25);
    expect(component.manualEventIndex()).toBe(20);
    expect(component.hasMoreBacklog()).toBe(false);

    for (let index = 0; index < 4; index++) {
      component.nextManualEvent();
    }
    fixture.detectChanges();
    expect(component.manualEventIndex()).toBe(24);
    expect(component.canNavigateNext()).toBe(false);
  });

  it('keeps the first shown event by id when a newer event arrives', () => {
    const { fixture, hubManualEvents } = setup({
      pages: [{ items: manualEventPage('backlog', 2, 10), totalCount: 2 }],
    });
    const component = fixture.componentInstance;

    expect(component.currentManualEvent()!.id).toBe('backlog-0');

    hubManualEvents.set([manualEvent('live-new', 0)]);
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['live-new', 'backlog-0', 'backlog-1']);
    expect(component.currentManualEvent()!.id).toBe('backlog-0');
    expect(component.manualEventIndex()).toBe(1);
    expect(
      (fixture.nativeElement.querySelector('.manual-event__counter') as HTMLElement).textContent!.trim(),
    ).toBe('2 of 3');
  });

  it('keeps the shown event by id when a newer event arrives after navigating to the second one', () => {
    const { fixture, hubManualEvents } = setup({
      pages: [{ items: manualEventPage('backlog', 2, 10), totalCount: 2 }],
    });
    const component = fixture.componentInstance;

    component.nextManualEvent();
    fixture.detectChanges();
    expect(component.currentManualEvent()!.id).toBe('backlog-1');

    hubManualEvents.set([manualEvent('live-new', 0)]);
    fixture.detectChanges();

    expect(component.currentManualEvent()!.id).toBe('backlog-1');
    expect(component.manualEventIndex()).toBe(2);
    expect(
      (fixture.nativeElement.querySelector('.manual-event__counter') as HTMLElement).textContent!.trim(),
    ).toBe('3 of 3');
  });

  it('keeps the shown event by id when an earlier event is resolved elsewhere', () => {
    const { fixture, hubManualEvents } = setup({
      pages: [{ items: manualEventPage('backlog', 3, 10), totalCount: 3 }],
    });
    const component = fixture.componentInstance;

    component.nextManualEvent();
    fixture.detectChanges();
    expect(component.currentManualEvent()!.id).toBe('backlog-1');

    hubManualEvents.set([manualEvent('backlog-0', 10, { isResolved: true })]);
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['backlog-1', 'backlog-2']);
    expect(component.currentManualEvent()!.id).toBe('backlog-1');
    expect(component.manualEventIndex()).toBe(0);
  });

  it('shows the event taking the position, clamped to the end, when the shown event is resolved elsewhere', () => {
    const { fixture, hubManualEvents } = setup({
      pages: [{ items: manualEventPage('backlog', 3, 10), totalCount: 3 }],
    });
    const component = fixture.componentInstance;

    component.nextManualEvent();
    component.nextManualEvent();
    fixture.detectChanges();
    expect(component.currentManualEvent()!.id).toBe('backlog-2');

    hubManualEvents.set([manualEvent('backlog-2', 12, { isResolved: true })]);
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['backlog-0', 'backlog-1']);
    expect(component.currentManualEvent()!.id).toBe('backlog-1');
    expect(component.manualEventIndex()).toBe(1);
  });

  it('drops a dismissed event from the hub and the backlog and lowers the count', () => {
    const { fixture, hubManualEvents, resolved } = setup({
      hubEvents: [manualEvent('live-0', 0)],
      pages: [{ items: manualEventPage('backlog', 2, 10), totalCount: 5 }],
    });
    const component = fixture.componentInstance;

    expect(eventIds(fixture)).toEqual(['live-0', 'backlog-0', 'backlog-1']);

    component.dismissManualEvent(component.currentManualEvent()!);
    fixture.detectChanges();

    expect(resolved).toEqual(['live-0']);
    expect(hubManualEvents()).toEqual([]);
    expect(eventIds(fixture)).toEqual(['backlog-0', 'backlog-1']);
    expect(component.manualEventCount()).toBe(4);

    component.dismissManualEvent(component.currentManualEvent()!);
    fixture.detectChanges();

    expect(resolved).toEqual(['live-0', 'backlog-0']);
    expect(eventIds(fixture)).toEqual(['backlog-1']);
    expect(component.manualEventCount()).toBe(3);
  });

  it('sends one dismiss request, disables the button and lowers the total once while it runs', () => {
    const pending = new Subject<unknown>();
    const { fixture, resolved } = setup({
      pages: [{ items: manualEventPage('m', 2), totalCount: 5 }],
      dismissManualEventPending: pending,
    });
    const component = fixture.componentInstance;
    const event = component.currentManualEvent()!;
    const dismissButton = (): HTMLButtonElement => {
      const buttons = Array.from(
        fixture.nativeElement.querySelectorAll('.manual-event__actions button'),
      ) as HTMLButtonElement[];
      return buttons.find((button) => button.textContent?.trim() === 'Dismiss')!;
    };

    component.dismissManualEvent(event);
    fixture.detectChanges();
    expect(resolved).toEqual(['m-0']);
    expect(dismissButton().disabled).toBe(true);

    component.dismissManualEvent(event);
    dismissButton().click();
    fixture.detectChanges();
    expect(resolved).toEqual(['m-0']);

    pending.next(undefined);
    fixture.detectChanges();

    expect(component.manualEventCount()).toBe(4);
    expect(eventIds(fixture)).toEqual(['m-1']);
    expect(resolved).toEqual(['m-0']);
    expect(dismissButton().disabled).toBe(false);
  });

  it('keeps the total and enables dismiss again after the request fails', () => {
    const pending = new Subject<unknown>();
    const { fixture, toastError } = setup({
      pages: [{ items: manualEventPage('m', 2), totalCount: 5 }],
      dismissManualEventPending: pending,
    });
    const component = fixture.componentInstance;
    const event = component.currentManualEvent()!;
    const dismissButton = (): HTMLButtonElement => {
      const buttons = Array.from(
        fixture.nativeElement.querySelectorAll('.manual-event__actions button'),
      ) as HTMLButtonElement[];
      return buttons.find((button) => button.textContent?.trim() === 'Dismiss')!;
    };

    component.dismissManualEvent(event);
    fixture.detectChanges();
    expect(dismissButton().disabled).toBe(true);

    pending.error(new ApiError('boom'));
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('boom');
    expect(component.manualEventCount()).toBe(5);
    expect(eventIds(fixture)).toEqual(['m-0', 'm-1']);
    expect(dismissButton().disabled).toBe(false);
  });

  it('tops up from the next slice only once dismissing takes the buffer to the refill threshold', () => {
    const { fixture, requests } = setup({
      pages: [
        { items: manualEventPage('p1', 20), totalCount: 30 },
        { items: manualEventPage('p2', 4, 20), totalCount: 30 },
      ],
    });
    const component = fixture.componentInstance;

    for (let i = 0; i < 16; i++) {
      component.dismissManualEvent(component.unresolvedManualEvents()[0]);
    }
    fixture.detectChanges();

    expect(component.unresolvedManualEvents()).toHaveLength(4);
    expect(requests).toHaveLength(1);

    component.dismissManualEvent(component.unresolvedManualEvents()[0]);
    fixture.detectChanges();

    expect(requests).toHaveLength(2);
    expect(eventIds(fixture)).toEqual(['p1-17', 'p1-18', 'p1-19', 'p2-0', 'p2-1', 'p2-2', 'p2-3']);
  });

  it('clears every source when dismissing all is confirmed and does nothing when it is not', async () => {
    const { fixture, hubManualEvents, confirmState, resolveAllCalls } = setup({
      hubEvents: [manualEvent('live-0', 0)],
      pages: [{ items: manualEventPage('backlog', 20, 10), totalCount: 30 }],
    });
    const component = fixture.componentInstance;
    for (let index = 0; index < 5; index++) {
      component.nextManualEvent();
    }

    confirmState.answer = false;
    await component.dismissAllManualEvents();
    fixture.detectChanges();

    expect(confirmState.asked).toBe(1);
    expect(resolveAllCalls()).toBe(0);
    expect(component.unresolvedManualEvents()).toHaveLength(21);

    confirmState.answer = true;
    await component.dismissAllManualEvents();
    fixture.detectChanges();

    expect(resolveAllCalls()).toBe(1);
    expect(hubManualEvents()).toEqual([]);
    expect(component.unresolvedManualEvents()).toEqual([]);
    expect(component.manualEventCount()).toBe(0);
    expect(component.manualEventIndex()).toBe(0);
    expect(component.hasMoreBacklog()).toBe(false);
    expect(component.canNavigateNext()).toBe(false);
    expect(component.currentManualEvent()).toBeNull();
    expect(fixture.nativeElement.querySelector('.manual-event')).toBeNull();
  });

  it('falls back to the default row order when the stored order is unusable and hides the cf score row', () => {
    const { fixture } = setup({ storedOrder: 'not json' });

    expect(fixture.componentInstance.rowOrder()).toEqual(DEFAULT_ROW_ORDER);
    expect(fixture.componentInstance.visibleRowOrder()).toEqual(['strikes', 'logs-events', 'jobs']);
    expect(fixture.nativeElement.querySelectorAll('.dashboard-row')).toHaveLength(3);
  });

  it('keeps a partial stored order, drops unknown ids and appends the missing rows', () => {
    const { fixture } = setup({
      storedOrder: JSON.stringify(['jobs', 'bogus', 'logs-events']),
      cfStats: CF_STATS,
    });

    expect(fixture.componentInstance.rowOrder()).toEqual(['jobs', 'logs-events', 'strikes', 'cf-scores']);
    expect(fixture.componentInstance.visibleRowOrder()).toEqual(['jobs', 'logs-events', 'strikes', 'cf-scores']);
  });

  it('persists the reordered rows and keeps the hidden ones at the end', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.onDrop({ previousIndex: 0, currentIndex: 2 } as Parameters<DashboardComponent['onDrop']>[0]);
    fixture.detectChanges();

    expect(component.rowOrder()).toEqual(['logs-events', 'jobs', 'strikes', 'cf-scores']);
    expect(JSON.parse(localStorage.getItem(ROW_ORDER_KEY)!)).toEqual([
      'logs-events',
      'jobs',
      'strikes',
      'cf-scores',
    ]);
  });

  it('toasts the backend message when loading more events fails', () => {
    const err = new ApiError('network timeout');
    const firstPage = manualEventPage('p1', 20);
    const { fixture, requests, toastError } = setup({
      pages: [
        { items: firstPage, totalCount: 30 },
        { items: manualEventPage('p2', 5, 20), totalCount: 30 },
      ],
      manualEventsError: err,
      manualEventsErrorFromCall: 2,
    });
    const component = fixture.componentInstance;

    expect(requests).toHaveLength(1);

    for (let index = 0; index < 19; index++) {
      component.nextManualEvent();
    }
    fixture.detectChanges();
    component.nextManualEvent();
    fixture.detectChanges();

    expect(requests).toHaveLength(2);
    expect(toastError).toHaveBeenCalledWith('Failed to load more events: network timeout');
  });

  it('toasts the backend message when dismissing a manual event fails', async () => {
    const err = new ApiError('unauthorized');
    const { fixture, toastError } = setup({
      dismissManualEventError: err,
      pages: [{ items: [manualEvent('m1', 0)], totalCount: 1 }],
    });
    const component = fixture.componentInstance;

    await component.dismissManualEvent(component.currentManualEvent()!);
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('unauthorized');
  });

  it('toasts the backend message when dismissing all manual events fails', async () => {
    const err = new ApiError('server error');
    const { fixture, toastError } = setup({ dismissAllManualEventsError: err });

    await fixture.componentInstance.dismissAllManualEvents();
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('server error');
  });

  it('toasts the backend message when triggering a job fails', () => {
    const err = new ApiError('job already running');
    const { fixture, toastError } = setup({ triggerJobError: err });

    fixture.componentInstance.triggerJob('Seeker');
    fixture.detectChanges();

    expect(toastError).toHaveBeenCalledWith('job already running');
  });

  it('reloads the custom format score card when cfScoresVersion goes up', () => {
    const { fixture, hubCfScoresVersion, cfStatsCalls, cfUpgradesCalls } = setup({ cfStats: CF_STATS });

    expect(cfStatsCalls()).toBe(1);
    expect(cfUpgradesCalls()).toBe(1);

    hubCfScoresVersion.set(1);
    fixture.detectChanges();

    expect(cfStatsCalls()).toBe(2);
    expect(cfUpgradesCalls()).toBe(2);
  });

  it('keeps the score card and its values visible while it reloads', async () => {
    const statsReload = new Subject<CfScoreStats | null>();
    const upgradesReload = new Subject<CfScoreUpgradesResponse>();
    const { fixture, hubCfScoresVersion, cfStatsCalls } = setup({
      getStatsResponse: (call) => (call === 1 ? of(CF_STATS) : statsReload),
      getUpgradesResponse: (call) => (call === 1 ? of(CF_UPGRADES) : upgradesReload),
    });

    hubCfScoresVersion.set(1);
    fixture.detectChanges();

    expect(cfStatsCalls()).toBe(2);
    expect(fixture.componentInstance.cfScoreStats()).toEqual(CF_STATS);
    expect(fixture.componentInstance.cfScoreUpgrades()).toEqual(CF_UPGRADES.items);
    expect(fixture.nativeElement.querySelector('.cf-scores')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.cf-scores__upgrade-title')?.textContent).toContain('The Show');

    statsReload.next({ ...CF_STATS, totalTracked: 9 });
    upgradesReload.next(CF_UPGRADES);
    await Promise.resolve();
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.cf-scores')?.textContent).toContain('9');
  });

  it('keeps the score card values when the reload fails', () => {
    const { fixture, hubCfScoresVersion, cfStatsCalls, cfUpgradesCalls } = setup({
      getStatsResponse: (call) => (call === 1 ? of(CF_STATS) : throwError(() => new ApiError('cf score error'))),
      getUpgradesResponse: (call) => (call === 1 ? of(CF_UPGRADES) : throwError(() => new ApiError('upgrades error'))),
    });

    hubCfScoresVersion.set(1);
    fixture.detectChanges();

    expect(cfStatsCalls()).toBe(2);
    expect(cfUpgradesCalls()).toBe(2);
    expect(fixture.componentInstance.cfScoreStats()).toEqual(CF_STATS);
    expect(fixture.componentInstance.cfScoreUpgrades()).toEqual(CF_UPGRADES.items);
    expect(fixture.nativeElement.querySelector('.cf-scores')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.cf-scores__upgrade-title')?.textContent).toContain('The Show');
  });

  it('renders without throwing when cf score stats load fails and exposes null', () => {
    const { fixture } = setup({ cfScoreStatsError: new ApiError('cf score error') });

    expect(fixture.componentInstance.cfScoreStats()).toBeNull();
  });

  it('renders without throwing when cf score upgrades load fails and exposes empty array', () => {
    const { fixture } = setup({ cfScoreUpgradesError: new ApiError('upgrades error') });

    expect(fixture.componentInstance.cfScoreUpgrades()).toEqual([]);
  });
  it('shows the connecting status line while the hub is disconnected', () => {
    const { fixture } = setup({ connected: false });

    const line: HTMLElement = fixture.nativeElement.querySelector('.status-line');
    expect(line.getAttribute('data-tone')).toBe('neutral');
    expect(line.textContent).toContain('Connecting to Cleanuparr...');
  });

  it('renders the support links when the support banner is enabled', () => {
    const { fixture } = setup({ displaySupportBanner: true });

    const links: HTMLAnchorElement[] = Array.from(fixture.nativeElement.querySelectorAll('.support-section__link'));
    expect(links.map((l) => l.getAttribute('href'))).toEqual([
      'https://github.com/Cleanuparr/Cleanuparr',
      'https://discord.gg/SCtMCgtsc4',
      'https://cleanuparr.github.io/Cleanuparr/support',
    ]);
    expect(links.map((l) => l.querySelector('.support-section__title')!.textContent)).toEqual([
      'Star on GitHub',
      'Join Discord',
      'Donate',
    ]);
  });

  it('hides the support links when the support banner is disabled', () => {
    const { fixture } = setup({ displaySupportBanner: false });

    expect(fixture.nativeElement.querySelector('.support-section')).toBeNull();
  });

  it('marks a streamed log and event fresh but not the initial ones', () => {
    const log = (message: string): LogEntry => ({ timestamp: new Date('2026-07-30T12:00:00Z'), level: 'Information', message });
    const event = (id: string): AppEvent => ({
      id,
      timestamp: new Date('2026-07-30T12:00:00Z'),
      eventType: 'StrikeReceived',
      message: `event ${id}`,
      severity: 'Information',
      isDryRun: false,
    });
    const first = log('first');
    const second = log('second');
    const { fixture, hubLogs, hubEvents } = setup();
    hubLogs.set([first, second]);
    hubEvents.set([event('e1'), event('e2')]);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('.timeline__item--fresh')).toHaveLength(0);

    hubLogs.set([log('streamed'), first, second]);
    hubEvents.set([event('e3'), event('e1'), event('e2')]);
    fixture.detectChanges();

    const fresh: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.timeline__item--fresh'));
    expect(fresh).toHaveLength(2);
    expect(fresh[0].textContent).toContain('streamed');
    expect(fresh[1].textContent).toContain('event e3');
  });

  it('reloads the backlog from the start when the connection returns after an outage', () => {
    const { fixture, hubManualEvents, hubConnected, requests } = setup({
      hubEvents: [manualEvent('hub-stale', 5), manualEvent('hub-kept', 20)],
      manualEventsResponses: [
        { items: manualEventPage('old', 3, 10), totalCount: 6 },
        {
          items: [
            manualEvent('new-0', 0),
            manualEvent('old-0', 10),
            manualEvent('old-2', 12),
            manualEvent('hub-kept', 20),
          ],
          totalCount: 4,
        },
      ],
    });
    const component = fixture.componentInstance;

    expect(eventIds(fixture)).toEqual(['hub-stale', 'old-0', 'old-1', 'old-2', 'hub-kept']);
    expect(component.manualEventCount()).toBe(6);

    reconnect(fixture, hubConnected);

    expect(requests).toHaveLength(2);
    expect(requests[1]).toEqual({ pageSize: 500, isResolved: false, toDate: undefined });
    expect(eventIds(fixture)).toEqual(['new-0', 'old-0', 'old-2', 'hub-kept']);
    expect(hubManualEvents().map((event) => event.id)).toEqual(['hub-kept']);
    expect(component.manualEventCount()).toBe(4);
    expect(component.hasMoreBacklog()).toBe(false);
  });

  it('keeps the shown event when the reload returns it from a later slice', () => {
    const firstPage = manualEventPage('p1', 20, 0);
    const secondPage = manualEventPage('p2', 5, 20);
    const all = [...firstPage, ...secondPage];
    const { fixture, hubConnected, requests } = setup({
      manualEventsResponses: [
        { items: firstPage, totalCount: 25 },
        { items: secondPage, totalCount: 25 },
        { items: all, totalCount: 25 },
      ],
    });
    const component = fixture.componentInstance;

    for (let index = 0; index < 22; index++) {
      component.nextManualEvent();
    }
    fixture.detectChanges();
    expect(component.currentManualEvent()!.id).toBe('p2-2');
    expect(requests).toHaveLength(2);

    reconnect(fixture, hubConnected);

    expect(requests).toHaveLength(3);
    expect(requests[2]).toEqual({ pageSize: 500, isResolved: false, toDate: undefined });
    expect(component.currentManualEvent()!.id).toBe('p2-2');
    expect(component.manualEventIndex()).toBe(22);
    expect(component.hasMoreBacklog()).toBe(false);
  });

  it('keeps an event pushed by the hub between the reload request and its answer', () => {
    const reloadPending = new Subject<PaginatedResult<ManualEvent>>();
    const { fixture, hubManualEvents, hubConnected, requests } = setup({
      manualEventsResponses: [
        { items: [manualEvent('old', 10)], totalCount: 1 },
        reloadPending,
      ],
    });

    reconnect(fixture, hubConnected);
    expect(requests).toHaveLength(2);

    hubManualEvents.set([manualEvent('pushed', 0)]);
    fixture.detectChanges();

    reloadPending.next({
      items: [manualEvent('server-new', 5), manualEvent('old', 10)],
      page: 1,
      pageSize: 500,
      totalCount: 2,
      totalPages: 1,
    });
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['pushed', 'server-new', 'old']);
    expect(hubManualEvents().map((event) => event.id)).toEqual(['pushed']);
    expect(fixture.componentInstance.manualEventCount()).toBe(3);
  });

  it('ignores a paging slice that finishes after the reconnect reload', () => {
    const page2Pending = new Subject<PaginatedResult<ManualEvent>>();
    const { fixture, hubConnected, requests } = setup({
      manualEventsResponses: [
        { items: manualEventPage('p1', 20, 0), totalCount: 30 },
        page2Pending,
        { items: [manualEvent('reload-only', 0)], totalCount: 1 },
      ],
    });
    const component = fixture.componentInstance;

    for (let index = 0; index < 19; index++) {
      component.nextManualEvent();
    }
    component.nextManualEvent();
    fixture.detectChanges();
    expect(requests).toHaveLength(2);
    expect(component.hasMoreBacklog()).toBe(true);
    expect(component.loadingMoreManualEvents()).toBe(true);

    reconnect(fixture, hubConnected);

    expect(requests).toHaveLength(3);
    expect(requests[2]).toEqual({ pageSize: 500, isResolved: false, toDate: undefined });
    expect(eventIds(fixture)).toEqual(['reload-only']);
    expect(component.hasMoreBacklog()).toBe(false);
    expect(component.loadingMoreManualEvents()).toBe(false);

    page2Pending.next({
      items: manualEventPage('p2', 5, 20),
      page: 1,
      pageSize: 20,
      totalCount: 30,
      totalPages: 2,
    });
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['reload-only']);
    expect(component.hasMoreBacklog()).toBe(false);
    expect(component.loadingMoreManualEvents()).toBe(false);
  });

  it('reloads once when the first connection arrives after the first load failed', () => {
    const { fixture, hubConnected, requests } = setup({
      connected: false,
      manualEventsResponses: [
        new ApiError('down'),
        { items: [manualEvent('loaded', 0)], totalCount: 1 },
      ],
    });

    expect(requests).toHaveLength(1);

    hubConnected.set(true);
    TestBed.tick();
    fixture.detectChanges();

    expect(requests).toHaveLength(2);
    expect(requests[1]).toEqual({ pageSize: 500, isResolved: false, toDate: undefined });
    expect(fixture.componentInstance.currentManualEvent()!.id).toBe('loaded');
    expect(
      (fixture.nativeElement.querySelector('.status-line') as HTMLElement).textContent,
    ).toContain('1 action needs you');
  });

  it('says pending actions are unavailable when the reload fails before the first load finished', () => {
    const { fixture, hubConnected, requests } = setup({
      manualEventsResponses: [new Subject<PaginatedResult<ManualEvent>>(), new ApiError('down')],
    });

    reconnect(fixture, hubConnected);

    expect(requests).toHaveLength(2);
    expect(
      (fixture.nativeElement.querySelector('.status-line') as HTMLElement).textContent,
    ).toContain('Could not load pending actions.');
  });

  it('says pending actions are unavailable when the reload after an outage fails', () => {
    const { fixture, hubConnected } = setup({
      manualEventsResponses: [
        { items: [], totalCount: 0 },
        new ApiError('down'),
        { items: [], totalCount: 0 },
      ],
    });
    const statusText = (): string | null =>
      (fixture.nativeElement.querySelector('.status-line') as HTMLElement).textContent;

    reconnect(fixture, hubConnected);
    expect(statusText()).toContain('Could not load pending actions.');

    reconnect(fixture, hubConnected);
    expect(statusText()).not.toContain('Could not load pending actions.');
  });

  it('does not bring back an event dismissed while the reload was running', () => {
    const reloadPending = new Subject<PaginatedResult<ManualEvent>>();
    const stale = [manualEvent('a', 0), manualEvent('b', 1)];
    const { fixture, hubConnected, requests } = setup({
      manualEventsResponses: [
        { items: stale, totalCount: 2 },
        reloadPending,
        { items: [stale[1]], totalCount: 1 },
      ],
    });
    const component = fixture.componentInstance;

    reconnect(fixture, hubConnected);
    component.dismissManualEvent(component.currentManualEvent()!);
    reloadPending.next({ items: stale, page: 1, pageSize: 500, totalCount: 2, totalPages: 1 });
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['b']);
    expect(component.manualEventCount()).toBe(1);
    expect(requests).toHaveLength(3);
    expect(component.loadingMoreManualEvents()).toBe(false);
  });

  it('does not bring back an event dismissed while the next slice was loading', () => {
    const slicePending = new Subject<PaginatedResult<ManualEvent>>();
    const firstPage = manualEventPage('p1', 20);
    const { fixture } = setup({
      manualEventsResponses: [{ items: firstPage, totalCount: 22 }, slicePending],
    });
    const component = fixture.componentInstance;
    for (let index = 0; index < 20; index++) {
      component.nextManualEvent();
    }
    const dismissed = component.currentManualEvent()!;
    expect(dismissed.id).toBe(firstPage[19].id);

    component.dismissManualEvent(dismissed);
    slicePending.next({ items: [dismissed, ...manualEventPage('p2', 2, 20)], page: 1, pageSize: 20, totalCount: 22, totalPages: 1 });
    fixture.detectChanges();

    expect(component.unresolvedManualEvents()).toHaveLength(21);
    expect(eventIds(fixture)).not.toContain(dismissed.id);
    expect(component.manualEventCount()).toBe(21);
  });

  it('does not count an event dismissed while the first page was loading', () => {
    const firstPending = new Subject<PaginatedResult<ManualEvent>>();
    const live = manualEvent('live', 0);
    const { fixture } = setup({ hubEvents: [live], manualEventsResponses: [firstPending] });
    const component = fixture.componentInstance;

    component.dismissManualEvent(component.currentManualEvent()!);
    firstPending.next({ items: [live, manualEvent('other', 1)], page: 1, pageSize: 20, totalCount: 2, totalPages: 1 });
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual(['other']);
    expect(component.manualEventCount()).toBe(1);
  });

  it('does not bring back events after dismiss all while the next slice was loading', async () => {
    const slicePending = new Subject<PaginatedResult<ManualEvent>>();
    const { fixture } = setup({
      manualEventsResponses: [{ items: manualEventPage('p1', 20), totalCount: 22 }, slicePending],
    });
    const component = fixture.componentInstance;
    for (let index = 0; index < 20; index++) {
      component.nextManualEvent();
    }
    expect(component.loadingMoreManualEvents()).toBe(true);

    await component.dismissAllManualEvents();
    slicePending.next({ items: manualEventPage('p2', 2, 20), page: 1, pageSize: 20, totalCount: 22, totalPages: 1 });
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual([]);
    expect(component.manualEventCount()).toBe(0);
    expect(component.loadingMoreManualEvents()).toBe(false);
  });

  it('does not bring back events after dismiss all while the reload was running', async () => {
    const reloadPending = new Subject<PaginatedResult<ManualEvent>>();
    const stale = [manualEvent('a', 0), manualEvent('b', 1)];
    const { fixture, hubConnected } = setup({
      manualEventsResponses: [
        { items: stale, totalCount: 2 },
        reloadPending,
        { items: [], totalCount: 0 },
      ],
    });
    const component = fixture.componentInstance;

    reconnect(fixture, hubConnected);
    await component.dismissAllManualEvents();
    reloadPending.next({ items: stale, page: 1, pageSize: 500, totalCount: 2, totalPages: 1 });
    fixture.detectChanges();

    expect(eventIds(fixture)).toEqual([]);
    expect(component.manualEventCount()).toBe(0);
    expect(component.loadingMoreManualEvents()).toBe(false);
  });

  it('sends no second request on a normal page open (control)', () => {
    const { fixture, requests } = setup({
      pages: [{ items: [manualEvent('a', 0)], totalCount: 1 }],
    });
    TestBed.tick();
    fixture.detectChanges();

    expect(requests).toHaveLength(1);
  });

  it('keeps the shown events after a failed reload and retries on the next reconnect', () => {
    const { fixture, hubConnected, requests, toastError } = setup({
      manualEventsResponses: [
        { items: [manualEvent('old-0', 10), manualEvent('old-1', 11)], totalCount: 5 },
        new ApiError('down'),
        { items: [manualEvent('fresh', 0)], totalCount: 1 },
      ],
    });
    const component = fixture.componentInstance;

    reconnect(fixture, hubConnected);

    expect(requests).toHaveLength(2);
    expect(eventIds(fixture)).toEqual(['old-0', 'old-1']);
    expect(component.manualEventCount()).toBe(5);
    expect(component.currentManualEvent()!.id).toBe('old-0');
    expect(toastError).toHaveBeenCalledWith('Failed to load more events: down');

    reconnect(fixture, hubConnected);

    expect(requests).toHaveLength(3);
    expect(eventIds(fixture)).toEqual(['fresh']);
    expect(component.manualEventCount()).toBe(1);
    expect(component.currentManualEvent()!.id).toBe('fresh');
  });
});
