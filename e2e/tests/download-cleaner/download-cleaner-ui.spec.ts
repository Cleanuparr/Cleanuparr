import { test, expect, type Page } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  deleteDownloadClient,
  getDownloadCleanerConfig,
  listDownloadClients,
  updateOrphanedFilesConfig,
  updateDownloadCleanerConfig,
} from '../helpers/app-api';
import { farFutureCron } from '../helpers/test-config';
import { loginAndGotoSettings,
  toggle,
  select,
  selectOption,
  ensureToggle,
  ensureAccordionExpanded,
  textInput,
  numberInput,
  addChip, chipInput, navLink, recordPosts } from '../helpers/ui';

const CLIENT_A = 'E2E DC One';
const CLIENT_B = 'E2E DC Two';
const CLIENT_TRANSMISSION = 'E2E DC Transmission';
const CLIENT_SABNZBD = 'E2E DC SABnzbd';
const CLIENT_AMULE = 'E2E DC aMule';

function clientPayload(name: string) {
  return {
    enabled: true,
    name,
    typeName: 'qBittorrent',
    host: 'http://localhost:8090',
    username: 'admin',
    password: 'adminadmin',
    urlBase: '',
    downloadDirectorySource: null,
    downloadDirectoryTarget: null,
  };
}

function transmissionClientPayload(name: string) {
  return {
    ...clientPayload(name),
    typeName: 'Transmission',
    host: 'http://localhost:9091',
    username: 'transmission',
    password: 'transmission',
  };
}

function sabnzbdClientPayload(name: string) {
  return {
    enabled: true,
    name,
    typeName: 'Sabnzbd',
    host: 'http://localhost:8070',
    apiKey: 'e2e-ui-key',
    urlBase: '',
    downloadDirectorySource: null,
    downloadDirectoryTarget: null,
  };
}

function amuleClientPayload(name: string) {
  return {
    enabled: true,
    name,
    typeName: 'Amule',
    host: 'http://localhost:4711',
    password: 'e2e-ui-password',
    urlBase: '',
    downloadDirectorySource: null,
    downloadDirectoryTarget: null,
  };
}

