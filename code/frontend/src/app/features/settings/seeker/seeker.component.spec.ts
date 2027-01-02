import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { SeekerApi } from '@core/api/seeker.api';
import { ConfirmService } from '@core/services/confirm.service';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { SeekerConfig, SeekerInstanceConfig, UpdateSeekerConfig } from '@shared/models/seeker-config.model';
import { RadarrReleaseGate, SelectionStrategy, SonarrSearchMode } from '@shared/models/enums';
import { SeekerComponent } from './seeker.component';

const SONARR: SeekerInstanceConfig = {
  arrInstanceId: '11111111-1111-1111-1111-111111111111',
  instanceName: 'Sonarr',
  instanceType: 'Sonarr',
  instanceVersion: 0,
  enabled: true,
  skipTags: ['alpha', 'beta'],
  includeTags: ['wanted'],
  arrInstanceEnabled: true,
  activeDownloadLimit: 3,
  ignoreStruckDownloads: false,
  recentGrabWindowHours: 24,
  restUnitsEnabled: false,
  restMaxDays: 30,
  minCycleTimeDays: 7,
  monitoredOnly: true,
  useCutoff: false,
  useCustomFormatScore: false,
  readsCustomFormatScores: true,
  choosesMonitoredOnly: true,
  sonarrSearchMode: SonarrSearchMode.Auto,
  radarrReleaseGate: RadarrReleaseGate.ReleaseDate,
};

const RADARR: SeekerInstanceConfig = {
  arrInstanceId: '22222222-2222-2222-2222-222222222222',
  instanceName: 'Radarr',
  instanceType: 'Radarr',
  instanceVersion: 0,
  enabled: false,
  skipTags: [],
  includeTags: [],
  lastProcessedAt: '2026-08-01T10:00:00Z',
  arrInstanceEnabled: true,
  activeDownloadLimit: 5,
  ignoreStruckDownloads: true,
  recentGrabWindowHours: 48,
  restUnitsEnabled: true,
  restMaxDays: 60,
  minCycleTimeDays: 14,
  monitoredOnly: false,
  useCutoff: true,
  useCustomFormatScore: true,
  readsCustomFormatScores: true,
  choosesMonitoredOnly: true,
  sonarrSearchMode: SonarrSearchMode.Auto,
  radarrReleaseGate: RadarrReleaseGate.ReleaseDate,
};

const CONFIG: SeekerConfig = {
  searchEnabled: true,
  searchInterval: 5,
  proactiveSearchEnabled: true,
  selectionStrategy: SelectionStrategy.BalancedWeighted,
  useRoundRobin: true,
  postReleaseGraceHours: 6,
  quietHoursEnabled: true,
  quietHoursStart: '23:00:00',
  quietHoursEnd: '07:30:00',
  instances: [SONARR, RADARR],
};

interface SetupOptions {
  config?: SeekerConfig;
  loadFails?: boolean;
  pending?: boolean;
  saveError?: ApiError;
}

interface Setup {
  fixture: ComponentFixture<SeekerComponent>;
  component: SeekerComponent;
  getConfig: ReturnType<typeof vi.fn>;
  updateConfig: ReturnType<typeof vi.fn>;
  confirm: ConfirmService;
  toasts: string[];
  pending: Subject<SeekerConfig>;
}

