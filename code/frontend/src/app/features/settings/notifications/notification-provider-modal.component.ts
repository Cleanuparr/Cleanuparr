import { Component, ChangeDetectionStrategy, inject, signal, computed, input, model, output, effect, untracked, viewChildren } from '@angular/core';
import { form, validate, FormField } from '@angular/forms/signals';
import {
  ButtonComponent, InputComponent, ToggleComponent, SelectComponent,
  ModalComponent, ChipInputComponent, NumberInputComponent, BadgeComponent,
  type SelectOption,
} from '@ui';
import { NotificationApi } from '@core/api/notification.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ToastService } from '@core/services/toast.service';
import { NotificationProviderDto, AppriseCliStatus } from '@shared/models/notification-provider.model';
import {
  NotificationProviderType,
  AppriseMode,
  NtfyAuthenticationType,
  NtfyPriority,
  PushoverPriority,
  WebhookMethod,
  EmailEncryption,
} from '@shared/models/enums';
import { NOTIFICATION_PROVIDER_DESCRIPTORS, NotificationProviderFormModel } from '@shared/utils/notification-provider.descriptors';

interface ProviderConfiguration {
  webhookUrl?: string;
  username?: string;
  avatarUrl?: string;
  botToken?: string;
  chatId?: string;
  topicId?: string;
  sendSilently?: boolean;
  apiKey?: string;
  channelId?: string;
  mode?: AppriseMode;
  url?: string;
  key?: string;
  tags?: string | string[];
  serviceUrls?: string;
  serverUrl?: string;
  topics?: string[];
  authenticationType?: NtfyAuthenticationType;
  password?: string;
  accessToken?: string;
  priority?: number | NtfyPriority | PushoverPriority;
  apiToken?: string;
  userKey?: string;
  devices?: string[];
  sound?: string;
  customSound?: string;
  retry?: number;
  expire?: number;
  applicationToken?: string;
  method?: WebhookMethod;
  headers?: string[];
  host?: string;
  port?: number;
  encryption?: EmailEncryption;
  from?: string;
  to?: string[];
}

function createDefaultModalModel(): NotificationProviderFormModel {
  return {
    name: '',
    enabled: true,
    includeImages: true,
    webhookUrl: '', username: '', avatarUrl: '',
    botToken: '', chatId: '', topicId: '', sendSilently: false,
    apiKey: '', channelId: '',
    appriseMode: AppriseMode.Api, appriseUrl: '', appriseKey: '', appriseTags: '', appriseServiceUrls: [],
    ntfyServerUrl: 'https://ntfy.sh', ntfyTopics: [], ntfyAuthType: NtfyAuthenticationType.None,
    ntfyUsername: '', ntfyPassword: '', ntfyAccessToken: '', ntfyPriority: NtfyPriority.Default, ntfyTags: [],
    gotifyServerUrl: '', gotifyApplicationToken: '', gotifyPriority: '5',
    webhookTargetUrl: '', webhookMethod: WebhookMethod.Post, webhookHeaders: [],
    emailHost: '', emailPort: 587, emailEncryption: EmailEncryption.Preferred, emailUsername: '', emailPassword: '', emailFrom: '', emailTo: [],
    pushoverApiToken: '', pushoverUserKey: '', pushoverDevices: [], pushoverPriority: PushoverPriority.Normal,
    pushoverRetry: 30, pushoverExpire: 3600, pushoverSound: '', pushoverCustomSound: '', pushoverTags: [],
    onFailedImportStrike: false, onStalledStrike: false, onSlowStrike: false, onQueueItemDeleted: false,
    onDownloadCleaned: false, onDownloadStopped: false, onCategoryChanged: false, onSearchTriggered: false, onSearchItemGrabbed: false, onForceImported: false,
    onErroredStrike: false,
    onSeekerCycleCompleted: false,
    onOrphanedFileMoved: false,
    onOrphanedFilePurged: false,
    onArrUnreachable: false,
    onDownloadClientUnreachable: false,
    onUpdateAvailable: false,
    onAppUpdated: false,
  };
}

const APPRISE_MODE_OPTIONS: SelectOption[] = [
  { label: 'API', value: AppriseMode.Api },
  { label: 'CLI', value: AppriseMode.Cli },
];

