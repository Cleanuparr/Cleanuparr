import { test, expect } from '../fixtures/base';

test.describe('General: appearance settings page', () => {
  test('picking a theme changes the page and survives a reload', async ({ authenticatedPage }) => {
    await authenticatedPage.goto('/settings/appearance');
    await expect(
      authenticatedPage.getByRole('heading', { name: 'Appearance', exact: true }),
    ).toBeVisible();

    const html = authenticatedPage.locator('html');
    await expect(html).toHaveAttribute('data-theme', /^(dark|light)$/);
    const initial = await html.getAttribute('data-theme');
    expect(['dark', 'light']).toContain(initial);

    const target = initial === 'dark' ? 'light' : 'dark';
    const targetButton = authenticatedPage.getByRole('button', {
      name: target === 'dark' ? 'Dark' : 'Light',
      exact: true,
    });
    await expect(targetButton).toHaveAttribute('aria-pressed', 'false');
    await targetButton.click();
    await expect(html).toHaveAttribute('data-theme', target);
    await expect(targetButton).toHaveAttribute('aria-pressed', 'true');

    await authenticatedPage.reload();
    await expect(html).toHaveAttribute('data-theme', target);
    await expect(
      authenticatedPage.getByRole('button', {
        name: target === 'dark' ? 'Dark' : 'Light',
        exact: true,
      }),
    ).toHaveAttribute('aria-pressed', 'true');

    const other = target === 'dark' ? 'light' : 'dark';
    await authenticatedPage
      .getByRole('button', { name: other === 'dark' ? 'Dark' : 'Light', exact: true })
      .click();
    await expect(html).toHaveAttribute('data-theme', other);
  });
});
