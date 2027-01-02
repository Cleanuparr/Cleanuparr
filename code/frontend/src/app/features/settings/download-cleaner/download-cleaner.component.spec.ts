import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { By } from '@angular/platform-browser';
import { CdkDragDrop } from '@angular/cdk/drag-drop';
import { of, Subject, throwError } from 'rxjs';
import { DownloadCleanerApi } from '@core/api/download-cleaner.api';
import { DownloadClientApi } from '@core/api/download-client.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { ConfirmService } from '@core/services/confirm.service';
import { ToastService } from '@core/services/toast.service';
import {
  DownloadCleanerConfig,
  OrphanedFilesConfig,
  SeedingRule,
} from '@shared/models/download-cleaner-config.model';
import { DownloadClientTypesResponse } from '@shared/models/download-client-config.model';
import {
  DownloadClientAuthField, DownloadClientCapability, DownloadClientTypeName,
  ScheduleUnit, SeedingRuleAction, TorrentPrivacyType,
} from '@shared/models/enums';
import { DownloadCleanerComponent } from './download-cleaner.component';
import { SeedingRuleModalComponent } from './seeding-rule-modal.component';

const RULE_A: SeedingRule = {
  id: 'rule-a',
  name: 'Movies cleanup',
  categories: ['movies'],
  trackerPatterns: [],
  priority: 0,
  privacyType: TorrentPrivacyType.Public,
  maxRatio: 2,
  minSeedTime: 0,
  maxSeedTime: 240,
  action: SeedingRuleAction.Delete,
  deleteSourceFiles: true,
};

const RULE_B: SeedingRule = {
  id: 'rule-b',
  name: 'TV cleanup',
  categories: ['tv'],
  trackerPatterns: ['tracker.example'],
  priority: 1,
  privacyType: TorrentPrivacyType.Private,
  maxRatio: -1,
  minSeedTime: 24,
  maxSeedTime: 720,
  action: SeedingRuleAction.Delete,
  deleteSourceFiles: false,
};

const CONFIG: DownloadCleanerConfig = {
  enabled: true,
  cronExpression: '0 0/15 * ? * * *',
  useAdvancedScheduling: false,
  ignoredDownloads: ['skip-me'],
  clients: [
    {
      downloadClientId: 'client-qb',
      downloadClientName: 'qBit box',
      downloadClientEnabled: true,
      downloadClientTypeName: DownloadClientTypeName.qBittorrent,
      seedingRules: [RULE_A, RULE_B],
      unlinkedConfig: {
        enabled: true,
        targetCategory: 'unlinked',
        useTag: true,
        recheckHardLinksBeforeCleanup: true,
        ignoredRootDirs: ['/mnt/cross-seed'],
        categories: ['tv'],
      },
      deadTorrentConfig: {
        enabled: true,
        targetCategory: 'dead',
        useTag: false,
        ignoreSeeders: false,
        maxStrikes: 5,
        categories: ['movies'],
      },
      orphanedFilesConfig: {
        enabled: true,
        scanDirectories: ['/data/torrents'],
        orphanedDirectory: '/data/orphaned',
        excludePatterns: ['*.nfo'],
        minFileAgeHours: 12,
        purgeAfterHours: 48,
      },
    },
    {
      downloadClientId: 'client-rt',
      downloadClientName: 'rTorrent box',
      downloadClientEnabled: true,
      downloadClientTypeName: DownloadClientTypeName.rTorrent,
      seedingRules: [],
      unlinkedConfig: null,
      deadTorrentConfig: null,
      orphanedFilesConfig: null,
    },
    {
      downloadClientId: 'client-sab',
      downloadClientName: 'SAB box',
      downloadClientEnabled: true,
      downloadClientTypeName: DownloadClientTypeName.Sabnzbd,
      seedingRules: [],
      unlinkedConfig: null,
      deadTorrentConfig: null,
      orphanedFilesConfig: null,
    },
  ],
};

function createApi(config: DownloadCleanerConfig, reloadedRules: SeedingRule[]) {
  return {
    getConfig: vi.fn(() => of(config)),
    getSeedingRules: vi.fn(() => of(reloadedRules)),
    deleteSeedingRule: vi.fn(() => of(undefined)),
    reorderSeedingRules: vi.fn(() => of(undefined)),
    updateUnlinkedConfig: vi.fn(() => of(undefined)),
    updateDeadTorrentConfig: vi.fn(() => of(undefined)),
    updateOrphanedFilesConfig: vi.fn((clientId: string, cfg: OrphanedFilesConfig) => of(cfg)),
    updateConfig: vi.fn(() => of(undefined)),
  };
}

const TYPES: DownloadClientTypesResponse = {
  types: [
    {
      typeName: DownloadClientTypeName.qBittorrent,
      supportsHttpAuth: true,
      authFields: [DownloadClientAuthField.Username, DownloadClientAuthField.Password],
      capabilities: [
        DownloadClientCapability.SeedingCleanup, DownloadClientCapability.TagFiltering,
        DownloadClientCapability.SeedersFiltering, DownloadClientCapability.DeadTorrent,
        DownloadClientCapability.IgnoreSeeders, DownloadClientCapability.OrphanClaims, DownloadClientCapability.Unlinked,
        DownloadClientCapability.Tagging,
      ],
    },
    {
      typeName: DownloadClientTypeName.rTorrent,
      supportsHttpAuth: true,
      authFields: [DownloadClientAuthField.Username, DownloadClientAuthField.Password],
      capabilities: [
        DownloadClientCapability.SeedingCleanup, DownloadClientCapability.OrphanClaims, DownloadClientCapability.Unlinked,
      ],
    },
    {
      typeName: DownloadClientTypeName.Sabnzbd,
      supportsHttpAuth: true,
      authFields: [DownloadClientAuthField.ApiKey],
      capabilities: [DownloadClientCapability.OrphanClaims],
    },
  ],
};

function createDownloadClientApi(types: DownloadClientTypesResponse = TYPES) {
  return {
    getTypes: vi.fn(() => of(types)),
  };
}

interface Setup {
  fixture: ComponentFixture<DownloadCleanerComponent>;
  component: DownloadCleanerComponent;
  api: ReturnType<typeof createApi>;
  downloadClientApi: ReturnType<typeof createDownloadClientApi>;
  toast: { success: ReturnType<typeof vi.fn>; error: ReturnType<typeof vi.fn> };
  confirm: ConfirmService;
}

