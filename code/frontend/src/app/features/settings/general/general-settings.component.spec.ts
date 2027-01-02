import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { Observable, of, throwError } from 'rxjs';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ConfirmService } from '@core/services/confirm.service';
import { SystemStatusService } from '@core/services/system-status.service';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { PASSWORD_PROMPT_CANCELLED_CODE } from '@core/interceptors/password-required.interceptor';
import { GeneralConfig } from '@shared/models/general-config.model';
import { CertificateValidationType, LogEventLevel } from '@shared/models/enums';
import { GeneralSettingsComponent } from './general-settings.component';

const CONFIG: GeneralConfig = {
  displaySupportBanner: false,
  dryRun: true,
  httpMaxRetries: 2,
  httpTimeout: 45,
  httpCertificateValidation: CertificateValidationType.DisabledForLocalAddresses,
  httpSendUserAgent: true,
  statusCheckEnabled: false,
  strikeInactivityWindowHours: 12,
  historyRetentionDays: 90,
  ignoredDownloads: ['ignored-hash'],
  connectivityCheckEnabled: false,
  connectivityCheckUrls: [],
  auth: {
    disableAuthForLocalAddresses: true,
    trustForwardedHeaders: true,
    trustedNetworks: ['10.0.0.0/8'],
  },
  log: {
    level: LogEventLevel.Debug,
    rollingSizeMB: 20,
    retainedFileCount: 7,
    timeLimitHours: 48,
    archiveEnabled: true,
    archiveRetainedCount: 4,
    archiveTimeLimitHours: 240,
  },
};

const SPARSE_CONFIG = {
  displaySupportBanner: true,
  dryRun: false,
  httpMaxRetries: 3,
  httpTimeout: 30,
  httpCertificateValidation: CertificateValidationType.Enabled,
  statusCheckEnabled: true,
  strikeInactivityWindowHours: 24,
  historyRetentionDays: 365,
} as GeneralConfig;

function createApi(config: GeneralConfig) {
  return {
    get: vi.fn(() => of(config)),
    update: vi.fn<(config: GeneralConfig) => Observable<undefined>>(() => of(undefined)),
    purgeStrikes: vi.fn(() => of({ deletedStrikes: 12, deletedItems: 3 })),
  };
}

interface Setup {
  fixture: ComponentFixture<GeneralSettingsComponent>;
  component: GeneralSettingsComponent;
  api: ReturnType<typeof createApi>;
  confirm: ConfirmService;
  toast: ToastService;
  hub: { requestRecentStrikes: ReturnType<typeof vi.fn> };
}

