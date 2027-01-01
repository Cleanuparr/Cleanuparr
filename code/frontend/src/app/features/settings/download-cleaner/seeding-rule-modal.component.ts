import { Component, ChangeDetectionStrategy, inject, signal, computed, effect, untracked, input, model, output, viewChildren } from '@angular/core';
import { form, required, min, minLength, validate, FormField } from '@angular/forms/signals';
import {
  ModalComponent, InputComponent, SelectComponent, ChipInputComponent,
  NumberInputComponent, ToggleComponent, ButtonComponent,
  type SelectOption,
} from '@ui';
import { DownloadCleanerApi } from '@core/api/download-cleaner.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ToastService } from '@core/services/toast.service';
import { SeedingRule } from '@shared/models/download-cleaner-config.model';
import { SeedingRuleAction, TorrentPrivacyType } from '@shared/models/enums';

interface SeedingRuleFormModel {
  name: string;
  categories: string[];
  trackerPatterns: string[];
  tagsAny: string[];
  tagsAll: string[];
  privacyType: TorrentPrivacyType;
  maxRatio: number | null;
  minSeedTime: number | null;
  maxSeedTime: number | null;
  minSeeders: number | null;
  maxInactiveDays: number | null;
  action: SeedingRuleAction;
  deleteSourceFiles: boolean;
}

const PRIVACY_TYPE_OPTIONS: SelectOption[] = [
  { label: 'Public', value: TorrentPrivacyType.Public },
  { label: 'Private', value: TorrentPrivacyType.Private },
  { label: 'Both', value: TorrentPrivacyType.Both },
];

const ACTION_OPTIONS: SelectOption[] = [
  { label: 'Delete', value: SeedingRuleAction.Delete },
  { label: 'Stop', value: SeedingRuleAction.Stop },
];

