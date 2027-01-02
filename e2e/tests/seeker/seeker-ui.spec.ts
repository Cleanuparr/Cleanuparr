import { test, expect } from '@playwright/test';
import { createArrInstance, deleteArrInstance, loginAndGetToken } from '../helpers/app-api';
import { TEST_CONFIG } from '../helpers/test-config';
import {
  loginAndGotoSettings,
  toggle,
  numberInput,
  ensureToggle,
  isToggleOn,
  saveSettings,
  expectGuardOnLeave,
  expectNoGuardOnLeave,
  chipInput,
} from '../helpers/ui';
import { CleanuparrApi } from '../helpers/api';

// Behavior-parity spec for the Seeker settings form.
test.describe('Seeker UI', () => {
  const interval = (page: import('@playwright/test').Page) =>
    page.locator('app-select').filter({ hasText: 'Search Interval' });
  const proactiveCard = (page: import('@playwright/test').Page) =>
    page.locator('app-card').filter({ hasText: 'Proactive Search' });
  const strategy = (page: import('@playwright/test').Page) =>
    page.locator('app-select').filter({ hasText: 'Selection Strategy' });

  test('Search Enabled gates the interval and the Proactive Search card', async ({ page }) => {
    await loginAndGotoSettings(page, 'seeker');
    const searchEnabled = toggle(page, 'Search Enabled');

    await ensureToggle(searchEnabled, false);
    await expect(interval(page)).toHaveCount(0);
    await expect(toggle(page, 'Proactive Search')).toHaveCount(0);

    await ensureToggle(searchEnabled, true);
    await expect(interval(page)).toBeVisible();
    await expect(toggle(page, 'Proactive Search')).toBeVisible();
  });

  test('Proactive Search gates the Selection Strategy select', async ({ page }) => {
    await loginAndGotoSettings(page, 'seeker');
    await ensureToggle(toggle(page, 'Search Enabled'), true);
    const proactive = toggle(page, 'Proactive Search');

    await ensureToggle(proactive, false);
    await expect(strategy(page)).toHaveCount(0);

    await ensureToggle(proactive, true);
    await expect(strategy(page)).toBeVisible();
  });

  test('proactive search disabled saves the grace period instead of an empty hidden field', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const configResponse = await api.seeker.getConfig();
    expect(configResponse.ok).toBe(true);
    const original = await configResponse.json() as Record<string, unknown>;
    const baseline = {
      ...original,
      searchEnabled: true,
      proactiveSearchEnabled: false,
      postReleaseGraceHours: 12,
    };
    const seeded = await api.seeker.updateConfig(baseline);
    expect(seeded.ok).toBe(true);
    try {
      await loginAndGotoSettings(page, 'seeker');
      await ensureToggle(toggle(page, 'Search Enabled'), true);
      await ensureToggle(toggle(page, 'Proactive Search'), true);
      const grace = numberInput(page, 'Post-Release Grace Period');
      await expect(grace).toHaveValue('12');

      await grace.fill('');
      await ensureToggle(toggle(page, 'Proactive Search'), false);
      await expect(grace).toHaveCount(0);
      await saveSettings(page, 'seeker');

      await page.reload();
      await ensureToggle(toggle(page, 'Search Enabled'), true);
      await ensureToggle(toggle(page, 'Proactive Search'), true);
      await expect(numberInput(page, 'Post-Release Grace Period')).toHaveValue('12');
    } finally {
      const restored = await api.seeker.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('keeps an instance switched off when search is turned off in the same save', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await (await api.seeker.getConfig()).json() as Record<string, unknown>;
    let createdId: string | undefined;
    try {
      const response = await api.arr.createInstance('radarr', {
        name: 'seeker-switched-off-e2e',
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'e2e-test-key',
        version: 6,
        enabled: true,
      });
      expect(response.status).toBeLessThan(300);
      const instanceId: string = (await response.json()).id;
      createdId = instanceId;
      const listed = await (await api.seeker.getConfig()).json() as { instances: { arrInstanceId: string }[] };
      const seeded = await api.seeker.updateConfig({
        ...listed,
        searchEnabled: true,
        proactiveSearchEnabled: true,
        instances: listed.instances.map((instance) => ({
          ...instance,
          enabled: instance.arrInstanceId === instanceId,
        })),
      });
      expect(seeded.ok).toBe(true);

      await loginAndGotoSettings(page, 'seeker');
      const row = page.locator('.instance-row').filter({ hasText: 'seeker-switched-off-e2e' });
      await ensureToggle(row.locator('.instance-row__header').getByRole('switch'), false);
      await ensureToggle(toggle(page, 'Search Enabled'), false);
      await saveSettings(page, 'seeker');

      const stored = await (await api.seeker.getConfig()).json() as {
        searchEnabled: boolean;
        instances: { arrInstanceId: string; enabled: boolean }[];
      };
      expect(stored.searchEnabled).toBe(false);
      expect(stored.instances.find((instance) => instance.arrInstanceId === instanceId)?.enabled).toBe(false);
    } finally {
      if (createdId) {
        await api.arr.deleteInstance('radarr', createdId);
      }
      const restored = await api.seeker.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('turns search off after the only enabled instance was deleted', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await (await api.seeker.getConfig()).json() as Record<string, unknown>;
    const created: string[] = [];
    try {
      for (const name of ['seeker-enabled-e2e', 'seeker-other-e2e']) {
        const response = await api.arr.createInstance('radarr', {
          name,
          url: TEST_CONFIG.mocks.arrUrl,
          apiKey: 'e2e-test-key',
          version: 6,
          enabled: true,
        });
        expect(response.status).toBeLessThan(300);
        created.push((await response.json()).id);
      }
      const [enabledId, otherId] = created;
      const listed = await (await api.seeker.getConfig()).json() as { instances: { arrInstanceId: string }[] };
      const seeded = await api.seeker.updateConfig({
        ...listed,
        searchEnabled: true,
        proactiveSearchEnabled: true,
        instances: listed.instances.map((instance) => ({
          ...instance,
          enabled: instance.arrInstanceId === enabledId,
        })),
      });
      expect(seeded.ok).toBe(true);
      const deleted = await api.arr.deleteInstance('radarr', enabledId);
      expect(deleted.status).toBeLessThan(300);
      created.splice(0, 1);

      await loginAndGotoSettings(page, 'seeker');
      await expect(page.locator('.instance-row').filter({ hasText: 'seeker-other-e2e' })).toBeVisible();
      await ensureToggle(toggle(page, 'Search Enabled'), false);
      await saveSettings(page, 'seeker');

      const stored = await (await api.seeker.getConfig()).json() as {
        searchEnabled: boolean;
        instances: { arrInstanceId: string; enabled: boolean }[];
      };
      expect(stored.searchEnabled).toBe(false);
      expect(stored.instances.find((instance) => instance.arrInstanceId === otherId)?.enabled).toBe(false);
    } finally {
      for (const id of created) {
        await api.arr.deleteInstance('radarr', id);
      }
      const restored = await api.seeker.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('Round Robin toggle asks for confirmation', async ({ page }) => {
    await loginAndGotoSettings(page, 'seeker');
    await ensureToggle(toggle(page, 'Search Enabled'), true);
    await ensureToggle(toggle(page, 'Proactive Search'), true);

    await toggle(page, 'Round Robin').click();
    const dialog = page.getByRole('alertdialog');
    await expect(dialog).toBeVisible({ timeout: 5_000 });
    // Dismiss without applying the change.
    await dialog.getByRole('button').first().click();
    await expect(dialog).toBeHidden();
  });

  test('unsaved-changes guard fires when dirty and clears after revert', async ({ page }) => {
    await loginAndGotoSettings(page, 'seeker');
    const searchEnabled = toggle(page, 'Search Enabled');

    await searchEnabled.click();
    await expectGuardOnLeave(page);
    await searchEnabled.click();
    await expectNoGuardOnLeave(page);
  });

  test('waiting Skip Tags text disables Save and asks before leaving', async ({ page }) => {
    const token = await loginAndGetToken();
    const name = `E2E Seeker Sonarr ${Date.now()}`;
    const create = await createArrInstance(token, 'sonarr', {
      name,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-test-key',
      version: 4,
    });
    const created = await create.text();
    expect(create.status, created).toBeLessThan(300);
    const instanceId = (JSON.parse(created) as { id: string }).id;

    try {
      await loginAndGotoSettings(page, 'seeker');
      const searchEnabled = toggle(page, 'Search Enabled');
      const proactive = toggle(page, 'Proactive Search');
      const searchEnabledWasOn = await isToggleOn(searchEnabled);
      await ensureToggle(searchEnabled, true);
      const proactiveWasOn = await isToggleOn(proactive);
      await ensureToggle(proactive, true);

      // New instances start with Seeker off, and Skip Tags shows for enabled ones only
      const row = page.locator('.instance-row').filter({ hasText: name });
      const instanceOn = row.locator('.instance-row__header').getByRole('switch');
      await ensureToggle(instanceOn, true);

      const skipTags = chipInput(row, 'Skip Tags');
      await expect(skipTags).toBeVisible();

      const grace = numberInput(page, 'Post-Release Grace Period');
      const originalGrace = await grace.inputValue();
      await grace.fill(originalGrace === '7' ? '8' : '7');

      const save = page.getByRole('button', { name: /Save Settings|Saved!/ });
      await expect(save).toBeEnabled();

      await skipTags.fill('pending-tag');
      await expect(save).toBeDisabled();

      await grace.fill(originalGrace);
      await expect(save).toBeDisabled();

      await expectGuardOnLeave(page);
      await expect(skipTags).toHaveValue('pending-tag');

      await skipTags.fill('');
      await ensureToggle(instanceOn, false);
      await ensureToggle(proactive, proactiveWasOn);
      await ensureToggle(searchEnabled, searchEnabledWasOn);
      await expectNoGuardOnLeave(page);
    } finally {
      const cleanup = await deleteArrInstance(token, 'sonarr', instanceId);
      expect.soft(cleanup.status, await cleanup.text()).toBeLessThan(300);
    }
  });
});
