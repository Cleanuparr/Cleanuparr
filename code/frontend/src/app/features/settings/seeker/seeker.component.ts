import { Component, ChangeDetectionStrategy, inject, signal, computed, effect, untracked, viewChildren } from '@angular/core';
import { form, applyWhen, min, max, required, validate, FormField } from '@angular/forms/signals';
import { DatePipe } from '@angular/common';
import { NgIcon } from '@ng-icons/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import {
  CardComponent, ButtonComponent, ToggleComponent,
  SelectComponent, ChipInputComponent, NumberInputComponent, TimeInputComponent,
  EmptyStateComponent, LoadingStateComponent, BadgeComponent, NewBadgeComponent,
  type SelectOption,
} from '@ui';
import { SeekerApi } from '@core/api/seeker.api';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { UpdateSeekerConfig } from '@shared/models/seeker-config.model';
import { HasPendingChanges } from '@core/guards/pending-changes.guard';
import { ApiError } from '@core/interceptors/error.interceptor';
import { createSettingsResource } from '@shared/utils/settings-resource.util';
import { createDirtyTracker, mergeSaved, SAVED_FLASH_MS } from '@shared/utils/dirty-tracker.util';
import { HiddenFieldRule, isNumberInRange, restoreHiddenFields } from '@shared/utils/hidden-field-restore.util';
import { RadarrReleaseGate, SelectionStrategy, SonarrSearchMode } from '@shared/models/enums';
import { instanceTypeSeverity } from '@shared/utils/instance-display.util';

const INTERVAL_OPTIONS: SelectOption[] = [
  { label: '2 minutes', value: 2 },
  { label: '3 minutes', value: 3 },
  { label: '4 minutes', value: 4 },
  { label: '5 minutes', value: 5 },
  { label: '6 minutes', value: 6 },
  { label: '10 minutes', value: 10 },
  { label: '12 minutes', value: 12 },
  { label: '15 minutes', value: 15 },
  { label: '20 minutes', value: 20 },
  { label: '30 minutes', value: 30 },
  { label: '1 hour', value: 60 },
  { label: '2 hours', value: 120 },
  { label: '3 hours', value: 180 },
  { label: '4 hours', value: 240 },
  { label: '6 hours', value: 360 },
];

const STRATEGY_OPTIONS: SelectOption[] = [
  { label: 'Balanced Weighted', value: SelectionStrategy.BalancedWeighted },
  { label: 'Oldest Search First', value: SelectionStrategy.OldestSearchFirst },
  { label: 'Oldest Search Weighted', value: SelectionStrategy.OldestSearchWeighted },
  { label: 'Newest First', value: SelectionStrategy.NewestFirst },
  { label: 'Newest Weighted', value: SelectionStrategy.NewestWeighted },
  { label: 'Random', value: SelectionStrategy.Random },
  { label: 'Custom Format Gap Weighted', value: SelectionStrategy.CustomFormatGapWeighted },
];

const SONARR_SEARCH_MODE_OPTIONS: SelectOption[] = [
  { label: 'Auto', value: SonarrSearchMode.Auto },
  { label: 'Season', value: SonarrSearchMode.Season },
  { label: 'Episode', value: SonarrSearchMode.Episode },
];

const RADARR_RELEASE_GATE_OPTIONS: SelectOption[] = [
  { label: 'Release dates', value: RadarrReleaseGate.ReleaseDate },
  { label: 'Follow Radarr availability', value: RadarrReleaseGate.ArrAvailability },
];

const STRATEGY_DESCRIPTIONS: Record<SelectionStrategy, string> = {
  [SelectionStrategy.BalancedWeighted]: 'Prioritizes items that are both newly added and haven\'t been searched recently. Good default for most libraries.',
  [SelectionStrategy.OldestSearchFirst]: 'Picks the items Sonarr or Radarr searched longest ago, never-searched items first. Manual searches and other tools count too.',
  [SelectionStrategy.OldestSearchWeighted]: 'Favors items that haven\'t been searched recently, but still gives other items a chance.',
  [SelectionStrategy.NewestFirst]: 'Always picks the most recently added items first. Best for keeping new additions up to date quickly.',
  [SelectionStrategy.NewestWeighted]: 'Favors recently added items, but still gives older items a chance.',
  [SelectionStrategy.Random]: 'Every item has an equal chance of being picked. No prioritization.',
  [SelectionStrategy.CustomFormatGapWeighted]: 'Favors items furthest below their custom format cutoff, while still rotating through items that were searched long ago. Instances without custom format scores use Balanced Weighted.',
};

interface SeekerFormModel {
  searchEnabled: boolean;
  searchInterval: number;
  proactiveSearchEnabled: boolean;
  selectionStrategy: SelectionStrategy;
  useRoundRobin: boolean;
  postReleaseGraceHours: number | null;
  quietHoursEnabled: boolean;
  quietHoursStart: string;
  quietHoursEnd: string;
}