@Component({
  selector: 'app-seeding-rule-modal',
  standalone: true,
  imports: [
    ModalComponent, InputComponent, SelectComponent, ChipInputComponent,
    NumberInputComponent, ToggleComponent, ButtonComponent, FormField,
  ],
  templateUrl: './seeding-rule-modal.component.html',
  styleUrl: './seeding-rule-modal.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SeedingRuleModalComponent {
  private readonly api = inject(DownloadCleanerApi);
  private readonly toast = inject(ToastService);

  readonly rule = input<SeedingRule | null>(null);
  readonly visible = model(false);
  readonly clientId = input<string | null>(null);
  readonly isTagFilterableClient = input(false);
  readonly isSelectedClientTransmission = input(false);
  /** Client can only delete: no Stop action, always deletes files, no tracker or privacy filters. */
  readonly restrictedSeedingClient = input(false);
  readonly isSeedersFilterableClient = input(false);
  readonly isInactivityFilterableClient = input(false);
  readonly saved = output<void>();

  readonly privacyTypeOptions = PRIVACY_TYPE_OPTIONS;
  readonly actionOptions = computed(() => this.restrictedSeedingClient()
    ? ACTION_OPTIONS.filter(o => o.value === SeedingRuleAction.Delete)
    : ACTION_OPTIONS);

  readonly isDeleteAction = computed(() => this.model().action === SeedingRuleAction.Delete);

  /** Min seed time only delays a removal triggered by max ratio, so it is meaningless without one. */
  readonly isMaxRatioEnabled = computed(() => (this.model().maxRatio ?? -1) >= 0);

  private readonly ruleChipInputs = viewChildren<ChipInputComponent>('ruleChipInput');
  readonly hasUncommittedInputs = computed(() =>
    this.ruleChipInputs().some(c => c.hasUncommittedInput())
  );

  readonly saving = signal(false);

  /** JSON snapshot of the model as loaded when the modal opened, for dirty tracking. */
  private readonly openSnapshot = signal('');
  readonly hasPendingChanges = computed(() =>
    this.visible() && (JSON.stringify(this.model()) !== this.openSnapshot() || this.hasUncommittedInputs()));

  private readonly defaults: SeedingRuleFormModel = {
    name: '', categories: [], trackerPatterns: [], tagsAny: [], tagsAll: [],
    privacyType: TorrentPrivacyType.Public, maxRatio: -1, minSeedTime: 0,
    maxSeedTime: -1, minSeeders: 0, maxInactiveDays: -1, action: SeedingRuleAction.Delete,
    deleteSourceFiles: true,
  };
  readonly model = signal<SeedingRuleFormModel>({ ...this.defaults });
  readonly form = form(this.model, (p) => {
    required(p.name, { message: 'Name is required' });
    minLength(p.categories, 1, { message: 'At least one category is required' });
    min(p.maxRatio, -1);
    min(p.minSeedTime, 0);
    min(p.maxSeedTime, -1);
    min(p.minSeeders, 0);
    min(p.maxInactiveDays, -1);
    validate(p.maxSeedTime, () => {
      const m = this.model();
      return (m.maxRatio ?? -1) < 0 && (m.maxSeedTime ?? -1) < 0
        ? { kind: 'disabled', message: 'Both max ratio and max seed time cannot be disabled at the same time' }
        : undefined;
    });
  });

  readonly disabledError = computed(() =>
    this.form.maxSeedTime().errors().find(e => e.kind === 'disabled')?.message
  );

  constructor() {
    // Populate the form from the input rule (or defaults) each time the modal opens.
    effect(() => {
      if (!this.visible()) {
        return;
      }
      const r = untracked(() => this.rule());
      untracked(() => {
        const next: SeedingRuleFormModel = r ? {
          name: r.name,
          categories: [...(r.categories ?? [])],
          trackerPatterns: [...(r.trackerPatterns ?? [])],
          tagsAny: [...(r.tagsAny ?? [])],
          tagsAll: [...(r.tagsAll ?? [])],
          privacyType: r.privacyType,
          maxRatio: r.maxRatio,
          minSeedTime: r.minSeedTime,
          maxSeedTime: r.maxSeedTime,
          minSeeders: r.minSeeders ?? 0,
          maxInactiveDays: r.maxInactiveDays ?? -1,
          action: r.action,
          deleteSourceFiles: r.deleteSourceFiles,
        } : { ...this.defaults };
        this.model.set(next);
        this.form().reset();
        this.openSnapshot.set(JSON.stringify(next));
      });
    });
  }

  save(): void {
    if (this.form().invalid()) {
      this.form().markAsTouched();
      return;
    }
    if (this.hasUncommittedInputs()) {
      return;
    }
    const clientId = this.clientId();
    if (!clientId) {
      return;
    }

    const m = this.model();
    const restricted = this.restrictedSeedingClient();
    const sanitize = (list: string[]) => list.map(s => s.trim()).filter(s => s.length > 0);

    const dto: Partial<SeedingRule> = {
      name: m.name.trim(),
      categories: sanitize(m.categories),
      trackerPatterns: restricted ? [] : sanitize(m.trackerPatterns),
      tagsAny: sanitize(m.tagsAny),
      tagsAll: sanitize(m.tagsAll),
      privacyType: restricted ? TorrentPrivacyType.Public : m.privacyType,
      maxRatio: m.maxRatio ?? -1,
      minSeedTime: m.minSeedTime ?? 0,
      maxSeedTime: m.maxSeedTime ?? -1,
      minSeeders: m.minSeeders ?? 0,
      maxInactiveDays: m.maxInactiveDays ?? -1,
      action: restricted ? SeedingRuleAction.Delete : m.action,
      deleteSourceFiles: restricted ? true : m.deleteSourceFiles,
    };

    const editing = this.rule();
    const request = editing?.id
      ? this.api.updateSeedingRule(editing.id, dto)
      : this.api.createSeedingRule(clientId, dto);

    this.saving.set(true);
    request.subscribe({
      next: () => {
        this.toast.success(editing ? 'Seeding rule updated' : 'Seeding rule created');
        this.saving.set(false);
        this.visible.set(false);
        this.saved.emit();
      },
      error: (err: ApiError) => {
        this.toast.error(err.message);
        this.saving.set(false);
      },
    });
  }
}
