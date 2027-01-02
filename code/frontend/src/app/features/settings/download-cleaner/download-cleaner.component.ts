import { Component, ChangeDetectionStrategy, inject, signal, computed, viewChild, viewChildren, effect, untracked, linkedSignal, WritableSignal } from '@angular/core';
import { forkJoin } from 'rxjs';
import { form, min, validate, FormField } from '@angular/forms/signals';
import { NgIconComponent } from '@ng-icons/core';
import { CdkDragDrop, CdkDropList, CdkDrag, CdkDragHandle, moveItemInArray } from '@angular/cdk/drag-drop';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import {
  CardComponent, ButtonComponent, InputComponent, ToggleComponent,
  NumberInputComponent, SelectComponent, ChipInputComponent, AccordionComponent,
  EmptyStateComponent, LoadingStateComponent, BadgeComponent, SpinnerComponent,
  TooltipComponent,
  type SelectOption,
} from '@ui';
import { DownloadCleanerApi } from '@core/api/download-cleaner.api';
import { DownloadClientApi, indexClientTypes } from '@core/api/download-client.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import {
  DownloadCleanerConfig, SeedingRule, ClientCleanerConfig, UnlinkedConfigModel,
  DeadTorrentConfigModel, OrphanedFilesConfig,
  createDefaultUnlinkedConfig, createDefaultDeadTorrentConfig, createDefaultOrphanedFilesConfig,
} from '@shared/models/download-cleaner-config.model';
import { DownloadClientTypeInfo } from '@shared/models/download-client-config.model';
import { ScheduleOptions } from '@shared/models/queue-cleaner-config.model';
import { ScheduleUnit, DownloadClientTypeName, DownloadClientCapability, SeedingRuleAction } from '@shared/models/enums';
import { HasPendingChanges } from '@core/guards/pending-changes.guard';
import { applySavedModel, syncCronOnAdvancedSwitch, createSettingsResource, saveSettings } from '@shared/utils/settings-resource.util';
import { createDirtyTracker, DirtyTracker, mergeSaved } from '@shared/utils/dirty-tracker.util';
import { generateCronExpression, parseCronToJobSchedule, scheduleSnapshot } from '@shared/utils/schedule.util';
import { SeedingRuleModalComponent } from './seeding-rule-modal.component';

const SCHEDULE_UNIT_OPTIONS: SelectOption[] = [
  { label: 'Seconds', value: ScheduleUnit.Seconds },
  { label: 'Minutes', value: ScheduleUnit.Minutes },
  { label: 'Hours', value: ScheduleUnit.Hours },
];

interface DownloadCleanerGlobalFormModel {
  enabled: boolean;
  useAdvancedScheduling: boolean;
  cronExpression: string;
  scheduleEvery: number;
  scheduleUnit: ScheduleUnit;
  ignoredDownloads: string[];
}

interface UnlinkedFormModel {
  enabled: boolean;
  targetCategory: string;
  useTag: boolean;
  recheckHardLinksBeforeCleanup: boolean;
  ignoredRootDirs: string[];
  categories: string[];
}

interface DeadTorrentFormModel {
  enabled: boolean;
  targetCategory: string;
  useTag: boolean;
  ignoreSeeders: boolean;
  maxStrikes: number | null;
  categories: string[];
}

interface OrphanedFilesFormModel {
  enabled: boolean;
  scanDirectories: string[];
  orphanedDirectory: string;
  excludePatterns: string[];
  minFileAgeHours: number | null;
  purgeAfterHours: number | null;
}