describe('GeneralSettingsComponent', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.inject(ToastService).clear();
    TestBed.inject(ConfirmService).state.set(null);
  });

  const systemStatus = { refresh: vi.fn() };

  function setup(config: GeneralConfig = CONFIG, api?: ReturnType<typeof createApi>): Setup {
    if (!api) {
      api = createApi(config);
    }
    const hub = { requestRecentStrikes: vi.fn() };

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: GeneralConfigApi, useValue: api },
        { provide: SystemStatusService, useValue: systemStatus },
        { provide: AppHubService, useValue: hub },
      ],
    });

    const fixture = TestBed.createComponent(GeneralSettingsComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      api,
      confirm: TestBed.inject(ConfirmService),
      toast: TestBed.inject(ToastService),
      hub,
    };
  }

  function saveButton(fixture: ComponentFixture<GeneralSettingsComponent>): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.form-actions button') as HTMLButtonElement;
  }

  function chipInput(fixture: ComponentFixture<GeneralSettingsComponent>, label: string): HTMLInputElement {
    const field = Array.from(fixture.nativeElement.querySelectorAll('app-chip-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return field.querySelector('input')!;
  }

  function type(fixture: ComponentFixture<GeneralSettingsComponent>, input: HTMLInputElement, value: string): void {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  it('keeps the save button disabled until an edit makes the form dirty', () => {
    const { fixture, component } = setup();

    expect(saveButton(fixture).disabled).toBe(true);

    component.genForm.httpTimeout().value.set(60);
    fixture.detectChanges();

    expect(component.dirty()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('flattens the nested auth and log config into the form and stays clean', () => {
    const { component } = setup();

    expect(component.genForm.dryRun().value()).toBe(true);
    expect(component.genForm.httpMaxRetries().value()).toBe(2);
    expect(component.genForm.httpTimeout().value()).toBe(45);
    expect(component.genForm.httpCertificateValidation().value()).toBe(
      CertificateValidationType.DisabledForLocalAddresses,
    );
    expect(component.genForm.ignoredDownloads().value()).toEqual(['ignored-hash']);
    expect(component.genForm.authDisableLocalAuth().value()).toBe(true);
    expect(component.genForm.authTrustedNetworks().value()).toEqual(['10.0.0.0/8']);
    expect(component.genForm.logLevel().value()).toBe(LogEventLevel.Debug);
    expect(component.genForm.logArchiveRetainedCount().value()).toBe(4);
    expect(component.dirty()).toBe(false);
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.hasErrors()).toBe(false);
  });

  it('applies the logging and auth defaults when the server omits those sections', () => {
    const { component } = setup(SPARSE_CONFIG);

    expect(component.genForm.logLevel().value()).toBe(LogEventLevel.Information);
    expect(component.genForm.logRollingSizeMB().value()).toBe(10);
    expect(component.genForm.logRetainedFileCount().value()).toBe(5);
    expect(component.genForm.logTimeLimitHours().value()).toBe(168);
    expect(component.genForm.logArchiveEnabled().value()).toBe(false);
    expect(component.genForm.logArchiveRetainedCount().value()).toBe(3);
    expect(component.genForm.logArchiveTimeLimitHours().value()).toBe(720);
    expect(component.genForm.authDisableLocalAuth().value()).toBe(false);
    expect(component.genForm.authTrustForwardedHeaders().value()).toBe(false);
    expect(component.genForm.authTrustedNetworks().value()).toEqual([]);
    expect(component.genForm.ignoredDownloads().value()).toEqual([]);
    expect(component.genForm.connectivityCheckEnabled().value()).toBe(false);
    expect(component.genForm.connectivityCheckUrls().value()).toEqual([]);
    expect(component.genForm.httpSendUserAgent().value()).toBe(false);
    expect(component.dirty()).toBe(false);
  });

  it('turns dirty after an edit, rebuilds the nested payload on save and goes clean again', () => {
    const { fixture, component, api } = setup();

    component.genForm.httpTimeout().value.set(60);
    component.genForm.logLevel().value.set(LogEventLevel.Warning);
    fixture.detectChanges();

    expect(component.dirty()).toBe(true);

    component.save();
    fixture.detectChanges();

    expect(systemStatus.refresh).toHaveBeenCalled();
    expect(api.update).toHaveBeenCalledWith({
      displaySupportBanner: false,
      dryRun: true,
      httpMaxRetries: 2,
      httpTimeout: 60,
      httpCertificateValidation: CertificateValidationType.DisabledForLocalAddresses,
      httpSendUserAgent: true,
      statusCheckEnabled: false,
      strikeInactivityWindowHours: 12,
      historyRetentionDays: 90,
      ignoredDownloads: ['ignored-hash'],
      connectivityCheckEnabled: false,
      connectivityCheckUrls: [],
      auth: {
        disableAuthForLocalAddresses: true,
        trustForwardedHeaders: true,
        trustedNetworks: ['10.0.0.0/8'],
      },
      log: {
        level: LogEventLevel.Warning,
        rollingSizeMB: 20,
        retainedFileCount: 7,
        timeLimitHours: 48,
        archiveEnabled: true,
        archiveRetainedCount: 4,
        archiveTimeLimitHours: 240,
      },
    });
    expect(component.dirty()).toBe(false);
    expect(component.saved()).toBe(true);
    expect(component.saving()).toBe(false);
  });

  it('substitutes the defaults for every numeric field left empty', () => {
    const { fixture, component, api } = setup();

    component.genForm.httpMaxRetries().value.set(null);
    component.genForm.httpTimeout().value.set(null);
    component.genForm.strikeInactivityWindowHours().value.set(null);
    component.genForm.historyRetentionDays().value.set(null);
    component.genForm.logRollingSizeMB().value.set(null);
    component.genForm.logRetainedFileCount().value.set(null);
    component.genForm.logTimeLimitHours().value.set(null);
    component.genForm.logArchiveRetainedCount().value.set(null);
    component.genForm.logArchiveTimeLimitHours().value.set(null);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(true);

    component.save();

    expect(api.update).toHaveBeenCalledWith(
      expect.objectContaining({
        httpMaxRetries: 3,
        httpTimeout: 30,
        strikeInactivityWindowHours: 24,
        historyRetentionDays: 365,
        log: expect.objectContaining({
          rollingSizeMB: 10,
          retainedFileCount: 5,
          timeLimitHours: 168,
          archiveRetainedCount: 3,
          archiveTimeLimitHours: 720,
        }),
      }),
    );
  });

  it('enforces the numeric bounds on the http and retention fields', () => {
    const { fixture, component } = setup();

    component.genForm.httpMaxRetries().value.set(6);
    component.genForm.httpTimeout().value.set(4);
    component.genForm.strikeInactivityWindowHours().value.set(200);
    component.genForm.historyRetentionDays().value.set(0);
    fixture.detectChanges();

    expect(component.genForm.httpMaxRetries().errors()[0]?.message).toBe('Maximum value is 5');
    expect(component.genForm.httpTimeout().errors()[0]?.message).toBe('Minimum value is 5');
    expect(component.genForm.strikeInactivityWindowHours().errors()[0]?.message).toBe(
      'Maximum value is 168 hours (7 days)',
    );
    expect(component.genForm.historyRetentionDays().errors()[0]?.message).toBe('Minimum value is 1');
    expect(component.hasErrors()).toBe(true);

    component.genForm.httpMaxRetries().value.set(5);
    component.genForm.httpTimeout().value.set(5);
    component.genForm.strikeInactivityWindowHours().value.set(168);
    component.genForm.historyRetentionDays().value.set(1);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
  });

  it('reveals the connectivity urls once the check is on and demands at least one', () => {
    const { fixture, component } = setup();

    expect(fixture.nativeElement.textContent).not.toContain('Connectivity Check URLs');

    component.genForm.connectivityCheckEnabled().value.set(true);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Connectivity Check URLs');
    expect(component.genForm.connectivityCheckUrls().errors()[0]?.message).toBe(
      'Add at least one URL when the connectivity check is enabled',
    );
    expect(component.hasErrors()).toBe(true);

    component.genForm.connectivityCheckUrls().value.set(['https://github.com']);
    fixture.detectChanges();

    expect(component.genForm.connectivityCheckUrls().errors()).toEqual([]);
    expect(component.hasErrors()).toBe(false);
  });

  it('rejects a zeroed archive retention on both fields while archiving is enabled', () => {
    const { fixture, component } = setup();

    component.genForm.logArchiveRetainedCount().value.set(0);
    component.genForm.logArchiveTimeLimitHours().value.set(0);
    fixture.detectChanges();

    const message = 'Retained count and time limit cannot both be 0 when archiving is enabled';
    expect(component.genForm.logArchiveRetainedCount().errors()[0]?.message).toBe(message);
    expect(component.genForm.logArchiveTimeLimitHours().errors()[0]?.message).toBe(message);
    expect(component.hasErrors()).toBe(true);

    component.genForm.logArchiveEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.genForm.logArchiveRetainedCount().errors()).toEqual([]);
    expect(component.genForm.logArchiveTimeLimitHours().errors()).toEqual([]);
    expect(component.hasErrors()).toBe(false);
  });

  it('shows the trusted networks while a setting that reads them is on', () => {
    const { fixture, component } = setup();

    expect(fixture.nativeElement.textContent).toContain('Additional Trusted Networks');
    expect(fixture.nativeElement.textContent).toContain('Trust Forwarded Headers');

    component.genForm.authDisableLocalAuth().value.set(false);
    component.genForm.authTrustForwardedHeaders().value.set(false);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).not.toContain('Additional Trusted Networks');
    expect(fixture.nativeElement.textContent).toContain('Trust Forwarded Headers');

    component.genForm.authTrustForwardedHeaders().value.set(true);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Additional Trusted Networks');
  });

  it('purges strikes only after the confirmation is accepted', async () => {
    const { component, api, confirm, toast } = setup();

    const cancelled = component.confirmPurgeStrikes();
    expect(confirm.state()?.title).toBe('Purge All Strikes');
    expect(confirm.state()?.destructive).toBe(true);
    confirm.cancel();
    await cancelled;

    expect(api.purgeStrikes).not.toHaveBeenCalled();

    const accepted = component.confirmPurgeStrikes();
    confirm.accept();
    await accepted;

    expect(api.purgeStrikes).toHaveBeenCalledTimes(1);
    expect(toast.toasts().at(-1)?.message).toBe('Purged 12 strikes');
    expect(component.purgingStrikes()).toBe(false);
  });

  it('rounds a fractional HTTP timeout on blur and saves the whole number', () => {
    const { fixture, component, api } = setup();
    const wrapper = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('app-number-input')).find(
      (el) => el.textContent!.includes('Timeout'),
    )!;
    const input = wrapper.querySelector('.number-field') as HTMLInputElement;

    input.value = '24.5';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(input.value).toBe('25');
    expect(component.genForm.httpTimeout().value()).toBe(25);
    expect(component.hasErrors()).toBe(false);

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(expect.objectContaining({ httpTimeout: 25 }));
  });

  it('asks the hub for recent strikes after purging them', async () => {
    const { fixture, confirm, hub } = setup();

    (fixture.nativeElement.querySelector('.purge-section button') as HTMLButtonElement).click();
    confirm.accept();
    await Promise.resolve();
    await Promise.resolve();
    fixture.detectChanges();

    expect(hub.requestRecentStrikes).toHaveBeenCalledExactlyOnceWith();
  });

  it('asks the hub for no recent strikes when the purge fails (control)', async () => {
    const api = createApi(CONFIG);
    api.purgeStrikes.mockReturnValue(throwError(() => new ApiError('purge failed')));
    const { fixture, confirm, hub } = setup(CONFIG, api);

    (fixture.nativeElement.querySelector('.purge-section button') as HTMLButtonElement).click();
    confirm.accept();
    await Promise.resolve();
    await Promise.resolve();
    fixture.detectChanges();

    expect(hub.requestRecentStrikes).not.toHaveBeenCalled();
  });

  it('reports a failed save without clearing the pending changes', () => {
    const { fixture, component, api, toast } = setup();

    api.update.mockReturnValue(throwError(() => ({ message: 'Invalid configuration' })));
    component.genForm.dryRun().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(toast.toasts().at(-1)?.message).toBe('Invalid configuration');
    expect(component.saving()).toBe(false);
    expect(component.saved()).toBe(false);
    expect(component.dirty()).toBe(true);
  });

  it('stays dirty without a toast when the password prompt is cancelled', () => {
    const { fixture, component, api, toast } = setup();
    const cancelled = new ApiError('Password prompt cancelled');
    cancelled.statusCode = 403;
    cancelled.code = PASSWORD_PROMPT_CANCELLED_CODE;
    api.update.mockReturnValue(throwError(() => cancelled));
    component.genForm.dryRun().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(toast.toasts()).toEqual([]);
    expect(component.saving()).toBe(false);
    expect(component.saved()).toBe(false);
    expect(component.dirty()).toBe(true);
  });

  it('shows the load error and recovers on retry', () => {
    const api = {
      get: vi.fn()
        .mockReturnValueOnce(throwError(() => new Error('offline')))
        .mockReturnValue(of(CONFIG)),
      update: vi.fn(() => of(undefined)),
      purgeStrikes: vi.fn(() => of({ deletedStrikes: 12, deletedItems: 3 })),
    };
    const { fixture, component, toast } = setup(CONFIG, api);

    expect(component.loadError()).toBe(true);
    expect(toast.toasts().at(-1)?.message).toBe('Failed to load general settings: offline');
    expect(fixture.nativeElement.textContent).toContain('Could not connect');

    component.retry();
    fixture.detectChanges();

    expect(component.loadError()).toBe(false);
    expect(component.genForm.dryRun().value()).toBe(true);
    expect(api.get).toHaveBeenCalledTimes(2);
  });

  it('explains what dry run does and flags live removal once it is off', () => {
    const { fixture, component } = setup();
    const note = (): HTMLElement => fixture.nativeElement.querySelector('.safety-state');

    expect(note().textContent).toContain('Dry run is on');
    expect(note().classList).not.toContain('safety-state--live');

    component.genForm.dryRun().value.set(false);
    fixture.detectChanges();

    expect(note().textContent).toContain('removes downloads for real');
    expect(note().classList).toContain('safety-state--live');
  });

  it('marks an unsaved dry run change as pending', () => {
    const { fixture, component } = setup();
    const note = (): HTMLElement => fixture.nativeElement.querySelector('.safety-state');

    expect(note().textContent).not.toContain('Takes effect when you save');

    component.genForm.dryRun().value.set(false);
    fixture.detectChanges();

    expect(note().textContent).toContain('Takes effect when you save');
  });

  it('uses the loaded dry run value as the pending baseline', () => {
    const { fixture, component } = setup(SPARSE_CONFIG);
    const note = (): HTMLElement => fixture.nativeElement.querySelector('.safety-state');

    component.genForm.dryRun().value.set(true);
    fixture.detectChanges();

    expect(note().textContent).toContain('Takes effect when you save');

    component.save();
    fixture.detectChanges();

    expect(note().textContent).not.toContain('Takes effect when you save');
  });

  it('treats waiting chip text as a pending change until the text is removed', () => {
    const { fixture, component } = setup();
    const input = chipInput(fixture, 'Ignored Downloads');

    expect(component.hasPendingChanges()).toBe(false);

    type(fixture, input, 'pending-hash');
    expect(component.hasPendingChanges()).toBe(true);

    type(fixture, input, '');
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('keeps both safety sentences in one text element with a space between them while a change is pending', () => {
    const { fixture, component } = setup();

    component.genForm.dryRun().value.set(false);
    fixture.detectChanges();

    const note = fixture.nativeElement.querySelector('.safety-state') as HTMLElement;
    const textElements = Array.from(note.children).filter(
      (child) => child.tagName !== 'NG-ICON',
    ) as HTMLElement[];

    expect(textElements).toHaveLength(1);
    expect(textElements[0].textContent).toContain(
      'Dry run is off. Cleanuparr removes downloads for real when a rule matches. Takes effect when you save.',
    );
  });

  const ARCHIVE_FIELDS = [
    {
      field: 'logArchiveRetainedCount',
      sentKey: 'archiveRetainedCount',
      invalid: 101,
      saved: 4,
      message: 'Maximum value is 100',
    },
    {
      field: 'logArchiveTimeLimitHours',
      sentKey: 'archiveTimeLimitHours',
      invalid: 1441,
      saved: 240,
      message: 'Maximum value is 1440 hours (60 days)',
    },
  ] as const;

  it.each(ARCHIVE_FIELDS)('keeps archive $field invalid while archive is on', ({ field, invalid, message }) => {
    const { fixture, component } = setup();

    component.genForm[field]().value.set(invalid);
    fixture.detectChanges();

    expect(component.genForm[field]().errors()[0]?.message).toBe(message);
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it.each(ARCHIVE_FIELDS)('saves the last saved archive $field when archive is off', ({ field, sentKey, invalid, saved }) => {
    const { fixture, component, api } = setup();

    component.genForm[field]().value.set(invalid);
    component.genForm.logArchiveEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.update.mock.calls[0][0];
    expect(sent.log?.[sentKey]).toBe(saved);
    expect(component.genForm[field]().value()).toBe(saved);
    expect(component.dirty()).toBe(false);
  });

  it('saves a valid edited archive field while archive is off', () => {
    const { fixture, component, api } = setup();

    component.genForm.logArchiveRetainedCount().value.set(7);
    component.genForm.logArchiveTimeLimitHours().value.set(99);
    component.genForm.logArchiveEnabled().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(
      expect.objectContaining({
        log: expect.objectContaining({ archiveRetainedCount: 7, archiveTimeLimitHours: 99 }),
      }),
    );
    expect(component.dirty()).toBe(false);
  });

  it('keeps the connectivity urls invalid while the check is on', () => {
    const { fixture, component } = setup();

    component.genForm.connectivityCheckEnabled().value.set(true);
    fixture.detectChanges();

    expect(component.genForm.connectivityCheckUrls().errors()[0]?.message).toBe(
      'Add at least one URL when the connectivity check is enabled',
    );
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves cleared connectivity urls when the check is off', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      connectivityCheckEnabled: false,
      connectivityCheckUrls: ['https://example.com/health'],
    });

    component.genForm.connectivityCheckEnabled().value.set(true);
    component.genForm.connectivityCheckUrls().value.set([]);
    fixture.detectChanges();
    component.genForm.connectivityCheckEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(
      expect.objectContaining({ connectivityCheckEnabled: false, connectivityCheckUrls: [] }),
    );
    expect(component.genForm.connectivityCheckUrls().value()).toEqual([]);
    expect(component.dirty()).toBe(false);
  });

  it('keeps other edits after a failed save that restored hidden archive fields', () => {
    const { fixture, component, api } = setup();
    api.update.mockReturnValue(throwError(() => ({ message: 'Invalid configuration' })));

    component.genForm.logArchiveRetainedCount().value.set(101);
    component.genForm.logArchiveEnabled().value.set(false);
    component.genForm.httpTimeout().value.set(60);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(component.genForm.logArchiveRetainedCount().value()).toBe(4);
    expect(component.genForm.httpTimeout().value()).toBe(60);
    expect(component.dirty()).toBe(true);
  });

  it('sends the current value when the saved hidden archive value is invalid too', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      log: { ...CONFIG.log!, archiveEnabled: false, archiveRetainedCount: 101 },
    });

    component.genForm.logArchiveRetainedCount().value.set(102);
    component.genForm.httpTimeout().value.set(60);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.update.mock.calls[0][0];
    expect(sent.log?.archiveRetainedCount).toBe(102);
    expect(component.genForm.logArchiveRetainedCount().value()).toBe(102);
  });
});
