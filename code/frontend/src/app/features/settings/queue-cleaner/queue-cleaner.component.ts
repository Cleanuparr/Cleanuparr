import { Component, ChangeDetectionStrategy, inject, signal, computed, viewChild, viewChildren, effect, untracked } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { form, applyWhen, required, min, max, validate, disabled, FormField } from '@angular/forms/signals';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import {
  CardComponent, ButtonComponent, InputComponent, ToggleComponent,
  NumberInputComponent, SelectComponent, ChipInputComponent, AccordionComponent,
  BadgeComponent, EmptyStateComponent, LoadingStateComponent,
  type SelectOption,
} from '@ui';
import { NgIcon } from '@ng-icons/core';
import { QueueCleanerApi } from '@core/api/queue-cleaner.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { QueueCleanerConfig, ScheduleOptions } from '@shared/models/queue-cleaner-config.model';
import { StallRule, SlowRule } from '@shared/models/queue-rule.model';
import { SlowRuleModalComponent } from './slow-rule-modal.component';
import { StallRuleModalComponent } from './stall-rule-modal.component';
import { ScheduleUnit, PatternMode } from '@shared/models/enums';
import { HasPendingChanges } from '@core/guards/pending-changes.guard';
import { applySavedModel, syncCronOnAdvancedSwitch, createSettingsResource, saveSettings } from '@shared/utils/settings-resource.util';
import { createDirtyTracker } from '@shared/utils/dirty-tracker.util';
import { HiddenFieldRule, isNumberInRange, restoreHiddenFields } from '@shared/utils/hidden-field-restore.util';
import { generateCronExpression, resolveSchedule, scheduleSnapshot } from '@shared/utils/schedule.util';
import { analyzeCoverage } from './coverage-analysis.util';

const PATTERN_MODE_OPTIONS: SelectOption[] = [
  { label: 'Exclude', value: PatternMode.Exclude },
  { label: 'Include', value: PatternMode.Include },
];

const SCHEDULE_UNIT_OPTIONS: SelectOption[] = [
  { label: 'Seconds', value: ScheduleUnit.Seconds },
  { label: 'Minutes', value: ScheduleUnit.Minutes },
  { label: 'Hours', value: ScheduleUnit.Hours },
];

interface QueueCleanerFormModel {
  enabled: boolean;
  useAdvancedScheduling: boolean;
  cronExpression: string;
  scheduleEvery: number;
  scheduleUnit: ScheduleUnit;
  ignoredDownloads: string[];
  processNoContentId: boolean;
  failedMaxStrikes: number | null;
  failedIgnorePrivate: boolean;
  failedDeletePrivate: boolean;
  failedSkipNotFound: boolean;
  failedPatterns: string[];
  failedPatternMode: PatternMode;
  failedChangeCategory: boolean;
  failedForceImport: boolean;
  failedForceImportMaxTries: number | null;
  metadataMaxStrikes: number | null;
  erroredMaxStrikes: number | null;
  erroredIgnorePrivate: boolean;
  erroredDeletePrivate: boolean;
  erroredChangeCategory: boolean;
}

/**
 * Every strike limit shares one rule: 0 disables the check and 3 is the lowest enabled value.
 * The API rejects 1 and 2, so without this the form saves a value the server refuses.
 */
function strikeLimitError(strikes: number | null): { kind: string; message: string } | undefined {
  return strikes !== null && strikes > 0 && strikes < 3
    ? { kind: 'min', message: 'Minimum value is 3 (or 0 to disable)' }
    : undefined;
}

function isValidStrikeLimit(strikes: number | null): boolean {
  return isNumberInRange(strikes, 0, 5000) && strikeLimitError(strikes) === undefined;
}

