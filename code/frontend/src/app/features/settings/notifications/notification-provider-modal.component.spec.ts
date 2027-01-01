import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { Observable, of, throwError } from 'rxjs';
import { NotificationApi } from '@core/api/notification.api';
import { ToastService } from '@core/services/toast.service';
import { AppriseCliStatus, NotificationProviderDto } from '@shared/models/notification-provider.model';
import {
  NotificationProviderType,
  AppriseMode,
  NtfyAuthenticationType,
  NtfyPriority,
  PushoverPriority,
  WebhookMethod,
  EmailEncryption,
} from '@shared/models/enums';
import { NOTIFICATION_PROVIDER_DESCRIPTORS } from '@shared/utils/notification-provider.descriptors';
import { NotificationProviderModalComponent } from './notification-provider-modal.component';

const DEFAULT_EVENTS = {
  onFailedImportStrike: false,
  onStalledStrike: false,
  onSlowStrike: false,
  onQueueItemDeleted: false,
  onDownloadCleaned: false,
  onDownloadStopped: false,
  onCategoryChanged: false,
  onSearchTriggered: false,
  onSearchItemGrabbed: false,
  onForceImported: false,
  onErroredStrike: false,
  onSeekerCycleCompleted: false,
  onOrphanedFileMoved: false,
  onOrphanedFilePurged: false,
  onArrUnreachable: false,
  onDownloadClientUnreachable: false,
  onUpdateAvailable: false,
  onAppUpdated: false,
};

const NTFY_PROVIDER: NotificationProviderDto = {
  id: 'ntfy-1',
  name: 'My ntfy',
  type: NotificationProviderType.Ntfy,
  isEnabled: false,
  includeImages: true,
  events: {
    onFailedImportStrike: false,
    onStalledStrike: true,
    onSlowStrike: false,
    onQueueItemDeleted: true,
    onDownloadCleaned: false,
    onDownloadStopped: false,
    onCategoryChanged: true,
    onSearchTriggered: false,
    onSearchItemGrabbed: true,
    onForceImported: false,
    onErroredStrike: false,
    onSeekerCycleCompleted: false,
    onOrphanedFileMoved: false,
    onOrphanedFilePurged: false,
    onArrUnreachable: false,
    onDownloadClientUnreachable: false,
    onUpdateAvailable: false,
    onAppUpdated: false,
  },
  configuration: {
    serverUrl: 'https://ntfy.example.com',
    topics: ['alpha', 'beta'],
    authenticationType: NtfyAuthenticationType.BasicAuth,
    username: 'user',
    password: 'secret',
    priority: NtfyPriority.High,
    tags: ['warning'],
  },
};

const DISCORD_PROVIDER: NotificationProviderDto = {
  id: 'discord-1',
  name: 'My discord',
  type: NotificationProviderType.Discord,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    webhookUrl: 'https://discord.com/api/webhooks/abc',
    username: 'Cleanuparr',
  },
};

const GOTIFY_PROVIDER: NotificationProviderDto = {
  id: 'gotify-1',
  name: 'My gotify',
  type: NotificationProviderType.Gotify,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    serverUrl: 'https://gotify.example.com',
    applicationToken: 'token',
    priority: 8,
  },
};

const WEBHOOK_PROVIDER: NotificationProviderDto = {
  id: 'webhook-1',
  name: 'My webhook',
  type: NotificationProviderType.Webhook,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    url: 'https://example.com/hook',
    method: WebhookMethod.Put,
    headers: ['X-Api-Key: ********'],
  },
};

const EMAIL_PROVIDER: NotificationProviderDto = {
  id: 'email-1',
  name: 'My email',
  type: NotificationProviderType.Email,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    host: 'smtp.example.com',
    port: 465,
    encryption: EmailEncryption.Always,
    username: 'user',
    password: '********',
    from: 'Cleanuparr <from@example.com>',
    to: ['a@example.com', 'b@example.com'],
  },
};

const NOTIFIARR_PROVIDER: NotificationProviderDto = {
  id: 'notifiarr-1',
  name: 'My notifiarr',
  type: NotificationProviderType.Notifiarr,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    apiKey: 'key123',
    channelId: '123456789012345678',
  },
};

const TELEGRAM_PROVIDER: NotificationProviderDto = {
  id: 'telegram-1',
  name: 'My telegram',
  type: NotificationProviderType.Telegram,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    botToken: 'bot-token',
    chatId: '-100123',
    topicId: '42',
    sendSilently: true,
  },
};

const APPRISE_PROVIDER: NotificationProviderDto = {
  id: 'apprise-1',
  name: 'My apprise',
  type: NotificationProviderType.Apprise,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    mode: AppriseMode.Api,
    url: 'http://apprise.example.com',
    key: 'config-key',
    tags: 'tag1,tag2',
    serviceUrls: 'discord://id/token\nslack://token',
  },
};

const PUSHOVER_PROVIDER: NotificationProviderDto = {
  id: 'pushover-1',
  name: 'My pushover',
  type: NotificationProviderType.Pushover,
  isEnabled: true,
  includeImages: true,
  events: DEFAULT_EVENTS,
  configuration: {
    apiToken: 'api-token',
    userKey: 'user-key',
    devices: ['phone1'],
    priority: PushoverPriority.High,
    retry: 60,
    expire: 7200,
    sound: 'siren',
    customSound: '',
    tags: ['urgent'],
  },
};

const TEST_MESSAGES: Record<string, string> = {
  discord: 'Discord test sent',
  telegram: 'Telegram test sent',
  gotify: 'Gotify test sent',
  webhook: 'Webhook test sent',
  email: 'Email test sent',
};