function dropEvent(previousIndex: number, currentIndex: number): CdkDragDrop<SeedingRule[]> {
  return { previousIndex, currentIndex } as unknown as CdkDragDrop<SeedingRule[]>;
}

function createToast() {
  return { success: vi.fn(), error: vi.fn() };
}

describe('DownloadCleanerComponent', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  async function setup(
    config: DownloadCleanerConfig = CONFIG,
    reloadedRules: SeedingRule[] = [RULE_B],
    downloadClientApi: ReturnType<typeof createDownloadClientApi> = createDownloadClientApi(),
  ): Promise<Setup> {
    const api = createApi(config, reloadedRules);
    const toast = createToast();

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: DownloadCleanerApi, useValue: api },
        { provide: DownloadClientApi, useValue: downloadClientApi },
        { provide: ToastService, useValue: toast },
      ],
    });

    const fixture = TestBed.createComponent(DownloadCleanerComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      api,
      downloadClientApi,
      toast,
      confirm: TestBed.inject(ConfirmService),
    };
  }

  function chipInput(fixture: ComponentFixture<DownloadCleanerComponent>, label: string): HTMLInputElement {
    const field = Array.from(fixture.nativeElement.querySelectorAll('app-chip-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return field.querySelector('input')!;
  }

  function type(fixture: ComponentFixture<DownloadCleanerComponent>, input: HTMLInputElement, value: string): void {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function sectionSaveButton(fixture: ComponentFixture<DownloadCleanerComponent>, header: string): HTMLButtonElement {
    const accordion = Array.from(fixture.nativeElement.querySelectorAll('app-accordion') as NodeListOf<HTMLElement>)
      .find((el) => el.querySelector('.accordion__title')?.textContent?.trim() === header)!;
    return accordion.querySelector('.card-actions button') as HTMLButtonElement;
  }

  it('treats waiting chip text as a pending change until the text is removed', async () => {
    const { fixture, component } = await setup();
    const input = chipInput(fixture, 'Ignored Downloads');

    expect(component.hasPendingChanges()).toBe(false);

    type(fixture, input, 'pending-hash');
    expect(component.hasPendingChanges()).toBe(true);

    type(fixture, input, '');
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('disables the unlinked Save while its chip inputs hold waiting text', async () => {
    const { fixture, component } = await setup();
    component.unlinkedExpanded.set(true);
    component.unlinkedModel.update((m) => ({ ...m, targetCategory: 'unlinked-2' }));
    fixture.detectChanges();

    expect(sectionSaveButton(fixture, 'Unlinked Downloads').disabled).toBe(false);

    for (const label of ['Ignored Root Directories', 'Unlinked Categories']) {
      const input = chipInput(fixture, label);
      type(fixture, input, 'pending-value');
      expect(sectionSaveButton(fixture, 'Unlinked Downloads').disabled).toBe(true);
      type(fixture, input, '');
      expect(sectionSaveButton(fixture, 'Unlinked Downloads').disabled).toBe(false);
    }
  });

  it('disables the dead torrents Save while its Categories chip holds waiting text', async () => {
    const { fixture, component } = await setup();
    component.deadTorrentExpanded.set(true);
    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: 6 }));
    fixture.detectChanges();

    expect(sectionSaveButton(fixture, 'Dead Torrents').disabled).toBe(false);

    const input = chipInput(fixture, 'Categories');
    type(fixture, input, 'pending-category');
    expect(sectionSaveButton(fixture, 'Dead Torrents').disabled).toBe(true);

    type(fixture, input, '');
    expect(sectionSaveButton(fixture, 'Dead Torrents').disabled).toBe(false);
  });

  it('disables the orphaned files Save while its chip inputs hold waiting text', async () => {
    const { fixture, component } = await setup();
    component.orphanedFilesExpanded.set(true);
    component.orphanedFilesModel.update((m) => ({ ...m, orphanedDirectory: '/data/other' }));
    fixture.detectChanges();

    expect(sectionSaveButton(fixture, 'Orphaned Files').disabled).toBe(false);

    for (const label of ['Scan Directories', 'Exclude Patterns']) {
      const input = chipInput(fixture, label);
      type(fixture, input, 'pending-value');
      expect(sectionSaveButton(fixture, 'Orphaned Files').disabled).toBe(true);
      type(fixture, input, '');
      expect(sectionSaveButton(fixture, 'Orphaned Files').disabled).toBe(false);
    }
  });

  it('keeps waiting section text when a section is collapsed', async () => {
    const { fixture, component } = await setup();
    component.deadTorrentExpanded.set(true);
    fixture.detectChanges();
    type(fixture, chipInput(fixture, 'Categories'), 'pending-category');

    component.deadTorrentExpanded.set(false);
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    component.deadTorrentExpanded.set(true);
    fixture.detectChanges();
    expect(chipInput(fixture, 'Categories').value).toBe('pending-category');
  });

  it.each([
    { section: 'unlinked', label: 'Unlinked Categories' },
    { section: 'dead torrents', label: 'Categories' },
    { section: 'orphaned files', label: 'Scan Directories' },
  ])('asks before a client switch drops waiting $section text', async ({ section, label }) => {
    const { fixture, component, confirm } = await setup();
    component.unlinkedExpanded.set(section === 'unlinked');
    component.deadTorrentExpanded.set(section === 'dead torrents');
    component.orphanedFilesExpanded.set(section === 'orphaned files');
    fixture.detectChanges();
    type(fixture, chipInput(fixture, label), 'pending-value');
    const ask = vi.spyOn(confirm, 'confirm').mockResolvedValue(false);

    await component.onClientChange('client-rt');
    fixture.detectChanges();
    expect(ask).toHaveBeenCalledTimes(1);
    expect(component.selectedClientId()).toBe('client-qb');
    expect(chipInput(fixture, label).value).toBe('pending-value');

    ask.mockResolvedValue(true);
    await component.onClientChange('client-rt');
    fixture.detectChanges();
    expect(component.selectedClientId()).toBe('client-rt');
    expect(component.hasPendingChanges()).toBe(false);

    await component.onClientChange('client-qb');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(ask).toHaveBeenCalledTimes(2);
    expect(chipInput(fixture, label).value).toBe('');
  });

  it('clears waiting text on a client switch when both clients show the section', async () => {
    const second = { ...CONFIG.clients[0], downloadClientId: 'client-qb-2', downloadClientName: 'Second' };
    const { fixture, component, confirm } = await setup({ ...CONFIG, clients: [...CONFIG.clients, second] });
    component.unlinkedExpanded.set(true);
    component.deadTorrentExpanded.set(true);
    component.orphanedFilesExpanded.set(true);
    fixture.detectChanges();
    const labels = ['Unlinked Categories', 'Scan Directories', 'Exclude Patterns'];
    const inputs = labels.map((label) => chipInput(fixture, label));
    inputs.forEach((input) => type(fixture, input, 'pending-value'));
    vi.spyOn(confirm, 'confirm').mockResolvedValue(true);

    await component.onClientChange('client-qb-2');
    fixture.detectChanges();
    await fixture.whenStable();

    expect(component.selectedClientId()).toBe('client-qb-2');
    expect(labels.map((label) => chipInput(fixture, label))).toEqual(inputs);
    expect(inputs.map((input) => input.value)).toEqual(['', '', '']);
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('stays clean when the stored interval is not one of the offered options', async () => {
    const { component } = await setup({ ...CONFIG, cronExpression: '0 0/7 * ? * * *' });

    expect(component.dcForm.scheduleUnit().value()).toBe(ScheduleUnit.Minutes);
    expect(component.dcForm.scheduleEvery().value()).toBe(1);
    expect(component.dirty()).toBe(false);
  });

  it('shows the schedule of a new installation as every hour', async () => {
    const { component } = await setup({ ...CONFIG, cronExpression: '0 0 * * * ?' });

    expect(component.dcForm.scheduleUnit().value()).toBe(ScheduleUnit.Hours);
    expect(component.dcForm.scheduleEvery().value()).toBe(1);
    expect(component.dirty()).toBe(false);
  });

  it('loads the global config, parses the cron into schedule fields and selects the first client', async () => {
    const { fixture, component } = await setup();

    expect(component.dcForm.enabled().value()).toBe(true);
    expect(component.dcForm.useAdvancedScheduling().value()).toBe(false);
    expect(component.dcForm.scheduleUnit().value()).toBe(ScheduleUnit.Minutes);
    expect(component.dcForm.scheduleEvery().value()).toBe(15);
    expect(component.dcForm.ignoredDownloads().value()).toEqual(['skip-me']);
    expect(component.selectedClientId()).toBe('client-qb');
    expect(component.clientOptions()).toEqual([
      { label: 'qBit box', value: 'client-qb' },
      { label: 'rTorrent box', value: 'client-rt' },
      { label: 'SAB box', value: 'client-sab' },
    ]);
    expect(component.hasPendingChanges()).toBe(false);

    component.seedingRulesExpanded.set(true);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Movies cleanup');
    expect(fixture.nativeElement.textContent).toContain('TV cleanup');
  });

  it('hydrates the per-client sections from the selected client and reports them clean', async () => {
    const { component } = await setup();

    expect(component.unlinkedModel()).toEqual({
      enabled: true,
      targetCategory: 'unlinked',
      useTag: true,
      recheckHardLinksBeforeCleanup: true,
      ignoredRootDirs: ['/mnt/cross-seed'],
      categories: ['tv'],
    });
    expect(component.deadTorrentModel()).toEqual({
      enabled: true,
      targetCategory: 'dead',
      useTag: false,
      ignoreSeeders: false,
      maxStrikes: 5,
      categories: ['movies'],
    });
    expect(component.orphanedFilesModel()).toEqual({
      enabled: true,
      scanDirectories: ['/data/torrents'],
      orphanedDirectory: '/data/orphaned',
      excludePatterns: ['*.nfo'],
      minFileAgeHours: 12,
      purgeAfterHours: 48,
    });
    expect(component.unlinkedDirty()).toBe(false);
    expect(component.deadTorrentDirty()).toBe(false);
    expect(component.orphanedFilesDirty()).toBe(false);
  });

  it('falls back to the section defaults when the server omits them for a client', async () => {
    const { fixture, component } = await setup();

    await component.onClientChange('client-rt');
    fixture.detectChanges();

    expect(component.clientConfigs()[1].unlinkedConfig).not.toBeNull();
    expect(component.unlinkedModel()).toEqual({
      enabled: false,
      targetCategory: 'cleanuparr-unlinked',
      useTag: false,
      recheckHardLinksBeforeCleanup: false,
      ignoredRootDirs: [],
      categories: [],
    });
    expect(component.deadTorrentModel()).toEqual({
      enabled: false,
      targetCategory: 'cleanuparr-dead',
      useTag: false,
      ignoreSeeders: true,
      maxStrikes: 0,
      categories: [],
    });
    expect(component.orphanedFilesModel()).toEqual({
      enabled: false,
      scanDirectories: [],
      orphanedDirectory: '',
      excludePatterns: [],
      minFileAgeHours: 24,
      purgeAfterHours: null,
    });
    expect(component.unlinkedDirty()).toBe(false);
    expect(component.deadTorrentDirty()).toBe(false);
    expect(component.orphanedFilesDirty()).toBe(false);
  });

  it('gates the tag and dead torrent sections on the selected download client type', async () => {
    const { fixture, component } = await setup();

    expect(component.isSelectedClientQBittorrent()).toBe(true);
    expect(component.isTagFilterableClient()).toBe(true);
    expect(component.isTaggingCapableClient()).toBe(true);
    expect(component.isSeedersFilterableClient()).toBe(true);
    expect(component.isDeadTorrentCapableClient()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Dead Torrents');

    await component.onClientChange('client-rt');
    fixture.detectChanges();

    expect(component.isSelectedClientQBittorrent()).toBe(false);
    expect(component.isTagFilterableClient()).toBe(false);
    expect(component.isTaggingCapableClient()).toBe(false);
    expect(component.isSeedersFilterableClient()).toBe(false);
    expect(component.isDeadTorrentCapableClient()).toBe(false);
    expect(fixture.nativeElement.textContent).not.toContain('Dead Torrents');
  });

  it('shows seeding and unlinked but not dead torrent or seeders for an aMule client', async () => {
    const types: DownloadClientTypesResponse = {
      types: [{
        typeName: DownloadClientTypeName.Amule,
        supportsHttpAuth: false,
        authFields: [DownloadClientAuthField.Password],
        capabilities: [
          DownloadClientCapability.SeedingCleanup, DownloadClientCapability.OrphanClaims, DownloadClientCapability.Unlinked,
        ],
      }],
    };
    const config: DownloadCleanerConfig = {
      ...CONFIG,
      clients: [{
        downloadClientId: 'client-am',
        downloadClientName: 'aMule box',
        downloadClientEnabled: true,
        downloadClientTypeName: DownloadClientTypeName.Amule,
        seedingRules: [],
        unlinkedConfig: null,
        deadTorrentConfig: null,
        orphanedFilesConfig: null,
      }],
    };
    const { fixture, component } = await setup(config, [], createDownloadClientApi(types));

    expect(component.isSeedingCleanupCapableClient()).toBe(true);
    expect(component.isUnlinkedCapableClient()).toBe(true);
    expect(component.isDeadTorrentCapableClient()).toBe(false);
    expect(component.isSeedersFilterableClient()).toBe(false);
    expect(component.isRestrictedSeedingClient()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Seeding');
    expect(fixture.nativeElement.textContent).not.toContain('Dead Torrents');
  });

  it('shows the ignore seeders toggle only for clients with the capability', async () => {
    const types: DownloadClientTypesResponse = {
      types: TYPES.types.map((type) => type.typeName === DownloadClientTypeName.rTorrent
        ? { ...type, capabilities: [DownloadClientCapability.DeadTorrent] }
        : type),
    };
    const { fixture, component } = await setup(CONFIG, [RULE_B], createDownloadClientApi(types));

    component.deadTorrentExpanded.set(true);
    component.deadTorrentModel.update((m) => ({ ...m, enabled: true }));
    fixture.detectChanges();
    expect(component.isIgnoreSeedersCapableClient()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Ignore Seeders');

    await component.onClientChange('client-rt');
    fixture.detectChanges();
    component.deadTorrentExpanded.set(true);
    component.deadTorrentModel.update((m) => ({ ...m, enabled: true }));
    fixture.detectChanges();

    expect(component.isIgnoreSeedersCapableClient()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('Dead Torrents');
    expect(fixture.nativeElement.textContent).not.toContain('Ignore Seeders');
  });

  it('shows the unlinked use-tag toggle only for tagging-capable clients', async () => {
    const { fixture, component } = await setup();

    component.unlinkedExpanded.set(true);
    fixture.detectChanges();
    expect(component.isTaggingCapableClient()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Use Tag Instead');

    await component.onClientChange('client-rt');
    fixture.detectChanges();
    component.unlinkedExpanded.set(true);
    component.unlinkedModel.update((m) => ({ ...m, enabled: true }));
    fixture.detectChanges();

    expect(component.isTaggingCapableClient()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('Unlinked Categories');
    expect(fixture.nativeElement.textContent).not.toContain('Use Tag Instead');
  });

  it('shows the recheck hardlinks toggle only while unlinked is enabled', async () => {
    const { fixture, component } = await setup();

    component.unlinkedExpanded.set(true);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Recheck hardlinks before cleanup');

    component.unlinkedModel.update((m) => ({ ...m, enabled: false }));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).not.toContain('Recheck hardlinks before cleanup');
  });

  it('sends the recheck hardlinks flag when saving the unlinked section', async () => {
    const { component, api } = await setup();

    component.unlinkedModel.update((m) => ({ ...m, recheckHardLinksBeforeCleanup: false }));
    component.saveUnlinkedConfig();

    expect(api.updateUnlinkedConfig).toHaveBeenCalledWith('client-qb', expect.objectContaining({
      recheckHardLinksBeforeCleanup: false,
    }));
  });

  it('labels the unlinked downloads accordion with its hardlink subtitle', async () => {
    const { fixture } = await setup();

    expect(fixture.nativeElement.textContent).toContain('Handle downloads with no hardlinks');
    expect(fixture.nativeElement.textContent).not.toContain('Clean up orphaned downloads');
  });

  it('expands and collapses the unlinked downloads accordion from its header', async () => {
    const { fixture, component } = await setup();
    const header = Array.from(
      fixture.nativeElement.querySelectorAll('.accordion__header') as NodeListOf<HTMLButtonElement>,
    ).find((button) => button.textContent?.includes('Unlinked Downloads'));

    expect(header).toBeDefined();

    header!.click();
    fixture.detectChanges();
    expect(component.unlinkedExpanded()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Enable management of downloads that have no hardlinks');

    header!.click();
    fixture.detectChanges();
    expect(component.unlinkedExpanded()).toBe(false);
    expect(fixture.nativeElement.textContent).not.toContain('Enable management of downloads that have no hardlinks');
  });

  it('hides seeding rules and unlinked downloads for a seeding-incapable client but keeps orphaned files', async () => {
    const { fixture, component } = await setup();

    await component.onClientChange('client-sab');
    fixture.detectChanges();

    expect(component.selectedClient()?.downloadClientTypeName).toBe(DownloadClientTypeName.Sabnzbd);
    expect(component.isSeedingCleanupCapableClient()).toBe(false);
    expect(fixture.nativeElement.textContent).not.toContain('Seeding Rules');
    expect(fixture.nativeElement.textContent).not.toContain('Unlinked Downloads');
    expect(fixture.nativeElement.textContent).not.toContain('Dead Torrents');
    expect(fixture.nativeElement.textContent).toContain('Orphaned Files');
  });

  it('gates seeding rules and unlinked downloads on separate capabilities', async () => {
    const types: DownloadClientTypesResponse = {
      types: TYPES.types.map((type) => type.typeName === DownloadClientTypeName.rTorrent
        ? { ...type, capabilities: [DownloadClientCapability.Unlinked] }
        : type),
    };
    const { fixture, component } = await setup(CONFIG, [RULE_B], createDownloadClientApi(types));

    await component.onClientChange('client-rt');
    fixture.detectChanges();

    expect(component.isSeedingCleanupCapableClient()).toBe(false);
    expect(component.isUnlinkedCapableClient()).toBe(true);
    expect(fixture.nativeElement.textContent).not.toContain('Seeding Rules');
    expect(fixture.nativeElement.textContent).toContain('Unlinked Downloads');
  });

  it('renders no form while the types endpoint is still loading, then renders once it resolves', async () => {
    const types$ = new Subject<DownloadClientTypesResponse>();
    const downloadClientApi = createDownloadClientApi();
    downloadClientApi.getTypes.mockReturnValue(types$);
    const api = createApi(CONFIG, [RULE_B]);

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: DownloadCleanerApi, useValue: api },
        { provide: DownloadClientApi, useValue: downloadClientApi },
      ],
    });
    const fixture = TestBed.createComponent(DownloadCleanerComponent);
    fixture.detectChanges();
    const component = fixture.componentInstance;

    // forkJoin withholds the config too, so the whole form waits on types, not just capability gating.
    expect(component.loadError()).toBe(false);
    expect(fixture.nativeElement.textContent).not.toContain('Seeding Rules');
    expect(fixture.nativeElement.textContent).not.toContain('General');

    types$.next(TYPES);
    types$.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.isSeedingCleanupCapableClient()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Seeding Rules');
  });

  it('shows the connection error state when the types endpoint fails and recovers on retry', async () => {
    const downloadClientApi = createDownloadClientApi();
    downloadClientApi.getTypes.mockReturnValue(throwError(() => new Error('offline')));
    const api = createApi(CONFIG, []);

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: DownloadCleanerApi, useValue: api },
        { provide: DownloadClientApi, useValue: downloadClientApi },
      ],
    });
    const fixture = TestBed.createComponent(DownloadCleanerComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const component = fixture.componentInstance;
    expect(component.loadError()).toBe(true);
    expect(fixture.nativeElement.textContent).not.toContain('Seeding Rules');
    expect(fixture.nativeElement.textContent).toContain('Could not connect to server');

    downloadClientApi.getTypes.mockReturnValue(of(TYPES));
    component.retry();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.loadError()).toBe(false);
    expect(component.selectedClientId()).toBe('client-qb');
  });

  it('keeps the selection when the discard prompt is cancelled and drops the edits once confirmed', async () => {
    const { fixture, component, confirm } = await setup();

    component.unlinkedModel.update((m) => ({ ...m, categories: ['tv', 'movies'] }));
    fixture.detectChanges();
    expect(component.unlinkedDirty()).toBe(true);
    expect(component.hasPendingChanges()).toBe(true);

    const cancelled = component.onClientChange('client-rt');
    expect(confirm.state()?.title).toBe('Unsaved Changes');
    confirm.cancel();
    await cancelled;
    fixture.detectChanges();

    expect(component.selectedClientId()).toBe('client-qb');
    expect(component.unlinkedModel().categories).toEqual(['tv', 'movies']);

    const accepted = component.onClientChange('client-rt');
    confirm.accept();
    await accepted;
    fixture.detectChanges();

    expect(component.selectedClientId()).toBe('client-rt');

    await component.onClientChange('client-qb');
    fixture.detectChanges();

    expect(component.unlinkedModel().categories).toEqual(['tv']);
    expect(component.unlinkedDirty()).toBe(false);
  });

  it('restores the selected client in the dropdown when the discard prompt is cancelled', async () => {
    const { fixture, component, confirm } = await setup();

    component.unlinkedModel.update((m) => ({ ...m, categories: ['tv', 'movies'] }));
    fixture.detectChanges();
    expect(component.unlinkedDirty()).toBe(true);

    const trigger = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.select-trigger')).find(
      (candidate) => candidate.textContent!.trim() === 'qBit box',
    )!;
    trigger.click();
    fixture.detectChanges();
    const options = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.select-option'));
    options.find((candidate) => candidate.textContent!.trim() === 'rTorrent box')!.click();
    fixture.detectChanges();

    expect(confirm.state()?.title).toBe('Unsaved Changes');
    confirm.cancel();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.selectedClientId()).toBe('client-qb');
    expect(trigger.textContent!.trim()).toBe('qBit box');
  });

  it('saves the unlinked section with the edited payload and clears its dirty flag', async () => {
    const { fixture, component, api } = await setup();

    component.unlinkedModel.update((m) => ({ ...m, enabled: false, categories: ['movies'] }));
    fixture.detectChanges();
    expect(component.unlinkedDirty()).toBe(true);

    component.saveUnlinkedConfig();
    fixture.detectChanges();

    expect(api.updateUnlinkedConfig).toHaveBeenCalledWith('client-qb', {
      enabled: false,
      targetCategory: 'unlinked',
      useTag: true,
      recheckHardLinksBeforeCleanup: true,
      ignoredRootDirs: ['/mnt/cross-seed'],
      categories: ['movies'],
    });
    expect(component.unlinkedDirty()).toBe(false);
    expect(component.unlinkedSaved()).toBe(true);
  });

  function numberField(fixture: ComponentFixture<DownloadCleanerComponent>, label: string): HTMLInputElement {
    const wrapper = Array.from(fixture.nativeElement.querySelectorAll('app-number-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return wrapper.querySelector('.number-field') as HTMLInputElement;
  }

  it('shows the saved default for empty numeric fields and stays clean', async () => {
    const { fixture, component, api } = await setup();
    component.deadTorrentExpanded.set(true);
    component.orphanedFilesExpanded.set(true);
    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: null }));
    component.orphanedFilesModel.update((m) => ({
      ...m,
      minFileAgeHours: null,
      purgeAfterHours: null,
    }));
    fixture.detectChanges();

    component.saveDeadTorrentConfig();
    component.saveOrphanedFilesConfig();
    fixture.detectChanges();

    expect(api.updateDeadTorrentConfig).toHaveBeenCalledWith('client-qb', {
      enabled: true,
      targetCategory: 'dead',
      useTag: false,
      ignoreSeeders: false,
      maxStrikes: 0,
      categories: ['movies'],
    });
    expect(api.updateOrphanedFilesConfig).toHaveBeenCalledWith('client-qb', {
      enabled: true,
      scanDirectories: ['/data/torrents'],
      orphanedDirectory: '/data/orphaned',
      excludePatterns: ['*.nfo'],
      minFileAgeHours: 24,
      purgeAfterHours: undefined,
    });
    expect(numberField(fixture, 'Strikes').value).toBe('0');
    expect(numberField(fixture, 'Min File Age').value).toBe('24');
    expect(numberField(fixture, 'Purge Orphaned After').value).toBe('');
    expect(component.deadTorrentDirty()).toBe(false);
    expect(component.orphanedFilesDirty()).toBe(false);
  });

  it('keeps the typed empty orphaned files fields when the save fails (control)', async () => {
    const { fixture, component, api } = await setup();
    api.updateOrphanedFilesConfig.mockReturnValue(throwError(() => ({ message: 'boom' })));

    component.orphanedFilesModel.update((m) => ({ ...m, minFileAgeHours: null, purgeAfterHours: null }));
    fixture.detectChanges();

    component.saveOrphanedFilesConfig();
    fixture.detectChanges();

    expect(component.orphanedFilesModel().minFileAgeHours).toBeNull();
    expect(component.orphanedFilesModel().purgeAfterHours).toBeNull();
    expect(component.orphanedFilesDirty()).toBe(true);
  });

  it('keeps a Min File Age edited while the orphaned files save is in flight (control)', async () => {
    const { fixture, component, api } = await setup();
    const save$ = new Subject<OrphanedFilesConfig>();
    api.updateOrphanedFilesConfig.mockReturnValue(save$);

    component.orphanedFilesModel.update((m) => ({ ...m, minFileAgeHours: null }));
    fixture.detectChanges();
    component.saveOrphanedFilesConfig();
    fixture.detectChanges();

    component.orphanedFilesModel.update((m) => ({ ...m, minFileAgeHours: 48 }));
    fixture.detectChanges();

    save$.next({} as OrphanedFilesConfig);
    save$.complete();
    fixture.detectChanges();

    expect(component.orphanedFilesModel().minFileAgeHours).toBe(48);
    expect(component.orphanedFilesDirty()).toBe(true);
  });

  it('fills a cleared Min File Age when another field is edited while the save is in flight', async () => {
    const { fixture, component, api } = await setup();
    const save$ = new Subject<OrphanedFilesConfig>();
    api.updateOrphanedFilesConfig.mockReturnValue(save$);
    const directory = component.orphanedFilesModel().orphanedDirectory;

    component.orphanedFilesModel.update((m) => ({ ...m, minFileAgeHours: null }));
    fixture.detectChanges();
    component.saveOrphanedFilesConfig();
    component.orphanedFilesModel.update((m) => ({ ...m, orphanedDirectory: '/later-edit' }));
    save$.next({} as OrphanedFilesConfig);
    save$.complete();
    fixture.detectChanges();

    expect(component.orphanedFilesModel()).toMatchObject({ minFileAgeHours: 24, orphanedDirectory: '/later-edit' });
    expect(component.orphanedFilesDirty()).toBe(true);

    component.orphanedFilesModel.update((m) => ({ ...m, orphanedDirectory: directory }));
    expect(component.orphanedFilesDirty()).toBe(false);
  });

  it('keeps the typed empty Dead Torrent Strikes when the save fails (control)', async () => {
    const { fixture, component, api } = await setup();
    api.updateDeadTorrentConfig.mockReturnValue(throwError(() => ({ message: 'boom' })));

    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: null }));
    fixture.detectChanges();

    component.saveDeadTorrentConfig();
    fixture.detectChanges();

    expect(component.deadTorrentModel().maxStrikes).toBeNull();
    expect(component.deadTorrentDirty()).toBe(true);
  });

  it('keeps Dead Torrent Strikes edited while the save is in flight (control)', async () => {
    const { fixture, component, api } = await setup();
    const save$ = new Subject<undefined>();
    api.updateDeadTorrentConfig.mockReturnValue(save$);

    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: null }));
    fixture.detectChanges();
    component.saveDeadTorrentConfig();
    fixture.detectChanges();

    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: 8 }));
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.deadTorrentModel().maxStrikes).toBe(8);
    expect(component.deadTorrentDirty()).toBe(true);
  });

  it('reorders the seeding rules locally and posts the new order', async () => {
    const { fixture, component, api } = await setup();

    component.onRulesReorder(dropEvent(0, 1));
    fixture.detectChanges();

    expect(component.selectedClient()?.seedingRules.map((r) => r.name)).toEqual([
      'TV cleanup',
      'Movies cleanup',
    ]);
    expect(api.reorderSeedingRules).toHaveBeenCalledWith('client-qb', ['rule-b', 'rule-a']);
  });

  it('deletes a seeding rule only once confirmed and reloads the list afterwards', async () => {
    const { fixture, component, api, confirm } = await setup();

    const cancelled = component.deleteRule(RULE_A);
    expect(confirm.state()?.message).toContain('Movies cleanup');
    confirm.cancel();
    await cancelled;

    expect(api.deleteSeedingRule).not.toHaveBeenCalled();

    const accepted = component.deleteRule(RULE_A);
    confirm.accept();
    await accepted;
    fixture.detectChanges();

    expect(api.deleteSeedingRule).toHaveBeenCalledWith('rule-a');
    expect(api.getSeedingRules).toHaveBeenCalledWith('client-qb');
    expect(component.selectedClient()?.seedingRules.map((r) => r.name)).toEqual(['TV cleanup']);
    expect(component.rulesReloading()).toBe(false);
  });

  it('opens the rule modal empty for a new rule and reloads the list when the modal saves', async () => {
    const { fixture, component, api } = await setup();

    component.openRuleModal(RULE_B);
    fixture.detectChanges();
    expect(component.editingRule()).toBe(RULE_B);
    expect(component.ruleModalVisible()).toBe(true);

    component.openRuleModal();
    fixture.detectChanges();
    expect(component.editingRule()).toBeNull();
    expect(component.ruleModalVisible()).toBe(true);

    component.onSeedingRuleSaved();
    fixture.detectChanges();

    expect(api.getSeedingRules).toHaveBeenCalledWith('client-qb');
    expect(component.selectedClient()?.seedingRules).toEqual([RULE_B]);
  });

  it('reloads the seeding rules when the seeding rule modal emits saved', async () => {
    const { fixture, component, api } = await setup();

    component.openRuleModal(RULE_B);
    fixture.detectChanges();
    const modal: SeedingRuleModalComponent = fixture.debugElement.query(
      By.directive(SeedingRuleModalComponent),
    ).componentInstance;
    modal.saved.emit();
    fixture.detectChanges();

    expect(api.getSeedingRules).toHaveBeenCalledWith('client-qb');
    expect(component.selectedClient()?.seedingRules).toEqual([RULE_B]);
  });

  it('turns dirty after a global edit and posts the generated cron before going clean again', async () => {
    const { fixture, component, api } = await setup();

    expect(component.dirty()).toBe(false);

    component.dcForm.scheduleUnit().value.set(ScheduleUnit.Hours);
    fixture.detectChanges();

    expect(component.dcForm.scheduleEvery().value()).toBe(1);
    expect(component.dirty()).toBe(true);

    component.save();
    fixture.detectChanges();

    expect(api.updateConfig).toHaveBeenCalledWith({
      enabled: true,
      cronExpression: '0 0 0/1 ? * * *',
      useAdvancedScheduling: false,
      ignoredDownloads: ['skip-me'],
    });
    expect(component.dirty()).toBe(false);
    expect(component.saved()).toBe(true);
  });

  it('shows the saved basic schedule in the cron field after switching on Advanced Scheduling', async () => {
    const { fixture, component } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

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

    (fixture.nativeElement.querySelector('.card-actions button') as HTMLButtonElement).click();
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
      'app-input[helpkey="download-cleaner:cronExpression"] input',
    ) as HTMLInputElement;
    expect(cronInput.value).toBe('0 0/10 * ? * * *');
  });

  it('shows the chosen basic schedule after switching to advanced without saving', async () => {
    const { fixture, component } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0/10 * ? * * *');
  });

  it('shows the newest basic schedule when it changed while the save was running', async () => {
    const { fixture, component, api } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });
    const save$ = new Subject<undefined>();
    api.updateConfig.mockReturnValue(save$);

    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    expect(api.updateConfig).toHaveBeenCalledTimes(1);
    component.dcForm.scheduleEvery().value.set(15);
    fixture.detectChanges();
    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0/15 * ? * * *');
  });

  it('keeps a saved advanced interval that the basic options do not offer', async () => {
    const { fixture, component } = await setup({
      ...CONFIG,
      cronExpression: '0 0 0/8 ? * * *',
      useAdvancedScheduling: true,
    });
    expect(component.dcForm.cronExpression().value()).toBe('0 0 0/8 ? * * *');
    expect(component.hasPendingChanges()).toBe(false);

    component.dcForm.useAdvancedScheduling().value.set(false);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0 0/8 ? * * *');
    expect(component.hasPendingChanges()).toBe(false);
  });

  it.each(['0 0 9 ? * * *', '0 0/10 * ? * * *'])(
    'keeps the typed cron expression %s when advanced scheduling is switched off and on',
    async (typed) => {
      const { fixture, component } = await setup({
        ...CONFIG,
        cronExpression: '0 0/5 * ? * * *',
        useAdvancedScheduling: true,
      });

      component.dcForm.cronExpression().value.set(typed);
      fixture.detectChanges();
      component.dcForm.useAdvancedScheduling().value.set(false);
      fixture.detectChanges();
      component.dcForm.useAdvancedScheduling().value.set(true);
      fixture.detectChanges();

      expect(component.dcForm.cronExpression().value()).toBe(typed);
    },
  );

  it('has no pending changes after the basic schedule is set back with a switch to advanced in between', async () => {
    const { fixture, component } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);
    component.dcForm.useAdvancedScheduling().value.set(false);
    component.dcForm.scheduleEvery().value.set(5);
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);

    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    expect(component.dcForm.cronExpression().value()).toBe('0 0/5 * ? * * *');
  });

  it('shows the changed basic schedule in the cron field after a save between two switches to advanced', async () => {
    const { fixture, component } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(false);
    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(false);

    component.dcForm.scheduleEvery().value.set(5);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0/5 * ? * * *');
  });

  it('shows the basic schedule in the cron field after a switch to advanced during a save', async () => {
    const { fixture, component, api } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });
    const save$ = new Subject<undefined>();
    api.updateConfig.mockReturnValue(save$);

    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    component.dcForm.scheduleEvery().value.set(15);
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();
    expect(component.dcForm.cronExpression().value()).toBe('0 0/15 * ? * * *');

    component.dcForm.useAdvancedScheduling().value.set(false);
    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0/10 * ? * * *');
  });

  it('replaces a typed cron expression when the basic schedule is changed afterwards', async () => {
    const { fixture, component } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });

    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    component.dcForm.cronExpression().value.set('0 30 4 ? * * *');
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(false);
    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0/10 * ? * * *');
  });

  it('keeps a cron expression typed while the save is running as unsaved', async () => {
    const { fixture, component, api } = await setup({
      ...CONFIG,
      cronExpression: '0 0/5 * ? * * *',
      useAdvancedScheduling: false,
    });
    const save$ = new Subject<undefined>();
    api.updateConfig.mockReturnValue(save$);

    component.dcForm.scheduleEvery().value.set(10);
    fixture.detectChanges();
    component.save();
    expect(api.updateConfig).toHaveBeenCalledTimes(1);

    component.dcForm.useAdvancedScheduling().value.set(true);
    fixture.detectChanges();
    component.dcForm.cronExpression().value.set('0 0 9 ? * * *');
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.dcForm.cronExpression().value()).toBe('0 0 9 ? * * *');
    expect(component.hasPendingChanges()).toBe(true);
  });

  it('posts the raw cron expression when advanced scheduling is on', async () => {
    const { fixture, component, api } = await setup();

    component.dcForm.useAdvancedScheduling().value.set(true);
    component.dcForm.cronExpression().value.set('0 0 3 ? * *');
    fixture.detectChanges();

    component.save();

    expect(api.updateConfig).toHaveBeenCalledWith({
      enabled: true,
      cronExpression: '0 0 3 ? * *',
      useAdvancedScheduling: true,
      ignoredDownloads: ['skip-me'],
    });
  });

  it('stays dirty when the model is edited again while the per-client save is in flight', async () => {
    const { fixture, component, api } = await setup();

    const save$ = new Subject<undefined>();
    api.updateUnlinkedConfig.mockReturnValue(save$);

    component.unlinkedModel.update((m) => ({ ...m, categories: ['movies'] }));
    fixture.detectChanges();
    component.saveUnlinkedConfig();
    fixture.detectChanges();

    component.unlinkedModel.update((m) => ({ ...m, categories: ['movies', 'tv'] }));
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.unlinkedDirty()).toBe(true);
    expect(component.hasPendingChanges()).toBe(true);
  });

  it('does not clean the newly selected client when a stale save from the previous one resolves', async () => {
    const { fixture, component, api, confirm } = await setup();

    const save$ = new Subject<undefined>();
    api.updateUnlinkedConfig.mockReturnValue(save$);

    component.unlinkedModel.update((m) => ({ ...m, categories: ['movies'] }));
    fixture.detectChanges();
    component.saveUnlinkedConfig();
    fixture.detectChanges();

    const switched = component.onClientChange('client-rt');
    confirm.accept();
    await switched;
    fixture.detectChanges();

    component.unlinkedModel.update((m) => ({ ...m, categories: ['tv', 'movies'] }));
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.selectedClientId()).toBe('client-rt');
    expect(component.unlinkedDirty()).toBe(true);
  });

  it('does not clean the newly selected client when a stale dead torrent save resolves', async () => {
    const { fixture, component, api, confirm } = await setup();

    const save$ = new Subject<undefined>();
    api.updateDeadTorrentConfig.mockReturnValue(save$);

    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: 6 }));
    fixture.detectChanges();
    component.saveDeadTorrentConfig();
    fixture.detectChanges();

    const switched = component.onClientChange('client-rt');
    confirm.accept();
    await switched;
    fixture.detectChanges();

    component.deadTorrentModel.update((m) => ({ ...m, maxStrikes: 7 }));
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.selectedClientId()).toBe('client-rt');
    expect(component.deadTorrentDirty()).toBe(true);
  });

  it('does not clean the newly selected client when a stale orphaned files save resolves', async () => {
    const { fixture, component, api, confirm } = await setup();

    const save$ = new Subject<OrphanedFilesConfig>();
    api.updateOrphanedFilesConfig.mockReturnValue(save$);

    component.orphanedFilesModel.update((m) => ({ ...m, orphanedDirectory: '/data/other' }));
    fixture.detectChanges();
    component.saveOrphanedFilesConfig();
    fixture.detectChanges();

    const switched = component.onClientChange('client-rt');
    confirm.accept();
    await switched;
    fixture.detectChanges();

    component.orphanedFilesModel.update((m) => ({ ...m, orphanedDirectory: '/data/another' }));
    fixture.detectChanges();

    save$.next({} as OrphanedFilesConfig);
    save$.complete();
    fixture.detectChanges();

    expect(component.selectedClientId()).toBe('client-rt');
    expect(component.orphanedFilesDirty()).toBe(true);
  });

  it('resyncs the model when a deferred save resolves after the user switched away and back with no edits', async () => {
    const { fixture, component, api, confirm } = await setup();

    const save$ = new Subject<undefined>();
    api.updateUnlinkedConfig.mockReturnValue(save$);

    component.unlinkedModel.update((m) => ({ ...m, categories: ['movies'] }));
    fixture.detectChanges();
    component.saveUnlinkedConfig();
    fixture.detectChanges();

    const away = component.onClientChange('client-rt');
    confirm.accept();
    await away;
    fixture.detectChanges();

    await component.onClientChange('client-qb');
    fixture.detectChanges();

    // rehydrated from the stale pre-save snapshot since the response hasn't arrived yet
    expect(component.unlinkedModel().categories).toEqual(['tv']);

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.unlinkedModel().categories).toEqual(['movies']);
    expect(component.unlinkedDirty()).toBe(false);
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('does not clobber a fresh edit made after switching back to the same client while the save was in flight', async () => {
    const { fixture, component, api, confirm } = await setup();

    const save$ = new Subject<undefined>();
    api.updateUnlinkedConfig.mockReturnValue(save$);

    component.unlinkedModel.update((m) => ({ ...m, categories: ['movies'] }));
    fixture.detectChanges();
    component.saveUnlinkedConfig();
    fixture.detectChanges();

    const away = component.onClientChange('client-rt');
    confirm.accept();
    await away;
    fixture.detectChanges();

    await component.onClientChange('client-qb');
    fixture.detectChanges();

    component.unlinkedModel.update((m) => ({ ...m, categories: ['tv', 'movies'] }));
    fixture.detectChanges();

    save$.next(undefined);
    save$.complete();
    fixture.detectChanges();

    expect(component.unlinkedModel().categories).toEqual(['tv', 'movies']);
    expect(component.unlinkedDirty()).toBe(true);
  });

  it('shows the connection error state when loading fails and recovers on retry', async () => {
    const api = createApi(CONFIG, []);
    api.getConfig.mockReturnValue(throwError(() => new Error('offline')));

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        { provide: DownloadCleanerApi, useValue: api },
        { provide: DownloadClientApi, useValue: createDownloadClientApi() },
      ],
    });
    const fixture = TestBed.createComponent(DownloadCleanerComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const component = fixture.componentInstance;
    expect(component.loadError()).toBe(true);

    api.getConfig.mockReturnValue(of(CONFIG));
    component.retry();
    fixture.detectChanges();
    await Promise.resolve();
    fixture.detectChanges();

    expect(component.loadError()).toBe(false);
    expect(api.getConfig).toHaveBeenCalledTimes(2);
    expect(component.selectedClientId()).toBe('client-qb');
  });

  it('renders without a selected client and stays clean when there are no clients', async () => {
    const { component } = await setup({ ...CONFIG, clients: [] });

    expect(component.selectedClientId()).toBeNull();
    expect(component.clientOptions()).toEqual([]);
    expect(component.hasPendingChanges()).toBe(false);
  });

  it('toasts the backend message when deleting a seeding rule fails', async () => {
    const { fixture, component, api, toast, confirm } = await setup();

    api.deleteSeedingRule.mockReturnValue(throwError(() => new ApiError('Network error')));

    const accepted = component.deleteRule(RULE_A);
    confirm.accept();
    await accepted;
    fixture.detectChanges();

    expect(toast.error).toHaveBeenCalledWith('Network error');
  });

  it('toasts the backend message when reordering seeding rules fails', async () => {
    const { fixture, component, api, toast } = await setup();

    api.reorderSeedingRules.mockReturnValue(throwError(() => new ApiError('Save failed')));

    component.onRulesReorder(dropEvent(0, 1));
    fixture.detectChanges();
    await Promise.resolve();
    fixture.detectChanges();

    expect(toast.error).toHaveBeenCalledWith('Save failed');
  });

  it('toasts the backend message when reloading seeding rules fails', async () => {
    const { fixture, component, api, toast } = await setup();

    api.getSeedingRules.mockReturnValue(throwError(() => new ApiError('reload failed')));

    component.onSeedingRuleSaved();
    fixture.detectChanges();
    await Promise.resolve();
    fixture.detectChanges();

    expect(toast.error).toHaveBeenCalledWith('Failed to reload seeding rules: reload failed');
    expect(component.rulesReloading()).toBe(false);
  });
});
