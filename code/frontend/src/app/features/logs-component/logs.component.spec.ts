import { WritableSignal, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Location } from '@angular/common';
import { SpyLocation, provideLocationMocks } from '@angular/common/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { of } from 'rxjs';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { LogEntry } from '@core/models/signalr.models';
import { LogsComponent } from './logs.component';
import { IntersectionObserverStub } from '../../../testing/intersection-observer.stub';
import { parseCsv } from '../../../testing/csv-parser';

function entry(timestamp: string, partial: Partial<LogEntry> = {}): LogEntry {
  return {
    level: 'Information',
    message: 'message',
    ...partial,
    timestamp: new Date(timestamp),
  };
}

const LOGS: LogEntry[] = [
  entry('2026-07-30T10:00:00Z', {
    level: 'Information',
    message: 'Queue scan finished',
    category: 'QueueCleaner',
    jobName: 'QueueCleaner',
    jobRunId: 'run-a',
  }),
  entry('2026-07-30T12:00:00Z', {
    level: 'ERROR',
    message: 'Connection refused',
    category: 'Sonarr',
    exception: 'SocketException: refused',
    instanceName: 'Sonarr Main',
    jobName: 'MalwareBlocker',
    jobRunId: 'run-b',
  }),
  entry('2026-07-30T11:00:00Z', {
    level: 'Error',
    message: 'Torrent stalled',
    category: 'QueueCleaner',
    downloadClientType: 'qBittorrent',
    downloadClientName: 'Seedbox',
    jobRunId: 'run-a',
  }),
];