interface InstanceState {
  arrInstanceId: string;
  instanceName: string;
  instanceType: string;
  instanceVersion: number;
  enabled: boolean;
  skipTags: string[];
  includeTags: string[];
  lastProcessedAt?: string;
  arrInstanceEnabled: boolean;
  activeDownloadLimit: number;
  ignoreStruckDownloads: boolean;
  recentGrabWindowHours: number;
  restUnitsEnabled: boolean;
  restMaxDays: number;
  minCycleTimeDays: number;
  monitoredOnly: boolean;
  useCutoff: boolean;
  readsCustomFormatScores: boolean;
  choosesMonitoredOnly: boolean;
  useCustomFormatScore: boolean;
  sonarrSearchMode: SonarrSearchMode;
  radarrReleaseGate: RadarrReleaseGate;
}

interface SeekerSnapshot {
  settings: SeekerFormModel;
  instances: InstanceState[];
}

@Component({
  selector: 'app-seeker',
  standalone: true,
  imports: [
    PageHeaderComponent, CardComponent, ButtonComponent,
    ToggleComponent, SelectComponent, ChipInputComponent, NumberInputComponent, TimeInputComponent,
    EmptyStateComponent, LoadingStateComponent, BadgeComponent, NewBadgeComponent, DatePipe, FormField, NgIcon,
  ],
  templateUrl: './seeker.component.html',
  styleUrl: './seeker.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SeekerComponent implements HasPendingChanges {
  private readonly api = inject(SeekerApi);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly chipInputs = viewChildren(ChipInputComponent);

  private readonly settings = createSettingsResource({
    load: () => this.api.getConfig(),
    errorMessage: 'Failed to load seeker settings',
  });
  private readonly configResource = this.settings.resource;

  readonly intervalOptions = INTERVAL_OPTIONS;
  readonly strategyOptions = STRATEGY_OPTIONS;
  readonly sonarrSearchModeOptions = SONARR_SEARCH_MODE_OPTIONS;
  readonly radarrReleaseGateOptions = RADARR_RELEASE_GATE_OPTIONS;
  readonly loader = this.settings.loader;
  readonly loadError = this.settings.loadError;
  readonly saving = signal(false);
  readonly saved = signal(false);

  // Scalar settings live in a Signal Forms model; the per-instance array stays a
  // signal (one-way bound rows with imperative updates) and is not a form field.
  private readonly model = signal<SeekerFormModel>({
    searchEnabled: true,
    searchInterval: 2,
    proactiveSearchEnabled: false,
    selectionStrategy: SelectionStrategy.BalancedWeighted,
    useRoundRobin: true,
    postReleaseGraceHours: 6,
    quietHoursEnabled: false,
    quietHoursStart: '23:00',
    quietHoursEnd: '07:00',
  });

  readonly searchVisible = computed(() => this.model().searchEnabled);
  readonly proactiveSearchVisible = computed(() => this.searchVisible() && this.model().proactiveSearchEnabled);
  readonly quietHoursVisible = computed(() => this.proactiveSearchVisible() && this.model().quietHoursEnabled);

  readonly seekerForm = form(this.model, (p) => {
    applyWhen(p.postReleaseGraceHours, () => this.proactiveSearchVisible(), (grace) => {
      min(grace, 0);
      max(grace, 72);
    });
    applyWhen(p.quietHoursStart, () => this.quietHoursVisible(), (start) => {
      required(start, { message: 'Start time is required' });
    });
    applyWhen(p.quietHoursEnd, () => this.quietHoursVisible(), (end) => {
      required(end, { message: 'End time is required' });
      validate(end, ({ valueOf }) =>
        valueOf(p.quietHoursStart) === valueOf(p.quietHoursEnd)
          ? { kind: 'sameTime', message: 'Start and end must differ' }
          : undefined);
    });
  });

  readonly instances = signal<InstanceState[]>([]);

  readonly instancesVisible = computed(() => this.proactiveSearchVisible() && this.instances().length > 0);

  readonly strategyDescription = computed(() => STRATEGY_DESCRIPTIONS[this.model().selectionStrategy] ?? '');

  readonly instanceError = computed(() => {
    if (this.instancesVisible() && !this.instances().some(i => i.enabled)) {
      return 'At least one instance must be enabled when proactive search is enabled';
    }
    return undefined;
  });

  readonly hasUncommittedInputs = computed(() =>
    this.chipInputs().some(c => c.hasUncommittedInput())
  );

  readonly hasErrors = computed(() =>
    this.seekerForm().invalid() || !!this.instanceError() || this.hasUncommittedInputs()
  );

  private readonly snapshotSource = computed<SeekerSnapshot>(() => ({ settings: this.model(), instances: this.instances() }));
  private readonly dirtyTracker = createDirtyTracker(this.snapshotSource, ({ settings, instances }) => ({
    ...settings,
    instances: [...instances].sort((a, b) => a.arrInstanceId.localeCompare(b.arrInstanceId)),
  }));
  readonly dirty = this.dirtyTracker.dirty;

  private readonly hiddenFieldRules: HiddenFieldRule<SeekerSnapshot>[] = [
    {
      isVisible: () => this.proactiveSearchVisible(),
      isValid: (snapshot) => isNumberInRange(snapshot.settings.postReleaseGraceHours, 0, 72),
      restore: (snapshot, saved) => ({
        ...snapshot,
        settings: { ...snapshot.settings, postReleaseGraceHours: saved.settings.postReleaseGraceHours },
      }),
    },
    {
      isVisible: () => this.quietHoursVisible(),
      isValid: (snapshot) => snapshot.settings.quietHoursStart !== '',
      restore: (snapshot, saved) => ({
        ...snapshot,
        settings: { ...snapshot.settings, quietHoursStart: saved.settings.quietHoursStart },
      }),
    },
    {
      isVisible: () => this.quietHoursVisible(),
      isValid: (snapshot) => snapshot.settings.quietHoursEnd !== ''
        && snapshot.settings.quietHoursEnd !== snapshot.settings.quietHoursStart,
      restore: (snapshot, saved) => ({
        ...snapshot,
        settings: { ...snapshot.settings, quietHoursEnd: saved.settings.quietHoursEnd },
      }),
    },
    {
      isVisible: () => this.searchVisible(),
      isValid: (snapshot) => !snapshot.settings.proactiveSearchEnabled
        || snapshot.instances.some((instance) => instance.enabled),
      restore: (snapshot, saved) => {
        const savedEnabled = new Map(saved.instances.map((instance) => [instance.arrInstanceId, instance.enabled]));
        return {
          settings: { ...snapshot.settings, proactiveSearchEnabled: saved.settings.proactiveSearchEnabled },
          instances: snapshot.instances.map((instance) => ({
            ...instance,
            enabled: savedEnabled.get(instance.arrInstanceId) ?? instance.enabled,
          })),
        };
      },
    },
  ];

  constructor() {
    effect(() => {
      const config = this.configResource.hasValue() ? this.configResource.value() : undefined;
      if (!config) {
        return;
      }
      untracked(() => {
        this.model.set({
          searchEnabled: config.searchEnabled,
          searchInterval: config.searchInterval,
          proactiveSearchEnabled: config.proactiveSearchEnabled,
          selectionStrategy: config.selectionStrategy,
          useRoundRobin: config.useRoundRobin,
          postReleaseGraceHours: config.postReleaseGraceHours,
          quietHoursEnabled: config.quietHoursEnabled,
          quietHoursStart: config.quietHoursStart.slice(0, 5),
          quietHoursEnd: config.quietHoursEnd.slice(0, 5),
        });
        this.instances.set(config.instances.map(i => ({
          arrInstanceId: i.arrInstanceId,
          instanceName: i.instanceName,
          instanceType: i.instanceType,
          instanceVersion: i.instanceVersion,
          enabled: i.enabled,
          skipTags: [...i.skipTags],
          includeTags: [...i.includeTags],
          lastProcessedAt: i.lastProcessedAt,
          arrInstanceEnabled: i.arrInstanceEnabled,
          activeDownloadLimit: i.activeDownloadLimit,
          ignoreStruckDownloads: i.ignoreStruckDownloads,
          recentGrabWindowHours: i.recentGrabWindowHours,
          restUnitsEnabled: i.restUnitsEnabled,
          restMaxDays: i.restMaxDays,
          minCycleTimeDays: i.minCycleTimeDays,
          monitoredOnly: i.monitoredOnly,
          useCutoff: i.useCutoff,
          readsCustomFormatScores: i.readsCustomFormatScores,
          choosesMonitoredOnly: i.choosesMonitoredOnly,
          useCustomFormatScore: i.useCustomFormatScore,
          sonarrSearchMode: i.sonarrSearchMode,
          radarrReleaseGate: i.radarrReleaseGate,
        })));
        this.dirtyTracker.markSaved();
      });
    });
  }

  retry(): void {
    this.settings.retry();
  }

  readonly confirmRoundRobin = (newValue: boolean): Promise<boolean> => {
    if (!newValue) {
      return this.confirm.confirm({
        title: 'Disable Round Robin',
        message: 'Disabling round robin will trigger a search for each enabled arr instance per run. This could result in too many requests to your indexers and potentially get you banned.',
        confirmLabel: 'Disable',
        destructive: true,
      });
    }
    return Promise.resolve(true);
  };

  patchInstance(index: number, patch: Partial<InstanceState>): void {
    this.instances.update(instances =>
      instances.map((instance, i) => (i === index ? { ...instance, ...patch } : instance))
    );
  }

  toggleInstance(index: number): void {
    this.patchInstance(index, { enabled: !this.instances()[index].enabled });
  }

  // The inputs clear to null.
  // The config needs a number.
  updateInstanceActiveDownloadLimit(index: number, limit: number | null): void {
    this.patchInstance(index, { activeDownloadLimit: limit ?? 3 });
  }

  updateInstanceMinCycleTimeDays(index: number, days: number | null): void {
    this.patchInstance(index, { minCycleTimeDays: days ?? 7 });
  }

  updateInstanceRecentGrabWindowHours(index: number, hours: number | null): void {
    this.patchInstance(index, { recentGrabWindowHours: hours ?? 24 });
  }

  updateInstanceRestUnitsEnabled(index: number, enabled: boolean): void {
    this.patchInstance(index, { restUnitsEnabled: enabled });
  }

  updateInstanceRestMaxDays(index: number, days: number | null): void {
    this.patchInstance(index, { restMaxDays: days ?? 30 });
  }

  updateInstanceSonarrSearchMode(index: number, mode: unknown): void {
    this.patchInstance(index, { sonarrSearchMode: mode as SonarrSearchMode });
  }

  searchesEpisodes(instance: InstanceState): boolean {
    return instance.instanceType === 'Sonarr' || (instance.instanceType === 'Whisparr' && instance.instanceVersion === 2);
  }

  readsCustomFormatScores(instance: InstanceState): boolean {
    return instance.readsCustomFormatScores;
  }

  choosesMonitoredOnly(instance: InstanceState): boolean {
    return instance.choosesMonitoredOnly;
  }

  updateInstanceRadarrReleaseGate(index: number, gate: unknown): void {
    this.patchInstance(index, { radarrReleaseGate: gate as RadarrReleaseGate });
  }

  getInstanceIcon(instanceType: string): string {
    return `icons/ext/${instanceType.toLowerCase()}-light.svg`;
  }

  readonly getInstanceTypeSeverity = instanceTypeSeverity;

  save(): void {
    const current = this.snapshotSource();
    const restored = restoreHiddenFields(current, this.dirtyTracker.lastSaved(), this.hiddenFieldRules);
    if (restored !== current) {
      this.model.set(restored.settings);
      this.instances.set(restored.instances);
    }
    const m = restored.settings;
    const searchInterval = m.searchInterval ?? 2;
    const postReleaseGraceHours = m.postReleaseGraceHours ?? 6;
    const savedModel: SeekerFormModel = { ...m, searchInterval, postReleaseGraceHours };
    const config: UpdateSeekerConfig = {
      searchEnabled: m.searchEnabled,
      searchInterval,
      proactiveSearchEnabled: m.proactiveSearchEnabled,
      selectionStrategy: m.selectionStrategy,
      useRoundRobin: m.useRoundRobin,
      postReleaseGraceHours,
      quietHoursEnabled: m.quietHoursEnabled,
      quietHoursStart: m.quietHoursStart || '23:00',
      quietHoursEnd: m.quietHoursEnd || '07:00',
      instances: restored.instances.map(i => ({
        arrInstanceId: i.arrInstanceId,
        enabled: i.enabled,
        skipTags: i.skipTags,
        includeTags: i.includeTags,
        activeDownloadLimit: i.activeDownloadLimit,
        ignoreStruckDownloads: i.ignoreStruckDownloads,
        recentGrabWindowHours: i.recentGrabWindowHours,
        restUnitsEnabled: i.restUnitsEnabled,
        restMaxDays: i.restMaxDays,
        minCycleTimeDays: i.minCycleTimeDays,
        monitoredOnly: i.monitoredOnly,
        useCutoff: i.useCutoff,
        useCustomFormatScore: i.useCustomFormatScore,
        sonarrSearchMode: i.sonarrSearchMode,
        radarrReleaseGate: i.radarrReleaseGate,
      })),
    };

    const savedSnapshot = { settings: savedModel, instances: restored.instances };
    this.saving.set(true);
    this.api.updateConfig(config).subscribe({
      next: () => {
        this.model.update((current) => mergeSaved(current, m, savedModel));
        this.toast.success('Seeker settings saved');
        this.saving.set(false);
        this.saved.set(true);
        setTimeout(() => this.saved.set(false), SAVED_FLASH_MS);
        this.dirtyTracker.markSaved(savedSnapshot);
      },
      error: (err: ApiError) => {
        this.toast.error(err.message);
        this.saving.set(false);
      },
    });
  }

  hasPendingChanges(): boolean {
    return this.dirty() || this.hasUncommittedInputs();
  }
}