describe('SeekerComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  function setup(options: SetupOptions = {}): Setup {
    const config = options.config ?? CONFIG;
    const toasts: string[] = [];

    const pending = new Subject<SeekerConfig>();
    const getConfig = vi.fn(() => {
      if (options.loadFails) {
        return throwError(() => new Error('boom'));
      }
      return options.pending ? pending : of(config);
    });
    const updateConfig = vi.fn(() =>
      options.saveError ? throwError(() => options.saveError) : of(undefined),
    );

    TestBed.configureTestingModule({
      providers: [
        { provide: SeekerApi, useValue: { getConfig, updateConfig } },
        {
          provide: ToastService,
          useValue: {
            success: (message: string) => toasts.push(`success:${message}`),
            error: (message: string) => toasts.push(`error:${message}`),
          },
        },
      ],
    });

    const fixture = TestBed.createComponent(SeekerComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      getConfig,
      updateConfig,
      confirm: TestBed.inject(ConfirmService),
      toasts,
      pending,
    };
  }

  function saveButton(fixture: ComponentFixture<SeekerComponent>): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.form-actions button') as HTMLButtonElement;
  }

  function toggleByLabel(fixture: ComponentFixture<SeekerComponent>, label: string): HTMLButtonElement {
    return fixture.nativeElement.querySelector(`[aria-label="${label}"]`) as HTMLButtonElement;
  }

  function searchModeSelect(fixture: ComponentFixture<SeekerComponent>, row: number): HTMLElement | undefined {
    const details = fixture.nativeElement.querySelectorAll('.instance-row__details')[row] as HTMLElement;
    return Array.from(details.querySelectorAll('app-select')).find(
      (el) => el.textContent!.includes('Search Mode'),
    ) as HTMLElement | undefined;
  }

  function releaseGateSelect(fixture: ComponentFixture<SeekerComponent>, row: number): HTMLElement | undefined {
    const details = fixture.nativeElement.querySelectorAll('.instance-row__details')[row] as HTMLElement;
    return Array.from(details.querySelectorAll('app-select')).find(
      (el) => el.textContent!.includes('Release Gate'),
    ) as HTMLElement | undefined;
  }

  it('gives every instance enable switch an accessible name containing the instance name', () => {
    const { fixture } = setup();
    const rows = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.instance-row'));
    expect(rows.length).toBeGreaterThan(0);

    for (const row of rows) {
      const instanceName = row.querySelector('.instance-row__name')!.textContent!.trim();
      const toggle = row.querySelector('.instance-row__header button[role="switch"]') as HTMLButtonElement;
      const name = (toggle.getAttribute('aria-label') ?? toggle.closest('label')?.textContent ?? '').trim();
      expect(name).toContain(instanceName);
    }
  });

  function text(fixture: ComponentFixture<SeekerComponent>): string {
    return fixture.nativeElement.textContent as string;
  }

  function numberField(fixture: ComponentFixture<SeekerComponent>, label: string): HTMLInputElement {
    const host = Array.from(fixture.nativeElement.querySelectorAll('app-number-input')).find((input) =>
      (input as HTMLElement).querySelector('.number-label')?.textContent?.includes(label),
    ) as HTMLElement;
    return host.querySelector('.number-field') as HTMLInputElement;
  }

  function chipField(fixture: ComponentFixture<SeekerComponent>, label: string): HTMLElement {
    return Array.from(fixture.nativeElement.querySelectorAll('app-chip-input')).find((input) =>
      (input as HTMLElement).querySelector('.chip-label')?.textContent?.includes(label),
    ) as HTMLElement;
  }

  function chipTexts(field: HTMLElement): string[] {
    return Array.from(field.querySelectorAll('.chip')).map((chip) =>
      (chip as HTMLElement).textContent!.replace('×', '').trim(),
    );
  }

  function setNumberField(fixture: ComponentFixture<SeekerComponent>, label: string, value: string): void {
    const field = numberField(fixture, label);
    field.value = value;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  it('loads the config into the form and the instance rows', () => {
    const { fixture, component } = setup();

    expect(component.seekerForm.searchEnabled().value()).toBe(true);
    expect(component.seekerForm.searchInterval().value()).toBe(5);
    expect(component.seekerForm.proactiveSearchEnabled().value()).toBe(true);
    expect(component.seekerForm.selectionStrategy().value()).toBe(SelectionStrategy.BalancedWeighted);
    expect(component.seekerForm.useRoundRobin().value()).toBe(true);
    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);

    expect(component.instances()).toEqual([
      { ...SONARR, skipTags: ['alpha', 'beta'], includeTags: ['wanted'] },
      { ...RADARR, skipTags: [], includeTags: [] },
    ]);
    expect(component.dirty()).toBe(false);
    expect(component.hasPendingChanges()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(true);
    expect(text(fixture)).toContain('Search for missing items and quality upgrades');
  });

  it('copies the loaded tags instead of sharing the response arrays', () => {
    const { component } = setup();

    component.patchInstance(0, { skipTags: ['gamma'], includeTags: ['delta'] });

    expect(SONARR.skipTags).toEqual(['alpha', 'beta']);
    expect(SONARR.includeTags).toEqual(['wanted']);
    expect(component.instances()[0].skipTags).toEqual(['gamma']);
    expect(component.instances()[0].includeTags).toEqual(['delta']);
  });

  it('renders the include and skip tag chips and the per-instance detail controls', () => {
    const { fixture } = setup();

    expect(chipTexts(chipField(fixture, 'Include Tags'))).toEqual(['wanted']);
    expect(chipTexts(chipField(fixture, 'Skip Tags'))).toEqual(['alpha', 'beta']);
    expect(toggleByLabel(fixture, 'Monitored Only')).not.toBeNull();
    expect(toggleByLabel(fixture, 'Use Cutoff')).not.toBeNull();
    expect(toggleByLabel(fixture, 'Use Custom Format Score')).not.toBeNull();
    expect(toggleByLabel(fixture, 'Ignore Struck Downloads')).not.toBeNull();
  });

  it('shows the empty state and refetches when the load fails', async () => {
    const { fixture, component, getConfig, toasts } = setup({ loadFails: true });

    expect(component.loadError()).toBe(true);
    expect(text(fixture)).toContain('Could not connect to server');
    expect(toasts).toContain('error:Failed to load seeker settings: boom');
    expect(fixture.nativeElement.querySelector('.settings-form')).toBeNull();

    (fixture.nativeElement.querySelector('app-empty-state button') as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(getConfig).toHaveBeenCalledTimes(2);
  });

  it('stops the deferred loader once the config resolves', () => {
    const { fixture, component } = setup();

    expect(component.loader.loading()).toBe(false);
    expect(component.loader.showSpinner()).toBe(false);
    expect(fixture.nativeElement.querySelector('app-loading-state')).toBeNull();
  });

  it('shows the spinner while the config is still in flight', async () => {
    vi.useFakeTimers();
    const { fixture, component, pending } = setup({ pending: true });

    expect(component.loader.loading()).toBe(true);
    expect(component.instances()).toEqual([]);

    vi.advanceTimersByTime(200);
    fixture.detectChanges();

    expect(component.loader.showSpinner()).toBe(true);
    expect(fixture.nativeElement.querySelector('app-loading-state')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.settings-form')).toBeNull();

    pending.next(CONFIG);
    pending.complete();
    vi.useRealTimers();
    await fixture.whenStable();

    expect(component.loader.loading()).toBe(false);
    expect(component.instances()).toHaveLength(2);
    expect(fixture.nativeElement.querySelector('.settings-form')).not.toBeNull();
  });

  it('hides the interval, proactive and instance cards while search is disabled', () => {
    const { fixture, component } = setup();

    component.seekerForm.searchEnabled().value.set(false);
    fixture.detectChanges();

    expect(text(fixture)).not.toContain('Search Interval');
    expect(text(fixture)).not.toContain('Proactive Search');
    expect(text(fixture)).not.toContain('Instances');
  });

  it('hides the proactive sub-settings and the instance card while proactive search is off', () => {
    const { fixture, component } = setup();

    component.seekerForm.proactiveSearchEnabled().value.set(false);
    fixture.detectChanges();

    expect(text(fixture)).not.toContain('Selection Strategy');
    expect(text(fixture)).not.toContain('Round Robin');
    expect(fixture.nativeElement.querySelector('.instance-list')).toBeNull();
  });

  it('hides the instance card when the config has no instances', () => {
    const { fixture } = setup({ config: { ...CONFIG, instances: [] } });

    expect(fixture.nativeElement.querySelector('.instance-list')).toBeNull();
    expect(text(fixture)).toContain('Selection Strategy');
  });

  it('describes the selected strategy', () => {
    const { fixture, component } = setup();

    expect(fixture.nativeElement.querySelector('.strategy-hint').textContent).toContain('Good default');

    component.seekerForm.selectionStrategy().value.set(SelectionStrategy.Random);
    fixture.detectChanges();

    expect(component.strategyDescription()).toBe('Every item has an equal chance of being picked. No prioritization.');
    expect(fixture.nativeElement.querySelector('.strategy-hint').textContent).toContain('equal chance');
  });

  it('offers the custom format gap strategy and describes its fallback', () => {
    const { fixture, component } = setup();

    expect(component.strategyOptions).toContainEqual({
      label: 'Custom Format Gap Weighted',
      value: SelectionStrategy.CustomFormatGapWeighted,
    });

    component.seekerForm.selectionStrategy().value.set(SelectionStrategy.CustomFormatGapWeighted);
    fixture.detectChanges();

    const hint = fixture.nativeElement.querySelector('.strategy-hint').textContent;
    expect(hint).toContain('furthest below their custom format cutoff');
    expect(hint).toContain('Instances without custom format scores use Balanced Weighted');
  });

  it('drops the strategy hint for a strategy it does not describe', () => {
    const { fixture, component } = setup({
      config: { ...CONFIG, selectionStrategy: 'Unknown' as SelectionStrategy },
    });

    expect(component.strategyDescription()).toBe('');
    expect(fixture.nativeElement.querySelector('.strategy-hint')).toBeNull();
  });

  it('patches only the instance at the given index', () => {
    const { fixture, component } = setup();

    component.patchInstance(1, { minCycleTimeDays: 30, monitoredOnly: true });
    fixture.detectChanges();

    expect(component.instances()[0].minCycleTimeDays).toBe(7);
    expect(component.instances()[1].minCycleTimeDays).toBe(30);
    expect(component.instances()[1].monitoredOnly).toBe(true);
    expect(component.hasPendingChanges()).toBe(true);
  });

  it('flips the enabled instance toggle and reveals its details', () => {
    const { fixture, component } = setup();
    const radarrToggle = fixture.nativeElement.querySelectorAll('.instance-row__header [role="switch"]')[1] as HTMLButtonElement;

    expect(fixture.nativeElement.querySelectorAll('.instance-row__details')).toHaveLength(1);

    radarrToggle.click();
    fixture.detectChanges();

    expect(component.instances()[1].enabled).toBe(true);
    expect(fixture.nativeElement.querySelectorAll('.instance-row__details')).toHaveLength(2);

    radarrToggle.click();
    fixture.detectChanges();

    expect(component.instances()[1].enabled).toBe(false);
    expect(fixture.nativeElement.querySelectorAll('.instance-row__details')).toHaveLength(1);
  });

  it('warns and disables the toggle for an instance disabled in arr settings', () => {
    const { fixture } = setup({
      config: { ...CONFIG, instances: [{ ...SONARR, arrInstanceEnabled: false }] },
    });

    expect(text(fixture)).toContain('Enable this instance in Arr Settings first');
    expect((fixture.nativeElement.querySelector('.instance-row__header [role="switch"]') as HTMLButtonElement).disabled).toBe(true);
  });

  it('renders the last processed timestamp only for instances that have one', () => {
    const { fixture } = setup();

    const metas = fixture.nativeElement.querySelectorAll('.instance-row__meta');

    expect(metas).toHaveLength(1);
    expect((metas[0] as HTMLElement).textContent).toContain('Last processed:');
  });

  it('flips the struck download toggle through the DOM and saves it', () => {
    const { fixture, component, updateConfig } = setup();
    const toggle = toggleByLabel(fixture, 'Ignore Struck Downloads');

    expect(toggle.getAttribute('aria-checked')).toBe('false');

    toggle.click();
    fixture.detectChanges();

    expect(toggle.getAttribute('aria-checked')).toBe('true');
    expect(component.hasPendingChanges()).toBe(true);

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(updateConfig.mock.calls[0][0].instances[0].ignoreStruckDownloads).toBe(true);
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('loads the rest toggle and saves it when flipped', () => {
    const { fixture, component, updateConfig } = setup();
    const toggle = toggleByLabel(fixture, 'Rest Items That Find Nothing');

    expect(toggle.getAttribute('aria-checked')).toBe('false');
    expect(component.instances()[1].restUnitsEnabled).toBe(true);

    toggle.click();
    fixture.detectChanges();
    saveButton(fixture).click();
    fixture.detectChanges();

    expect(updateConfig.mock.calls[0][0].instances[0].restUnitsEnabled).toBe(true);
  });

  it('shows the max rest days input only while the rest toggle is on and saves it', () => {
    const { fixture, component, updateConfig } = setup();

    expect(text(fixture)).not.toContain('Max Rest (Days)');

    toggleByLabel(fixture, 'Rest Items That Find Nothing').click();
    fixture.detectChanges();

    expect(numberField(fixture, 'Max Rest').value).toBe('30');

    setNumberField(fixture, 'Max Rest', '45');
    expect(component.instances()[0].restMaxDays).toBe(45);

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(updateConfig.mock.calls[0][0].instances[0].restMaxDays).toBe(45);

    setNumberField(fixture, 'Max Rest', '');
    expect(component.instances()[0].restMaxDays).toBe(30);

    toggleByLabel(fixture, 'Rest Items That Find Nothing').click();
    fixture.detectChanges();

    expect(text(fixture)).not.toContain('Max Rest (Days)');
  });

  it('patches the remaining instance toggles from the DOM', () => {
    const { fixture, component } = setup();

    toggleByLabel(fixture, 'Monitored Only').click();
    toggleByLabel(fixture, 'Use Cutoff').click();
    toggleByLabel(fixture, 'Use Custom Format Score').click();
    fixture.detectChanges();

    expect(component.instances()[0].monitoredOnly).toBe(false);
    expect(component.instances()[0].useCutoff).toBe(true);
    expect(component.instances()[0].useCustomFormatScore).toBe(true);
  });

  it('shows the always-on specials and anime toggles for Sonarr only', () => {
    const { fixture } = setup();

    const specialsToggle = toggleByLabel(fixture, 'Search for specials');
    const animeToggle = toggleByLabel(fixture, 'Search for anime');

    expect(specialsToggle).not.toBeNull();
    expect(specialsToggle.disabled).toBe(true);
    expect(specialsToggle.getAttribute('aria-checked')).toBe('true');
    expect(animeToggle).not.toBeNull();
    expect(animeToggle.disabled).toBe(true);
    expect(animeToggle.getAttribute('aria-checked')).toBe('true');

    const radarrToggle = fixture.nativeElement.querySelectorAll('.instance-row__header [role="switch"]')[1] as HTMLButtonElement;
    radarrToggle.click();
    fixture.detectChanges();

    const radarrDetails = fixture.nativeElement.querySelectorAll('.instance-row__details')[1] as HTMLElement;
    expect(radarrDetails.textContent).not.toContain('Search for specials');
    expect(radarrDetails.textContent).not.toContain('Search for anime');
  });

  it('shows the search mode select for Sonarr only', () => {
    const { fixture } = setup();

    expect(searchModeSelect(fixture, 0)).toBeDefined();

    const radarrToggle = fixture.nativeElement.querySelectorAll('.instance-row__header [role="switch"]')[1] as HTMLButtonElement;
    radarrToggle.click();
    fixture.detectChanges();

    expect(searchModeSelect(fixture, 1)).toBeUndefined();
  });

  it('shows the loaded search mode as selected', () => {
    const { fixture } = setup({
      config: { ...CONFIG, instances: [{ ...SONARR, sonarrSearchMode: SonarrSearchMode.Season }, RADARR] },
    });

    const trigger = searchModeSelect(fixture, 0)!.querySelector('.select-trigger') as HTMLButtonElement;
    expect(trigger.textContent!.trim()).toBe('Season');
  });

  it('sends the picked search mode on save', () => {
    const { fixture, component, updateConfig } = setup();

    const select = searchModeSelect(fixture, 0)!;
    (select.querySelector('.select-trigger') as HTMLButtonElement).click();
    fixture.detectChanges();
    const option = Array.from(select.querySelectorAll('.select-option')).find(
      (el) => el.textContent!.trim() === 'Episode',
    ) as HTMLButtonElement;
    option.click();
    fixture.detectChanges();

    expect(component.dirty()).toBe(true);

    saveButton(fixture).click();
    fixture.detectChanges();

    const sent = updateConfig.mock.calls[0][0] as UpdateSeekerConfig;
    expect(sent.instances[0].sonarrSearchMode).toBe(SonarrSearchMode.Episode);
    expect(sent.instances[1].sonarrSearchMode).toBe(SonarrSearchMode.Auto);
  });

  it('shows the release gate select for Radarr only', () => {
    const { fixture } = setup();

    expect(releaseGateSelect(fixture, 0)).toBeUndefined();

    const radarrToggle = fixture.nativeElement.querySelectorAll('.instance-row__header [role="switch"]')[1] as HTMLButtonElement;
    radarrToggle.click();
    fixture.detectChanges();

    expect(releaseGateSelect(fixture, 1)).toBeDefined();
  });

  it('marks a Whisparr v3 row as new and shows no release gate or search mode', () => {
    const whisparr: SeekerInstanceConfig = { ...RADARR, instanceName: 'Whisparr', instanceType: 'Whisparr', instanceVersion: 3, enabled: true };
    const { fixture } = setup({ config: { ...CONFIG, instances: [whisparr] } });

    const badge = fixture.nativeElement.querySelector('.instance-row__info app-new-badge') as HTMLElement;
    expect(badge.getAttribute('featureId')).toBe('seeker-whisparr');
    expect(releaseGateSelect(fixture, 0)).toBeUndefined();
    expect(fixture.nativeElement.textContent).not.toContain('Search Mode');
  });

  it('marks a Whisparr v2 row as new and shows the search mode without the specials and anime toggles', () => {
    const whisparr: SeekerInstanceConfig = { ...SONARR, instanceName: 'Whisparr', instanceType: 'Whisparr', instanceVersion: 2 };
    const { fixture } = setup({ config: { ...CONFIG, instances: [whisparr] } });

    const badge = fixture.nativeElement.querySelector('.instance-row__info app-new-badge') as HTMLElement;
    expect(badge.getAttribute('featureId')).toBe('seeker-whisparr');
    expect(searchModeSelect(fixture, 0)).toBeDefined();
    expect(releaseGateSelect(fixture, 0)).toBeUndefined();
    expect(fixture.nativeElement.textContent).not.toContain('Search for specials');
    expect(fixture.nativeElement.textContent).not.toContain('Search for anime');
  });

  it('marks a Lidarr row as new and shows no release gate or search mode', () => {
    const lidarr: SeekerInstanceConfig = { ...RADARR, instanceName: 'Lidarr', instanceType: 'Lidarr', enabled: true };
    const { fixture } = setup({ config: { ...CONFIG, instances: [lidarr] } });

    const badge = fixture.nativeElement.querySelector('.instance-row__info app-new-badge') as HTMLElement;
    expect(badge.getAttribute('featureId')).toBe('seeker-lidarr');
    expect(releaseGateSelect(fixture, 0)).toBeUndefined();
    expect(fixture.nativeElement.textContent).not.toContain('Search Mode');
  });

  it('marks a Chaptarr row as new and hides the custom format score toggle', () => {
    const chaptarr: SeekerInstanceConfig = { ...RADARR, instanceName: 'Chaptarr', instanceType: 'Chaptarr', enabled: true, useCustomFormatScore: false, readsCustomFormatScores: false };
    const { fixture } = setup({ config: { ...CONFIG, instances: [chaptarr] } });

    const badge = fixture.nativeElement.querySelector('.instance-row__info app-new-badge') as HTMLElement;
    expect(badge.getAttribute('featureId')).toBe('seeker-chaptarr');
    expect(releaseGateSelect(fixture, 0)).toBeUndefined();
    expect(fixture.nativeElement.textContent).not.toContain('Search Mode');
    expect(fixture.nativeElement.textContent).not.toContain('Use Custom Format Score');
  });

  it('marks a Sportarr row as new and hides search mode, monitored only and custom format score', () => {
    const sportarr: SeekerInstanceConfig = { ...SONARR, instanceName: 'Sportarr', instanceType: 'Sportarr', enabled: true, useCustomFormatScore: false, readsCustomFormatScores: false, choosesMonitoredOnly: false };
    const { fixture } = setup({ config: { ...CONFIG, instances: [sportarr] } });

    const badge = fixture.nativeElement.querySelector('.instance-row__info app-new-badge') as HTMLElement;
    expect(badge.getAttribute('featureId')).toBe('seeker-sportarr');
    expect(searchModeSelect(fixture, 0)).toBeUndefined();
    expect(fixture.nativeElement.textContent).not.toContain('Search for specials');
    expect(fixture.nativeElement.textContent).not.toContain('Search for anime');
    expect(fixture.nativeElement.textContent).not.toContain('Monitored Only');
    expect(fixture.nativeElement.textContent).not.toContain('Use Custom Format Score');
  });

  it('follows the server flags rather than the instance type for the toggles', () => {
    const hidden: SeekerInstanceConfig = { ...RADARR, enabled: true, readsCustomFormatScores: false, choosesMonitoredOnly: false };
    const { fixture } = setup({ config: { ...CONFIG, instances: [hidden] } });

    expect(fixture.nativeElement.textContent).not.toContain('Use Custom Format Score');
    expect(fixture.nativeElement.textContent).not.toContain('Monitored Only');
  });

  it('shows the custom format score toggle for a Radarr row', () => {
    const radarr: SeekerInstanceConfig = { ...RADARR, enabled: true };
    const { fixture } = setup({ config: { ...CONFIG, instances: [radarr] } });

    expect(fixture.nativeElement.textContent).toContain('Use Custom Format Score');
  });

  it('sends the picked release gate for the Radarr row only', () => {
    const { fixture, updateConfig } = setup();

    const radarrToggle = fixture.nativeElement.querySelectorAll('.instance-row__header [role="switch"]')[1] as HTMLButtonElement;
    radarrToggle.click();
    fixture.detectChanges();

    const select = releaseGateSelect(fixture, 1)!;
    (select.querySelector('.select-trigger') as HTMLButtonElement).click();
    fixture.detectChanges();
    const option = Array.from(select.querySelectorAll('.select-option')).find(
      (el) => el.textContent!.trim() === 'Follow Radarr availability',
    ) as HTMLButtonElement;
    option.click();
    fixture.detectChanges();

    saveButton(fixture).click();
    fixture.detectChanges();

    const sent = updateConfig.mock.calls[0][0] as UpdateSeekerConfig;
    expect(sent.instances[0].radarrReleaseGate).toBe(RadarrReleaseGate.ReleaseDate);
    expect(sent.instances[1].radarrReleaseGate).toBe(RadarrReleaseGate.ArrAvailability);
  });

  it('patches the instance limits typed into the numeric inputs', () => {
    const { fixture, component } = setup();

    setNumberField(fixture, 'Active Download Limit', '9');
    setNumberField(fixture, 'Recent Grab Window', '48');
    setNumberField(fixture, 'Min Cycle Time', '21');

    expect(component.instances()[0].activeDownloadLimit).toBe(9);
    expect(component.instances()[0].recentGrabWindowHours).toBe(48);
    expect(component.instances()[0].minCycleTimeDays).toBe(21);
  });

  it('falls back to the default limits when the numeric inputs are cleared', () => {
    const { fixture, component } = setup();

    setNumberField(fixture, 'Active Download Limit', '');
    setNumberField(fixture, 'Recent Grab Window', '');
    setNumberField(fixture, 'Min Cycle Time', '');

    expect(component.instances()[0].activeDownloadLimit).toBe(3);
    expect(component.instances()[0].recentGrabWindowHours).toBe(24);
    expect(component.instances()[0].minCycleTimeDays).toBe(7);
  });

  it('patches the skip tags edited in the chip input', () => {
    const { fixture, component } = setup();
    const field = chipField(fixture, 'Skip Tags');
    const input = field.querySelector('.chip-input') as HTMLInputElement;

    input.value = 'gamma';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(component.instances()[0].skipTags).toEqual(['alpha', 'beta', 'gamma']);

    (field.querySelector('.chip__remove') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(component.instances()[0].skipTags).toEqual(['beta', 'gamma']);
  });

  it('treats waiting chip text as a pending change until the text is removed', () => {
    const { fixture, component } = setup();
    const input = chipField(fixture, 'Skip Tags').querySelector('.chip-input') as HTMLInputElement;

    expect(component.hasPendingChanges()).toBe(false);

    input.value = 'pending-tag';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    input.value = '';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('disables Save while a chip input holds waiting text and saves the tag after Enter', () => {
    const { fixture, component, updateConfig } = setup();
    component.patchInstance(0, { ignoreStruckDownloads: true });
    fixture.detectChanges();

    const field = chipField(fixture, 'Skip Tags');
    const input = field.querySelector('.chip-input') as HTMLInputElement;
    input.value = 'gamma';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);

    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(updateConfig.mock.calls[0][0].instances[0].skipTags).toEqual(['alpha', 'beta', 'gamma']);
  });

  it('patches the include tags edited in the chip input', () => {
    const { fixture, component } = setup();
    const field = chipField(fixture, 'Include Tags');
    const input = field.querySelector('.chip-input') as HTMLInputElement;

    input.value = 'anime';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(component.instances()[0].includeTags).toEqual(['wanted', 'anime']);
    expect(component.instances()[0].skipTags).toEqual(['alpha', 'beta']);
    expect(component.dirty()).toBe(true);
  });

  it('blocks saving while proactive search has no enabled instance', () => {
    const { fixture, component } = setup();

    component.toggleInstance(0);
    fixture.detectChanges();

    expect(component.instanceError()).toBe('At least one instance must be enabled when proactive search is enabled');
    expect(fixture.nativeElement.querySelector('.instance-error').textContent).toContain('At least one instance');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);

    component.seekerForm.proactiveSearchEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.instanceError()).toBeUndefined();
    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('blocks saving while the grace period is out of range', () => {
    const { fixture, component } = setup();

    component.seekerForm.postReleaseGraceHours().value.set(100);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);

    component.seekerForm.postReleaseGraceHours().value.set(12);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('blocks saving while a visible quiet hours time is cleared', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursStart().value.set('');
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('allows saving a cleared quiet hours time once quiet hours are off', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursStart().value.set('');
    component.seekerForm.quietHoursEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('allows saving a cleared quiet hours time once proactive search is off', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursEnd().value.set('');
    component.seekerForm.proactiveSearchEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('blocks saving while a visible grace period is out of range', () => {
    const { fixture, component } = setup();

    component.seekerForm.postReleaseGraceHours().value.set(100);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('allows saving an out of range grace period once proactive search is off', () => {
    const { fixture, component } = setup();

    component.seekerForm.postReleaseGraceHours().value.set(100);
    component.seekerForm.proactiveSearchEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);
  });

  it('sends default quiet hours for cleared times', () => {
    const { fixture, component, updateConfig } = setup();

    component.seekerForm.quietHoursStart().value.set('');
    component.seekerForm.quietHoursEnd().value.set('');
    fixture.detectChanges();

    component.save();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ quietHoursStart: '23:00', quietHoursEnd: '07:00' }),
    );
  });

  it('confirms before turning round robin off and leaves it on when cancelled', async () => {
    const { fixture, component, confirm } = setup();

    const cancelled = component.confirmRoundRobin(false);
    expect(confirm.state()?.title).toBe('Disable Round Robin');
    confirm.cancel();

    expect(await cancelled).toBe(false);

    toggleByLabel(fixture, 'Round Robin').click();
    confirm.accept();
    await fixture.whenStable();

    expect(component.seekerForm.useRoundRobin().value()).toBe(false);
    expect(await component.confirmRoundRobin(true)).toBe(true);
    expect(confirm.state()).toBeNull();
  });

  it('loads quiet hours trimmed to HH:mm', () => {
    const { component } = setup();

    expect(component.seekerForm.quietHoursEnabled().value()).toBe(true);
    expect(component.seekerForm.quietHoursStart().value()).toBe('23:00');
    expect(component.seekerForm.quietHoursEnd().value()).toBe('07:30');
  });

  it('renders the time inputs only when quiet hours are enabled', () => {
    const { fixture, component } = setup();

    expect(fixture.nativeElement.querySelectorAll('app-time-input').length).toBe(2);

    component.seekerForm.quietHoursEnabled().value.set(false);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('app-time-input').length).toBe(0);
  });

  it('shows the quiet until time as hour and minute selects', () => {
    const { fixture } = setup();

    const until = Array.from(fixture.nativeElement.querySelectorAll('app-time-input')).find((el) =>
      (el as HTMLElement).textContent!.includes('Quiet Until'),
    ) as HTMLElement;
    const shown = Array.from(until.querySelectorAll('.select-trigger__text')).map((el) => el.textContent!.trim());

    expect(shown).toEqual(['07', '30']);
  });

  it('marks the form invalid when quiet hours start and end match', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursEnd().value.set('23:00');
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(true);
    expect(text(fixture)).toContain('Start and end must differ');
  });

  it('posts every edited field and goes clean again', () => {
    const { fixture, component, updateConfig, toasts } = setup();

    component.seekerForm.searchInterval().value.set(10);
    component.seekerForm.selectionStrategy().value.set(SelectionStrategy.NewestFirst);
    component.seekerForm.postReleaseGraceHours().value.set(24);
    component.patchInstance(0, { skipTags: ['gamma'], includeTags: ['anime'], ignoreStruckDownloads: true, recentGrabWindowHours: 48 });
    fixture.detectChanges();

    expect(component.dirty()).toBe(true);

    saveButton(fixture).click();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith({
      searchEnabled: true,
      searchInterval: 10,
      proactiveSearchEnabled: true,
      selectionStrategy: SelectionStrategy.NewestFirst,
      useRoundRobin: true,
      postReleaseGraceHours: 24,
      quietHoursEnabled: true,
      quietHoursStart: '23:00',
      quietHoursEnd: '07:30',
      instances: [
        {
          arrInstanceId: SONARR.arrInstanceId,
          enabled: true,
          skipTags: ['gamma'],
          includeTags: ['anime'],
          activeDownloadLimit: 3,
          ignoreStruckDownloads: true,
          recentGrabWindowHours: 48,
          restUnitsEnabled: false,
          restMaxDays: 30,
          minCycleTimeDays: 7,
          monitoredOnly: true,
          useCutoff: false,
          useCustomFormatScore: false,
          sonarrSearchMode: SonarrSearchMode.Auto,
          radarrReleaseGate: RadarrReleaseGate.ReleaseDate,
        },
        {
          arrInstanceId: RADARR.arrInstanceId,
          enabled: false,
          skipTags: [],
          includeTags: [],
          activeDownloadLimit: 5,
          ignoreStruckDownloads: true,
          recentGrabWindowHours: 48,
          restUnitsEnabled: true,
          restMaxDays: 60,
          minCycleTimeDays: 14,
          monitoredOnly: false,
          useCutoff: true,
          useCustomFormatScore: true,
          sonarrSearchMode: SonarrSearchMode.Auto,
          radarrReleaseGate: RadarrReleaseGate.ReleaseDate,
        },
      ],
    });
    expect(component.dirty()).toBe(false);
    expect(component.saving()).toBe(false);
    expect(component.saved()).toBe(true);
    expect(toasts).toContain('success:Seeker settings saved');
    expect(text(fixture)).toContain('Saved!');
  });

  it('falls back to the default interval and grace period on cleared inputs and shows them', () => {
    const { fixture, component, updateConfig } = setup();

    component.seekerForm.searchInterval().value.set(null as unknown as number);
    component.seekerForm.postReleaseGraceHours().value.set(null);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ searchInterval: 2, postReleaseGraceHours: 6 }),
    );
    expect(component.seekerForm.searchInterval().value()).toBe(2);
    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);
    expect(component.dirty()).toBe(false);
  });

  it('shows the default grace period and goes clean after saving a cleared one', () => {
    const { fixture, component, updateConfig } = setup();

    setNumberField(fixture, 'Post-Release Grace Period', '');
    expect(component.seekerForm.postReleaseGraceHours().value()).toBeNull();
    expect(component.dirty()).toBe(true);

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(expect.objectContaining({ postReleaseGraceHours: 6 }));
    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);
    expect(numberField(fixture, 'Post-Release Grace Period').value).toBe('6');
    expect(component.dirty()).toBe(false);
  });

  it('keeps the typed empty grace period when the save fails (control)', () => {
    const saveError = Object.assign(new ApiError('boom'), { statusCode: 500 });
    const { fixture, component } = setup({ saveError });

    setNumberField(fixture, 'Post-Release Grace Period', '');
    component.save();
    fixture.detectChanges();

    expect(component.seekerForm.postReleaseGraceHours().value()).toBeNull();
    expect(component.dirty()).toBe(true);
  });

  it('fills a cleared grace period when another field is edited while the save is in flight', () => {
    const { fixture, component, updateConfig } = setup();
    const save$ = new Subject<undefined>();
    updateConfig.mockReturnValue(save$);
    const roundRobin = component.seekerForm.useRoundRobin().value();

    setNumberField(fixture, 'Post-Release Grace Period', '');
    component.save();
    component.seekerForm.useRoundRobin().value.set(!roundRobin);
    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);
    expect(component.seekerForm.useRoundRobin().value()).toBe(!roundRobin);
    expect(component.dirty()).toBe(true);

    component.seekerForm.useRoundRobin().value.set(roundRobin);
    expect(component.dirty()).toBe(false);
  });

  it('keeps a grace period edited while the save is in flight (control)', () => {
    const { fixture, component, updateConfig } = setup();
    const save$ = new Subject<undefined>();
    updateConfig.mockReturnValue(save$);

    setNumberField(fixture, 'Post-Release Grace Period', '');
    component.save();
    fixture.detectChanges();

    setNumberField(fixture, 'Post-Release Grace Period', '12');

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(12);
    expect(component.dirty()).toBe(true);
  });

  it('clears the saved label after the confirmation delay', () => {
    vi.useFakeTimers();
    const { fixture, component } = setup();

    component.patchInstance(0, { ignoreStruckDownloads: true });
    component.save();
    fixture.detectChanges();

    expect(component.saved()).toBe(true);

    vi.advanceTimersByTime(1500);
    fixture.detectChanges();

    expect(component.saved()).toBe(false);
    expect(text(fixture)).toContain('Save Settings');
  });

  it('reports the server message on a rejected save and stays dirty', () => {
    const saveError = Object.assign(new ApiError('Active download limit must be positive'), { statusCode: 400 });
    const { fixture, component, toasts } = setup({ saveError });

    component.patchInstance(0, { ignoreStruckDownloads: true });
    component.save();
    fixture.detectChanges();

    expect(toasts).toContain('error:Active download limit must be positive');
    expect(component.saving()).toBe(false);
    expect(component.saved()).toBe(false);
    expect(component.hasPendingChanges()).toBe(true);
  });

  it('reports a generic message when the save fails for another reason', () => {
    const saveError = Object.assign(new ApiError('Internal Server Error'), { statusCode: 500 });
    const { component, toasts } = setup({ saveError });

    component.patchInstance(0, { ignoreStruckDownloads: true });
    component.save();

    expect(toasts).toContain('error:Internal Server Error');
  });

  it('maps the instance type to an icon and a badge severity', () => {
    const { fixture, component } = setup();

    expect(component.getInstanceIcon('Sonarr')).toBe('icons/ext/sonarr-light.svg');
    expect(component.getInstanceIcon('Radarr')).toBe('icons/ext/radarr-light.svg');
    expect(component.getInstanceTypeSeverity('Sonarr')).toBe('info');
    expect(component.getInstanceTypeSeverity('Radarr')).toBe('warning');
    expect(component.getInstanceTypeSeverity('Lidarr')).toBe('lidarr');

    const icons = fixture.nativeElement.querySelectorAll('.instance-row__icon');
    expect((icons[0] as HTMLImageElement).getAttribute('src')).toBe('icons/ext/sonarr-light.svg');
    expect((icons[1] as HTMLImageElement).getAttribute('src')).toBe('icons/ext/radarr-light.svg');
  });

  const QUIET_CONFIG: SeekerConfig = {
    ...CONFIG,
    quietHoursStart: '22:15:00',
    quietHoursEnd: '06:45:00',
  };

  it('keeps the grace period invalid while proactive search is on', () => {
    const { fixture, component } = setup();

    component.seekerForm.postReleaseGraceHours().value.set(100);
    fixture.detectChanges();

    expect(component.seekerForm.postReleaseGraceHours().errors().length).toBeGreaterThan(0);
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved grace period when proactive search is off', () => {
    const { fixture, component, updateConfig } = setup();

    component.seekerForm.postReleaseGraceHours().value.set(100);
    component.seekerForm.proactiveSearchEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ postReleaseGraceHours: 6 }),
    );
    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);
    expect(component.dirty()).toBe(false);
  });

  it('saves the last saved grace period when search is off', () => {
    const { fixture, component, updateConfig } = setup();

    component.seekerForm.postReleaseGraceHours().value.set(100);
    component.seekerForm.searchEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ postReleaseGraceHours: 6 }),
    );
    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);
  });

  it('keeps a visible quiet hours start invalid', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursStart().value.set('');
    fixture.detectChanges();

    expect(component.seekerForm.quietHoursStart().errors()[0]?.message).toBe('Start time is required');
    expect(text(fixture)).toContain('Start time is required');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved quiet hours start when quiet hours are off', () => {
    const { fixture, component, updateConfig } = setup({ config: QUIET_CONFIG });

    component.seekerForm.quietHoursStart().value.set('');
    component.seekerForm.quietHoursEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ quietHoursStart: '22:15' }),
    );
    expect(component.seekerForm.quietHoursStart().value()).toBe('22:15');
    expect(component.dirty()).toBe(false);
  });

  it('keeps a visible quiet hours end invalid', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursEnd().value.set('');
    fixture.detectChanges();

    expect(component.seekerForm.quietHoursEnd().errors()[0]?.message).toBe('End time is required');
    expect(text(fixture)).toContain('End time is required');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved quiet hours end when quiet hours are off', () => {
    const { fixture, component, updateConfig } = setup({ config: QUIET_CONFIG });

    component.seekerForm.quietHoursEnd().value.set('');
    component.seekerForm.quietHoursEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ quietHoursEnd: '06:45' }),
    );
    expect(component.seekerForm.quietHoursEnd().value()).toBe('06:45');
    expect(component.dirty()).toBe(false);
  });

  it('keeps matching quiet hours times invalid', () => {
    const { fixture, component } = setup();

    component.seekerForm.quietHoursEnd().value.set('23:00');
    fixture.detectChanges();

    expect(component.seekerForm.quietHoursEnd().errors()[0]?.message).toBe('Start and end must differ');
    expect(text(fixture)).toContain('Start and end must differ');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves the last saved quiet hours end when the times match while quiet hours are off', () => {
    const { fixture, component, updateConfig } = setup({ config: QUIET_CONFIG });

    component.seekerForm.quietHoursEnd().value.set('22:15');
    component.seekerForm.quietHoursEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    expect(updateConfig).toHaveBeenCalledWith(
      expect.objectContaining({ quietHoursEnd: '06:45' }),
    );
    expect(component.seekerForm.quietHoursEnd().value()).toBe('06:45');
    expect(component.dirty()).toBe(false);
  });

  it('keeps the instance error while search and proactive search are on', () => {
    const { fixture, component } = setup();

    component.toggleInstance(0);
    fixture.detectChanges();

    expect(component.instanceError()).toBe('At least one instance must be enabled when proactive search is enabled');
    expect(text(fixture)).toContain('At least one instance must be enabled when proactive search is enabled');
    expect(component.hasErrors()).toBe(true);
    expect(saveButton(fixture).disabled).toBe(true);
  });

  it('saves a switched off instance as edited when search is off', () => {
    const { fixture, component, updateConfig } = setup();

    component.toggleInstance(0);
    component.seekerForm.searchEnabled().value.set(false);
    fixture.detectChanges();

    expect(component.instanceError()).toBeUndefined();
    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = updateConfig.mock.calls[0][0] as UpdateSeekerConfig;
    expect(sent.instances[0].enabled).toBe(false);
    expect(sent.instances[1].enabled).toBe(false);
    expect(component.instances()[0].enabled).toBe(false);
    expect(component.dirty()).toBe(false);
  });

  it.each([
    { name: 'no instance is enabled', instances: [{ ...CONFIG.instances[0], enabled: false }] },
    { name: 'there are no instances', instances: [] },
  ])('saves proactive search as edited when search is off and $name', ({ instances }) => {
    const { fixture, component, updateConfig } = setup({
      config: { ...CONFIG, proactiveSearchEnabled: false, instances },
    });

    component.seekerForm.proactiveSearchEnabled().value.set(true);
    component.seekerForm.searchEnabled().value.set(false);
    fixture.detectChanges();
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = updateConfig.mock.calls[0][0] as UpdateSeekerConfig;
    expect(sent.searchEnabled).toBe(false);
    expect(sent.proactiveSearchEnabled).toBe(true);
    expect(component.seekerForm.proactiveSearchEnabled().value()).toBe(true);
    expect(component.dirty()).toBe(false);
  });

  it('saves a valid edited hidden instance field as edited', () => {
    const { fixture, component, updateConfig } = setup();

    component.patchInstance(0, { skipTags: ['new-tag'] });
    component.seekerForm.searchEnabled().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    const sent = updateConfig.mock.calls[0][0] as UpdateSeekerConfig;
    expect(sent.instances[0].skipTags).toEqual(['new-tag']);
    expect(sent.instances[0].enabled).toBe(true);
    expect(component.dirty()).toBe(false);
  });

  it('keeps other edits after a failed save that restored hidden fields', () => {
    const saveError = Object.assign(new ApiError('boom'), { statusCode: 400 });
    const { fixture, component } = setup({ saveError });

    component.seekerForm.postReleaseGraceHours().value.set(100);
    component.patchInstance(0, { skipTags: ['keep-me'] });
    component.seekerForm.searchEnabled().value.set(false);
    fixture.detectChanges();

    component.save();
    fixture.detectChanges();

    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(6);
    expect(component.instances()[0].skipTags).toEqual(['keep-me']);
    expect(component.dirty()).toBe(true);
  });

  it('sends the current grace period when the saved hidden value is invalid too', () => {
    const config: SeekerConfig = { ...CONFIG, searchEnabled: false, postReleaseGraceHours: 100 };
    const { fixture, component, updateConfig } = setup({ config });

    component.seekerForm.postReleaseGraceHours().value.set(90);
    component.patchInstance(0, { skipTags: ['keep-me'] });
    fixture.detectChanges();

    expect(component.hasErrors()).toBe(false);
    expect(saveButton(fixture).disabled).toBe(false);

    component.save();
    fixture.detectChanges();

    const sent = updateConfig.mock.calls[0][0] as UpdateSeekerConfig;
    expect(sent.postReleaseGraceHours).toBe(90);
    expect(component.seekerForm.postReleaseGraceHours().value()).toBe(90);
  });
});