describe('LogsComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    delete (navigator as { clipboard?: Clipboard }).clipboard;
  });

  function stubClipboard(writeText: () => Promise<void>): void {
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText },
      configurable: true,
    });
  }

  function setup(
    logs: LogEntry[] = LOGS,
    queryParams: Record<string, string> = {},
    connected = true,
  ): {
    fixture: ComponentFixture<LogsComponent>;
    logsSignal: WritableSignal<LogEntry[]>;
    toastSuccess: ReturnType<typeof vi.fn>;
    toastError: ReturnType<typeof vi.fn>;
    toastInfo: ReturnType<typeof vi.fn>;
    clearLogs: ReturnType<typeof vi.fn>;
  } {
    const logsSignal = signal(logs);
    const toastSuccessSpy = vi.fn();
    const toastErrorSpy = vi.fn();
    const toastInfoSpy = vi.fn();
    const clearLogsSpy = vi.fn();
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);

    TestBed.configureTestingModule({
      providers: [
        {
          provide: AppHubService,
          useValue: {
            logs: logsSignal,
            isConnected: signal(connected),
            clearLogs: clearLogsSpy,
            requestRecentLogs: () => undefined,
          },
        },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { queryParamMap: convertToParamMap(queryParams) },
            queryParamMap: of(convertToParamMap(queryParams)),
          },
        },
        { provide: Router, useValue: { navigate: vi.fn() } },
        {
          provide: ToastService,
          useValue: { success: toastSuccessSpy, error: toastErrorSpy, info: toastInfoSpy },
        },
      ],
    });

    const fixture = TestBed.createComponent(LogsComponent);
    fixture.detectChanges();
    return { fixture, logsSignal, toastSuccess: toastSuccessSpy, toastError: toastErrorSpy, toastInfo: toastInfoSpy, clearLogs: clearLogsSpy };
  }

  async function setupRouted(
    logs: LogEntry[] = LOGS,
    initialUrl = '/logs',
  ): Promise<{
    harness: RouterTestingHarness;
    component: LogsComponent;
    router: Router;
    location: SpyLocation;
    logsSignal: WritableSignal<LogEntry[]>;
    clearLogs: ReturnType<typeof vi.fn>;
  }> {
    const logsSignal = signal(logs);
    const clearLogsSpy = vi.fn();
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);

    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'logs', component: LogsComponent }]),
        provideLocationMocks(),
        {
          provide: AppHubService,
          useValue: {
            logs: logsSignal,
            isConnected: signal(true),
            clearLogs: clearLogsSpy,
            requestRecentLogs: () => undefined,
          },
        },
        {
          provide: ToastService,
          useValue: { success: vi.fn(), error: vi.fn(), info: vi.fn() },
        },
      ],
    });

    const harness = await RouterTestingHarness.create(initialUrl);
    const router = TestBed.inject(Router);
    router.initialNavigation();
    const component = harness.routeDebugElement!.componentInstance as LogsComponent;
    const location = TestBed.inject(Location) as unknown as SpyLocation;
    return {
      harness,
      component,
      router,
      location,
      logsSignal,
      clearLogs: clearLogsSpy,
    };
  }

  function messagesOf(component: LogsComponent): string[] {
    return component.filteredLogs().map((log) => log.message);
  }

  function messages(fixture: ComponentFixture<LogsComponent>): string[] {
    return messagesOf(fixture.componentInstance);
  }

  function expandLog(harness: RouterTestingHarness, message: string): HTMLElement {
    const row = Array.from<HTMLElement>(harness.fixture.nativeElement.querySelectorAll('.log-entry')).find(
      (element) => element.textContent!.includes(message),
    )!;
    (row.querySelector('.log-entry__row') as HTMLElement).click();
    harness.detectChanges();
    return row;
  }

  function runIdButton(harness: RouterTestingHarness, runId: string): HTMLButtonElement {
    return Array.from<HTMLButtonElement>(harness.fixture.nativeElement.querySelectorAll('.log-entry__run-id')).find(
      (element) => element.textContent!.trim() === runId,
    )!;
  }

  it('returns every log sorted newest first when no filter is active', () => {
    const { fixture } = setup();

    expect(messages(fixture)).toEqual(['Connection refused', 'Torrent stalled', 'Queue scan finished']);
  });

  it('matches the level filter regardless of the casing stored on the log', () => {
    const { fixture } = setup();

    fixture.componentInstance.selectedLevel.set('error');
    fixture.detectChanges();

    expect(messages(fixture)).toEqual(['Connection refused', 'Torrent stalled']);
  });

  it('searches the message and the other searched fields case-insensitively without failing on absent fields', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.searchQuery.set('STALLED');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Torrent stalled']);

    component.searchQuery.set('socketexception');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Connection refused']);

    component.searchQuery.set('sonarr main');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Connection refused']);

    component.searchQuery.set('SEEDBOX');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Torrent stalled']);

    component.searchQuery.set('qbittorrent');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Torrent stalled']);

    component.searchQuery.set('run-a');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Torrent stalled', 'Queue scan finished']);
  });

  it('searches the raw job name and the display name shown on the row', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.searchQuery.set('malwareblocker');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Connection refused']);

    component.searchQuery.set('malware blocker');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Connection refused']);

    component.searchQuery.set('queue cleaner');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Queue scan finished']);
  });

  it('narrows the result when several filters are active at once', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.selectedCategory.set('QueueCleaner');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Torrent stalled', 'Queue scan finished']);

    component.selectedLevel.set('error');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual(['Torrent stalled']);

    component.searchQuery.set('connection');
    fixture.detectChanges();
    expect(messages(fixture)).toEqual([]);
  });

  it('control: pre-filters on the job run id taken from the route query parameters', async () => {
    const { harness, component } = await setupRouted(LOGS, '/logs?jobRunId=run-b');

    expect(component.selectedJobRunId()).toBe('run-b');
    expect(messagesOf(component)).toEqual(['Connection refused']);
    expect(harness.fixture.nativeElement.querySelector('.active-filter')).not.toBeNull();

    await component.clearJobRunFilter();
    harness.detectChanges();

    expect(messagesOf(component)).toHaveLength(3);
  });

  it('sets the job run parameter when a run id is clicked and keeps other parameters and the fragment', async () => {
    const { harness, component, location } = await setupRouted(LOGS, '/logs?other=keep#section');

    expandLog(harness, 'Connection refused');
    runIdButton(harness, 'run-b').click();

    await vi.waitFor(() => {
      expect(component.selectedJobRunId()).toBe('run-b');
      expect(location.path()).toBe('/logs?other=keep&jobRunId=run-b#section');
    });
    harness.detectChanges();

    expect(messagesOf(component)).toEqual(['Connection refused']);
  });

  it('keeps the other filters, the scroll position and the live log list when the address changes', async () => {
    const { harness, component, location, logsSignal } = await setupRouted(LOGS, '/logs');
    component.selectedLevel.set('Error');
    harness.detectChanges();
    const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => undefined);

    expandLog(harness, 'Connection refused');
    runIdButton(harness, 'run-b').click();

    await vi.waitFor(() => {
      expect(location.path()).toContain('jobRunId=run-b');
    });
    harness.detectChanges();

    expect(component.selectedLevel()).toBe('Error');
    expect(harness.routeDebugElement!.componentInstance).toBe(component);
    expect(scrollTo).not.toHaveBeenCalled();

    logsSignal.set([
      entry('2026-07-30T13:00:00Z', { level: 'Error', message: 'Fresh run log', jobRunId: 'run-b' }),
      ...LOGS,
    ]);
    harness.detectChanges();

    expect(messagesOf(component)).toEqual(['Fresh run log', 'Connection refused']);
  });

  it('removes the job run parameter when the filter is cleared and keeps other parameters and the fragment', async () => {
    const { harness, component, location } = await setupRouted(LOGS, '/logs?jobRunId=run-b&other=keep#section');

    (harness.fixture.nativeElement.querySelector('.active-filter button') as HTMLButtonElement).click();

    await vi.waitFor(() => {
      expect(component.selectedJobRunId()).toBeNull();
      expect(location.path()).toBe('/logs?other=keep#section');
    });
    harness.detectChanges();

    expect(messagesOf(component)).toHaveLength(3);
  });

  it('keeps a clicked job run filter after a reload', async () => {
    const first = await setupRouted(LOGS, '/logs');
    expandLog(first.harness, 'Connection refused');
    runIdButton(first.harness, 'run-b').click();

    await vi.waitFor(() => {
      expect(first.location.path()).toBe('/logs?jobRunId=run-b');
    });
    const clickedPath = first.location.path();
    first.harness.fixture.destroy();
    TestBed.resetTestingModule();

    const second = await setupRouted(LOGS, clickedPath);

    expect(second.component.selectedJobRunId()).toBe('run-b');
    expect(messagesOf(second.component)).toEqual(['Connection refused']);
  });

  it('updates the job run filter on Back and Forward', async () => {
    const { harness, component, location } = await setupRouted(LOGS, '/logs?jobRunId=run-a');

    await component.filterByJobRunId('run-b');
    harness.detectChanges();
    expect(location.path()).toBe('/logs?jobRunId=run-b');
    expect(messagesOf(component)).toEqual(['Connection refused']);

    location.back();
    await vi.waitFor(() => {
      expect(component.selectedJobRunId()).toBe('run-a');
    });
    harness.detectChanges();
    expect(messagesOf(component)).toEqual(['Torrent stalled', 'Queue scan finished']);

    location.forward();
    await vi.waitFor(() => {
      expect(component.selectedJobRunId()).toBe('run-b');
    });
    harness.detectChanges();
    expect(messagesOf(component)).toEqual(['Connection refused']);
  });

  it('adds no history entry when the same job run filter is applied again', async () => {
    const { harness, component, location } = await setupRouted(LOGS, '/logs');

    await component.filterByJobRunId('run-b');
    harness.detectChanges();
    expect(location.path()).toBe('/logs?jobRunId=run-b');
    const changes = location.urlChanges.length;

    await component.filterByJobRunId('run-b');
    harness.detectChanges();

    expect(location.urlChanges.length).toBe(changes);
    expect(location.path()).toBe('/logs?jobRunId=run-b');
  });

  it('lists deduped sorted categories behind an all-categories entry and skips empty ones', () => {
    const { fixture, logsSignal } = setup();

    logsSignal.set([
      ...LOGS,
      entry('2026-07-30T13:00:00Z', { category: 'Arr' }),
      entry('2026-07-30T14:00:00Z', { category: '' }),
      entry('2026-07-30T15:00:00Z'),
    ]);
    fixture.detectChanges();

    expect(fixture.componentInstance.categoryOptions()).toEqual([
      { label: 'All Categories', value: '' },
      { label: 'Arr', value: 'Arr' },
      { label: 'QueueCleaner', value: 'QueueCleaner' },
      { label: 'Sonarr', value: 'Sonarr' },
    ]);
  });

  it('copies a single log to clipboard and shows success toast', async () => {
    const { fixture, toastSuccess } = setup();
    const writeTextSpy = vi.fn(() => Promise.resolve());
    stubClipboard(writeTextSpy);

    const log = LOGS[0];
    fixture.componentInstance.copyLog(log);
    await Promise.resolve();

    expect(writeTextSpy).toHaveBeenCalledWith(`[${log.timestamp}] [${log.level}] [${log.category}] ${log.message}`);
    expect(toastSuccess).toHaveBeenCalledWith('Log copied');
  });

  it('shows error toast when copying single log fails', async () => {
    const { fixture, toastError } = setup();
    stubClipboard(vi.fn(() => Promise.reject(new Error('copy failed'))));

    fixture.componentInstance.copyLog(LOGS[0]);
    await Promise.resolve();

    expect(toastError).toHaveBeenCalledWith('Failed to copy log');
  });

  it('copies all filtered logs to clipboard and shows success toast with count', async () => {
    const { fixture, toastSuccess } = setup();
    const writeTextSpy = vi.fn(() => Promise.resolve());
    stubClipboard(writeTextSpy);

    fixture.componentInstance.copyAllLogs();
    await Promise.resolve();

    expect(writeTextSpy).toHaveBeenCalled();
    expect(toastSuccess).toHaveBeenCalledWith('3 logs copied');
  });

  it('counts only the logs that were copied when a log arrives mid-copy', async () => {
    const { fixture, logsSignal, toastSuccess } = setup();
    let finishWrite!: () => void;
    stubClipboard(() => new Promise<void>((resolve) => {
      finishWrite = resolve;
    }));

    fixture.componentInstance.copyAllLogs();
    logsSignal.update((logs) => [...logs, { ...logs[0], message: 'late arrival' }]);
    finishWrite();
    await Promise.resolve();

    expect(toastSuccess).toHaveBeenCalledWith('3 logs copied');
  });

  it('shows error toast when copying all logs fails', async () => {
    const { fixture, toastError } = setup();
    stubClipboard(vi.fn(() => Promise.reject(new Error('copy failed'))));

    fixture.componentInstance.copyAllLogs();
    await Promise.resolve();

    expect(toastError).toHaveBeenCalledWith('Failed to copy logs');
  });

  it('groups copy, export and clear behind one actions menu with clear last and separated', () => {
    const { fixture } = setup();
    const root: HTMLElement = fixture.nativeElement;

    expect(root.querySelector('.export-menu')).toBeNull();

    fixture.componentInstance.showActionsMenu.set(true);
    fixture.detectChanges();

    const items = Array.from(root.querySelectorAll('.export-menu > *'));
    expect(items.map((el) => el.textContent!.trim())).toEqual([
      'Copy all',
      'Export as JSON',
      'Export as CSV',
      'Export as text',
      '',
      'Clear logs',
    ]);
    expect(items[4].tagName).toBe('HR');
    expect(items[5].classList).toContain('export-menu__item--danger');
  });

  it('opens the actions menu as a plain disclosure that closes on Escape', () => {
    const { fixture } = setup();
    const root: HTMLElement = fixture.nativeElement;
    const trigger = root.querySelector('.export-wrapper button') as HTMLButtonElement;

    trigger.click();
    fixture.detectChanges();

    expect(root.querySelector('.export-menu')).not.toBeNull();
    expect(root.querySelector('[role="menu"], [role="menuitem"]')).toBeNull();
    expect(trigger.getAttribute('aria-expanded')).toBe('true');

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    fixture.detectChanges();

    expect(root.querySelector('.export-menu')).toBeNull();
  });

  it('closes the actions menu on a click outside it but not inside it', () => {
    const { fixture } = setup();
    const root: HTMLElement = fixture.nativeElement;
    document.body.appendChild(root);
    fixture.componentInstance.showActionsMenu.set(true);
    fixture.detectChanges();

    (root.querySelector('.export-menu') as HTMLElement).click();
    fixture.detectChanges();
    expect(fixture.componentInstance.showActionsMenu()).toBe(true);

    document.body.click();
    fixture.detectChanges();
    expect(fixture.componentInstance.showActionsMenu()).toBe(false);
    root.remove();
  });

  it('closes the actions menu after copying all logs', () => {
    const { fixture } = setup();
    stubClipboard(vi.fn(() => Promise.resolve()));
    fixture.componentInstance.showActionsMenu.set(true);

    fixture.componentInstance.copyAllLogs();

    expect(fixture.componentInstance.showActionsMenu()).toBe(false);
  });

  it('counts the active select filters and toggles the filter group', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const group = (): HTMLElement => fixture.nativeElement.querySelector('.filter-group');

    expect(component.activeFilterCount()).toBe(0);
    expect(group().classList).not.toContain('filter-group--open');

    component.selectedLevel.set('Warning');
    component.selectedJobName.set('QueueCleaner');
    fixture.detectChanges();

    const toggle: HTMLButtonElement = fixture.nativeElement.querySelector('.filter-toggle button');
    expect(component.activeFilterCount()).toBe(2);
    expect(toggle.textContent).toContain('2');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');

    toggle.click();
    fixture.detectChanges();

    expect(group().classList).toContain('filter-group--open');
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
  });

  it('keeps the expanded row open when a new log streams in above it', () => {
    const { fixture, logsSignal } = setup();
    const component = fixture.componentInstance;
    const expandable = LOGS[1];

    component.toggleExpand(expandable);
    logsSignal.set([entry('2026-07-30T13:00:00Z', { message: 'Fresh' }), ...LOGS]);
    fixture.detectChanges();

    const expanded = fixture.nativeElement.querySelectorAll('.log-entry--expanded');
    expect(expanded).toHaveLength(1);
    expect(expanded[0].textContent).toContain('Connection refused');
  });

  it('marks streamed logs fresh but not the initial load or a bulk reload', () => {
    const { fixture, logsSignal } = setup();
    const component = fixture.componentInstance;

    expect(component.freshLogs().size).toBe(0);

    const streamed = entry('2026-07-30T13:00:00Z', { message: 'Fresh' });
    logsSignal.set([streamed, ...LOGS]);
    expect([...component.freshLogs()]).toEqual([streamed]);

    const bulk = Array.from({ length: 10 }, (_, n) => entry('2026-07-30T14:00:00Z', { message: `bulk ${n}` }));
    logsSignal.set(bulk);
    expect(component.freshLogs().size).toBe(0);
  });
  it('clears the logs, closes the actions menu and toasts', () => {
    const { fixture, clearLogs, toastInfo } = setup();
    fixture.componentInstance.showActionsMenu.set(true);
    fixture.detectChanges();

    const clear: HTMLButtonElement = fixture.nativeElement.querySelector('.export-menu__item--danger');
    clear.click();
    fixture.detectChanges();

    expect(clearLogs).toHaveBeenCalledOnce();
    expect(toastInfo).toHaveBeenCalledWith('Logs cleared');
    expect(fixture.nativeElement.querySelector('.export-menu')).toBeNull();
  });

  it.each([
    ['json', 'application/json', 'cleanuparr-logs.json', 'Connection refused'],
    ['csv', 'text/csv', 'cleanuparr-logs.csv', '"Timestamp","Level","Category","Message"'],
  ] as const)('exports the logs as %s and closes the actions menu', async (format, type, fileName, expected) => {
    const { fixture, toastSuccess } = setup();
    const blobs: Blob[] = [];
    const createObjectURL = vi.fn((blob: Blob) => {
      blobs.push(blob);
      return 'blob:logs';
    });
    const revokeObjectURL = vi.fn();
    vi.stubGlobal('URL', { createObjectURL, revokeObjectURL });
    let downloaded = '';
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      downloaded = this.download;
    });
    fixture.componentInstance.showActionsMenu.set(true);

    fixture.componentInstance.exportLogs(format);
    fixture.detectChanges();

    expect(blobs[0].type).toBe(type);
    expect(await blobs[0].text()).toContain(expected);
    expect(downloaded).toBe(fileName);
    expect(revokeObjectURL).toHaveBeenCalledWith('blob:logs');
    expect(toastSuccess).toHaveBeenCalledWith(`Logs exported as ${format.toUpperCase()}`);
    expect(fixture.componentInstance.showActionsMenu()).toBe(false);
  });

  it('keeps commas, quotes and line breaks inside their csv columns', async () => {
    const log = entry('2026-07-30T10:00:00Z', {
      level: 'Error',
      category: 'Sonarr, "Main"',
      message: 'line one\nline two, "quoted"',
      exception: 'trace, "detail"',
      jobName: 'QueueCleaner',
      instanceName: 'Sonarr, "Main"',
      downloadClientType: 'qBittorrent',
      downloadClientName: 'Seed, "box"',
      jobRunId: 'run-csv',
    });
    const { fixture } = setup([log]);
    const blobs: Blob[] = [];
    vi.stubGlobal('URL', {
      createObjectURL: vi.fn((blob: Blob) => {
        blobs.push(blob);
        return 'blob:logs';
      }),
      revokeObjectURL: vi.fn(),
    });
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);

    fixture.componentInstance.exportLogs('csv');
    fixture.detectChanges();

    const rows = parseCsv(await blobs[0].text());
    expect(rows).toHaveLength(2);
    expect(rows[0]).toEqual([
      'Timestamp',
      'Level',
      'Category',
      'Message',
      'Exception',
      'JobName',
      'InstanceName',
      'DownloadClientType',
      'DownloadClientName',
      'JobRunId',
    ]);
    expect(rows[1]).toEqual([
      String(log.timestamp),
      'Error',
      'Sonarr, "Main"',
      'line one\nline two, "quoted"',
      'trace, "detail"',
      'QueueCleaner',
      'Sonarr, "Main"',
      'qBittorrent',
      'Seed, "box"',
      'run-csv',
    ]);
  });

  it('prefixes a formula-like message with a quote so spreadsheets treat it as text', async () => {
    const formula = '=HYPERLINK("http://example.com","x")';
    const log = entry('2026-07-30T10:00:00Z', { message: formula });
    const { fixture } = setup([log]);
    const blobs: Blob[] = [];
    vi.stubGlobal('URL', {
      createObjectURL: vi.fn((blob: Blob) => {
        blobs.push(blob);
        return 'blob:logs';
      }),
      revokeObjectURL: vi.fn(),
    });
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);

    fixture.componentInstance.exportLogs('csv');
    fixture.detectChanges();

    const rows = parseCsv(await blobs[0].text());
    expect(rows[1][3]).toBe(`'${formula}`);
  });

  it('collapses an expanded log when it is toggled again', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;

    component.toggleExpand(LOGS[1]);
    fixture.detectChanges();
    expect(component.expandedLog()).toBe(LOGS[1]);

    component.toggleExpand(LOGS[1]);
    fixture.detectChanges();
    expect(component.expandedLog()).toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.log-entry--expanded')).toHaveLength(0);
  });

  it('toggles an expandable row with Enter and Space and leaves a plain row inert', () => {
    const { fixture } = setup(LOGS.concat(entry('2026-07-30T09:00:00Z', { message: 'Plain' })));
    const component = fixture.componentInstance;
    const rows: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.log-entry__row'));

    rows[0].dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();
    expect(component.expandedLog()).toBe(LOGS[1]);

    rows[0].dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }));
    fixture.detectChanges();
    expect(component.expandedLog()).toBeNull();

    const plain = rows[3];
    expect(plain.getAttribute('role')).toBeNull();
    expect(plain.getAttribute('tabindex')).toBeNull();
    plain.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    plain.dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }));
    plain.click();
    fixture.detectChanges();
    expect(component.expandedLog()).toBeNull();
  });

  it('prevents Space scrolling and repeated toggles on an expandable row', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const row = fixture.nativeElement.querySelector('.log-entry__row') as HTMLElement;
    const press = (key: string, repeat = false): KeyboardEvent => {
      const event = new KeyboardEvent('keydown', { key, repeat, bubbles: true, cancelable: true });
      row.dispatchEvent(event);
      fixture.detectChanges();
      return event;
    };

    const repeatEnter = press('Enter', true);
    expect(repeatEnter.defaultPrevented).toBe(false);
    expect(component.expandedLog()).toBeNull();

    const opened = press(' ');
    expect(opened.defaultPrevented).toBe(true);
    expect(component.expandedLog()).toBe(LOGS[1]);

    const held = press(' ', true);
    expect(held.defaultPrevented).toBe(true);
    expect(component.expandedLog()).toBe(LOGS[1]);

    press('Enter', true);
    expect(component.expandedLog()).toBe(LOGS[1]);

    press(' ');
    expect(component.expandedLog()).toBeNull();
  });

  it('control: leaves a row that cannot expand with the browser default', () => {
    const { fixture } = setup(LOGS.concat(entry('2026-07-30T09:00:00Z', { message: 'Plain' })));
    const component = fixture.componentInstance;
    const plain = fixture.nativeElement.querySelectorAll('.log-entry__row')[3] as HTMLElement;

    for (const key of [' ', 'Enter']) {
      const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
      plain.dispatchEvent(event);
      fixture.detectChanges();
      expect(event.defaultPrevented).toBe(false);
    }
    expect(component.expandedLog()).toBeNull();
  });

  it('control: keeps the copy button working and outside the row toggle', async () => {
    const { fixture, toastSuccess } = setup();
    const component = fixture.componentInstance;
    const writeText = vi.fn(() => Promise.resolve());
    stubClipboard(writeText);
    const row = fixture.nativeElement.querySelector('.log-entry__row') as HTMLElement;
    const button = row.querySelector('.log-entry__copy') as HTMLButtonElement;

    for (const key of [' ', 'Enter']) {
      const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
      button.dispatchEvent(event);
      fixture.detectChanges();
      expect(event.defaultPrevented).toBe(false);
    }
    expect(component.expandedLog()).toBeNull();

    button.click();
    await Promise.resolve();
    fixture.detectChanges();

    expect(writeText).toHaveBeenCalled();
    expect(toastSuccess).toHaveBeenCalledWith('Log copied');
    expect(component.expandedLog()).toBeNull();
  });

  it('updates the level, category and job filters from the selects', () => {
    const { fixture } = setup();
    const component = fixture.componentInstance;
    const choose = (selectIndex: number, label: string): void => {
      const trigger: HTMLElement = fixture.nativeElement.querySelectorAll('.select-trigger')[selectIndex];
      trigger.click();
      fixture.detectChanges();
      const option = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.select-option')).find(
        (el) => el.textContent!.trim() === label,
      )!;
      option.click();
      fixture.detectChanges();
    };

    choose(0, 'Error');
    choose(1, 'QueueCleaner');
    choose(2, 'Queue Cleaner');

    expect(component.selectedLevel()).toBe('Error');
    expect(component.selectedCategory()).toBe('QueueCleaner');
    expect(component.selectedJobName()).toBe('QueueCleaner');
  });

  it('shows the disconnected badge and connecting message when the hub is down', () => {
    const { fixture, logsSignal } = setup([], {}, false);
    logsSignal.set([]);
    fixture.detectChanges();

    const root: HTMLElement = fixture.nativeElement;
    expect(root.querySelector('.toolbar app-badge')!.textContent).toContain('Disconnected');
    expect(root.textContent).toContain('Connecting to the server...');
  });
});