@Component({
  selector: 'app-download-cleaner',
  standalone: true,
  imports: [
    NgIconComponent,
    CdkDropList, CdkDrag, CdkDragHandle,
    PageHeaderComponent, CardComponent, ButtonComponent, InputComponent,
    ToggleComponent, NumberInputComponent, SelectComponent, ChipInputComponent, AccordionComponent,
    EmptyStateComponent, LoadingStateComponent, BadgeComponent, SpinnerComponent,
    TooltipComponent, FormField, SeedingRuleModalComponent,
  ],
  templateUrl: './download-cleaner.component.html',
  styleUrl: './download-cleaner.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DownloadCleanerComponent implements HasPendingChanges {
  private readonly api = inject(DownloadCleanerApi);
  private readonly downloadClientApi = inject(DownloadClientApi);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly chipInputs = viewChildren(ChipInputComponent);
  private readonly unlinkedChipInputs = viewChildren<ChipInputComponent>('unlinkedChipInput');
  private readonly deadTorrentChipInputs = viewChildren<ChipInputComponent>('deadTorrentChipInput');
  private readonly orphanedFilesChipInputs = viewChildren<ChipInputComponent>('orphanedFilesChipInput');
  private readonly seedingRuleModal = viewChild(SeedingRuleModalComponent);

  private hasCapability(typeName: DownloadClientTypeName | undefined, capability: DownloadClientCapability): boolean {
    return !!typeName && (this.typesByName()[typeName]?.capabilities ?? []).includes(capability);
  }

  private readonly orphanedFilesSnapshots = signal<Record<string, string>>({});

  readonly SeedingRuleAction = SeedingRuleAction;

  readonly scheduleUnitOptions = SCHEDULE_UNIT_OPTIONS;

  private readonly settings = createSettingsResource({
    load: () => forkJoin({ config: this.api.getConfig(), types: this.downloadClientApi.getTypes() }),
    errorMessage: 'Failed to load download cleaner settings',
  });
  private readonly loadResource = this.settings.resource;

  /** Type info indexed by type name, from the backend; empty while loading or on error. */
  private readonly typesByName = computed<Partial<Record<DownloadClientTypeName, DownloadClientTypeInfo>>>(() =>
    this.loadResource.hasValue() ? indexClientTypes(this.loadResource.value().types) : {});

  readonly loader = this.settings.loader;
  readonly loadError = this.settings.loadError;
  readonly saving = signal(false);
  readonly saved = signal(false);
  readonly unlinkedSaving = signal(false);
  readonly unlinkedSaved = signal(false);
  readonly deadTorrentSaving = signal(false);
  readonly deadTorrentSaved = signal(false);
  readonly orphanedFilesSaving = signal(false);
  readonly orphanedFilesSaved = signal(false);
  readonly rulesReloading = signal(false);
  private readonly unlinkedSnapshots = signal<Record<string, string>>({});
  private readonly deadTorrentSnapshots = signal<Record<string, string>>({});

  // Global settings
  private readonly model = signal<DownloadCleanerGlobalFormModel>({
    enabled: false,
    useAdvancedScheduling: false,
    cronExpression: '',
    scheduleEvery: 5,
    scheduleUnit: ScheduleUnit.Minutes,
    ignoredDownloads: [],
  });

  readonly dcForm = form(this.model, (p) => {
    validate(p.scheduleEvery, ({ value, valueOf }) => {
      if (!valueOf(p.enabled) || valueOf(p.useAdvancedScheduling)) {
        return undefined;
      }
      const options = ScheduleOptions[valueOf(p.scheduleUnit)] ?? [];
      return options.includes(value()) ? undefined : { kind: 'schedule', message: 'Please select a value' };
    });
    validate(p.cronExpression, ({ value, valueOf }) => {
      return valueOf(p.enabled) && valueOf(p.useAdvancedScheduling) && !value().trim()
        ? { kind: 'required', message: 'Cron expression is required' }
        : undefined;
    });
  });

  // Per-client settings
  readonly clientConfigs = signal<ClientCleanerConfig[]>([]);
  readonly selectedClientId = signal<string | null>(null);
  readonly clientSelectValue = linkedSignal<unknown>(() => this.selectedClientId());

  readonly selectedClient = computed(() =>
    this.clientConfigs().find(c => c.downloadClientId === this.selectedClientId()) ?? null
  );

  readonly clientOptions = computed<SelectOption[]>(() =>
    this.clientConfigs()
      .map(c => ({ label: c.downloadClientName, value: c.downloadClientId }))
      .sort((a, b) => a.label.localeCompare(b.label))
  );

  readonly isSelectedClientDisabled = computed(() =>
    this.selectedClient()?.downloadClientEnabled === false
  );

  readonly isSelectedClientQBittorrent = computed(() =>
    this.selectedClient()?.downloadClientTypeName === DownloadClientTypeName.qBittorrent
  );

  readonly isSelectedClientTransmission = computed(() =>
    this.selectedClient()?.downloadClientTypeName === DownloadClientTypeName.Transmission
  );

  readonly isRestrictedSeedingClient = computed(() =>
    this.selectedClient()?.downloadClientTypeName === DownloadClientTypeName.Amule
  );

  readonly isTagFilterableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.TagFiltering));

  readonly isTaggingCapableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.Tagging));

  readonly isSeedersFilterableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.SeedersFiltering));

  // Dead torrent detection needs a seeder count; rTorrent does not report one.
  readonly isDeadTorrentCapableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.DeadTorrent));

  readonly isIgnoreSeedersCapableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.IgnoreSeeders));

  /** Seeding rules need seeding support (SABnzbd has none). */
  readonly isSeedingCleanupCapableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.SeedingCleanup));

  readonly isUnlinkedCapableClient = computed(() =>
    this.hasCapability(this.selectedClient()?.downloadClientTypeName as DownloadClientTypeName, DownloadClientCapability.Unlinked));

  readonly seedingRulesExpanded = signal(false);
  readonly unlinkedExpanded = signal(false);
  readonly deadTorrentExpanded = signal(false);
  readonly orphanedFilesExpanded = signal(false);

  // Seeding rule modal
  readonly ruleModalVisible = signal(false);
  readonly editingRule = signal<SeedingRule | null>(null);

  readonly unlinkedModel = linkedSignal<string | null, UnlinkedFormModel>({
    source: this.selectedClientId,
    computation: (id) => {
      const snap = id ? untracked(() => this.unlinkedSnapshots())[id] : undefined;
      return snap ? JSON.parse(snap) as UnlinkedFormModel : this.toUnlinkedModel(null);
    },
  });
  readonly unlinkedForm = form(this.unlinkedModel, (p) => {
    validate(p.categories, () => {
      const m = this.unlinkedModel();
      return m.enabled && m.categories.length === 0
        ? { kind: 'required', message: 'At least one category is required' }
        : undefined;
    });
  });

  readonly deadTorrentModel = linkedSignal<string | null, DeadTorrentFormModel>({
    source: this.selectedClientId,
    computation: (id) => {
      const snap = id ? untracked(() => this.deadTorrentSnapshots())[id] : undefined;
      return snap ? JSON.parse(snap) as DeadTorrentFormModel : this.toDeadTorrentModel(null);
    },
  });
  readonly deadTorrentForm = form(this.deadTorrentModel, (p) => {
    validate(p.categories, () => {
      const m = this.deadTorrentModel();
      return m.enabled && m.categories.length === 0
        ? { kind: 'required', message: 'At least one category is required' }
        : undefined;
    });
    validate(p.maxStrikes, () => {
      const m = this.deadTorrentModel();
      return m.enabled && (m.maxStrikes ?? 0) < 3
        ? { kind: 'min', message: 'Strikes must be at least 3' }
        : undefined;
    });
  });

  readonly orphanedFilesModel = linkedSignal<string | null, OrphanedFilesFormModel>({
    source: this.selectedClientId,
    computation: (id) => {
      const snap = id ? untracked(() => this.orphanedFilesSnapshots())[id] : undefined;
      return snap ? JSON.parse(snap) as OrphanedFilesFormModel : this.toOrphanedFilesModel(null);
    },
  });
  readonly orphanedFilesForm = form(this.orphanedFilesModel, (p) => {
    validate(p.scanDirectories, () => {
      const m = this.orphanedFilesModel();
      return m.enabled && m.scanDirectories.length === 0
        ? { kind: 'required', message: 'At least one scan directory is required' }
        : undefined;
    });
    validate(p.orphanedDirectory, () => {
      const m = this.orphanedFilesModel();
      return m.enabled && !m.orphanedDirectory.trim()
        ? { kind: 'required', message: 'Orphaned directory is required' }
        : undefined;
    });
    min(p.minFileAgeHours, 0);
    min(p.purgeAfterHours, 1);
  });

  private readonly dirtyTracker = createDirtyTracker(this.model, scheduleSnapshot);
  readonly dirty = this.dirtyTracker.dirty;

  private readonly unlinkedDirtyTracker = createDirtyTracker(this.unlinkedModel);
  readonly unlinkedDirty = this.unlinkedDirtyTracker.dirty;

  private readonly deadTorrentDirtyTracker = createDirtyTracker(this.deadTorrentModel);
  readonly deadTorrentDirty = this.deadTorrentDirtyTracker.dirty;

  private readonly orphanedFilesDirtyTracker = createDirtyTracker(this.orphanedFilesModel);
  readonly orphanedFilesDirty = this.orphanedFilesDirtyTracker.dirty;

  private toUnlinkedModel(c: UnlinkedConfigModel | null): UnlinkedFormModel {
    const d = c ?? createDefaultUnlinkedConfig();
    return {
      enabled: d.enabled,
      targetCategory: d.targetCategory,
      useTag: d.useTag,
      recheckHardLinksBeforeCleanup: d.recheckHardLinksBeforeCleanup,
      ignoredRootDirs: [...(d.ignoredRootDirs ?? [])],
      categories: [...(d.categories ?? [])],
    };
  }

  private toDeadTorrentModel(c: DeadTorrentConfigModel | null): DeadTorrentFormModel {
    const d = c ?? createDefaultDeadTorrentConfig();
    return {
      enabled: d.enabled,
      targetCategory: d.targetCategory,
      useTag: d.useTag,
      ignoreSeeders: d.ignoreSeeders,
      maxStrikes: d.maxStrikes,
      categories: [...(d.categories ?? [])],
    };
  }

  private toOrphanedFilesModel(c: OrphanedFilesConfig | null): OrphanedFilesFormModel {
    const d = c ?? createDefaultOrphanedFilesConfig();
    return {
      enabled: d.enabled,
      scanDirectories: [...(d.scanDirectories ?? [])],
      orphanedDirectory: d.orphanedDirectory,
      excludePatterns: [...(d.excludePatterns ?? [])],
      minFileAgeHours: d.minFileAgeHours,
      purgeAfterHours: d.purgeAfterHours ?? null,
    };
  }

  readonly scheduleIntervalOptions = computed(() => {
    const values = ScheduleOptions[this.model().scheduleUnit] ?? [];
    return values.map(v => ({ label: `${v}`, value: v }));
  });

  constructor() {
    syncCronOnAdvancedSwitch(this.model, this.dirtyTracker);

    effect(() => {
      const unit = this.model().scheduleUnit;
      const options = ScheduleOptions[unit] ?? [];
      const current = this.model().scheduleEvery;
      if (options.length > 0 && !options.includes(current)) {
        untracked(() => this.model.update(m => ({ ...m, scheduleEvery: options[0] })));
      }
    });

    effect(() => {
      const dc = this.loadResource.hasValue() ? this.loadResource.value().config : undefined;
      if (!dc) {
        return;
      }
      untracked(() => {
        this.config = dc;
        const parsed = parseCronToJobSchedule(dc.cronExpression);
        this.model.set({
          enabled: dc.enabled,
          useAdvancedScheduling: dc.useAdvancedScheduling,
          cronExpression: dc.cronExpression,
          scheduleEvery: parsed?.every ?? 5,
          scheduleUnit: parsed?.type ?? ScheduleUnit.Minutes,
          ignoredDownloads: dc.ignoredDownloads ?? [],
        });

        this.clientConfigs.set((dc.clients ?? []).map(c => ({
          ...c,
          seedingRules: c.seedingRules ?? [],
          unlinkedConfig: c.unlinkedConfig ?? createDefaultUnlinkedConfig(),
          deadTorrentConfig: c.deadTorrentConfig ?? createDefaultDeadTorrentConfig(),
          orphanedFilesConfig: c.orphanedFilesConfig ?? createDefaultOrphanedFilesConfig(),
        })));

        const unlinkedSnapshots: Record<string, string> = {};
        const deadTorrentSnapshots: Record<string, string> = {};
        const orphanedFilesSnapshots: Record<string, string> = {};
        for (const c of dc.clients ?? []) {
          unlinkedSnapshots[c.downloadClientId] = JSON.stringify(this.toUnlinkedModel(c.unlinkedConfig ?? null));
          deadTorrentSnapshots[c.downloadClientId] = JSON.stringify(this.toDeadTorrentModel(c.deadTorrentConfig ?? null));
          orphanedFilesSnapshots[c.downloadClientId] = JSON.stringify(this.toOrphanedFilesModel(c.orphanedFilesConfig ?? null));
        }
        this.unlinkedSnapshots.set(unlinkedSnapshots);
        this.deadTorrentSnapshots.set(deadTorrentSnapshots);
        this.orphanedFilesSnapshots.set(orphanedFilesSnapshots);

        // Set selection after snapshots so the sub-config linkedSignals hydrate from saved state.
        if (dc.clients?.length > 0) {
          this.selectedClientId.set(dc.clients[0].downloadClientId);
        }

        // Defer snapshot so constructor effects (e.g. schedule unit clamping) settle first
        queueMicrotask(() => {
          this.dirtyTracker.markSaved();
        });
      });
    });

    // Re-syncs the three per-client trackers' saved baseline whenever the selected client
    // changes: the linkedSignal models above already recompute from the per-client snapshot
    // Records, so this just captures that recomputed value as "clean" for the new client.
    effect(() => {
      const id = this.selectedClientId();
      if (!id) {
        return;
      }
      untracked(() => {
        this.clientSwitchCount++;
        this.unlinkedDirtyTracker.markSaved();
        this.deadTorrentDirtyTracker.markSaved();
        this.orphanedFilesDirtyTracker.markSaved();
      });
    });
  }

  private clientSwitchCount = 0;

  /** Resyncs a model rehydrated from the pre-save snapshot when the user left and returned mid-save without editing. */
  private applySavedClientModel<T extends object>(
    model: WritableSignal<T>,
    tracker: DirtyTracker<T>,
    switchCountAtSave: number,
    typed: T,
    saved: T,
  ): void {
    const switched = this.clientSwitchCount !== switchCountAtSave && !tracker.dirty();
    model.update((current) => switched ? saved : mergeSaved(current, typed, saved));
    tracker.markSaved(saved);
  }

  readonly hasUncommittedInputs = computed(() =>
    this.chipInputs().some(c => c.hasUncommittedInput())
  );

  readonly hasUnlinkedUncommittedInputs = computed(() =>
    this.unlinkedChipInputs().some(c => c.hasUncommittedInput())
  );

  readonly hasDeadTorrentUncommittedInputs = computed(() =>
    this.deadTorrentChipInputs().some(c => c.hasUncommittedInput())
  );

  readonly hasOrphanedFilesUncommittedInputs = computed(() =>
    this.orphanedFilesChipInputs().some(c => c.hasUncommittedInput())
  );

  readonly hasGlobalErrors = computed(() =>
    this.dcForm().invalid() || this.hasUncommittedInputs()
  );

  private config: DownloadCleanerConfig | null = null;

  retry(): void {
    this.settings.retry();
  }

  // --- Seeding rule modal CRUD ---

  openRuleModal(rule?: SeedingRule): void {
    this.editingRule.set(rule ?? null);
    this.ruleModalVisible.set(true);
  }

  onSeedingRuleSaved(): void {
    const clientId = this.selectedClientId();
    if (clientId) {
      this.reloadSeedingRules(clientId);
    }
  }

  async deleteRule(rule: SeedingRule): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: 'Delete Seeding Rule',
      message: `Are you sure you want to delete "${rule.name}"?`,
      confirmLabel: 'Delete',
      destructive: true,
    });
    if (!confirmed || !rule.id) {
      return;
    }
    const clientId = this.selectedClientId();
    if (!clientId) {
      return;
    }

    this.api.deleteSeedingRule(rule.id).subscribe({
      next: () => {
        this.toast.success('Seeding rule deleted');
        this.reloadSeedingRules(clientId);
      },
      error: (err: ApiError) => this.toast.error(err.message),
    });
  }

  onRulesReorder(event: CdkDragDrop<SeedingRule[]>): void {
    const clientId = this.selectedClientId();
    if (!clientId) {
      return;
    }

    const rules = [...(this.selectedClient()?.seedingRules ?? [])];
    moveItemInArray(rules, event.previousIndex, event.currentIndex);

    this.clientConfigs.update(configs =>
      configs.map(c => c.downloadClientId === clientId ? { ...c, seedingRules: rules } : c)
    );

    const orderedIds = rules.map(r => r.id!).filter(Boolean);
    this.api.reorderSeedingRules(clientId, orderedIds).subscribe({
      error: (err: ApiError) => {
        this.toast.error(err.message);
        this.reloadSeedingRules(clientId);
      },
    });
  }

  private reloadSeedingRules(clientId: string): void {
    this.rulesReloading.set(true);
    this.api.getSeedingRules(clientId).subscribe({
      next: (rules) => {
        this.clientConfigs.update(configs =>
          configs.map(c => c.downloadClientId === clientId ? { ...c, seedingRules: rules } : c)
        );
        this.rulesReloading.set(false);
      },
      error: (err: ApiError) => {
        this.toast.error(`Failed to reload seeding rules: ${err.message}`);
        this.rulesReloading.set(false);
      },
    });
  }

  async onClientChange(newClientId: unknown): Promise<void> {
    this.clientSelectValue.set(newClientId);
    const hasWaitingText = this.hasUnlinkedUncommittedInputs()
      || this.hasDeadTorrentUncommittedInputs()
      || this.hasOrphanedFilesUncommittedInputs();
    if (this.unlinkedDirty() || this.deadTorrentDirty() || this.orphanedFilesDirty() || hasWaitingText) {
      const confirmed = await this.confirm.confirm({
        title: 'Unsaved Changes',
        message: 'You have unsaved changes for this client. Discard them?',
        confirmLabel: 'Discard',
        destructive: true,
      });
      if (!confirmed) {
        this.clientSelectValue.set(this.selectedClientId());
        return;
      }
    }
    // Changing the selection resets the per-client linkedSignal models to the newly
    // selected client's saved snapshot, discarding any edits on the previous client.
    this.selectedClientId.set(newClientId as string | null);
    for (const chip of [...this.unlinkedChipInputs(), ...this.deadTorrentChipInputs(), ...this.orphanedFilesChipInputs()]) {
      chip.inputValue.set('');
    }
  }

  // --- Unlinked config ---

  saveUnlinkedConfig(): void {
    const clientId = this.selectedClientId();
    if (!clientId) {
      return;
    }
    const m = this.unlinkedModel();
    const dto: UnlinkedConfigModel = {
      enabled: m.enabled,
      targetCategory: m.targetCategory,
      useTag: m.useTag,
      recheckHardLinksBeforeCleanup: m.recheckHardLinksBeforeCleanup,
      ignoredRootDirs: m.ignoredRootDirs,
      categories: m.categories,
    };
    const switchCountAtSave = this.clientSwitchCount;

    saveSettings({
      request: this.api.updateUnlinkedConfig(clientId, dto),
      toast: this.toast,
      saving: this.unlinkedSaving,
      saved: this.unlinkedSaved,
      successMessage: 'Unlinked config saved',
      onSaved: () => {
        this.unlinkedSnapshots.update(s => ({ ...s, [clientId]: JSON.stringify(m) }));
        if (this.selectedClientId() === clientId) {
          this.applySavedClientModel(this.unlinkedModel, this.unlinkedDirtyTracker, switchCountAtSave, m, m);
        }
      },
    });
  }

  // --- Dead torrent per-client config ---

  saveDeadTorrentConfig(): void {
    const clientId = this.selectedClientId();
    if (!clientId) {
      return;
    }
    const m = this.deadTorrentModel();
    const maxStrikes = m.maxStrikes ?? 0;
    const savedModel: DeadTorrentFormModel = { ...m, maxStrikes };
    const dto: DeadTorrentConfigModel = {
      enabled: savedModel.enabled,
      targetCategory: savedModel.targetCategory,
      useTag: savedModel.useTag,
      ignoreSeeders: savedModel.ignoreSeeders,
      maxStrikes,
      categories: savedModel.categories,
    };
    const switchCountAtSave = this.clientSwitchCount;

    saveSettings({
      request: this.api.updateDeadTorrentConfig(clientId, dto),
      toast: this.toast,
      saving: this.deadTorrentSaving,
      saved: this.deadTorrentSaved,
      successMessage: 'Dead torrent config saved',
      onSaved: () => {
        this.deadTorrentSnapshots.update(s => ({ ...s, [clientId]: JSON.stringify(savedModel) }));
        if (this.selectedClientId() === clientId) {
          this.applySavedClientModel(this.deadTorrentModel, this.deadTorrentDirtyTracker, switchCountAtSave, m, savedModel);
        }
      },
    });
  }

  // --- Orphaned files per-client config ---

  saveOrphanedFilesConfig(): void {
    const clientId = this.selectedClientId();
    if (!clientId) {
      return;
    }
    const m = this.orphanedFilesModel();
    const minFileAgeHours = m.minFileAgeHours ?? 24;
    const savedModel: OrphanedFilesFormModel = { ...m, minFileAgeHours };
    const dto: OrphanedFilesConfig = {
      enabled: savedModel.enabled,
      scanDirectories: savedModel.scanDirectories,
      orphanedDirectory: savedModel.orphanedDirectory,
      excludePatterns: savedModel.excludePatterns,
      minFileAgeHours,
      purgeAfterHours: savedModel.purgeAfterHours ?? undefined,
    };
    const switchCountAtSave = this.clientSwitchCount;

    saveSettings({
      request: this.api.updateOrphanedFilesConfig(clientId, dto),
      toast: this.toast,
      saving: this.orphanedFilesSaving,
      saved: this.orphanedFilesSaved,
      successMessage: 'Orphaned files settings saved',
      onSaved: () => {
        this.orphanedFilesSnapshots.update(s => ({ ...s, [clientId]: JSON.stringify(savedModel) }));
        if (this.selectedClientId() === clientId) {
          this.applySavedClientModel(this.orphanedFilesModel, this.orphanedFilesDirtyTracker, switchCountAtSave, m, savedModel);
        }
      },
    });
  }

  // --- Global config save ---

  save(): void {
    if (!this.config) {
      return;
    }

    const m = this.model();
    const jobSchedule = { every: m.scheduleEvery ?? 5, type: m.scheduleUnit };
    const cronExpression = m.useAdvancedScheduling
      ? m.cronExpression
      : generateCronExpression(jobSchedule);

    const config = {
      enabled: m.enabled,
      cronExpression,
      useAdvancedScheduling: m.useAdvancedScheduling,
      ignoredDownloads: m.ignoredDownloads,
    };

    saveSettings({
      request: this.api.updateConfig(config),
      toast: this.toast,
      saving: this.saving,
      saved: this.saved,
      successMessage: 'Download cleaner settings saved',
      onSaved: () => applySavedModel(this.model, this.dirtyTracker, m, { ...m, cronExpression }),
    });
  }

  hasPendingChanges(): boolean {
    return this.dirty() || this.unlinkedDirty() || this.deadTorrentDirty() || this.orphanedFilesDirty()
      || this.hasUncommittedInputs()
      || !!this.seedingRuleModal()?.hasPendingChanges();
  }
}
