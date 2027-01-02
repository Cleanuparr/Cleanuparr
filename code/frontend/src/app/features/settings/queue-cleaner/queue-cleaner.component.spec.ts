import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { By } from '@angular/platform-browser';
import { Observable, Subject, of, throwError } from 'rxjs';
import { QueueCleanerApi } from '@core/api/queue-cleaner.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { QueueCleanerConfig } from '@shared/models/queue-cleaner-config.model';
import { SlowRule, StallRule } from '@shared/models/queue-rule.model';
import { PatternMode, QueueRuleContentType, ScheduleUnit, TorrentPrivacyType } from '@shared/models/enums';
import { QueueCleanerComponent } from './queue-cleaner.component';
import { StallRuleModalComponent } from './stall-rule-modal.component';
import { SlowRuleModalComponent } from './slow-rule-modal.component';

const CONFIG: QueueCleanerConfig = {
  enabled: true,
  cronExpression: '0 0/10 * ? * * *',
  useAdvancedScheduling: false,
  ignoredDownloads: ['ignored-hash'],
  processNoContentId: true,
  failedImport: {
    maxStrikes: 4,
    ignorePrivate: false,
    deletePrivate: true,
    skipIfNotFoundInClient: true,
    patterns: ['unpack'],
    changeCategory: false,
    forceImport: false,
    forceImportMaxTries: 3,
  },
  downloadingMetadataMaxStrikes: 6,
  errored: { maxStrikes: 0, ignorePrivate: false, deletePrivate: false, changeCategory: false },
};

const STALL_RULES: StallRule[] = [
  {
    id: 'stall-1',
    name: 'Everything stalled',
    enabled: true,
    maxStrikes: 3,
    privacyType: TorrentPrivacyType.Both,
    contentType: QueueRuleContentType.All,
    minCompletionPercentage: 0,
    maxCompletionPercentage: 100,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: true,
  },
];

const SLOW_RULES: SlowRule[] = [
  {
    id: 'slow-1',
    name: 'Early slow downloads',
    enabled: true,
    maxStrikes: 5,
    privacyType: TorrentPrivacyType.Both,
    contentType: QueueRuleContentType.All,
    minCompletionPercentage: 0,
    maxCompletionPercentage: 50,
    deletePrivateTorrentsFromClient: false,
    changeCategory: false,
    resetStrikesOnProgress: false,
    minSpeed: '1MB',
    maxTimeHours: 0,
    ignoreWhileAltSpeedActive: false,
  },
];

function createApi(config: QueueCleanerConfig, stall: StallRule[], slow: SlowRule[]) {
  const state = { stall, slow };
  return {
    state,
    getConfig: vi.fn(() => of(config)),
    updateConfig: vi.fn<(config: QueueCleanerConfig) => Observable<undefined>>(() => of(undefined)),
    getStallRules: vi.fn(() => of(state.stall)),
    getSlowRules: vi.fn(() => of(state.slow)),
    deleteStallRule: vi.fn(() => of(undefined)),
    deleteSlowRule: vi.fn(() => of(undefined)),
  };
}

function createToast() {
  return { success: vi.fn(), error: vi.fn() };
}

interface Setup {
  fixture: ComponentFixture<QueueCleanerComponent>;
  component: QueueCleanerComponent;
  api: ReturnType<typeof createApi>;
  toast: { success: ReturnType<typeof vi.fn>; error: ReturnType<typeof vi.fn> };
  confirm: ConfirmService;
}