const NTFY_AUTH_OPTIONS: SelectOption[] = [
  { label: 'None', value: NtfyAuthenticationType.None },
  { label: 'Basic Auth', value: NtfyAuthenticationType.BasicAuth },
  { label: 'Access Token', value: NtfyAuthenticationType.AccessToken },
];

const NTFY_PRIORITY_OPTIONS: SelectOption[] = [
  { label: 'Min', value: NtfyPriority.Min },
  { label: 'Low', value: NtfyPriority.Low },
  { label: 'Default', value: NtfyPriority.Default },
  { label: 'High', value: NtfyPriority.High },
  { label: 'Max', value: NtfyPriority.Max },
];

const GOTIFY_PRIORITY_OPTIONS: SelectOption[] = [
  { label: '0', value: '0' },
  { label: '1', value: '1' },
  { label: '2', value: '2' },
  { label: '3', value: '3' },
  { label: '4', value: '4' },
  { label: '5 (Default)', value: '5' },
  { label: '6', value: '6' },
  { label: '7', value: '7' },
  { label: '8', value: '8' },
  { label: '9', value: '9' },
  { label: '10', value: '10' },
];

const WEBHOOK_METHOD_OPTIONS: SelectOption[] = [
  { label: 'POST', value: WebhookMethod.Post },
  { label: 'PUT', value: WebhookMethod.Put },
];

const EMAIL_ENCRYPTION_OPTIONS: SelectOption[] = [
  { label: 'Preferred', value: EmailEncryption.Preferred },
  { label: 'Always', value: EmailEncryption.Always },
  { label: 'Never', value: EmailEncryption.Never },
];

// Accepts "addr" or "Name <addr>".
const EMAIL_ADDRESS_PATTERN = /^(?:[^@\s<>]+@[^@\s<>]+|[^<>]*<[^@\s<>]+@[^@\s<>]+>)$/;