@Component({
  selector: 'app-queue-cleaner',
  standalone: true,
  imports: [
    PageHeaderComponent, CardComponent, ButtonComponent, InputComponent,
    ToggleComponent, NumberInputComponent, SelectComponent, ChipInputComponent,
    AccordionComponent, BadgeComponent, EmptyStateComponent, LoadingStateComponent,
    NgIcon, FormField, SlowRuleModalComponent, StallRuleModalComponent,
  ],
  templateUrl: './queue-cleaner.component.html',
  styleUrl: './queue-cleaner.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QueueCleanerComponent implements HasPendingChanges {
  private readonly api = inject(QueueCleanerApi);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly chipInputs = viewChildren(ChipInputComponent);
  private readonly stallModal = viewChild(StallRuleModalComponent);
  private readonly slowModal = viewChild(SlowRuleModalComponent);

  readonly patternModeOptions = PATTERN_MODE_OPTIONS;
  readonly scheduleUnitOptions = SCHEDULE_UNIT_OPTIONS;
  private readonly settings = createSettingsResource({
    load: () => this.api.getConfig(),
    errorMessage: 'Failed to load queue cleaner settings',
  });
  private readonly configResource = this.settings.resource;
  private readonly stallRulesResource = rxResource({
    stream: () => this.api.getStallRules(),
    defaultValue: [] as StallRule[],
  });
  private readonly slowRulesResource = rxResource({
    stream: () => this.api.getSlowRules(),
    defaultValue: [] as SlowRule[],
  });

  readonly loader = this.settings.loader;
  readonly loadError = this.settings.loadError;
  readonly saving = signal(false);
  readonly saved = signal(false);

  private readonly model = signal<QueueCleanerFormModel>({
    enabled: false,
    useAdvancedScheduling: false,
    cronExpression: '',
    scheduleEvery: 5,
    scheduleUnit: ScheduleUnit.Minutes,
    ignoredDownloads: [],
    processNoContentId: false,
    failedMaxStrikes: 3,
    failedIgnorePrivate: false,
    failedDeletePrivate: false,
    failedSkipNotFound: false,
    failedPatterns: [],
    failedPatternMode: PatternMode.Exclude,
    failedChangeCategory: false,
    failedForceImport: false,
    failedForceImportMaxTries: 3,
    metadataMaxStrikes: 3,
    erroredMaxStrikes: 0,
    erroredIgnorePrivate: false,
    erroredDeletePrivate: false,
    erroredChangeCategory: false,
  });

  readonly jobDetailsVisible = computed(() => this.model().enabled);
  private readonly basicScheduleVisible = computed(() => this.jobDetailsVisible() && !this.model().useAdvancedScheduling);
  readonly cronScheduleVisible = computed(() => this.jobDetailsVisible() && this.model().useAdvancedScheduling);

  readonly failedSubFieldsDisabled = computed(() => this.model().failedMaxStrikes === 0);

  readonly failedDeletePrivateDisabled = computed(() =>
    this.failedSubFieldsDisabled() || this.model().failedIgnorePrivate
  );

  readonly erroredSubFieldsDisabled = computed(() => this.model().erroredMaxStrikes === 0);

  readonly erroredDeletePrivateDisabled = computed(() =>
    this.erroredSubFieldsDisabled() || this.model().erroredIgnorePrivate
  );

  readonly qcForm = form(this.model, (p) => {
    applyWhen(p.failedMaxStrikes, () => this.jobDetailsVisible(), (strikes) => {
      required(strikes, { message: 'This field is required' });
      min(strikes, 0, { message: 'Value cannot be negative' });
      max(strikes, 5000, { message: 'Value cannot exceed 5000' });
      validate(strikes, ({ value }) => strikeLimitError(value()));
    });

    applyWhen(p.failedForceImportMaxTries, () => this.jobDetailsVisible(), (tries) => {
      required(tries, { message: 'This field is required' });
      min(tries, 1, { message: 'Value must be at least 1' });
      max(tries, 5000, { message: 'Value cannot exceed 5000' });
    });

    applyWhen(p.metadataMaxStrikes, () => this.jobDetailsVisible(), (strikes) => {
      required(strikes, { message: 'This field is required' });
      min(strikes, 0, { message: 'Value cannot be negative' });
      max(strikes, 5000, { message: 'Value cannot exceed 5000' });
      validate(strikes, ({ value }) => strikeLimitError(value()));
    });

    applyWhen(p.erroredMaxStrikes, () => this.jobDetailsVisible(), (strikes) => {
      required(strikes, { message: 'This field is required' });
      min(strikes, 0, { message: 'Value cannot be negative' });
      max(strikes, 5000, { message: 'Value cannot exceed 5000' });
      validate(strikes, ({ value }) => strikeLimitError(value()));
    });

    applyWhen(p.scheduleEvery, () => this.basicScheduleVisible(), (scheduleEvery) => {
      validate(scheduleEvery, ({ value, valueOf }) => {
        const options = ScheduleOptions[valueOf(p.scheduleUnit)] ?? [];
        return options.includes(value()) ? undefined : { kind: 'schedule', message: 'Please select a value' };
      });
    });

    applyWhen(p.cronExpression, () => this.cronScheduleVisible(), (cronExpression) => {
      validate(cronExpression, ({ value }) => {
        return !value().trim()
          ? { kind: 'required', message: 'Cron expression is required' }
          : undefined;
      });
    });

    applyWhen(p.failedPatterns, () => this.jobDetailsVisible(), (failedPatterns) => {
      validate(failedPatterns, ({ value, valueOf }) => {
        if (valueOf(p.failedMaxStrikes) === 0) {
          return undefined;
        }
        return valueOf(p.failedPatternMode) === PatternMode.Include && value().length === 0
          ? { kind: 'required', message: 'At least one pattern is required when using Include mode' }
          : undefined;
      });
    });

    disabled(p.failedIgnorePrivate, () => this.model().failedMaxStrikes === 0);
    disabled(p.failedChangeCategory, () => this.model().failedMaxStrikes === 0);
    disabled(p.failedDeletePrivate, () => this.failedDeletePrivateDisabled());
    disabled(p.failedSkipNotFound, () => this.model().failedMaxStrikes === 0);
    disabled(p.failedPatternMode, () => this.model().failedMaxStrikes === 0);
    disabled(p.failedPatterns, () => this.model().failedMaxStrikes === 0);
    disabled(p.failedForceImportMaxTries, () => !this.model().failedForceImport);

    disabled(p.erroredIgnorePrivate, () => this.erroredSubFieldsDisabled());
    disabled(p.erroredChangeCategory, () => this.erroredSubFieldsDisabled());
    disabled(p.erroredDeletePrivate, () => this.erroredDeletePrivateDisabled());
  });

  readonly scheduleIntervalOptions = computed(() => {
    const values = ScheduleOptions[this.model().scheduleUnit] ?? [];
    return values.map(v => ({ label: `${v}`, value: v }));
  });

  // UI-only expansion state
  readonly failedExpanded = signal(false);
  readonly metadataExpanded = signal(false);
  readonly erroredExpanded = signal(false);

  // Stall rules
  readonly stallRules = computed(() => (this.stallRulesResource.hasValue() ? this.stallRulesResource.value() : []));
  readonly stallRulesLoading = computed(() => this.stallRulesResource.isLoading());
  readonly stallExpanded = signal(false);
  readonly stallModalVisible = signal(false);
  readonly editingStallRule = signal<StallRule | null>(null);

  // Slow rules
  readonly slowRules = computed(() => (this.slowRulesResource.hasValue() ? this.slowRulesResource.value() : []));
  readonly slowRulesLoading = computed(() => this.slowRulesResource.isLoading());
  readonly slowExpanded = signal(false);
  readonly slowModalVisible = signal(false);
  readonly editingSlowRule = signal<SlowRule | null>(null);

  readonly usenetExpanded = signal(false);

  private readonly dirtyTracker = createDirtyTracker(this.model, scheduleSnapshot);
  readonly dirty = this.dirtyTracker.dirty;

  private readonly hiddenFieldRules: HiddenFieldRule<QueueCleanerFormModel>[] = [
    {
      isVisible: () => this.jobDetailsVisible(),
      isValid: (m) => isValidStrikeLimit(m.failedMaxStrikes),
      restore: (m, saved) => ({ ...m, failedMaxStrikes: saved.failedMaxStrikes }),
    },
    {
      isVisible: () => this.jobDetailsVisible(),
      isValid: (m) => m.failedMaxStrikes === 0 || m.failedPatternMode !== PatternMode.Include || m.failedPatterns.length > 0,
      restore: (m, saved) => ({
        ...m,
        failedPatternMode: saved.failedPatternMode,
        failedPatterns: [...saved.failedPatterns],
      }),
    },
    {
      // Include mode without patterns is only valid, and only saved, with the limit at 0.
      isVisible: () => this.jobDetailsVisible(),
      isValid: (m) => m.failedMaxStrikes === 0 || m.failedPatternMode !== PatternMode.Include || m.failedPatterns.length > 0,
      restore: (m, saved) => ({ ...m, failedMaxStrikes: saved.failedMaxStrikes }),
    },
    {
      isVisible: () => this.jobDetailsVisible() && this.model().failedForceImport,
      isValid: (m) => isNumberInRange(m.failedForceImportMaxTries, 1, 5000),
      restore: (m, saved) => ({ ...m, failedForceImportMaxTries: saved.failedForceImportMaxTries }),
    },
    {
      isVisible: () => this.jobDetailsVisible(),
      isValid: (m) => isValidStrikeLimit(m.metadataMaxStrikes),
      restore: (m, saved) => ({ ...m, metadataMaxStrikes: saved.metadataMaxStrikes }),
    },
    {
      isVisible: () => this.jobDetailsVisible(),
      isValid: (m) => isValidStrikeLimit(m.erroredMaxStrikes),
      restore: (m, saved) => ({ ...m, erroredMaxStrikes: saved.erroredMaxStrikes }),
    },
    {
      isVisible: () => this.cronScheduleVisible(),
      isValid: (m) => !m.useAdvancedScheduling || m.cronExpression.trim() !== '',
      restore: (m, saved) => ({ ...m, cronExpression: saved.cronExpression }),
    },
  ];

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

    // These reset effects guard on the current value: model.update always creates a new object,
    // so writing unconditionally would re-trigger the effect forever (infinite loop / page freeze).
    effect(() => {
      const m = this.model();
      if (m.failedIgnorePrivate && m.failedDeletePrivate) {
        untracked(() => this.model.update(mm => ({ ...mm, failedDeletePrivate: false })));
      }
    });

    effect(() => {
      const m = this.model();
      if (m.failedChangeCategory && m.failedDeletePrivate) {
        untracked(() => this.model.update(mm => ({ ...mm, failedDeletePrivate: false })));
      }
    });

    effect(() => {
      const m = this.model();
      if (m.erroredIgnorePrivate && m.erroredDeletePrivate) {
        untracked(() => this.model.update(mm => ({ ...mm, erroredDeletePrivate: false })));
      }
    });

    effect(() => {
      const m = this.model();
      if (m.erroredChangeCategory && m.erroredDeletePrivate) {
        untracked(() => this.model.update(mm => ({ ...mm, erroredDeletePrivate: false })));
      }
    });

    effect(() => {
      const config = this.configResource.hasValue() ? this.configResource.value() : undefined;
      if (!config) {
        return;
      }
      untracked(() => {
        this.config = config;
        const schedule = resolveSchedule(config.cronExpression, ScheduleOptions, {
          every: 5,
          type: ScheduleUnit.Minutes,
        });
        this.model.set({
          enabled: config.enabled,
          useAdvancedScheduling: config.useAdvancedScheduling,
          cronExpression: config.cronExpression,
          scheduleEvery: schedule.every,
          scheduleUnit: schedule.type,
          ignoredDownloads: config.ignoredDownloads ?? [],
          processNoContentId: config.processNoContentId,
          failedMaxStrikes: config.failedImport.maxStrikes,
          failedIgnorePrivate: config.failedImport.ignorePrivate,
          failedDeletePrivate: config.failedImport.deletePrivate,
          failedSkipNotFound: config.failedImport.skipIfNotFoundInClient,
          failedPatterns: config.failedImport.patterns ?? [],
          failedPatternMode: config.failedImport.patternMode ?? PatternMode.Exclude,
          failedChangeCategory: config.failedImport.changeCategory ?? false,
          failedForceImport: config.failedImport.forceImport,
          failedForceImportMaxTries: config.failedImport.forceImportMaxTries,
          metadataMaxStrikes: config.downloadingMetadataMaxStrikes,
          erroredMaxStrikes: config.errored.maxStrikes,
          erroredIgnorePrivate: config.errored.ignorePrivate,
          erroredDeletePrivate: config.errored.deletePrivate,
          erroredChangeCategory: config.errored.changeCategory,
        });
        this.dirtyTracker.markSaved();
      });
    });

    effect(() => {
      const err = this.stallRulesResource.error();
      if (err) {
        this.toast.error(`Failed to load stall rules: ${err.message}`);
      }
    });

    effect(() => {
      const err = this.slowRulesResource.error();
      if (err) {
        this.toast.error(`Failed to load slow rules: ${err.message}`);
      }
    });
  }

  readonly patternLabel = computed(() =>
    this.model().failedPatternMode === PatternMode.Include ? 'Included Patterns' : 'Excluded Patterns'
  );

  readonly patternHint = computed(() =>
    this.model().failedPatternMode === PatternMode.Include
      ? 'Only failed imports containing these patterns will be removed and everything else will be skipped'
      : 'Failed imports containing these patterns will be skipped and everything else will be removed'
  );

  // Coverage analysis
  readonly stallCoverage = computed(() => analyzeCoverage(this.stallRules()));
  readonly slowCoverage = computed(() => analyzeCoverage(this.slowRules()));

  readonly hasUncommittedInputs = computed(() =>
    this.chipInputs().some(c => c.hasUncommittedInput())
  );

  readonly hasErrors = computed(() =>
    this.qcForm().invalid() || this.hasUncommittedInputs()
  );

  private config: QueueCleanerConfig | null = null;

  retry(): void {
    this.settings.retry();
    this.stallRulesResource.reload();
    this.slowRulesResource.reload();
  }

  // Stall rule CRUD
  openStallModal(rule?: StallRule): void {
    this.editingStallRule.set(rule ?? null);
    this.stallModalVisible.set(true);
  }

  reloadStallRules(): void {
    this.stallRulesResource.reload();
  }

  async deleteStallRule(rule: StallRule): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: 'Delete Stall Rule',
      message: `Are you sure you want to delete "${rule.name}"?`,
      confirmLabel: 'Delete',
      destructive: true,
    });
    if (!confirmed || !rule.id) return;
    this.api.deleteStallRule(rule.id).subscribe({
      next: () => {
        this.toast.success('Stall rule deleted');
        this.stallRulesResource.reload();
      },
      error: (err: ApiError) => this.toast.error(err.message),
    });
  }

  // Slow rule CRUD
  openSlowModal(rule?: SlowRule): void {
    this.editingSlowRule.set(rule ?? null);
    this.slowModalVisible.set(true);
  }

  reloadSlowRules(): void {
    this.slowRulesResource.reload();
  }

  async deleteSlowRule(rule: SlowRule): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: 'Delete Slow Rule',
      message: `Are you sure you want to delete "${rule.name}"?`,
      confirmLabel: 'Delete',
      destructive: true,
    });
    if (!confirmed || !rule.id) return;
    this.api.deleteSlowRule(rule.id).subscribe({
      next: () => {
        this.toast.success('Slow rule deleted');
        this.slowRulesResource.reload();
      },
      error: (err: ApiError) => this.toast.error(err.message),
    });
  }

  save(): void {
    if (!this.config) return;

    const current = this.model();
    const m = restoreHiddenFields(current, this.dirtyTracker.lastSaved(), this.hiddenFieldRules);
    if (m !== current) {
      this.model.set(m);
    }
    const jobSchedule = { every: m.scheduleEvery ?? 5, type: m.scheduleUnit };
    const cronExpression = m.useAdvancedScheduling
      ? m.cronExpression
      : generateCronExpression(jobSchedule);

    const config: QueueCleanerConfig = {
      enabled: m.enabled,
      useAdvancedScheduling: m.useAdvancedScheduling,
      cronExpression,
      ignoredDownloads: m.ignoredDownloads,
      processNoContentId: m.processNoContentId,
      failedImport: {
        maxStrikes: m.failedMaxStrikes ?? 3,
        ignorePrivate: m.failedIgnorePrivate,
        deletePrivate: m.failedChangeCategory ? false : m.failedDeletePrivate,
        skipIfNotFoundInClient: m.failedSkipNotFound,
        patterns: m.failedPatterns,
        patternMode: m.failedPatternMode,
        changeCategory: m.failedChangeCategory,
        forceImport: m.failedForceImport,
        forceImportMaxTries: m.failedForceImportMaxTries ?? 3,
      },
      downloadingMetadataMaxStrikes: m.metadataMaxStrikes ?? 3,
      errored: {
        maxStrikes: m.erroredMaxStrikes ?? 0,
        ignorePrivate: m.erroredIgnorePrivate,
        deletePrivate: m.erroredChangeCategory ? false : m.erroredDeletePrivate,
        changeCategory: m.erroredChangeCategory,
      },
    };

    saveSettings({
      request: this.api.updateConfig(config),
      toast: this.toast,
      saving: this.saving,
      saved: this.saved,
      successMessage: 'Queue cleaner settings saved',
      onSaved: () => applySavedModel(this.model, this.dirtyTracker, m, { ...m, cronExpression }),
    });
  }

  hasPendingChanges(): boolean {
    return this.dirty()
      || this.hasUncommittedInputs()
      || !!this.stallModal()?.hasPendingChanges()
      || !!this.slowModal()?.hasPendingChanges();
  }
}
