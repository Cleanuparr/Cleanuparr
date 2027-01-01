import { test, expect } from '../fixtures/base';
import { select } from '../helpers/ui';

test.describe('General: Escape in a dropdown', () => {
  test('closes the dropdown first and the window second', async ({ authenticatedPage: page }) => {
    await page.goto('/settings/download-clients');
    await page.getByRole('button', { name: 'Add Client' }).first().click();
    const modal = page.getByRole('dialog', { name: 'Add Client' });
    const name = modal.getByLabel('Name', { exact: true });
    await name.fill('Typed before Escape');

    const trigger = select(modal, 'Client Type');
    await trigger.click();
    await expect(trigger).toHaveAttribute('aria-expanded', 'true');
    await page.keyboard.press('Escape');

    await expect(trigger).toHaveAttribute('aria-expanded', 'false');
    await expect(name).toHaveValue('Typed before Escape');

    await trigger.click();
    await modal.getByRole('listbox').click({ position: { x: 2, y: 2 } });
    await page.keyboard.press('Escape');
    await expect(trigger).toHaveAttribute('aria-expanded', 'false');
    await expect(name).toHaveValue('Typed before Escape');

    await page.keyboard.press('Escape');
    await expect(modal).toBeHidden();
  });
});