const WEBHOOK_HEADER_PATTERN = /^[!#$%&'*+.^_`|~0-9A-Za-z-]+\s*:/;

const ULONG_MAX = 18446744073709551615n;

// Mirrors ulong.TryParse in NotifiarrConfig.Validate: digits with surrounding whitespace.
function isValidNotifiarrChannelId(value: string): boolean {
  const trimmed = value.trim();
  return /^\d+$/.test(trimmed) && BigInt(trimmed) <= ULONG_MAX;
}

const WEBHOOK_SAMPLE_PAYLOAD = JSON.stringify({
  eventType: 'queueItemDeleted',
  title: 'Deleting item from queue with reason: Stalled',
  description: 'Some.Show.S01E02.1080p.WEB-DL',
  severity: 'important',
  data: {
    reason: 'Stalled',
    removedFromClient: 'True',
    hash: 'c9e15763f722f23e98a29decdfae341b98d53056',
    instanceType: 'Sonarr',
    url: 'http://localhost:8989',
  },
  image: null,
  timestamp: '2026-10-28T12:00:00+00:00',
}, null, 2);

const PUSHOVER_PRIORITY_OPTIONS: SelectOption[] = [
  { label: 'Lowest', value: PushoverPriority.Lowest },
  { label: 'Low', value: PushoverPriority.Low },
  { label: 'Normal', value: PushoverPriority.Normal },
  { label: 'High', value: PushoverPriority.High },
  { label: 'Emergency', value: PushoverPriority.Emergency },
];

const PUSHOVER_SOUND_OPTIONS: SelectOption[] = [
  { label: '(Use default)', value: '' },
  { label: 'Pushover (Default)', value: 'pushover' },
  { label: 'Bike', value: 'bike' },
  { label: 'Bugle', value: 'bugle' },
  { label: 'Cash Register', value: 'cashregister' },
  { label: 'Classical', value: 'classical' },
  { label: 'Cosmic', value: 'cosmic' },
  { label: 'Falling', value: 'falling' },
  { label: 'Gamelan', value: 'gamelan' },
  { label: 'Incoming', value: 'incoming' },
  { label: 'Intermission', value: 'intermission' },
  { label: 'Magic', value: 'magic' },
  { label: 'Mechanical', value: 'mechanical' },
  { label: 'Piano Bar', value: 'pianobar' },
  { label: 'Siren', value: 'siren' },
  { label: 'Space Alarm', value: 'spacealarm' },
  { label: 'Tugboat', value: 'tugboat' },
  { label: 'Alien (Long)', value: 'alien' },
  { label: 'Climb (Long)', value: 'climb' },
  { label: 'Persistent (Long)', value: 'persistent' },
  { label: 'Echo (Long)', value: 'echo' },
  { label: 'Up Down (Long)', value: 'updown' },
  { label: 'Vibrate Only', value: 'vibrate' },
  { label: 'Silent', value: 'none' },
  { label: 'Custom...', value: '__custom__' },
];

@Component({
  selector: 'app-notification-provider-modal',
  standalone: true,
  imports: [
    ButtonComponent, InputComponent, ToggleComponent, SelectComponent,
    ModalComponent, ChipInputComponent, NumberInputComponent, FormField, BadgeComponent,
  ],
  templateUrl: './notification-provider-modal.component.html',
  styleUrl: './notification-provider-modal.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NotificationProviderModalComponent {
  private readonly api = inject(NotificationApi);
  private readonly toast = inject(ToastService);

  readonly editingProvider = input<NotificationProviderDto | null>(null);
  readonly initialType = input<NotificationProviderType>(NotificationProviderType.Discord);
  readonly visible = model(false);
  readonly saved = output<void>();

  readonly modalType = signal<NotificationProviderType>(NotificationProviderType.Discord);
  readonly testing = signal(false);
  readonly saving = signal(false);

  readonly checkingAppriseCli = signal(false);
  readonly appriseCliStatus = signal<AppriseCliStatus | null>(null);
  private appriseCliChecked = false;

  readonly modalModel = signal<NotificationProviderFormModel>(createDefaultModalModel());
  readonly supportsImages = computed(() => NOTIFICATION_PROVIDER_DESCRIPTORS[this.modalType()].supportsImages);

  private readonly chipInputs = viewChildren(ChipInputComponent);
  readonly hasUncommittedInputs = computed(() => this.chipInputs().some(c => c.hasUncommittedInput()));

  /** JSON snapshot of the model as loaded when the modal opened, for dirty tracking. */
  private readonly openSnapshot = signal('');
  readonly hasPendingChanges = computed(() =>
    this.visible() && (JSON.stringify(this.modalModel()) !== this.openSnapshot() || this.hasUncommittedInputs()));

  /** A required-field validator body driven by the active provider's descriptor. */
  private requiredError(field: keyof NotificationProviderFormModel, message: string) {
    return () => {
      const m = this.modalModel();
      if (!NOTIFICATION_PROVIDER_DESCRIPTORS[this.modalType()].requiredFields(m).includes(field)) {
        return undefined;
      }
      const value = m[field];
      const empty = Array.isArray(value) ? value.length === 0 : !String(value ?? '').trim();
      return empty ? { kind: 'required', message } : undefined;
    };
  }

  readonly modalForm = form(this.modalModel, (p) => {
    validate(p.name, () =>
      !this.modalModel().name.trim() ? { kind: 'required', message: 'Name is required' } : undefined);

    validate(p.webhookUrl, this.requiredError('webhookUrl', 'Webhook URL is required'));
    validate(p.botToken, this.requiredError('botToken', 'Bot token is required'));
    validate(p.chatId, this.requiredError('chatId', 'Chat ID is required'));
    validate(p.apiKey, this.requiredError('apiKey', 'API key is required'));
    validate(p.channelId, this.requiredError('channelId', 'Channel ID is required'));
    validate(p.channelId, () => {
      if (this.modalType() !== NotificationProviderType.Notifiarr) {
        return undefined;
      }
      const channelId = this.modalModel().channelId;
      if (!channelId.trim()) {
        return undefined;
      }
      return isValidNotifiarrChannelId(channelId)
        ? undefined
        : { kind: 'pattern', message: 'Channel ID must be a valid numeric ID' };
    });
    validate(p.appriseUrl, this.requiredError('appriseUrl', 'Server URL is required'));
    validate(p.appriseKey, this.requiredError('appriseKey', 'Config key is required'));
    validate(p.ntfyServerUrl, this.requiredError('ntfyServerUrl', 'Server URL is required'));
    validate(p.ntfyTopics, this.requiredError('ntfyTopics', 'At least one topic is required'));
    validate(p.ntfyUsername, this.requiredError('ntfyUsername', 'Username is required'));
    validate(p.ntfyPassword, this.requiredError('ntfyPassword', 'Password is required'));
    validate(p.ntfyAccessToken, this.requiredError('ntfyAccessToken', 'Access token is required'));
    validate(p.pushoverApiToken, this.requiredError('pushoverApiToken', 'API token is required'));
    validate(p.pushoverUserKey, this.requiredError('pushoverUserKey', 'User key is required'));
    validate(p.gotifyServerUrl, this.requiredError('gotifyServerUrl', 'Server URL is required'));
    validate(p.gotifyApplicationToken, this.requiredError('gotifyApplicationToken', 'Application token is required'));
    validate(p.webhookTargetUrl, this.requiredError('webhookTargetUrl', 'URL is required'));
    validate(p.emailHost, this.requiredError('emailHost', 'Host is required'));
    validate(p.emailFrom, this.requiredError('emailFrom', 'From is required'));
    validate(p.emailTo, this.requiredError('emailTo', 'At least one recipient is required'));

    validate(p.emailPort, () => {
      if (this.modalType() !== NotificationProviderType.Email) {
        return undefined;
      }
      const port = this.modalModel().emailPort;
      if (port == null || port < 1) {
        return { kind: 'min', message: 'Minimum port is 1' };
      }
      return port > 65535 ? { kind: 'max', message: 'Maximum port is 65535' } : undefined;
    });

    validate(p.emailFrom, () => {
      const from = this.modalModel().emailFrom.trim();
      return this.modalType() === NotificationProviderType.Email && from !== '' && !EMAIL_ADDRESS_PATTERN.test(from)
        ? { kind: 'pattern', message: 'Enter a valid email address' } : undefined;
    });

    validate(p.emailTo, () =>
      this.modalType() === NotificationProviderType.Email
        && this.modalModel().emailTo.some((a) => !EMAIL_ADDRESS_PATTERN.test(a.trim()))
        ? { kind: 'pattern', message: 'Each recipient must be a valid email address' } : undefined);

    validate(p.webhookHeaders, () =>
      this.modalType() === NotificationProviderType.Webhook
        && this.modalModel().webhookHeaders.some((h) => !WEBHOOK_HEADER_PATTERN.test(h))
        ? { kind: 'pattern', message: 'Each header must use the format Name: Value' } : undefined);

    // Apprise: CLI mode needs at least one service URL instead of a server URL + config key.
    validate(p.appriseServiceUrls, () =>
      this.modalType() === NotificationProviderType.Apprise && this.modalModel().appriseMode === AppriseMode.Cli && this.modalModel().appriseServiceUrls.length === 0
        ? { kind: 'required', message: 'At least one service URL is required' } : undefined);

    // Pushover: retry/expire only apply (and are only bounded) at Emergency priority; skip
    // otherwise so stale values from a hidden field can't keep the modal Save disabled.
    validate(p.pushoverRetry, () => {
      if (this.modalType() !== NotificationProviderType.Pushover
        || this.modalModel().pushoverPriority !== PushoverPriority.Emergency) {
        return undefined;
      }
      const retry = this.modalModel().pushoverRetry;
      return retry == null || retry < 30 ? { kind: 'min', message: 'Minimum 30 seconds' } : undefined;
    });
    validate(p.pushoverExpire, () => {
      if (this.modalType() !== NotificationProviderType.Pushover
        || this.modalModel().pushoverPriority !== PushoverPriority.Emergency) {
        return undefined;
      }
      const expire = this.modalModel().pushoverExpire;
      if (expire == null || expire < 1) return { kind: 'min', message: 'Minimum 1 second' };
      if (expire > 10800) return { kind: 'max', message: 'Maximum 10800 seconds' };
      return undefined;
    });
  });

  // Options (exposed for template)
  readonly gotifyPriorityOptions = GOTIFY_PRIORITY_OPTIONS;
  readonly webhookMethodOptions = WEBHOOK_METHOD_OPTIONS;
  readonly webhookSamplePayload = WEBHOOK_SAMPLE_PAYLOAD;
  readonly emailEncryptionOptions = EMAIL_ENCRYPTION_OPTIONS;
  readonly appriseOptions = APPRISE_MODE_OPTIONS;
  readonly ntfyAuthOptions = NTFY_AUTH_OPTIONS;
  readonly ntfyPriorityOptions = NTFY_PRIORITY_OPTIONS;
  readonly pushoverPriorityOptions = PUSHOVER_PRIORITY_OPTIONS;
  readonly pushoverSoundOptions = PUSHOVER_SOUND_OPTIONS;

  constructor() {
    // Populate the form from the input provider (or defaults) each time the modal opens.
    effect(() => {
      if (!this.visible()) {
        return;
      }
      const provider = untracked(() => this.editingProvider());
      const initialType = untracked(() => this.initialType());
      untracked(() => {
        const next = provider ? this.buildModelFromProvider(provider) : createDefaultModalModel();
        this.modalType.set(provider ? provider.type : initialType);
        this.modalForm().reset(next);
        this.openSnapshot.set(JSON.stringify(next));
        this.appriseCliChecked = false;
        this.appriseCliStatus.set(null);
      });
    });

    effect(() => {
      const isAppriseCli = this.modalType() === NotificationProviderType.Apprise
        && this.modalModel().appriseMode === AppriseMode.Cli;
      if (!this.visible() || !isAppriseCli) {
        return;
      }
      untracked(() => this.checkAppriseCli());
    });
  }

  private checkAppriseCli(): void {
    if (this.appriseCliChecked) {
      return;
    }
    this.appriseCliChecked = true;
    this.checkingAppriseCli.set(true);
    this.api.getAppriseCliStatus().subscribe({
      next: (status) => {
        this.appriseCliStatus.set(status);
        this.checkingAppriseCli.set(false);
      },
      error: () => {
        this.appriseCliStatus.set({ available: false });
        this.checkingAppriseCli.set(false);
      },
    });
  }

  private buildModelFromProvider(provider: NotificationProviderDto): NotificationProviderFormModel {
    const config = provider.configuration as ProviderConfiguration;
    const model = createDefaultModalModel();
    model.name = provider.name;
    model.enabled = provider.isEnabled;
    model.includeImages = provider.includeImages;

    switch (provider.type) {
      case NotificationProviderType.Discord:
        model.webhookUrl = config.webhookUrl ?? '';
        model.username = config.username ?? '';
        model.avatarUrl = config.avatarUrl ?? '';
        break;
      case NotificationProviderType.Telegram:
        model.botToken = config.botToken ?? '';
        model.chatId = config.chatId ?? '';
        model.topicId = config.topicId ?? '';
        model.sendSilently = config.sendSilently ?? false;
        break;
      case NotificationProviderType.Notifiarr:
        model.apiKey = config.apiKey ?? '';
        model.channelId = config.channelId ?? '';
        break;
      case NotificationProviderType.Apprise:
        model.appriseMode = config.mode ?? AppriseMode.Api;
        model.appriseUrl = config.url ?? '';
        model.appriseKey = config.key ?? '';
        model.appriseTags = (config.tags as string) ?? '';
        model.appriseServiceUrls = config.serviceUrls ? config.serviceUrls.split('\n').filter((s: string) => s.trim()) : [];
        break;
      case NotificationProviderType.Ntfy:
        model.ntfyServerUrl = config.serverUrl ?? 'https://ntfy.sh';
        model.ntfyTopics = config.topics ?? [];
        model.ntfyAuthType = config.authenticationType ?? NtfyAuthenticationType.None;
        model.ntfyUsername = config.username ?? '';
        model.ntfyPassword = config.password ?? '';
        model.ntfyAccessToken = config.accessToken ?? '';
        model.ntfyPriority = Object.values(NtfyPriority).includes(config.priority as NtfyPriority)
          ? (config.priority as NtfyPriority)
          : NtfyPriority.Default;
        model.ntfyTags = (config.tags as string[]) ?? [];
        break;
      case NotificationProviderType.Pushover:
        model.pushoverApiToken = config.apiToken ?? '';
        model.pushoverUserKey = config.userKey ?? '';
        model.pushoverDevices = config.devices ?? [];
        model.pushoverPriority = Object.values(PushoverPriority).includes(config.priority as PushoverPriority)
          ? (config.priority as PushoverPriority)
          : PushoverPriority.Normal;
        model.pushoverRetry = config.retry ?? 30;
        model.pushoverExpire = config.expire ?? 3600;
        model.pushoverSound = config.sound ?? '';
        model.pushoverCustomSound = config.customSound ?? '';
        model.pushoverTags = (config.tags as string[]) ?? [];
        break;
      case NotificationProviderType.Gotify:
        model.gotifyServerUrl = config.serverUrl ?? '';
        model.gotifyApplicationToken = config.applicationToken ?? '';
        model.gotifyPriority = String(config.priority ?? 5);
        break;
      case NotificationProviderType.Webhook:
        model.webhookTargetUrl = config.url ?? '';
        model.webhookMethod = config.method ?? WebhookMethod.Post;
        model.webhookHeaders = config.headers ?? [];
        break;
      case NotificationProviderType.Email:
        model.emailHost = config.host ?? '';
        model.emailPort = config.port ?? 587;
        model.emailEncryption = config.encryption ?? EmailEncryption.Preferred;
        model.emailUsername = config.username ?? '';
        model.emailPassword = config.password ?? '';
        model.emailFrom = config.from ?? '';
        model.emailTo = config.to ?? [];
        break;
    }

    model.onFailedImportStrike = provider.events.onFailedImportStrike;
    model.onStalledStrike = provider.events.onStalledStrike;
    model.onSlowStrike = provider.events.onSlowStrike;
    model.onQueueItemDeleted = provider.events.onQueueItemDeleted;
    model.onDownloadCleaned = provider.events.onDownloadCleaned;
    model.onDownloadStopped = provider.events.onDownloadStopped;
    model.onCategoryChanged = provider.events.onCategoryChanged;
    model.onSearchTriggered = provider.events.onSearchTriggered;
    model.onSearchItemGrabbed = provider.events.onSearchItemGrabbed;
    model.onForceImported = provider.events.onForceImported;
    model.onErroredStrike = provider.events.onErroredStrike;
    model.onSeekerCycleCompleted = provider.events.onSeekerCycleCompleted;
    model.onOrphanedFileMoved = provider.events.onOrphanedFileMoved;
    model.onOrphanedFilePurged = provider.events.onOrphanedFilePurged;
    model.onArrUnreachable = provider.events.onArrUnreachable;
    model.onDownloadClientUnreachable = provider.events.onDownloadClientUnreachable;
    model.onUpdateAvailable = provider.events.onUpdateAvailable;
    model.onAppUpdated = provider.events.onAppUpdated;

    return model;
  }

  testNotification(): void {
    if (this.hasUncommittedInputs()) {
      return;
    }
    const descriptor = NOTIFICATION_PROVIDER_DESCRIPTORS[this.modalType()];
    const providerId = this.editingProvider()?.id;
    this.testing.set(true);
    this.api.test(descriptor, descriptor.buildTestRequest(this.modalModel(), providerId)).subscribe({
      next: (r) => { this.toast.success(r.message || 'Test sent'); this.testing.set(false); },
      error: (err: ApiError) => { this.toast.error(err.message); this.testing.set(false); },
    });
  }

  saveProvider(): void {
    if (this.modalForm().invalid() || this.hasUncommittedInputs()) {
      return;
    }
    const descriptor = NOTIFICATION_PROVIDER_DESCRIPTORS[this.modalType()];
    const editing = this.editingProvider();
    const request = descriptor.buildRequest(this.modalModel());
    this.saving.set(true);
    const obs = editing
      ? this.api.update(descriptor, editing.id, request)
      : this.api.create(descriptor, request);
    obs.subscribe({ next: () => this.onSaveSuccess(editing), error: (err: ApiError) => this.onSaveError(err.message) });
  }

  private onSaveSuccess(editing: NotificationProviderDto | null): void {
    this.toast.success(editing ? 'Provider updated' : 'Provider added');
    this.visible.set(false);
    this.saving.set(false);
    this.saved.emit();
  }

  private onSaveError(message: string): void {
    this.toast.error(message);
    this.saving.set(false);
  }
}
