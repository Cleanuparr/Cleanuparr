import { test, expect } from '@playwright/test';
import { loginAndGotoSettings } from '../helpers/ui';

test.describe('Account settings UI: API key from environment', () => {
  test('regenerate is disabled and the hint names the variable', async ({ page }) => {
    await loginAndGotoSettings(page, 'account');
    const card = page.locator('app-card').filter({ hasText: 'API Key' });

    await expect(card.getByRole('button', { name: 'Regenerate API Key' })).toBeDisabled();
    await expect(card.getByText('CLEANUPARR_API_KEY')).toBeVisible();
  });
});