function createApi(cliStatus: Observable<AppriseCliStatus> = of({ available: true, version: '1.9.0' })) {
  const created: NotificationProviderDto = DISCORD_PROVIDER;
  return {
    getAppriseCliStatus: vi.fn(() => cliStatus),
    create: vi.fn(() => of(created)),
    update: vi.fn(() => of(created)),
    test: vi.fn((descriptor) => of({ message: TEST_MESSAGES[descriptor.urlSegment] ?? '' })),
  };
}

function createToast() {
  return { success: vi.fn(), error: vi.fn() };
}

interface SetupOptions {
  initialType?: NotificationProviderType;
  editingProvider?: NotificationProviderDto;
  appriseCliStatus?: Observable<AppriseCliStatus>;
}

interface Setup {
  fixture: ComponentFixture<NotificationProviderModalComponent>;
  component: NotificationProviderModalComponent;
  api: ReturnType<typeof createApi>;
  toast: ReturnType<typeof createToast>;
  onSaved: ReturnType<typeof vi.fn>;
}

const ALL_LABEL_SELECTORS = '.input-label, .select-label, .chip-label, .number-label, .toggle__label';

describe('NotificationProviderModalComponent', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  function setup(options: SetupOptions = {}): Setup {
    const api = createApi(options.appriseCliStatus);
    const toast = createToast();

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: NotificationApi, useValue: api },
        { provide: ToastService, useValue: toast },
      ],
    });

    const fixture = TestBed.createComponent(NotificationProviderModalComponent);
    fixture.componentRef.setInput('editingProvider', options.editingProvider ?? null);
    fixture.componentRef.setInput('initialType', options.initialType ?? NotificationProviderType.Discord);
    fixture.componentRef.setInput('visible', true);
    fixture.detectChanges();

    const onSaved = vi.fn();
    fixture.componentInstance.saved.subscribe(onSaved);

    return { fixture, component: fixture.componentInstance, api, toast, onSaved };
  }

  function providerFieldLabels(fixture: ComponentFixture<NotificationProviderModalComponent>): string[] {
    return Array.from(fixture.nativeElement.querySelectorAll(ALL_LABEL_SELECTORS))
      .filter((label) => !(label as HTMLElement).closest('.event-flags'))
      .map((label) => (label as HTMLElement).textContent!.trim())
      .filter((label) => label !== 'Enabled' && label !== 'Name' && label !== 'Include Images');
  }

  function errorMessages(fixture: ComponentFixture<NotificationProviderModalComponent>): string[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.input-error, .chip-error, .number-error')).map(
      (error) => (error as HTMLElement).textContent!.trim(),
    );
  }

  function modalTitle(fixture: ComponentFixture<NotificationProviderModalComponent>): string {
    return (fixture.nativeElement.querySelector('.modal__title') as HTMLElement).textContent!.trim();
  }

  function footerButtons(fixture: ComponentFixture<NotificationProviderModalComponent>): HTMLButtonElement[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.modal__footer button'));
  }

  it('starts a new provider from the defaults and titles the modal for the initial type', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Ntfy });

    expect(modalTitle(fixture)).toBe('Add Ntfy Provider');
    expect(component.modalType()).toBe(NotificationProviderType.Ntfy);
    expect(component.modalModel()).toMatchObject({
      name: '',
      enabled: true,
      appriseMode: AppriseMode.Api,
      ntfyServerUrl: 'https://ntfy.sh',
      ntfyTopics: [],
      ntfyAuthType: NtfyAuthenticationType.None,
      ntfyPriority: NtfyPriority.Default,
      gotifyPriority: '5',
      webhookMethod: WebhookMethod.Post,
      webhookHeaders: [],
      emailHost: '',
      emailPort: 587,
      emailEncryption: EmailEncryption.Preferred,
      emailUsername: '',
      emailPassword: '',
      emailFrom: '',
      emailTo: [],
      pushoverPriority: PushoverPriority.Normal,
      pushoverRetry: 30,
      pushoverExpire: 3600,
      ...DEFAULT_EVENTS,
    });
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.modalForm().invalid()).toBe(true);
  });

  it('hydrates the model from an existing provider without reporting pending changes', () => {
    const { fixture, component } = setup({ editingProvider: NTFY_PROVIDER });

    expect(modalTitle(fixture)).toBe('Edit Ntfy Provider');
    expect(component.modalType()).toBe(NotificationProviderType.Ntfy);
    expect(component.modalModel()).toMatchObject({
      name: 'My ntfy',
      enabled: false,
      ntfyServerUrl: 'https://ntfy.example.com',
      ntfyTopics: ['alpha', 'beta'],
      ntfyAuthType: NtfyAuthenticationType.BasicAuth,
      ntfyUsername: 'user',
      ntfyPassword: 'secret',
      ntfyAccessToken: '',
      ntfyPriority: NtfyPriority.High,
      ntfyTags: ['warning'],
      onFailedImportStrike: false,
      onStalledStrike: true,
      onCategoryChanged: true,
      onSearchItemGrabbed: true,
      onForceImported: false,
    });
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('hydrates the model from an existing notifiarr provider without reporting pending changes', () => {
    const { fixture, component } = setup({ editingProvider: NOTIFIARR_PROVIDER });

    expect(modalTitle(fixture)).toBe('Edit Notifiarr Provider');
    expect(component.modalType()).toBe(NotificationProviderType.Notifiarr);
    expect(component.modalModel()).toMatchObject({
      name: 'My notifiarr',
      enabled: true,
      apiKey: 'key123',
      channelId: '123456789012345678',
    });
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('hydrates the model from an existing telegram provider without reporting pending changes', () => {
    const { fixture, component } = setup({ editingProvider: TELEGRAM_PROVIDER });

    expect(modalTitle(fixture)).toBe('Edit Telegram Provider');
    expect(component.modalType()).toBe(NotificationProviderType.Telegram);
    expect(component.modalModel()).toMatchObject({
      name: 'My telegram',
      enabled: true,
      botToken: 'bot-token',
      chatId: '-100123',
      topicId: '42',
      sendSilently: true,
    });
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('hydrates the model from an existing apprise provider without reporting pending changes', () => {
    const { fixture, component } = setup({ editingProvider: APPRISE_PROVIDER });

    expect(modalTitle(fixture)).toBe('Edit Apprise Provider');
    expect(component.modalType()).toBe(NotificationProviderType.Apprise);
    expect(component.modalModel()).toMatchObject({
      name: 'My apprise',
      enabled: true,
      appriseMode: AppriseMode.Api,
      appriseUrl: 'http://apprise.example.com',
      appriseKey: 'config-key',
      appriseTags: 'tag1,tag2',
      appriseServiceUrls: ['discord://id/token', 'slack://token'],
    });
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('hydrates the model from an existing pushover provider without reporting pending changes', () => {
    const { fixture, component } = setup({ editingProvider: PUSHOVER_PROVIDER });

    expect(modalTitle(fixture)).toBe('Edit Pushover Provider');
    expect(component.modalType()).toBe(NotificationProviderType.Pushover);
    expect(component.modalModel()).toMatchObject({
      name: 'My pushover',
      enabled: true,
      pushoverApiToken: 'api-token',
      pushoverUserKey: 'user-key',
      pushoverDevices: ['phone1'],
      pushoverPriority: PushoverPriority.High,
      pushoverRetry: 60,
      pushoverExpire: 7200,
      pushoverSound: 'siren',
      pushoverCustomSound: '',
      pushoverTags: ['urgent'],
    });
    expect(component.hasPendingChanges()).toBe(false);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('shows the required error when an array-valued field is empty', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Ntfy });

    component.modalModel.update((m) => ({ ...m, name: 'Provider' }));
    fixture.detectChanges();

    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(errorMessages(fixture)).toContain('At least one topic is required');
  });

  const FIELD_SETS: { type: NotificationProviderType; labels: string[] }[] = [
    { type: NotificationProviderType.Discord, labels: ['Webhook URL', 'Username', 'Avatar URL'] },
    { type: NotificationProviderType.Telegram, labels: ['Bot Token', 'Chat ID', 'Topic ID', 'Send Silently'] },
    { type: NotificationProviderType.Notifiarr, labels: ['API Key', 'Channel ID'] },
    { type: NotificationProviderType.Apprise, labels: ['Mode', 'Server URL', 'Configuration Key', 'Tags'] },
    {
      type: NotificationProviderType.Ntfy,
      labels: ['Server URL', 'Topics', 'Authentication', 'Priority', 'Tags'],
    },
    {
      type: NotificationProviderType.Pushover,
      labels: ['API Token', 'User Key', 'Devices', 'Priority', 'Sound', 'Tags'],
    },
    {
      type: NotificationProviderType.Gotify,
      labels: ['Server URL', 'Application Token', 'Priority'],
    },
    { type: NotificationProviderType.Webhook, labels: ['URL', 'Method', 'Headers'] },
    { type: NotificationProviderType.Email, labels: ['Host', 'Port', 'Encryption', 'Username', 'Password', 'From', 'To'] },
  ];

  it.each(FIELD_SETS)('renders only the $type field set', ({ type, labels }) => {
    const { fixture } = setup({ initialType: type });

    expect(providerFieldLabels(fixture)).toEqual(labels);
  });

  const REQUIRED_FIELDS: {
    type: NotificationProviderType;
    errors: string[];
    fill: (component: NotificationProviderModalComponent) => void;
  }[] = [
    {
      type: NotificationProviderType.Discord,
      errors: ['Webhook URL is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, webhookUrl: 'https://discord.com/hook' })),
    },
    {
      type: NotificationProviderType.Telegram,
      errors: ['Bot token is required', 'Chat ID is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, botToken: 'token', chatId: '-100' })),
    },
    {
      type: NotificationProviderType.Notifiarr,
      errors: ['API key is required', 'Channel ID is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, apiKey: 'key', channelId: '123' })),
    },
    {
      type: NotificationProviderType.Apprise,
      errors: ['Server URL is required', 'Config key is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, appriseUrl: 'http://apprise', appriseKey: 'key' })),
    },
    {
      type: NotificationProviderType.Ntfy,
      errors: ['At least one topic is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, ntfyTopics: ['topic'] })),
    },
    {
      type: NotificationProviderType.Pushover,
      errors: ['API token is required', 'User key is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, pushoverApiToken: 'token', pushoverUserKey: 'key' })),
    },
    {
      type: NotificationProviderType.Gotify,
      errors: ['Server URL is required', 'Application token is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, gotifyServerUrl: 'http://gotify', gotifyApplicationToken: 'token' })),
    },
    {
      type: NotificationProviderType.Webhook,
      errors: ['URL is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, webhookTargetUrl: 'https://example.com/hook' })),
    },
    {
      type: NotificationProviderType.Email,
      errors: ['Host is required', 'From is required', 'At least one recipient is required'],
      fill: (c) => c.modalModel.update((m) => ({ ...m, emailHost: 'smtp.example.com', emailFrom: 'from@example.com', emailTo: ['a@example.com'] })),
    },
  ];

  it.each(REQUIRED_FIELDS)('enforces the required $type fields before saving', ({ type, errors, fill }) => {
    const { fixture, component, api } = setup({ initialType: type });

    component.modalModel.update((m) => ({ ...m, name: 'Provider' }));
    fixture.detectChanges();

    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(errors);
    expect(component.modalForm().invalid()).toBe(true);
    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);

    component.saveProvider();
    expect(Object.values(api).some((method) => method.mock.calls.length > 0)).toBe(false);

    fill(component);
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual([]);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('swaps the active validators when the provider type changes', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Discord });

    component.modalModel.update((m) => ({ ...m, name: 'Provider', webhookUrl: 'https://discord.com/hook' }));
    fixture.detectChanges();
    expect(component.modalForm().invalid()).toBe(false);

    component.modalType.set(NotificationProviderType.Gotify);
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(component.modalForm().invalid()).toBe(true);
    expect(component.modalForm.webhookUrl().errors()).toEqual([]);
    expect(errorMessages(fixture)).toEqual(['Server URL is required', 'Application token is required']);
  });

  it('switches the Apprise field set and validators between API and CLI mode', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Apprise });

    component.modalModel.update((m) => ({
      ...m,
      name: 'Provider',
      appriseUrl: 'http://apprise',
      appriseKey: 'key',
    }));
    fixture.detectChanges();
    expect(component.modalForm().invalid()).toBe(false);

    component.modalModel.update((m) => ({ ...m, appriseMode: AppriseMode.Cli }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(providerFieldLabels(fixture)).toEqual(['Mode', 'Service URLs', 'Tags']);
    expect(errorMessages(fixture)).toEqual(['At least one service URL is required']);

    component.modalModel.update((m) => ({ ...m, appriseServiceUrls: ['discord://id/token'] }));
    fixture.detectChanges();

    expect(component.modalForm().invalid()).toBe(false);
  });

  it('reports the detected Apprise CLI version once CLI mode is selected', () => {
    const { fixture, component, api } = setup({ initialType: NotificationProviderType.Apprise });

    expect(api.getAppriseCliStatus).not.toHaveBeenCalled();

    component.modalModel.update((m) => ({ ...m, appriseMode: AppriseMode.Cli }));
    fixture.detectChanges();

    expect(api.getAppriseCliStatus).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('Apprise CLI detected: 1.9.0');
  });

  it('warns when the Apprise CLI is missing on the server', () => {
    const { fixture, component } = setup({
      initialType: NotificationProviderType.Apprise,
      appriseCliStatus: of({ available: false }),
    });

    component.modalModel.update((m) => ({ ...m, appriseMode: AppriseMode.Cli }));
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Apprise CLI not found');
  });

  it('treats a failed Apprise CLI probe as unavailable and checks only once per session', () => {
    const { fixture, component, api } = setup({
      initialType: NotificationProviderType.Apprise,
      appriseCliStatus: throwError(() => new Error('offline')),
    });

    component.modalModel.update((m) => ({ ...m, appriseMode: AppriseMode.Cli }));
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Apprise CLI not found');

    component.modalModel.update((m) => ({ ...m, appriseMode: AppriseMode.Api }));
    fixture.detectChanges();
    component.modalModel.update((m) => ({ ...m, appriseMode: AppriseMode.Cli }));
    fixture.detectChanges();

    expect(api.getAppriseCliStatus).toHaveBeenCalledTimes(1);
  });

  it('requires the ntfy credentials that match the selected authentication type', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Ntfy });

    component.modalModel.update((m) => ({ ...m, name: 'Provider', ntfyTopics: ['topic'] }));
    fixture.detectChanges();
    expect(component.modalForm().invalid()).toBe(false);

    component.modalModel.update((m) => ({ ...m, ntfyAuthType: NtfyAuthenticationType.BasicAuth }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(providerFieldLabels(fixture)).toContain('Username');
    expect(providerFieldLabels(fixture)).toContain('Password');
    expect(errorMessages(fixture)).toEqual(['Username is required', 'Password is required']);

    component.modalModel.update((m) => ({ ...m, ntfyAuthType: NtfyAuthenticationType.AccessToken }));
    fixture.detectChanges();

    expect(providerFieldLabels(fixture)).toContain('Access Token');
    expect(providerFieldLabels(fixture)).not.toContain('Username');
    expect(errorMessages(fixture)).toEqual(['Access token is required']);

    component.modalModel.update((m) => ({ ...m, ntfyAccessToken: 'tk_123' }));
    fixture.detectChanges();

    expect(component.modalForm().invalid()).toBe(false);
  });

  it('bounds the Pushover retry and expire fields only for emergency priority', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Pushover });

    component.modalModel.update((m) => ({
      ...m,
      name: 'Provider',
      pushoverApiToken: 'token',
      pushoverUserKey: 'key',
      pushoverRetry: 5,
      pushoverExpire: 99999,
    }));
    fixture.detectChanges();

    expect(component.modalForm().invalid()).toBe(false);
    expect(providerFieldLabels(fixture)).not.toContain('Retry (seconds)');

    component.modalModel.update((m) => ({ ...m, pushoverPriority: PushoverPriority.Emergency }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(providerFieldLabels(fixture)).toContain('Retry (seconds)');
    expect(errorMessages(fixture)).toEqual(['Minimum 30 seconds', 'Maximum 10800 seconds']);

    component.modalModel.update((m) => ({ ...m, pushoverRetry: 60, pushoverExpire: 0 }));
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['Minimum 1 second']);

    component.modalModel.update((m) => ({ ...m, pushoverExpire: 3600 }));
    fixture.detectChanges();

    expect(component.modalForm().invalid()).toBe(false);
  });

  it('parses the Gotify priority into a number and falls back to 5 when it is not numeric', () => {
    const { fixture, component, api } = setup({ editingProvider: GOTIFY_PROVIDER });

    expect(component.modalModel().gotifyPriority).toBe('8');

    component.saveProvider();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Gotify], 'gotify-1', {
      name: 'My gotify',
      serverUrl: 'https://gotify.example.com',
      applicationToken: 'token',
      priority: 8,
      isEnabled: true,
      ...DEFAULT_EVENTS,
    });

    component.modalModel.update((m) => ({ ...m, gotifyPriority: 'not-a-number' }));
    fixture.detectChanges();
    component.saveProvider();

    expect(api.update).toHaveBeenLastCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Gotify], 'gotify-1', expect.objectContaining({ priority: 5 }));
  });

  it('hydrates a Webhook provider and sends its method and headers unchanged', () => {
    const { fixture, component, api } = setup({ editingProvider: WEBHOOK_PROVIDER });

    expect(component.modalModel()).toMatchObject({
      webhookTargetUrl: 'https://example.com/hook',
      webhookMethod: WebhookMethod.Put,
      webhookHeaders: ['X-Api-Key: ********'],
    });
    expect(component.hasPendingChanges()).toBe(false);

    component.saveProvider();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Webhook], 'webhook-1', {
      name: 'My webhook',
      url: 'https://example.com/hook',
      method: WebhookMethod.Put,
      headers: ['X-Api-Key: ********'],
      includeImages: true,
      isEnabled: true,
      ...DEFAULT_EVENTS,
    });
  });

  it('rejects Webhook headers that are not in Name: Value format', () => {
    const { fixture, component } = setup({ editingProvider: WEBHOOK_PROVIDER });

    component.modalModel.update((m) => ({ ...m, webhookHeaders: ['no-separator'] }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['Each header must use the format Name: Value']);
    expect(component.modalForm().invalid()).toBe(true);

    component.modalModel.update((m) => ({ ...m, webhookHeaders: [': value'] }));
    fixture.detectChanges();
    expect(component.modalForm().invalid()).toBe(true);

    component.modalModel.update((m) => ({ ...m, webhookHeaders: ['X-Token: abc', 'Authorization: Bearer x:y'] }));
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual([]);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('hydrates an Email provider and sends its settings unchanged', () => {
    const { fixture, component, api } = setup({ editingProvider: EMAIL_PROVIDER });

    expect(component.modalModel()).toMatchObject({
      emailHost: 'smtp.example.com',
      emailPort: 465,
      emailEncryption: EmailEncryption.Always,
      emailUsername: 'user',
      emailPassword: '********',
      emailFrom: 'Cleanuparr <from@example.com>',
      emailTo: ['a@example.com', 'b@example.com'],
    });
    expect(component.hasPendingChanges()).toBe(false);

    component.saveProvider();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Email], 'email-1', {
      name: 'My email',
      host: 'smtp.example.com',
      port: 465,
      encryption: EmailEncryption.Always,
      username: 'user',
      password: '********',
      from: 'Cleanuparr <from@example.com>',
      to: ['a@example.com', 'b@example.com'],
      includeImages: true,
      isEnabled: true,
      ...DEFAULT_EVENTS,
    });
  });

  it('falls back to Email defaults when the stored configuration omits fields', () => {
    const { component } = setup({ editingProvider: { ...EMAIL_PROVIDER, configuration: {} } });

    expect(component.modalModel()).toMatchObject({
      emailHost: '',
      emailPort: 587,
      emailEncryption: EmailEncryption.Preferred,
      emailUsername: '',
      emailPassword: '',
      emailFrom: '',
      emailTo: [],
    });
  });

  it('rejects an Email port outside 1-65535', () => {
    const { fixture, component } = setup({ editingProvider: EMAIL_PROVIDER });

    component.modalModel.update((m) => ({ ...m, emailPort: 0 }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual(['Minimum port is 1']);
    expect(component.modalForm().invalid()).toBe(true);

    component.modalModel.update((m) => ({ ...m, emailPort: 65536 }));
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual(['Maximum port is 65535']);
    expect(component.modalForm().invalid()).toBe(true);

    component.modalModel.update((m) => ({ ...m, emailPort: 25 }));
    fixture.detectChanges();
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('rejects invalid Email From and To addresses', () => {
    const { fixture, component } = setup({ editingProvider: EMAIL_PROVIDER });

    component.modalModel.update((m) => ({ ...m, emailFrom: 'not-an-address' }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual(['Enter a valid email address']);
    expect(component.modalForm().invalid()).toBe(true);

    component.modalModel.update((m) => ({ ...m, emailFrom: 'from@example.com', emailTo: ['a@example.com', 'nope'] }));
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual(['Each recipient must be a valid email address']);
    expect(component.modalForm().invalid()).toBe(true);

    component.modalModel.update((m) => ({ ...m, emailTo: ['a@example.com'] }));
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual([]);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('shows the Include Images toggle only for providers that send images', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Apprise });

    const labels = (): string[] => Array.from(fixture.nativeElement.querySelectorAll(ALL_LABEL_SELECTORS))
      .map((label) => (label as HTMLElement).textContent!.trim());
    expect(labels()).toContain('Include Images');

    component.modalType.set(NotificationProviderType.Gotify);
    fixture.detectChanges();
    expect(labels()).not.toContain('Include Images');
  });

  it('hydrates includeImages false and sends it on save', () => {
    const { fixture, component, api } = setup({ editingProvider: { ...DISCORD_PROVIDER, includeImages: false } });

    expect(component.modalModel().includeImages).toBe(false);
    expect(component.hasPendingChanges()).toBe(false);

    component.saveProvider();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(
      NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Discord],
      'discord-1',
      expect.objectContaining({ includeImages: false }),
    );
  });

  it('shows the sample payload only for Webhook', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Webhook });

    const code = fixture.nativeElement.querySelector('.sample-payload__code') as HTMLElement;
    expect(JSON.parse(code.textContent!)).toHaveProperty('eventType');

    component.modalType.set(NotificationProviderType.Discord);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.sample-payload__code')).toBeNull();
  });

  it('sends a test notification with the current values and toasts the server message', () => {
    const { fixture, component, api, toast } = setup({ editingProvider: DISCORD_PROVIDER });

    (fixture.nativeElement.querySelector('.modal__footer button') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(api.test).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Discord], {
      webhookUrl: 'https://discord.com/api/webhooks/abc',
      username: 'Cleanuparr',
      avatarUrl: undefined,
      includeImages: true,
      providerId: 'discord-1',
    });
    expect(toast.success).toHaveBeenCalledWith('Discord test sent');
    expect(component.testing()).toBe(false);
  });

  it('falls back to a generic message and reports a failed test notification', () => {
    const { fixture, component, api, toast } = setup({ initialType: NotificationProviderType.Ntfy });

    component.modalModel.update((m) => ({ ...m, name: 'Provider', ntfyTopics: ['topic'] }));
    fixture.detectChanges();

    component.testNotification();
    fixture.detectChanges();

    expect(api.test).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Ntfy], {
      serverUrl: 'https://ntfy.sh',
      topics: ['topic'],
      authenticationType: NtfyAuthenticationType.None,
      username: undefined,
      password: undefined,
      accessToken: undefined,
      priority: NtfyPriority.Default,
      tags: undefined,
      providerId: undefined,
    });
    expect(toast.success).toHaveBeenCalledWith('Test sent');

    api.test.mockReturnValue(throwError(() => new Error('offline')));
    component.testNotification();
    fixture.detectChanges();

    expect(toast.error).toHaveBeenCalledWith('offline');
    expect(component.testing()).toBe(false);
  });

  it('creates a Discord provider, closes the modal and emits saved', () => {
    const { fixture, component, api, toast, onSaved } = setup({ initialType: NotificationProviderType.Discord });

    component.modalModel.update((m) => ({
      ...m,
      name: 'Alerts',
      webhookUrl: 'https://discord.com/hook',
      avatarUrl: 'https://example.com/a.png',
      onCategoryChanged: true,
      onForceImported: true,
    }));
    fixture.detectChanges();

    (footerButtons(fixture)[1]).click();
    fixture.detectChanges();

    expect(api.create).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Discord], {
      name: 'Alerts',
      webhookUrl: 'https://discord.com/hook',
      username: undefined,
      avatarUrl: 'https://example.com/a.png',
      includeImages: true,
      isEnabled: true,
      ...DEFAULT_EVENTS,
      onCategoryChanged: true,
      onForceImported: true,
    });
    expect(api.update).not.toHaveBeenCalled();
    expect(toast.success).toHaveBeenCalledWith('Provider added');
    expect(component.visible()).toBe(false);
    expect(component.saving()).toBe(false);
    expect(onSaved).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['Orphaned File Moved', 'onOrphanedFileMoved'],
    ['Orphaned File Purged', 'onOrphanedFilePurged'],
    ['Arr Unreachable', 'onArrUnreachable'],
    ['Download Client Unreachable', 'onDownloadClientUnreachable'],
    ['Update Available', 'onUpdateAvailable'],
    ['App Updated', 'onAppUpdated'],
  ] as const)('renders the %s toggle and sends its value on save', (label, flag) => {
    const { fixture, component, api } = setup({ initialType: NotificationProviderType.Discord });

    const toggle = fixture.nativeElement.querySelector(
      `.event-flags button[aria-label="${label}"]`,
    ) as HTMLButtonElement;
    expect(toggle).not.toBeNull();
    expect(toggle.getAttribute('aria-checked')).toBe('false');

    toggle.click();
    fixture.detectChanges();
    expect(component.modalModel()[flag]).toBe(true);

    component.modalModel.update((m) => ({ ...m, name: 'Alerts', webhookUrl: 'https://discord.com/hook' }));
    component.saveProvider();
    fixture.detectChanges();

    expect(api.create).toHaveBeenCalledWith(
      NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Discord],
      expect.objectContaining({ [flag]: true }),
    );
  });

  it('renders the Seeker Cycle Completed toggle and sends its value on save', () => {
    const { fixture, component, api } = setup({ initialType: NotificationProviderType.Discord });

    const toggle = fixture.nativeElement.querySelector(
      '.event-flags button[aria-label="Seeker Cycle Completed"]',
    ) as HTMLButtonElement;
    expect(toggle).not.toBeNull();
    expect(toggle.getAttribute('aria-checked')).toBe('false');

    toggle.click();
    fixture.detectChanges();
    expect(toggle.getAttribute('aria-checked')).toBe('true');
    expect(component.modalModel().onSeekerCycleCompleted).toBe(true);

    component.modalModel.update((m) => ({ ...m, name: 'Alerts', webhookUrl: 'https://discord.com/hook' }));
    component.saveProvider();
    fixture.detectChanges();

    expect(api.create).toHaveBeenCalledWith(
      NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Discord],
      expect.objectContaining({ onSeekerCycleCompleted: true }),
    );
  });

  it('updates an existing ntfy provider with the loaded configuration', () => {
    const { fixture, component, api, toast, onSaved } = setup({ editingProvider: NTFY_PROVIDER });

    component.modalModel.update((m) => ({ ...m, ntfyTopics: ['alpha'] }));
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    component.saveProvider();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Ntfy], 'ntfy-1', {
      name: 'My ntfy',
      serverUrl: 'https://ntfy.example.com',
      topics: ['alpha'],
      authenticationType: NtfyAuthenticationType.BasicAuth,
      username: 'user',
      password: 'secret',
      accessToken: undefined,
      priority: NtfyPriority.High,
      tags: ['warning'],
      isEnabled: false,
      ...NTFY_PROVIDER.events,
    });
    expect(toast.success).toHaveBeenCalledWith('Provider updated');
    expect(onSaved).toHaveBeenCalledTimes(1);
  });

  it('maps the Pushover custom sound and drops retry and expire outside emergency priority', () => {
    const { fixture, component, api } = setup({ initialType: NotificationProviderType.Pushover });

    component.modalModel.update((m) => ({
      ...m,
      name: 'Phone',
      pushoverApiToken: 'token',
      pushoverUserKey: 'key',
      pushoverDevices: ['myphone'],
      pushoverSound: '__custom__',
      pushoverCustomSound: 'siren-long',
      pushoverTags: ['tag1'],
    }));
    fixture.detectChanges();

    component.saveProvider();

    expect(api.create).toHaveBeenCalledWith(NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Pushover], {
      name: 'Phone',
      apiToken: 'token',
      userKey: 'key',
      devices: ['myphone'],
      priority: PushoverPriority.Normal,
      sound: 'siren-long',
      retry: undefined,
      expire: undefined,
      tags: ['tag1'],
      isEnabled: true,
      ...DEFAULT_EVENTS,
    });

    component.modalModel.update((m) => ({
      ...m,
      pushoverPriority: PushoverPriority.Emergency,
      pushoverSound: 'siren',
    }));
    fixture.detectChanges();
    component.saveProvider();

    expect(api.create).toHaveBeenLastCalledWith(
      NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Pushover],
      expect.objectContaining({ sound: 'siren', retry: 30, expire: 3600 }),
    );
  });

  it('keeps the modal open and toasts when the save request fails', () => {
    const { fixture, component, api, toast, onSaved } = setup({ initialType: NotificationProviderType.Notifiarr });

    component.modalModel.update((m) => ({ ...m, name: 'Provider', apiKey: 'key', channelId: '123' }));
    fixture.detectChanges();

    api.create.mockReturnValue(throwError(() => new Error('boom')));
    component.saveProvider();
    fixture.detectChanges();

    expect(toast.error).toHaveBeenCalledWith('boom');
    expect(toast.success).not.toHaveBeenCalled();
    expect(component.visible()).toBe(true);
    expect(component.saving()).toBe(false);
    expect(onSaved).not.toHaveBeenCalled();
  });

  it.each(FIELD_SETS.map(({ type }) => type))('opens %s without error messages and with Save and Test disabled', (type) => {
    const { fixture } = setup({ initialType: type });

    expect(errorMessages(fixture)).toEqual([]);
    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);
  });

  it('opens an existing provider with a missing required value without errors and refuses Save', () => {
    const { fixture } = setup({
      editingProvider: { ...TELEGRAM_PROVIDER, configuration: {} },
    });

    expect(errorMessages(fixture)).toEqual([]);
    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);
  });

  function inputFor(fixture: ComponentFixture<NotificationProviderModalComponent>, label: string): HTMLInputElement {
    const field = Array.from(fixture.nativeElement.querySelectorAll('app-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return field.querySelector('input')!;
  }

  function chipInputFor(fixture: ComponentFixture<NotificationProviderModalComponent>, label: string): HTMLInputElement {
    const field = Array.from(fixture.nativeElement.querySelectorAll('app-chip-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return field.querySelector('input')!;
  }

  it('shows the Discord Webhook URL error only after focus and blur', () => {
    const { fixture } = setup({ initialType: NotificationProviderType.Discord });
    const input = inputFor(fixture, 'Webhook URL');

    expect(errorMessages(fixture)).toEqual([]);
    input.focus();
    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['Webhook URL is required']);
  });

  it('shows the Telegram Chat ID error only after focus and blur', () => {
    const { fixture } = setup({ initialType: NotificationProviderType.Telegram });
    const input = inputFor(fixture, 'Chat ID');

    expect(errorMessages(fixture)).toEqual([]);
    input.focus();
    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['Chat ID is required']);
  });

  it('shows the ntfy Topics error only after the chip input is blurred', () => {
    const { fixture } = setup({ initialType: NotificationProviderType.Ntfy });
    const chipField = Array.from(fixture.nativeElement.querySelectorAll('app-chip-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Topics'))!;
    const input = chipField.querySelector('input')!;

    expect(errorMessages(fixture)).toEqual([]);
    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['At least one topic is required']);
  });

  it('shows the ntfy Topics error when the last topic is removed from an existing provider', () => {
    const singleTopicNtfy: NotificationProviderDto = {
      ...NTFY_PROVIDER,
      configuration: {
        ...(NTFY_PROVIDER.configuration as Record<string, unknown>),
        topics: ['only'],
      },
    };
    const { fixture, component } = setup({ editingProvider: singleTopicNtfy });
    const chipField = Array.from(fixture.nativeElement.querySelectorAll('app-chip-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Topics'))!;

    expect(errorMessages(fixture)).toEqual([]);

    (chipField.querySelector('.chip__remove') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(component.modalModel().ntfyTopics).toEqual([]);
    expect(errorMessages(fixture)).toEqual(['At least one topic is required']);
    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);
  });

  it('shows the Notifiarr Channel ID required error only after focus and blur', () => {
    const { fixture } = setup({ initialType: NotificationProviderType.Notifiarr });
    const input = inputFor(fixture, 'Channel ID');

    expect(errorMessages(fixture)).toEqual([]);
    input.focus();
    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['Channel ID is required']);
  });

  it.each(['channel1', 'abc123', '12.34', '-123', '18446744073709551616'])(
    'rejects the Notifiarr Channel ID %s',
    (channelId) => {
      const { fixture, component } = setup({ initialType: NotificationProviderType.Notifiarr });

      component.modalModel.update((m) => ({ ...m, name: 'Provider', apiKey: 'key', channelId }));
      fixture.detectChanges();
      component.modalForm().markAsTouched();
      fixture.detectChanges();

      expect(errorMessages(fixture)).toEqual(['Channel ID must be a valid numeric ID']);
      expect(component.modalForm().invalid()).toBe(true);
      expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);
    },
  );

  it.each(['0', '123', ' 123 ', '18446744073709551615'])(
    'accepts the Notifiarr Channel ID %s',
    (channelId) => {
      const { fixture, component } = setup({ initialType: NotificationProviderType.Notifiarr });

      component.modalModel.update((m) => ({ ...m, name: 'Provider', apiKey: 'key', channelId }));
      fixture.detectChanges();
      component.modalForm().markAsTouched();
      fixture.detectChanges();

      expect(errorMessages(fixture)).toEqual([]);
      expect(component.modalForm().invalid()).toBe(false);
      expect(footerButtons(fixture).some((button) => button.disabled)).toBe(false);
    },
  );

  it('ignores the Channel ID value for providers other than Notifiarr', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Discord });

    component.modalModel.update((m) => ({
      ...m,
      name: 'Provider',
      webhookUrl: 'https://discord.com/api/webhooks/1/a',
      channelId: 'not-a-number',
    }));
    fixture.detectChanges();
    component.modalForm().markAsTouched();
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual([]);
    expect(component.modalForm().invalid()).toBe(false);
  });

  it('shows the Email Port error after the number input gets an invalid value and is blurred', () => {
    const { fixture } = setup({ initialType: NotificationProviderType.Email });
    const numberField = Array.from(fixture.nativeElement.querySelectorAll('app-number-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Port'))!;
    const input = numberField.querySelector('input')!;

    expect(errorMessages(fixture)).toEqual([]);
    input.value = '0';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual([]);

    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual(['Minimum port is 1']);
  });

  it('starts clean when the modal opens a second time', () => {
    const { fixture, component } = setup({ initialType: NotificationProviderType.Telegram });
    const input = inputFor(fixture, 'Bot Token');

    input.focus();
    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();
    expect(errorMessages(fixture)).toEqual(['Bot token is required']);

    component.visible.set(false);
    fixture.detectChanges();
    component.visible.set(true);
    fixture.detectChanges();

    expect(errorMessages(fixture)).toEqual([]);
  });

  it('tracks pending changes only while the modal is open', () => {
    const { fixture, component } = setup({ editingProvider: DISCORD_PROVIDER });

    expect(component.hasPendingChanges()).toBe(false);

    component.modalModel.update((m) => ({ ...m, username: 'Renamed' }));
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    component.visible.set(false);
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);
  });

  it.each([
    { type: NotificationProviderType.Ntfy, label: 'Topics', provider: NTFY_PROVIDER },
    { type: NotificationProviderType.Pushover, label: 'Devices', provider: PUSHOVER_PROVIDER },
  ])('disables Save and Test while the $type $label chip input holds waiting text', ({ label, provider }) => {
    const { fixture, component, api } = setup({ editingProvider: provider });
    const input = chipInputFor(fixture, label);

    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(false);

    input.value = 'pending';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);

    footerButtons(fixture).forEach((button) => button.click());
    component.testNotification();
    component.saveProvider();
    fixture.detectChanges();

    expect(api.test).not.toHaveBeenCalled();
    expect(api.update).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  });

  it('enables Save and Test again after Enter adds the waiting text and saves it', () => {
    const { fixture, component, api } = setup({ editingProvider: NTFY_PROVIDER });
    const input = chipInputFor(fixture, 'Topics');

    input.value = 'gamma';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(true);

    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(component.modalModel().ntfyTopics).toEqual(['alpha', 'beta', 'gamma']);
    expect(footerButtons(fixture).every((button) => button.disabled)).toBe(false);

    footerButtons(fixture)[1].click();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(
      NOTIFICATION_PROVIDER_DESCRIPTORS[NotificationProviderType.Ntfy],
      'ntfy-1',
      expect.objectContaining({ topics: ['alpha', 'beta', 'gamma'] }),
    );
  });

  it('treats waiting chip text as a pending change until the text is removed', () => {
    const { fixture, component } = setup({ editingProvider: NTFY_PROVIDER });
    const input = chipInputFor(fixture, 'Topics');

    expect(component.hasPendingChanges()).toBe(false);

    input.value = 'gamma';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    input.value = '';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('clears waiting chip text after the modal is closed and reopened', () => {
    const { fixture, component } = setup({ editingProvider: NTFY_PROVIDER });
    const input = chipInputFor(fixture, 'Topics');

    input.value = 'gamma';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(input.value).toBe('gamma');

    component.visible.set(false);
    fixture.detectChanges();
    component.visible.set(true);
    fixture.detectChanges();

    expect(chipInputFor(fixture, 'Topics').value).toBe('');
    expect(component.hasPendingChanges()).toBe(false);
  });
});