// Behavior-parity spec for the Download Cleaner form: global config, seeding-rule modal,
// and the per-client sub-configs (the linkedSignal-backed part with the highest migration risk).
test.describe.serial('Download Cleaner UI', () => {
  const createdIds: string[] = [];

  test.beforeAll(async () => {
    const token = await loginAndGetToken();
    await createDownloadClient(token, clientPayload(CLIENT_A));
    await createDownloadClient(token, clientPayload(CLIENT_B));
    await createDownloadClient(token, transmissionClientPayload(CLIENT_TRANSMISSION));
    await createDownloadClient(token, sabnzbdClientPayload(CLIENT_SABNZBD));
    await createDownloadClient(token, amuleClientPayload(CLIENT_AMULE));
    const clients = await listDownloadClients(token);
    for (const c of clients) {
      if ([CLIENT_A, CLIENT_B, CLIENT_TRANSMISSION, CLIENT_SABNZBD, CLIENT_AMULE].includes(c.name)) createdIds.push(c.id);
    }
  });

  test.afterAll(async () => {
    const token = await loginAndGetToken();
    for (const id of createdIds) {
      await deleteDownloadClient(token, id).catch(() => undefined);
    }
  });

  async function enableAndSelect(page: Page, clientName = CLIENT_A) {
    await loginAndGotoSettings(page, 'download-cleaner');
    await ensureToggle(toggle(page, 'Enabled'), true);
    await expect(select(page, 'Download Client')).toBeVisible();
    await selectOption(page, 'Download Client', clientName);
  }

  test('global Enabled gates the schedule and the per-client card', async ({ page }) => {
    await loginAndGotoSettings(page, 'download-cleaner');
    const enabled = toggle(page, 'Enabled');

    await ensureToggle(enabled, false);
    await expect(toggle(page, 'Advanced Scheduling')).toHaveCount(0);
    await expect(select(page, 'Download Client')).toHaveCount(0);

    await ensureToggle(enabled, true);
    await expect(toggle(page, 'Advanced Scheduling')).toBeVisible();
    await expect(select(page, 'Download Client')).toBeVisible();
  });

  test('seeding-rule modal requires a name and at least one category', async ({ page }) => {
    await enableAndSelect(page);
    await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
    await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

    const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
    await expect(modal).toBeVisible();

    const createRequests = recordPosts(page, '/api/seeding-rules/');

    const nameCard = modal.locator('app-input').filter({ hasText: 'Rule Name' });
    const catCard = modal.locator('app-chip-input').filter({ hasText: 'Categories' });
    await expect(nameCard.locator('.input-error')).toHaveCount(0);
    await expect(catCard.locator('.chip-error')).toHaveCount(0);

    await modal.getByRole('button', { name: 'Create', exact: true }).click();
    await expect(modal).toBeVisible();
    await expect(nameCard.locator('.input-error')).toHaveText('Name is required');
    await expect(catCard.locator('.chip-error')).toHaveText('At least one category is required');
    expect(createRequests).toEqual([]);

    await nameCard.locator('input').fill('My Rule');
    await expect(nameCard.locator('.input-error')).toHaveCount(0);
    await expect(catCard.locator('.chip-error')).toHaveText('At least one category is required');
  });

  test('saves Max Inactive Days and shows it on the rule card', async ({ page }) => {
    await enableAndSelect(page);
    await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
    await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

    const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
    await expect(modal).toBeVisible();

    await textInput(modal, 'Rule Name').fill('Inactive Rule');
    await addChip(modal, 'Categories', 'e2e-inactive');
    await numberInput(modal, 'Max Ratio').fill('2');
    await numberInput(modal, 'Max Inactive Days').fill('30');

    await modal.getByRole('button', { name: 'Create', exact: true }).click();
    await expect(modal).toBeHidden({ timeout: 10_000 });

    const card = page.locator('.rule-card').filter({ hasText: 'Inactive Rule' });
    await expect(card.getByText('Max Inactive: 30d', { exact: true })).toBeVisible({ timeout: 10_000 });
  });

  test('Max Inactive Days is hidden for a client that does not support it', async ({ page }) => {
    await enableAndSelect(page, CLIENT_TRANSMISSION);
    await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
    await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

    const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
    await expect(modal).toBeVisible();
    await expect(modal.locator('app-number-input').filter({ hasText: 'Min Seeders' })).toBeVisible();
    await expect(modal.locator('app-number-input').filter({ hasText: 'Max Inactive Days' })).toHaveCount(0);
  });

  test('Delete Source Files is shown only for the delete action', async ({ page }) => {
    await enableAndSelect(page);
    await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
    await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

    const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
    await expect(modal).toBeVisible();
    await expect(toggle(modal, 'Delete Source Files')).toBeVisible();

    await selectOption(modal, 'Action', 'Stop');
    await expect(toggle(modal, 'Delete Source Files')).toHaveCount(0);

    await selectOption(modal, 'Action', 'Delete');
    await expect(toggle(modal, 'Delete Source Files')).toBeVisible();
  });

  test('saves the stop action and shows it on the rule card', async ({ page }) => {
    await enableAndSelect(page);
    await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
    await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

    const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
    await expect(modal).toBeVisible();

    await textInput(modal, 'Rule Name').fill('Stop Rule');
    await addChip(modal, 'Categories', 'e2e-stop');
    await numberInput(modal, 'Max Ratio').fill('2');
    await selectOption(modal, 'Action', 'Stop');

    await modal.getByRole('button', { name: 'Create', exact: true }).click();
    await expect(modal).toBeHidden({ timeout: 10_000 });

    const card = page.locator('.rule-card').filter({ hasText: 'Stop Rule' });
    await expect(card.getByText('Action: Stop', { exact: true })).toBeVisible({ timeout: 10_000 });
    await expect(card.getByText(/^Delete Files:/)).toHaveCount(0);
  });

  test('per-client Dead Torrents requires strikes >= 3', async ({ page }) => {
    await enableAndSelect(page);
    const accordion = page.locator('app-accordion').filter({ hasText: 'Dead Torrents' });
    await ensureAccordionExpanded(page, 'Dead Torrents', accordion.getByRole('switch', { name: 'Enabled' }));

    await accordion.getByRole('switch', { name: 'Enabled' }).click();
    const strikes = accordion.locator('app-number-input').filter({ hasText: 'Strikes' });
    await strikes.locator('input').fill('1');
    await expect(strikes.locator('.number-error')).toBeVisible();

    await strikes.locator('input').fill('5');
    await expect(strikes.locator('.number-error')).toHaveCount(0);
  });

  test('switching client with unsaved per-client edits prompts to discard', async ({ page }) => {
    await enableAndSelect(page, CLIENT_A);

    // Make a per-client edit (enable Dead Torrents) so the client's sub-config is dirty.
    const accordion = page.locator('app-accordion').filter({ hasText: 'Dead Torrents' });
    await ensureAccordionExpanded(page, 'Dead Torrents', accordion.getByRole('switch', { name: 'Enabled' }));
    await accordion.getByRole('switch', { name: 'Enabled' }).click();

    // Switching clients must prompt to discard the unsaved edits.
    await selectOption(page, 'Download Client', CLIENT_B);
    const dialog = page.getByRole('alertdialog', { name: 'Unsaved Changes' });
    await expect(dialog).toBeVisible({ timeout: 5_000 });
    await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(dialog).toBeHidden();
    await expect(select(page, 'Download Client')).toHaveText(CLIENT_A);

    await selectOption(page, 'Download Client', CLIENT_B);
    await dialog.getByRole('button', { name: 'Discard', exact: true }).click();
    await expect(select(page, 'Download Client')).toHaveText(CLIENT_B);
  });

  test('SABnzbd hides seeding rules, unlinked downloads and dead torrents, but keeps orphaned files', async ({ page }) => {
    await enableAndSelect(page, CLIENT_SABNZBD);

    await expect(page.locator('app-accordion').filter({ hasText: 'Seeding Rules' })).toHaveCount(0);
    await expect(page.locator('app-accordion').filter({ hasText: 'Unlinked Downloads' })).toHaveCount(0);
    await expect(page.locator('app-accordion').filter({ hasText: 'Dead Torrents' })).toHaveCount(0);
    await expect(page.locator('app-accordion').filter({ hasText: 'Orphaned Files' })).toBeVisible();
  });

  test('empty Min File Age is saved as 24 and shown while Purge Orphaned After stays empty', async ({ page }) => {
    const token = await loginAndGetToken();
    const clients = await listDownloadClients(token);
    const clientId = clients.find((client) => client.name === CLIENT_A)!.id;
    const configRes = await getDownloadCleanerConfig(token);
    expect(configRes.ok).toBe(true);
    const config = (await configRes.json()) as {
      clients: Array<{
        downloadClientId: string;
        orphanedFilesConfig: {
          enabled: boolean;
          scanDirectories: string[];
          orphanedDirectory: string;
          excludePatterns: string[];
          minFileAgeHours: number;
          purgeAfterHours?: number | null;
        } | null;
      }>;
    };
    const original = config.clients.find((client) => client.downloadClientId === clientId)?.orphanedFilesConfig ?? {
      enabled: false,
      scanDirectories: [],
      orphanedDirectory: '/e2e-orphan-dest',
      excludePatterns: [],
      minFileAgeHours: 24,
      purgeAfterHours: null,
    };

    try {
      await enableAndSelect(page, CLIENT_A);
      const accordion = page.locator('app-accordion').filter({ hasText: 'Orphaned Files' });
      await ensureAccordionExpanded(page, 'Orphaned Files', accordion.getByRole('switch', { name: 'Enabled' }));
      await ensureToggle(accordion.getByRole('switch', { name: 'Enabled' }), true);

      const scanDir = `/e2e-orphan-scan-${Date.now()}`;
      const orphanedDir = `/e2e-orphan-dest-${Date.now()}`;
      await addChip(accordion, 'Scan Directories', scanDir);
      await textInput(accordion, 'Orphaned Directory').fill(orphanedDir);
      await numberInput(accordion, 'Min File Age').fill('');
      await numberInput(accordion, 'Purge Orphaned After').fill('');

      const saveButton = accordion.getByRole('button', { name: 'Save', exact: true });
      await expect(saveButton).toBeEnabled();
      const saved = page.waitForResponse(
        (response) =>
          response.request().method() === 'PUT' &&
          response.url().endsWith(`/api/orphaned-files-config/${clientId}`),
      );
      await saveButton.click();
      const savedResponse = await saved;
      expect(savedResponse.status()).toBe(200);
      const savedBody = (await savedResponse.json()) as { minFileAgeHours: number; purgeAfterHours: number | null };
      expect(savedBody.minFileAgeHours).toBe(24);
      expect(savedBody.purgeAfterHours).toBeNull();

      await expect(numberInput(accordion, 'Min File Age')).toHaveValue('24');
      await expect(numberInput(accordion, 'Purge Orphaned After')).toHaveValue('');
      await expect(saveButton).toBeDisabled();
    } finally {
      const restored = await updateOrphanedFilesConfig(token, clientId, original);
      expect(restored.ok).toBe(true);
    }
  });

  test('the aMule seeding-rule modal offers only Delete and hides the privacy, tracker and source-file fields', async ({ page }) => {
    await enableAndSelect(page, CLIENT_AMULE);
    await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
    await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

    const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
    await expect(modal).toBeVisible();

    await expect(modal.locator('app-select').filter({ hasText: 'Privacy Type' })).toHaveCount(0);
    await expect(modal.locator('app-chip-input').filter({ hasText: 'Tracker Patterns' })).toHaveCount(0);
    await expect(toggle(modal, 'Delete Source Files')).toHaveCount(0);

    const action = modal.locator('app-select').filter({ hasText: 'Action' });
    await action.getByRole('combobox').click();
    await expect(action.getByRole('option')).toHaveCount(1);
    await expect(action.getByRole('option', { name: 'Delete', exact: true })).toBeVisible();
  });

  test('a failed types load shows the error state and recovers on retry', async ({ page }) => {
    await page.route('**/download_client/types', (route) => route.abort());
    await loginAndGotoSettings(page, 'download-cleaner');

    await expect(page.getByRole('heading', { name: 'Could not connect to server' })).toBeVisible();

    await page.unroute('**/download_client/types');
    await page.getByRole('button', { name: 'Retry' }).click();

    await expect(toggle(page, 'Enabled')).toBeVisible();
  });

  test('leaving the page with waiting seeding-rule text asks first', async ({ page }) => {
    const token = await loginAndGetToken();
    const current = (await (await getDownloadCleanerConfig(token)).json()) as {
      enabled: boolean;
      cronExpression: string;
      useAdvancedScheduling: boolean;
      ignoredDownloads: string[];
    };

    const update = await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads: current.ignoredDownloads ?? [],
    });
    expect(update.status, await update.text()).toBeLessThan(300);

    try {
      await enableAndSelect(page);
      await ensureAccordionExpanded(page, 'Seeding Rules', page.getByRole('button', { name: 'Add Seeding Rule' }));
      await page.getByRole('button', { name: 'Add Seeding Rule' }).click();

      const modal = page.getByRole('dialog', { name: 'Add Seeding Rule' });
      await expect(modal).toBeVisible();
      await chipInput(modal, 'Categories').fill('pending-category');

      await navLink(page, 'Dashboard').dispatchEvent('click');
      await expect(page.getByRole('alertdialog', { name: 'Unsaved Changes' })).toBeVisible({ timeout: 5_000 });
    } finally {
      const cleanup = await updateDownloadCleanerConfig(token, {
        enabled: current.enabled,
        cronExpression: current.cronExpression,
        useAdvancedScheduling: current.useAdvancedScheduling,
        ignoredDownloads: current.ignoredDownloads ?? [],
      });
      expect.soft(cleanup.status, await cleanup.text()).toBeLessThan(300);
    }
  });
});
