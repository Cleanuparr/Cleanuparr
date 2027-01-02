import { test, expect, type Page, type Locator } from '@playwright/test';
import { loginAndGotoSettings,
  toggle,
  selectOption,
  ensureToggle,
  ensureAccordionExpanded,
  saveSettings,
  expectGuardOnLeave,
  expectNoGuardOnLeave, recordPosts } from '../helpers/ui';
import { loginAndGetToken } from '../helpers/app-api';
import { CleanuparrApi } from '../helpers/api';

// Behavior-parity spec for the Queue Cleaner settings form + stall-rule modal.
test.describe('Queue Cleaner UI', () => {
  // Privacy Type's hint contains "applies to", so hasText alone matches both fields.
  // Excluding the Privacy Type label picks the right one.
  function appliesToSelect(modal: Locator): Locator {
    return modal.locator('app-select').filter({ hasText: 'Applies to' }).filter({ hasNotText: 'Privacy Type' });
  }

  async function selectAppliesTo(modal: Locator, optionText: string): Promise<void> {
    const el = appliesToSelect(modal);
    await el.getByRole('combobox').click();
    await el.getByRole('option', { name: optionText, exact: true }).click();
  }

  async function openStallModal(page: Page) {
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Stalled Download Rules',
      page.getByRole('button', { name: 'Add Stall Rule' }),
    );
    await page.getByRole('button', { name: 'Add Stall Rule' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Stall Rule' });
    await expect(modal).toBeVisible();
    return modal;
  }

  test('master Enabled gates the form; advanced scheduling swaps fields', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const enabled = toggle(page, 'Enabled');

    await ensureToggle(enabled, false);
    await expect(toggle(page, 'Advanced Scheduling')).toHaveCount(0);

    await ensureToggle(enabled, true);
    const adv = toggle(page, 'Advanced Scheduling');
    await expect(adv).toBeVisible();

    await ensureToggle(adv, false);
    await expect(page.locator('app-select').filter({ hasText: 'Schedule Unit' })).toBeVisible();

    await ensureToggle(adv, true);
    await expect(page.locator('app-input').filter({ hasText: 'Cron Expression' })).toBeVisible();
    await expect(page.locator('app-select').filter({ hasText: 'Schedule Unit' })).toHaveCount(0);
  });

  test('saved basic schedule shows in the cron field after switching to advanced and survives reload', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await api.queueCleaner.getJsonConfig();
    try {
      await loginAndGotoSettings(page, 'queue-cleaner');
      await ensureToggle(toggle(page, 'Enabled'), true);
      await ensureToggle(toggle(page, 'Advanced Scheduling'), false);
      await selectOption(page, 'Schedule Unit', 'Minutes');
      const taken = String(original.cronExpression);
      const interval = [1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30].find(
        (value) => `0 0/${value} * ? * * *` !== taken,
      )!;
      const cron = `0 0/${interval} * ? * * *`;
      await selectOption(page, 'Every', String(interval));
      await saveSettings(page, 'queue_cleaner');

      await ensureToggle(toggle(page, 'Advanced Scheduling'), true);
      const cronInput = page.locator('app-input').filter({ hasText: 'Cron Expression' }).locator('input');
      await expect(cronInput).toHaveValue(cron);

      await saveSettings(page, 'queue_cleaner');
      await page.reload();
      await expect(toggle(page, 'Advanced Scheduling')).toHaveAttribute('aria-checked', 'true');
      await expect(cronInput).toHaveValue(cron);
    } finally {
      const restored = await api.queueCleaner.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('an unsaved basic schedule shows in the cron field after switching to advanced', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureToggle(toggle(page, 'Advanced Scheduling'), false);
    await selectOption(page, 'Schedule Unit', 'Hours');
    await selectOption(page, 'Every', '6');

    await ensureToggle(toggle(page, 'Advanced Scheduling'), true);
    const cronInput = page.locator('app-input').filter({ hasText: 'Cron Expression' }).locator('input');
    await expect(cronInput).toHaveValue('0 0 0/6 ? * * *');
  });

  test('saving with Force Import off keeps the stored Max Tries after the field was cleared', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await api.queueCleaner.getJsonConfig();
    try {
      const seeded = await api.queueCleaner.updateConfig({
        ...original,
        enabled: true,
        failedImport: { ...(original.failedImport as object), forceImport: true, forceImportMaxTries: 7 },
      });
      expect(seeded.ok).toBe(true);
      await loginAndGotoSettings(page, 'queue-cleaner');
      await ensureAccordionExpanded(page, 'Failed Import', toggle(page, 'Force Import'));
      const input = page.locator('app-number-input').filter({ hasText: 'Force Import Max Tries' }).locator('input');
      await expect(input).toHaveValue('7');

      await input.fill('');
      await ensureToggle(toggle(page, 'Force Import'), false);
      await saveSettings(page, 'queue_cleaner');

      await ensureToggle(toggle(page, 'Force Import'), true);
      await expect(input).toHaveValue('7');
      const stored = await api.queueCleaner.getJsonConfig();
      expect(stored.failedImport).toMatchObject({ forceImport: false, forceImportMaxTries: 7 });
    } finally {
      const restored = await api.queueCleaner.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('clearing Force Import Max Tries shows the required error only while Force Import is on', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(page, 'Failed Import', toggle(page, 'Force Import'));
    await ensureToggle(toggle(page, 'Force Import'), true);

    const wrapper = page.locator('app-number-input').filter({ hasText: 'Force Import Max Tries' });
    const input = wrapper.locator('input');
    await input.fill('');
    await input.press('Tab');
    await expect(wrapper.locator('.number-error')).toHaveText('This field is required');
    await expect(page.getByRole('button', { name: 'Save Settings' })).toBeDisabled();

    await ensureToggle(toggle(page, 'Force Import'), false);
    await expect(wrapper.locator('.number-error')).toHaveCount(0);
    await expect(input).toBeDisabled();
  });

  test('queue cleaner disabled saves the failed import max strikes instead of empty hidden fields', async ({ page }) => {
    const api = new CleanuparrApi({ token: await loginAndGetToken() });
    const original = await api.queueCleaner.getJsonConfig();
    try {
      await loginAndGotoSettings(page, 'queue-cleaner');
      await ensureToggle(toggle(page, 'Enabled'), true);
      const failedImport = page.locator('app-accordion').filter({ hasText: 'Failed Import' });
      const failedMaxStrikes = failedImport.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input');
      await ensureAccordionExpanded(page, 'Failed Import', failedMaxStrikes);
      const oldValue = await failedMaxStrikes.inputValue();

      await failedMaxStrikes.fill('');
      await ensureToggle(toggle(page, 'Enabled'), false);
      await expect(failedImport).toHaveCount(0);
      await saveSettings(page, 'queue_cleaner');

      await page.reload();
      await ensureToggle(toggle(page, 'Enabled'), true);
      const failedImportAfter = page.locator('app-accordion').filter({ hasText: 'Failed Import' });
      const maxStrikesAfter = failedImportAfter.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input');
      await ensureAccordionExpanded(page, 'Failed Import', maxStrikesAfter);
      await expect(maxStrikesAfter).toHaveValue(oldValue);
    } finally {
      const restored = await api.queueCleaner.updateConfig(original);
      expect(restored.ok).toBe(true);
    }
  });

  test('stall modal shows name-required and completion-range validation', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openStallModal(page);

    const createRequests = recordPosts(page, '/api/queue-rules/stall');

    const nameCard = modal.locator('app-input').filter({ hasText: 'Name' });
    await expect(nameCard.locator('.input-error')).toHaveCount(0);

    await modal.getByRole('button', { name: 'Create' }).click();
    await expect(modal).toBeVisible();
    await expect(nameCard.locator('.input-error')).toHaveText('Name is required');
    expect(createRequests).toEqual([]);

    await nameCard.locator('input').fill('My Rule');
    await expect(nameCard.locator('.input-error')).toHaveCount(0);

    const maxCard = modal.locator('app-number-input').filter({ hasText: 'Max Completion' });
    await modal.locator('app-number-input').filter({ hasText: 'Min Completion' }).locator('input').fill('80');
    await maxCard.locator('input').fill('10');
    await expect(maxCard.locator('.number-error')).toBeVisible();

    await modal.getByRole('button', { name: 'Cancel' }).click();
    await expect(modal).toBeHidden();
  });

  test('stall modal: the size field takes no minus sign', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openStallModal(page);
    await modal.getByRole('switch', { name: 'Reset Strikes on Progress' }).click();

    const size = modal.locator('app-size-input').filter({ hasText: 'Minimum Progress' }).locator('input');
    await size.pressSequentially('-5');

    await expect(size).toHaveValue('5');
  });

  test('stall modal: reset-on-progress reveals size field; public disables delete-private', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openStallModal(page);

    const minProgress = modal.locator('app-size-input').filter({ hasText: 'Minimum Progress' });
    await expect(minProgress).toHaveCount(0);
    await modal.getByRole('switch', { name: 'Reset Strikes on Progress' }).click();
    await expect(minProgress).toBeVisible();

    await selectOption(modal, 'Privacy Type', 'Public');
    await expect(modal.getByRole('switch', { name: 'Delete Private from Client' })).toBeDisabled();

    await modal.getByRole('button', { name: 'Cancel' }).click();
  });

  async function openSlowModal(page: Page) {
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Slow Download Rules',
      page.getByRole('button', { name: 'Add Slow Rule' }),
    );
    await page.getByRole('button', { name: 'Add Slow Rule' }).click();
    const modal = page.getByRole('dialog', { name: 'Add Slow Rule' });
    await expect(modal).toBeVisible();
    return modal;
  }

  test('slow modal: a new rule starts with the default speed unit', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openSlowModal(page);
    const minSpeed = modal.locator('app-size-input').filter({ hasText: 'Min Speed' });
    const activeUnit = minSpeed.locator('.size-unit-btn--active');
    await minSpeed.locator('input').fill('5');
    await minSpeed.getByRole('button', { name: 'MB/s' }).click();
    await expect(activeUnit).toHaveText('MB/s');
    await modal.getByRole('button', { name: 'Cancel' }).click();
    await expect(modal).toBeHidden();

    await openSlowModal(page);

    await expect(activeUnit).toHaveText('KB/s');
  });

  test('slow modal validates name + completion range and disables delete-private for public', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openSlowModal(page);

    const createRequests = recordPosts(page, '/api/queue-rules/slow');

    const nameCard = modal.locator('app-input').filter({ hasText: 'Name' });
    await expect(nameCard.locator('.input-error')).toHaveCount(0);

    await modal.getByRole('button', { name: 'Create' }).click();
    await expect(modal).toBeVisible();
    await expect(nameCard.locator('.input-error')).toHaveText('Name is required');
    expect(createRequests).toEqual([]);

    await nameCard.locator('input').fill('My Slow Rule');
    await expect(nameCard.locator('.input-error')).toHaveCount(0);

    const maxCard = modal.locator('app-number-input').filter({ hasText: 'Max Completion' });
    await modal.locator('app-number-input').filter({ hasText: 'Min Completion' }).locator('input').fill('80');
    await maxCard.locator('input').fill('10');
    await expect(maxCard.locator('.number-error')).toBeVisible();

    await selectOption(modal, 'Privacy Type', 'Public');
    await expect(modal.getByRole('switch', { name: 'Delete Private from Client' })).toBeDisabled();

    await modal.getByRole('button', { name: 'Cancel' }).click();
    await expect(modal).toBeHidden();
  });

  test('a stall rule created in the UI is persisted and survives a reload', async ({ page }) => {
    const name = `ui-stall-${Date.now()}`;
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openStallModal(page);

    await modal.locator('app-input').filter({ hasText: 'Name' }).locator('input').fill(name);
    await modal.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input').fill('12');
    await modal.locator('app-number-input').filter({ hasText: 'Min Completion' }).locator('input').fill('0');
    await modal.locator('app-number-input').filter({ hasText: 'Max Completion' }).locator('input').fill('90');

    // Create writes through its own endpoint, not the page's Save Settings button.
    const created = page.waitForResponse(
      (r) => r.url().endsWith('/api/queue-rules/stall') && r.request().method() === 'POST',
    );
    await modal.getByRole('button', { name: 'Create' }).click();
    expect((await created).status()).toBeLessThan(300);
    await expect(modal).toBeHidden();

    const card = page.locator('.rule-card').filter({ hasText: name });
    await expect(card).toBeVisible();

    await page.reload();
    // Enabled gates the rule sections and was never saved, so re-arm it client-side.
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Stalled Download Rules',
      page.getByRole('button', { name: 'Add Stall Rule' }),
    );
    await expect(card).toBeVisible();

    await card.getByRole('button', { name: 'Delete rule' }).click();
    const confirmDialog = page.getByRole('alertdialog', { name: 'Delete Stall Rule' });
    await confirmDialog.getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(card).toHaveCount(0);
  });

  test('a slow rule created in the UI is persisted and survives a reload', async ({ page }) => {
    const name = `ui-slow-${Date.now()}`;
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openSlowModal(page);

    await modal.locator('app-input').filter({ hasText: 'Name' }).locator('input').fill(name);
    await modal.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input').fill('9');
    await modal.locator('app-number-input').filter({ hasText: 'Min Completion' }).locator('input').fill('0');
    await modal.locator('app-number-input').filter({ hasText: 'Max Completion' }).locator('input').fill('100');
    await modal.locator('app-size-input').filter({ hasText: 'Minimum Speed' }).locator('input').first().fill('50');

    const created = page.waitForResponse(
      (r) => r.url().endsWith('/api/queue-rules/slow') && r.request().method() === 'POST',
    );
    await modal.getByRole('button', { name: 'Create' }).click();
    expect((await created).status()).toBeLessThan(300);
    await expect(modal).toBeHidden();

    const card = page.locator('.rule-card').filter({ hasText: name });
    await expect(card).toBeVisible();

    await page.reload();
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Slow Download Rules',
      page.getByRole('button', { name: 'Add Slow Rule' }),
    );
    await expect(card).toBeVisible();

    await card.getByRole('button', { name: 'Delete rule' }).click();
    await page.getByRole('alertdialog', { name: 'Delete Slow Rule' })
      .getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(card).toHaveCount(0);
  });

  test('editing a stall rule loads its values and persists the change', async ({ page }) => {
    const name = `ui-edit-${Date.now()}`;
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openStallModal(page);

    await modal.locator('app-input').filter({ hasText: 'Name' }).locator('input').fill(name);
    await modal.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input').fill('7');
    await modal.getByRole('button', { name: 'Create' }).click();
    await expect(modal).toBeHidden();

    const card = page.locator('.rule-card').filter({ hasText: name });
    await card.getByRole('button', { name: 'Edit rule' }).click();

    // The modal reads the values back from the rule the list endpoint served.
    const editModal = page.getByRole('dialog', { name: 'Edit Stall Rule' });
    await expect(editModal.locator('app-input').filter({ hasText: 'Name' }).locator('input')).toHaveValue(name);
    await expect(editModal.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input')).toHaveValue('7');

    await editModal.locator('app-number-input').filter({ hasText: 'Max Strikes' }).locator('input').fill('11');
    const updated = page.waitForResponse(
      (r) => r.url().includes('/api/queue-rules/stall/') && r.request().method() === 'PUT',
    );
    await editModal.getByRole('button', { name: 'Update' }).click();
    expect((await updated).status()).toBeLessThan(300);
    await expect(editModal).toBeHidden();

    await page.reload();
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Stalled Download Rules',
      page.getByRole('button', { name: 'Add Stall Rule' }),
    );
    await expect(card).toContainText('Max Strikes: 11');

    await card.getByRole('button', { name: 'Delete rule' }).click();
    await page.getByRole('alertdialog', { name: 'Delete Stall Rule' })
      .getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(card).toHaveCount(0);
  });

  test('stall modal: Applies to persists after save and reload', async ({ page }) => {
    const name = `ui-content-type-stall-${Date.now()}`;
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openStallModal(page);

    await modal.locator('app-input').filter({ hasText: 'Name' }).locator('input').fill(name);
    await selectAppliesTo(modal, 'New');

    const created = page.waitForResponse(
      (r) => r.url().endsWith('/api/queue-rules/stall') && r.request().method() === 'POST',
    );
    await modal.getByRole('button', { name: 'Create' }).click();
    expect((await created).status()).toBeLessThan(300);
    await expect(modal).toBeHidden();

    const card = page.locator('.rule-card').filter({ hasText: name });
    await expect(card).toBeVisible();

    await page.reload();
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Stalled Download Rules',
      page.getByRole('button', { name: 'Add Stall Rule' }),
    );
    await expect(card).toBeVisible();

    await card.getByRole('button', { name: 'Edit rule' }).click();
    const editModal = page.getByRole('dialog', { name: 'Edit Stall Rule' });
    await expect(appliesToSelect(editModal).getByRole('combobox')).toHaveText('New');

    await editModal.getByRole('button', { name: 'Cancel' }).click();
    await card.getByRole('button', { name: 'Delete rule' }).click();
    await page.getByRole('alertdialog', { name: 'Delete Stall Rule' })
      .getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(card).toHaveCount(0);
  });

  test('slow modal: Applies to persists after save and reload', async ({ page }) => {
    const name = `ui-content-type-slow-${Date.now()}`;
    await loginAndGotoSettings(page, 'queue-cleaner');
    const modal = await openSlowModal(page);

    await modal.locator('app-input').filter({ hasText: 'Name' }).locator('input').fill(name);
    await modal.locator('app-size-input').filter({ hasText: 'Minimum Speed' }).locator('input').first().fill('50');
    await selectAppliesTo(modal, 'Upgrade');

    const created = page.waitForResponse(
      (r) => r.url().endsWith('/api/queue-rules/slow') && r.request().method() === 'POST',
    );
    await modal.getByRole('button', { name: 'Create' }).click();
    expect((await created).status()).toBeLessThan(300);
    await expect(modal).toBeHidden();

    const card = page.locator('.rule-card').filter({ hasText: name });
    await expect(card).toBeVisible();

    await page.reload();
    await ensureToggle(toggle(page, 'Enabled'), true);
    await ensureAccordionExpanded(
      page,
      'Slow Download Rules',
      page.getByRole('button', { name: 'Add Slow Rule' }),
    );
    await expect(card).toBeVisible();

    await card.getByRole('button', { name: 'Edit rule' }).click();
    const editModal = page.getByRole('dialog', { name: 'Edit Slow Rule' });
    await expect(appliesToSelect(editModal).getByRole('combobox')).toHaveText('Upgrade');

    await editModal.getByRole('button', { name: 'Cancel' }).click();
    await card.getByRole('button', { name: 'Delete rule' }).click();
    await page.getByRole('alertdialog', { name: 'Delete Slow Rule' })
      .getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(card).toHaveCount(0);
  });

  test('unsaved-changes guard fires when dirty and clears after revert', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    const enabled = toggle(page, 'Enabled');

    await enabled.click();
    await expectGuardOnLeave(page);
    await enabled.click();
    await expectNoGuardOnLeave(page);
  });

  test('Usenet toggle is always checked and cannot be toggled off', async ({ page }) => {
    await loginAndGotoSettings(page, 'queue-cleaner');
    await ensureToggle(toggle(page, 'Enabled'), true);
    const usenetToggle = toggle(page, 'Remove failed SABnzbd downloads');
    await ensureAccordionExpanded(page, 'Usenet', usenetToggle);

    await expect(usenetToggle).toHaveAttribute('aria-checked', 'true');
    await expect(usenetToggle).toBeDisabled();

    await usenetToggle.click({ force: true });
    await expect(usenetToggle).toHaveAttribute('aria-checked', 'true');
  });
});