describe('QueueCleanerComponent', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  function setup(
    config: QueueCleanerConfig = CONFIG,
    stall: StallRule[] = STALL_RULES,
    slow: SlowRule[] = SLOW_RULES,
    api?: ReturnType<typeof createApi>,
  ): Setup {
    if (!api) {
      api = createApi(config, stall, slow);
    }

    const toast = createToast();

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: QueueCleanerApi, useValue: api },
        { provide: ToastService, useValue: toast },
      ],
    });

    const fixture = TestBed.createComponent(QueueCleanerComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      api,
      toast,
      confirm: TestBed.inject(ConfirmService),
    };
  }

  function saveButton(fixture: ComponentFixture<QueueCleanerComponent>): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.form-actions button') as HTMLButtonElement;
  }

  function chipInput(fixture: ComponentFixture<QueueCleanerComponent>, label: string): HTMLInputElement {
    const field = Array.from(fixture.nativeElement.querySelectorAll('app-chip-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return field.querySelector('input')!;
  }

  function type(fixture: ComponentFixture<QueueCleanerComponent>, input: HTMLInputElement, value: string): void {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function failedImportAccordion(fixture: ComponentFixture<QueueCleanerComponent>): HTMLButtonElement {
    const header = Array.from<HTMLButtonElement>(
      fixture.nativeElement.querySelectorAll('button.accordion__header'),
    ).find((button) => button.textContent!.includes('Failed Import'))!;
    header.click();
    fixture.detectChanges();
    return header;
  }

  function numberInputByLabel(
    fixture: ComponentFixture<QueueCleanerComponent>,
    label: string,
  ): HTMLElement {
    return Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('app-number-input')).find(
      (el) => el.textContent!.includes(label),
    )!;
  }

  it('keeps the save button disabled until an edit makes the form dirty', () => {
    const { fixture, component } = setup();

    expect(saveButton(fixture).disabled).toBe(true);

    component.qcForm.metadataMaxStrikes().value.set(9);
    fixture.detectChanges();

    expect(component.dirty()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('loads the config into the form, parses the cron and defaults the pattern mode', () => {
    const { component } = setup();

    expect(component.qcForm.enabled().value()).toBe(true);
    expect(component.qcForm.processNoContentId().value()).toBe(true);
    expect(component.qcForm.scheduleUnit().value()).toBe(ScheduleUnit.Minutes);
    expect(component.qcForm.scheduleEvery().value()).toBe(10);
    expect(component.qcForm.ignoredDownloads().value()).toEqual(['ignored-hash']);
    expect(component.qcForm.failedMaxStrikes().value()).toBe(4);
    expect(component.qcForm.failedPatterns().value()).toEqual(['unpack']);
    expect(component.qcForm.failedPatternMode().value()).toBe(PatternMode.Exclude);
    expect(component.qcForm.metadataMaxStrikes().value()).toBe(6);
    expect(component.qcForm.erroredMaxStrikes().value()).toBe(0);
    expect(component.dirty()).toBe(false);
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('shows the saved basic schedule in the cron field after switching on Advanced Scheduling', async () => {
    const { fixture, component } = setup({ ...CONFIG, cronExpression: '0 0/5 * ? * * *', useAdvancedScheduling: false });

    const everySelect = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('app-select')).find(
      (el) => el.textContent!.includes('Every'),
    )!;
    (everySelect.querySelector('.select-trigger') as HTMLButtonElement).click();
    fixture.detectChanges();
    const tenMinutes = Array.from<HTMLButtonElement>(everySelect.querySelectorAll('.select-option')).find(
      (el) => el.textContent!.trim() === '10',
    )!;
    tenMinutes.click();
    fixture.detectChanges();

    saveButton(fixture).click();
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);

    const advanced = fixture.nativeElement.querySelector(
      'button.toggle__track[aria-label="Advanced Scheduling"]',
    ) as HTMLButtonElement;
    advanced.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const cronInput = fixture.nativeElement.querySelector(
      'app-input[helpkey="queue-cleaner:cronExpression"] input',
    ) as HTMLInputElement;
    expect(cronInput.value).toBe('0 0/10 * ? * * *');
  });

  it('shows the chosen basic schedule after switching to advanced without saving', () => {
    const { fixture, component } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0/10 * ? * * *');
  });

  it('shows the newest basic schedule when it changed while the save was running', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });
    const save$ = new Subject<undefined>();
    api.updateConfig.mockReturnValue(save$);

    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    expect(api.updateConfig).toHaveBeenCalledTimes(1);
    component.qcForm.scheduleEvery().value.set(15);
    fixture.detectChanges();
    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0/15 * ? * * *');
  });

  it('keeps a saved advanced interval that the basic options do not offer', () => {
    const { fixture, component } = setup({
      ...CONFIG,
      cronExpression: '0 0 0/8 ? * * *',
      useAdvancedScheduling: true,
    });
    expect(component.qcForm.cronExpression().value()).toBe('0 0 0/8 ? * * *');
    expect(component.hasPendingChanges()).toBe(false);

    component.qcForm.useAdvancedScheduling().value.set(false);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0 0/8 ? * * *');
    expect(component.hasPendingChanges()).toBe(false);
  });

  it.each(['0 0 9 ? * * *', '0 0/10 * ? * * *'])(
    'keeps the typed cron expression %s when advanced scheduling is switched off and on',
    (typed) => {
      const { fixture, component } = setup({
        ...CONFIG,
        cronExpression: '0 0/5 * ? * * *',
        useAdvancedScheduling: true,
      });

      component.qcForm.cronExpression().value.set(typed);
      fixture.detectChanges();
      component.qcForm.useAdvancedScheduling().value.set(false);
      fixture.detectChanges();
      component.qcForm.useAdvancedScheduling().value.set(true);
      fixture.detectChanges();

      expect(component.qcForm.cronExpression().value()).toBe(typed);
    },
  );

  it('has no pending changes after the basic schedule is set back with a switch to advanced in between', () => {
    const { fixture, component } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);
    component.qcForm.useAdvancedScheduling().value.set(false);
    component.qcForm.scheduleEvery().value.set(5);
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);

    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    expect(component.qcForm.cronExpression().value()).toBe('0 0/5 * ? * * *');
  });

  it('shows the changed basic schedule in the cron field after a save between two switches to advanced', () => {
    const { fixture, component } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(false);
    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);

    component.qcForm.scheduleEvery().value.set(5);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0/5 * ? * * *');
  });

  it('shows the basic schedule in the cron field after a switch to advanced during a save', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });
    const save$ = new Subject<undefined>();
    api.updateConfig.mockReturnValue(save$);

    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    component.qcForm.scheduleEvery().value.set(15);
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();
    expect(component.qcForm.cronExpression().value()).toBe('0 0/15 * ? * * *');

    component.qcForm.useAdvancedScheduling().value.set(false);
    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0/10 * ? * * *');
  });

  it('replaces a typed cron expression when the basic schedule is changed afterwards', () => {
    const { fixture, component } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    component.qcForm.cronExpression().value.set('0 30 4 ? * * *');
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(false);
    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0/10 * ? * * *');
  });

  it('keeps a cron expression typed while the save is running as unsaved', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });
    const save$ = new Subject<undefined>();
    api.updateConfig.mockReturnValue(save$);

    component.qcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    saveButton(fixture).click();
    expect(api.updateConfig).toHaveBeenCalledTimes(1);

    component.qcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    component.qcForm.cronExpression().value.set('0 0 9 ? * * *');
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().value()).toBe('0 0 9 ? * * *');
    expect(component.hasPendingChanges()).toBe(true);
  });

  it('stays clean when the stored interval is not one of the offered options', () => {
    const { component } = setup({ ...CONFIG, cronExpression: '0 0/7 * ? * * *' });

    expect(component.qcForm.scheduleUnit().value()).toBe(ScheduleUnit.Minutes);
    expect(component.qcForm.scheduleEvery().value()).toBe(1);
    expect(component.dirty()).toBe(false);
  });

  it('disables the failed import sub-fields and stops requiring patterns when max strikes is zero', () => {
    const { fixture, component } = setup();

    component.qcForm.failedMaxStrikes().value.set(0);
    component.qcForm.failedPatternMode().value.set(PatternMode.Include);
    component.qcForm.failedPatterns().value.set([]);
    fixture.detectChanges();

    expect(component.failedSubFieldsDisabled()).toBe(true);
    expect(component.qcForm.failedIgnorePrivate().disabled()).toBe(true);
    expect(component.qcForm.failedChangeCategory().disabled()).toBe(true);
    expect(component.qcForm.failedSkipNotFound().disabled()).toBe(true);
    expect(component.qcForm.failedPatternMode().disabled()).toBe(true);
    expect(component.qcForm.failedPatterns().disabled()).toBe(true);
    expect(component.qcForm.failedPatterns().errors()).toEqual([]);

    component.qcForm.failedMaxStrikes().value.set(4);
    fixture.detectChanges();

    expect(component.failedSubFieldsDisabled()).toBe(false);
    expect(component.qcForm.failedPatterns().errors()[0]?.message).toBe(
      'At least one pattern is required when using Include mode',
    );
  });

  it('clears delete private whenever ignore private or change category is turned on', () => {
    const { fixture, component } = setup();

    expect(component.qcForm.failedDeletePrivate().value()).toBe(true);

    component.qcForm.failedIgnorePrivate().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.failedDeletePrivate().value()).toBe(false);
    expect(component.failedDeletePrivateDisabled()).toBe(true);

    component.qcForm.failedIgnorePrivate().value.set(false);
    component.qcForm.failedDeletePrivate().value.set(true);
    fixture.detectChanges();
    expect(component.qcForm.failedDeletePrivate().value()).toBe(true);

    component.qcForm.failedChangeCategory().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.failedDeletePrivate().value()).toBe(false);
  });

  it('swaps the pattern label and hint with the pattern mode', () => {
    const { fixture, component } = setup();

    expect(component.patternLabel()).toBe('Excluded Patterns');
    expect(component.patternHint()).toContain('will be skipped');

    component.qcForm.failedPatternMode().value.set(PatternMode.Include);
    fixture.detectChanges();

    expect(component.patternLabel()).toBe('Included Patterns');
    expect(component.patternHint()).toContain('Only failed imports');
  });

  it('warns about coverage gaps only for the rule list that leaves ranges uncovered', () => {
    const { fixture, component } = setup();

    expect(component.stallCoverage().hasGaps).toBe(false);
    expect(component.slowCoverage().gaps).toEqual([
      { privacyType: TorrentPrivacyType.Public, contentType: QueueRuleContentType.New, from: 50, to: 100 },
      { privacyType: TorrentPrivacyType.Public, contentType: QueueRuleContentType.Upgrade, from: 50, to: 100 },
      { privacyType: TorrentPrivacyType.Public, contentType: 'Unknown', from: 50, to: 100 },
      { privacyType: TorrentPrivacyType.Private, contentType: QueueRuleContentType.New, from: 50, to: 100 },
      { privacyType: TorrentPrivacyType.Private, contentType: QueueRuleContentType.Upgrade, from: 50, to: 100 },
      { privacyType: TorrentPrivacyType.Private, contentType: 'Unknown', from: 50, to: 100 },
    ]);

    component.stallExpanded.set(true);
    component.slowExpanded.set(true);
    fixture.detectChanges();

    const warnings = fixture.nativeElement.querySelectorAll('.coverage-warning');
    expect(warnings).toHaveLength(1);
    expect((warnings[0] as HTMLElement).textContent).toContain('50% - 100% completion not covered');
  });

  it('renders the loaded rules and opens the modals for a new and an existing rule', () => {
    const { fixture, component } = setup();

    component.stallExpanded.set(true);
    component.slowExpanded.set(true);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Everything stalled');
    expect(fixture.nativeElement.textContent).toContain('Early slow downloads');

    component.openStallModal(STALL_RULES[0]);
    fixture.detectChanges();
    expect(component.editingStallRule()).toBe(STALL_RULES[0]);
    expect(component.stallModalVisible()).toBe(true);

    component.stallModalVisible.set(false);
    component.openSlowModal();
    fixture.detectChanges();
    expect(component.editingSlowRule()).toBeNull();
    expect(component.slowModalVisible()).toBe(true);
  });

  it('leaves out the Min Speed line for a slow rule that only has a maximum time', () => {
    const rule: SlowRule = { ...SLOW_RULES[0], minSpeed: '', maxTimeHours: 3 };
    const { fixture, component } = setup(CONFIG, STALL_RULES, [rule]);

    component.slowExpanded.set(true);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Max Time: 3h');
    expect(fixture.nativeElement.textContent).not.toContain('Min Speed:');
  });

  it('keeps showing the Min Speed line when a slow rule has a minimum speed', () => {
    const { fixture, component } = setup();

    component.slowExpanded.set(true);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Min Speed: 1MB');
  });

  it('offers the applies-to select for both rule modals, defaulting new rules to All', () => {
    const { fixture, component } = setup();

    component.openStallModal();
    fixture.detectChanges();
    const stallSelect = fixture.nativeElement.querySelector(
      'app-select[helpkey="queue-cleaner:stallRule.contentType"]',
    );
    expect(stallSelect).toBeTruthy();
    expect(stallSelect.textContent).toContain('All');

    component.stallModalVisible.set(false);
    component.openSlowModal();
    fixture.detectChanges();
    const slowSelect = fixture.nativeElement.querySelector(
      'app-select[helpkey="queue-cleaner:slowRule.contentType"]',
    );
    expect(slowSelect).toBeTruthy();
    expect(slowSelect.textContent).toContain('All');
  });

  it('shows the empty state copy when a rule list is empty', () => {
    const { fixture, component } = setup(CONFIG, [], []);

    component.stallExpanded.set(true);
    component.slowExpanded.set(true);
    fixture.detectChanges();

    const text: string = fixture.nativeElement.textContent;
    expect(text).toContain('No Stall Rules');
    expect(text).toContain('Create a stall rule to detect downloads that have stopped progressing.');
    expect(text).toContain('No Slow Rules');
    expect(text).toContain('Create a slow rule to detect downloads that are progressing too slowly.');
  });

  it('refetches the stall rules when the modal reports a save', () => {
    const { fixture, component, api } = setup();

    api.state.stall = [];
    component.reloadStallRules();
    fixture.detectChanges();

    expect(api.getStallRules).toHaveBeenCalledTimes(2);
    expect(component.stallRules()).toEqual([]);
  });

  it('reloads the stall rules when the stall rule modal emits saved', () => {
    const { fixture, component, api } = setup();

    component.openStallModal();
    fixture.detectChanges();
    api.state.stall = [];
    const modal: StallRuleModalComponent = fixture.debugElement.query(
      By.directive(StallRuleModalComponent),
    ).componentInstance;
    modal.saved.emit();
    fixture.detectChanges();

    expect(api.getStallRules).toHaveBeenCalledTimes(2);
    expect(component.stallRules()).toEqual([]);
  });

  it('reloads the slow rules when the slow rule modal emits saved', () => {
    const { fixture, component, api } = setup();

    component.openSlowModal();
    fixture.detectChanges();
    api.state.slow = [];
    const modal: SlowRuleModalComponent = fixture.debugElement.query(
      By.directive(SlowRuleModalComponent),
    ).componentInstance;
    modal.saved.emit();
    fixture.detectChanges();

    expect(api.getSlowRules).toHaveBeenCalledTimes(2);
    expect(component.slowRules()).toEqual([]);
  });

  it('deletes a slow rule only once confirmed and reloads the list afterwards', async () => {
    const { fixture, component, api, confirm } = setup();

    const cancelled = component.deleteSlowRule(SLOW_RULES[0]);
    expect(confirm.state()?.message).toContain('Early slow downloads');
    confirm.cancel();
    await cancelled;

    expect(api.deleteSlowRule).not.toHaveBeenCalled();

    api.state.slow = [];
    const accepted = component.deleteSlowRule(SLOW_RULES[0]);
    confirm.accept();
    await accepted;
    fixture.detectChanges();

    expect(api.deleteSlowRule).toHaveBeenCalledWith('slow-1');
    expect(component.slowRules()).toEqual([]);
  });

  it('turns dirty after an edit and posts the generated cron before going clean again', () => {
    const { fixture, component, api } = setup();

    component.qcForm.scheduleEvery().value.set(20);
    component.qcForm.metadataMaxStrikes().value.set(9);
    fixture.detectChanges();

    expect(component.dirty()).toBe(true);

    component.save();
    fixture.detectChanges();

    expect(api.updateConfig).toHaveBeenCalledWith({
      enabled: true,
      cronExpression: '0 0/20 * ? * * *',
      useAdvancedScheduling: false,
      ignoredDownloads: ['ignored-hash'],
      processNoContentId: true,
      failedImport: {
        maxStrikes: 4,
        ignorePrivate: false,
        deletePrivate: true,
        skipIfNotFoundInClient: true,
        patterns: ['unpack'],
        patternMode: PatternMode.Exclude,
        changeCategory: false,
        forceImport: false,
        forceImportMaxTries: 3,
      },
      downloadingMetadataMaxStrikes: 9,
      errored: { maxStrikes: 0, ignorePrivate: false, deletePrivate: false, changeCategory: false },
    });
    expect(component.dirty()).toBe(false);
    expect(component.saved()).toBe(true);
  });

  it('disables the errored sub-toggles while max strikes is 0', () => {
    const { fixture, component } = setup();

    expect(component.qcForm.erroredIgnorePrivate().disabled()).toBe(true);
    expect(component.qcForm.erroredChangeCategory().disabled()).toBe(true);
    expect(component.qcForm.erroredDeletePrivate().disabled()).toBe(true);

    component.qcForm.erroredMaxStrikes().value.set(3);
    fixture.detectChanges();

    expect(component.qcForm.erroredIgnorePrivate().disabled()).toBe(false);
    expect(component.qcForm.erroredChangeCategory().disabled()).toBe(false);
    expect(component.qcForm.erroredDeletePrivate().disabled()).toBe(false);
  });

  it('clears errored delete private when ignore private or change category turns on', () => {
    const { fixture, component } = setup();

    component.qcForm.erroredMaxStrikes().value.set(3);
    component.qcForm.erroredDeletePrivate().value.set(true);
    fixture.detectChanges();

    component.qcForm.erroredIgnorePrivate().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.erroredDeletePrivate().value()).toBe(false);

    component.qcForm.erroredIgnorePrivate().value.set(false);
    component.qcForm.erroredDeletePrivate().value.set(true);
    fixture.detectChanges();

    component.qcForm.erroredChangeCategory().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.erroredDeletePrivate().value()).toBe(false);
  });

  it('sends the errored download settings', () => {
    const { fixture, component, api } = setup();

    component.qcForm.erroredMaxStrikes().value.set(5);
    component.qcForm.erroredDeletePrivate().value.set(true);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(api.updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({
        errored: { maxStrikes: 5, ignorePrivate: false, deletePrivate: true, changeCategory: false },
      })
    );
  });

  it('sends the force import toggle', () => {
    const { fixture, component, api } = setup();

    component.qcForm.failedForceImport().value.set(true);
    fixture.detectChanges();

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(api.updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({
        failedImport: expect.objectContaining({ forceImport: true }),
      }),
    );
  });

  it('falls back to three tries when the field is empty and the saved limit is invalid', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, forceImportMaxTries: 0 },
    });

    // An empty number input clears the field, and the save button is disabled until it is filled.
    component.qcForm.failedForceImportMaxTries().value.set(null);
    fixture.detectChanges();
    component.save();

    expect(api.updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({
        failedImport: expect.objectContaining({ forceImportMaxTries: 3 }),
      }),
    );
  });

  it('sends the force import try limit', () => {
    const { fixture, component, api } = setup();

    component.qcForm.failedForceImport().value.set(true);
    component.qcForm.failedForceImportMaxTries().value.set(5);
    fixture.detectChanges();

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(api.updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({
        failedImport: expect.objectContaining({ forceImportMaxTries: 5 }),
      }),
    );
  });

  it('shows the required error on Force Import Max Tries and disables Save when it is cleared', () => {
    const { fixture } = setup({
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, forceImport: true, forceImportMaxTries: 3 },
    });
    failedImportAccordion(fixture);
    const wrapper = numberInputByLabel(fixture, 'Force Import Max Tries');
    const input = wrapper.querySelector('.number-field') as HTMLInputElement;

    input.value = '';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(saveButton(fixture).disabled).toBe(true);
    expect(wrapper.querySelector('.number-error')?.textContent?.trim()).toBe('This field is required');
  });

  it('shows no Force Import Max Tries error while Force Import is off', () => {
    const { fixture, component } = setup({
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, forceImport: false, forceImportMaxTries: 3 },
    });
    failedImportAccordion(fixture);
    const wrapper = numberInputByLabel(fixture, 'Force Import Max Tries');
    const input = wrapper.querySelector('.number-field') as HTMLInputElement;

    component.qcForm.failedForceImportMaxTries().value.set(null);
    fixture.detectChanges();
    input.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(wrapper.querySelector('.number-error')).toBeNull();
  });

  it('shows the saved try limit again when force import comes back after saving with a cleared limit', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, forceImport: true, forceImportMaxTries: 7 },
    });

    component.qcForm.failedForceImportMaxTries().value.set(null);
    component.qcForm.failedForceImport().value.set(false);
    fixture.detectChanges();
    saveButton(fixture).click();
    fixture.detectChanges();
    component.qcForm.failedForceImport().value.set(true);
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0] as QueueCleanerConfig;
    expect(sent.failedImport.forceImportMaxTries).toBe(7);
    expect(component.qcForm.failedForceImportMaxTries().value()).toBe(7);
    expect(component.hasErrors()).toBe(false);
  });

  it('rejects a force import try limit of zero', () => {
    const { fixture, component } = setup();

    component.qcForm.failedForceImport().value.set(true);
    component.qcForm.failedForceImportMaxTries().value.set(0);
    fixture.detectChanges();

    expect(component.qcForm.failedForceImportMaxTries().errors().length).toBeGreaterThan(0);
  });

  it('locks the try limit while force import is off', () => {
    const { fixture, component } = setup();

    expect(component.qcForm.failedForceImportMaxTries().disabled()).toBe(true);

    component.qcForm.failedForceImport().value.set(true);
    fixture.detectChanges();

    expect(component.qcForm.failedForceImportMaxTries().disabled()).toBe(false);
  });

  it('leaves force import available when striking is off', () => {
    const { fixture, component } = setup();

    component.qcForm.failedMaxStrikes().value.set(0);
    fixture.detectChanges();

    expect(component.qcForm.failedForceImport().disabled()).toBe(false);
  });

  it('falls back to three strikes on empty inputs and never deletes private when changing category', () => {
    const { fixture, component, api } = setup();

    component.qcForm.failedChangeCategory().value.set(true);
    component.qcForm.failedMaxStrikes().value.set(null);
    component.qcForm.metadataMaxStrikes().value.set(null);
    fixture.detectChanges();

    component.save();

    expect(api.updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({
        failedImport: expect.objectContaining({
          maxStrikes: 3,
          deletePrivate: false,
          changeCategory: true,
        }),
        downloadingMetadataMaxStrikes: 3,
      }),
    );
  });

  // The API rejects 1 and 2 for all three, so the form must not let them through.
  it.each([
    ['erroredMaxStrikes'],
    ['metadataMaxStrikes'],
    ['failedMaxStrikes'],
  ] as const)('rejects 1 and 2 for %s, accepts 0 and 3 or more', (field) => {
    const { fixture, component } = setup();
    const strikeField = () => component.qcForm[field]();

    for (const rejected of [1, 2]) {
      strikeField().value.set(rejected);
      fixture.detectChanges();
      expect(strikeField().errors()[0].message).toBe('Minimum value is 3 (or 0 to disable)');
    }

    for (const accepted of [0, 3, 10]) {
      strikeField().value.set(accepted);
      fixture.detectChanges();
      expect(strikeField().errors().length).toBe(0);
    }
  });

  it('shows the load error and recovers on retry', () => {
    const api = {
      state: { stall: STALL_RULES, slow: SLOW_RULES },
      getConfig: vi.fn()
        .mockReturnValueOnce(throwError(() => new Error('offline')))
        .mockReturnValue(of(CONFIG)),
      updateConfig: vi.fn(() => of(undefined)),
      getStallRules: vi.fn(() => of(STALL_RULES)),
      getSlowRules: vi.fn(() => of(SLOW_RULES)),
      deleteStallRule: vi.fn(() => of(undefined)),
      deleteSlowRule: vi.fn(() => of(undefined)),
    };
    const { fixture, component } = setup(CONFIG, STALL_RULES, SLOW_RULES, api);

    expect(component.loadError()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Could not connect');

    component.retry();
    fixture.detectChanges();

    expect(component.loadError()).toBe(false);
    expect(component.qcForm.enabled().value()).toBe(true);
    expect(api.getConfig).toHaveBeenCalledTimes(2);
  });

  it('renders the Usenet toggle checked and disabled, hides it when Enabled is off, and stays clean', () => {
    const { fixture, component } = setup();

    const usenetAccordion = fixture.nativeElement.querySelector('app-accordion:last-of-type');
    expect(usenetAccordion?.textContent).toContain('Usenet');

    component.usenetExpanded.set(true);
    fixture.detectChanges();

    const usenetToggle = fixture.nativeElement.querySelector('app-toggle[helpkey="queue-cleaner:usenet.removeFailed"] button');
    expect(usenetToggle.getAttribute('aria-checked')).toBe('true');
    expect(usenetToggle.disabled).toBe(true);
    expect(component.dirty()).toBe(false);

    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('app-toggle[helpkey="queue-cleaner:usenet.removeFailed"]')).toBeNull();
  });

  it('toasts which rule load failed alongside the backend message', () => {
    const api = createApi(CONFIG, STALL_RULES, SLOW_RULES);
    api.getStallRules.mockReturnValue(throwError(() => new ApiError('stall boom')));
    api.getSlowRules.mockReturnValue(throwError(() => new ApiError('slow boom')));
    const { toast } = setup(CONFIG, STALL_RULES, SLOW_RULES, api);

    expect(toast.error).toHaveBeenCalledWith('Failed to load stall rules: stall boom');
    expect(toast.error).toHaveBeenCalledWith('Failed to load slow rules: slow boom');
  });

  it('returns empty array for stallRules after load failure', () => {
    const api = createApi(CONFIG, STALL_RULES, SLOW_RULES);
    api.getStallRules.mockReturnValue(throwError(() => new ApiError('stall boom')));
    const { component } = setup(CONFIG, STALL_RULES, SLOW_RULES, api);

    expect(component.stallRules()).toEqual([]);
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

  it('returns empty array for slowRules after load failure', () => {
    const api = createApi(CONFIG, STALL_RULES, SLOW_RULES);
    api.getSlowRules.mockReturnValue(throwError(() => new ApiError('slow boom')));
    const { component } = setup(CONFIG, STALL_RULES, SLOW_RULES, api);

    expect(component.slowRules()).toEqual([]);
  });

  const STRIKE_FIELDS = [
    { field: 'failedMaxStrikes', saved: 4 },
    { field: 'metadataMaxStrikes', saved: 6 },
    { field: 'erroredMaxStrikes', saved: 0 },
  ] as const;

  function sentStrikeCount(config: QueueCleanerConfig, field: (typeof STRIKE_FIELDS)[number]['field']): number {
    if (field === 'failedMaxStrikes') {
      return config.failedImport.maxStrikes;
    }
    if (field === 'metadataMaxStrikes') {
      return config.downloadingMetadataMaxStrikes;
    }
    return config.errored.maxStrikes;
  }

  it.each(STRIKE_FIELDS)('keeps $field invalid while the queue cleaner is on', ({ field }) => {
    const { fixture, component } = setup();

    component.qcForm[field]().value.set(2);
    fixture.detectChanges();

    expect(component.qcForm[field]().errors()[0]?.message).toBe('Minimum value is 3 (or 0 to disable)');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it.each(STRIKE_FIELDS)('saves the last saved $field when the queue cleaner is off', ({ field, saved }) => {
    const { fixture, component, api } = setup();

    component.qcForm[field]().value.set(2);
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0] as QueueCleanerConfig;
    expect(sentStrikeCount(sent, field)).toBe(saved);
    expect(component.qcForm[field]().value()).toBe(saved);
    expect(component.dirty()).toBe(false);
  });

  it('keeps the force import try limit invalid while the queue cleaner is on', () => {
    const config: QueueCleanerConfig = {
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, forceImport: true },
    };
    const { fixture, component } = setup(config);

    component.qcForm.failedForceImportMaxTries().value.set(0);
    fixture.detectChanges();

    expect(component.qcForm.failedForceImportMaxTries().errors()[0]?.message).toBe('Value must be at least 1');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved force import try limit when the queue cleaner is off', () => {
    const config: QueueCleanerConfig = {
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, forceImport: true },
    };
    const { fixture, component, api } = setup(config);

    component.qcForm.failedForceImportMaxTries().value.set(0);
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0] as QueueCleanerConfig;
    expect(sent.failedImport.forceImportMaxTries).toBe(3);
    expect(component.qcForm.failedForceImportMaxTries().value()).toBe(3);
    expect(component.dirty()).toBe(false);
  });

  it('keeps the include mode patterns invalid while the queue cleaner is on', () => {
    const { fixture, component } = setup();

    component.qcForm.failedPatternMode().value.set(PatternMode.Include);
    component.qcForm.failedPatterns().value.set([]);
    fixture.detectChanges();

    expect(component.qcForm.failedPatterns().errors()[0]?.message).toBe(
      'At least one pattern is required when using Include mode',
    );
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved failed patterns when the queue cleaner is off', () => {
    const { fixture, component, api } = setup();

    component.qcForm.failedPatternMode().value.set(PatternMode.Include);
    component.qcForm.failedPatterns().value.set([]);
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0] as QueueCleanerConfig;
    expect(sent.failedImport.patterns).toEqual(['unpack']);
    expect(component.qcForm.failedPatterns().value()).toEqual(['unpack']);
    expect(component.dirty()).toBe(false);
  });

  it('saves the last saved pattern mode when include mode has no saved patterns', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, patterns: [], patternMode: PatternMode.Exclude },
    });

    component.qcForm.failedPatternMode().value.set(PatternMode.Include);
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0];
    expect(sent.failedImport.patternMode).toBe(PatternMode.Exclude);
    expect(sent.failedImport.patterns).toEqual([]);
    expect(component.qcForm.failedPatternMode().value()).toBe(PatternMode.Exclude);
    expect(component.dirty()).toBe(false);
  });

  it('saves the last saved strike limit when include mode was saved without patterns', () => {
    const { fixture, component, api } = setup({
      ...CONFIG,
      failedImport: { ...CONFIG.failedImport, maxStrikes: 0, patterns: [], patternMode: PatternMode.Include },
    });

    component.qcForm.failedMaxStrikes().value.set(3);
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0];
    expect(sent.failedImport.maxStrikes).toBe(0);
    expect(component.qcForm.failedMaxStrikes().value()).toBe(0);
    expect(component.dirty()).toBe(false);
  });

  it('keeps the cron expression invalid while the queue cleaner is on', () => {
    const { fixture, component } = setup({ ...CONFIG, useAdvancedScheduling: true });

    component.qcForm.cronExpression().value.set('');
    fixture.detectChanges();

    expect(component.qcForm.cronExpression().errors()[0]?.message).toBe('Cron expression is required');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved cron expression when the queue cleaner is off', () => {
    const { fixture, component, api } = setup({ ...CONFIG, useAdvancedScheduling: true });

    component.qcForm.cronExpression().value.set('');
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0] as QueueCleanerConfig;
    expect(sent.cronExpression).toBe(CONFIG.cronExpression);
    expect(component.qcForm.cronExpression().value()).toBe(CONFIG.cronExpression);
    expect(component.dirty()).toBe(false);
  });

  it('saves a valid edited field while the queue cleaner is off', () => {
    const { fixture, component, api } = setup();

    component.qcForm.metadataMaxStrikes().value.set(9);
    component.qcForm.enabled().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(api.updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ downloadingMetadataMaxStrikes: 9 }),
    );
    expect(component.dirty()).toBe(false);
  });

  it('keeps other edits after a failed save that restored hidden fields', () => {
    const { fixture, component, api } = setup();
    api.updateConfig.mockReturnValue(throwError(() => ({ message: 'Invalid configuration' })));

    component.qcForm.metadataMaxStrikes().value.set(2);
    component.qcForm.enabled().value.set(false);
    component.qcForm.ignoredDownloads().value.set(['keep-me']);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(component.qcForm.metadataMaxStrikes().value()).toBe(6);
    expect(component.qcForm.ignoredDownloads().value()).toEqual(['keep-me']);
    expect(component.dirty()).toBe(true);
  });

  it('sends the current value when the saved hidden value is invalid too', () => {
    const config: QueueCleanerConfig = {
      ...CONFIG,
      enabled: false,
      downloadingMetadataMaxStrikes: 2,
    };
    const { fixture, component, api } = setup(config);

    component.qcForm.metadataMaxStrikes().value.set(1);
    component.qcForm.ignoredDownloads().value.set(['keep-me']);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = api.updateConfig.mock.calls[0][0] as QueueCleanerConfig;
    expect(sent.downloadingMetadataMaxStrikes).toBe(1);
    expect(component.qcForm.metadataMaxStrikes().value()).toBe(1);
  });

  it('says that failed usenet imports are deleted instead of getting a category', () => {
    const { fixture, component } = setup();
    component.failedExpanded.set(true);
    fixture.detectChanges();

    const toggle = Array.from(fixture.nativeElement.querySelectorAll('app-toggle') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Change category instead of delete'))!;

    expect(toggle.querySelector('.toggle__hint')!.textContent!.trim()).toBe(
      'Changes the category to the post-import category set in your arr. Usenet jobs are always deleted',
    );
  });
});
