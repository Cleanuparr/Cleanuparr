import { expect, type Page, type Locator } from '@playwright/test';
import { TEST_CONFIG } from './test-config';

type Scope = Page | Locator;

/**
 * Log in through the browser UI and land on the dashboard.
 * Mirrors the flow used by the OIDC UI specs.
 */
export async function loginViaBrowser(page: Page): Promise<void> {
  await page.goto(`${TEST_CONFIG.appUrl}/auth/login`);
  await page.getByRole('textbox', { name: 'Username' }).fill(TEST_CONFIG.adminUsername);
  await page.getByRole('textbox', { name: 'Password' }).fill(TEST_CONFIG.adminPassword);
  await page.getByRole('button', { name: 'Sign In', exact: true }).click();
  await expect(page).toHaveURL(/\/dashboard/, { timeout: 15_000 });
}

export async function gotoSettings(page: Page, path: string): Promise<void> {
  await page.goto(`${TEST_CONFIG.appUrl}/settings/${path}`);
}

/** Log in, then navigate directly to a settings sub-page. */
export async function loginAndGotoSettings(page: Page, path: string): Promise<void> {
  await loginViaBrowser(page);
  await gotoSettings(page, path);
}

// --- Form-control locators ---------------------------------------------------
// The shared inputs and selects link their <label> to the control with for/id.
// The label also holds a help button and a "new" badge. Thus the accessible name
// contains more words than the label, and getByLabel is not reliable.
// Most helpers find the custom element by its tag and its label text.
// Then they find the native control in that element.
// The toggle helper finds the control by its aria-label.

/** A toggle (role=switch) located by its label (aria-label). */
export function toggle(scope: Scope, label: string): Locator {
  return scope.getByRole('switch', { name: label, exact: true });
}

/** The native <input> inside an app-input whose label contains `label`. */
export function textInput(scope: Scope, label: string): Locator {
  return scope.locator('app-input').filter({ hasText: label }).locator('input');
}

/** The native number <input> whose accessible name starts with `label`. Hints are excluded because they name other fields. */
export function numberInput(scope: Scope, label: string): Locator {
  return scope.getByRole('spinbutton', { name: new RegExp(`^${escapeRegExp(label)}\\b`) });
}

function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

/** The text entry <input> inside an app-chip-input whose label contains `label`. Hints are excluded because they name other fields. */
export function chipInput(scope: Scope, label: string): Locator {
  return scope.locator(`app-chip-input:has(.chip-label:has-text(${JSON.stringify(label)}))`).locator('input');
}

/** The combobox trigger button inside an app-select whose label contains `label`. */
export function select(scope: Scope, label: string): Locator {
  return scope.locator('app-select').filter({ hasText: label }).getByRole('combobox');
}

/** Open an app-select (by label) and pick an option by its visible text. */
export async function selectOption(scope: Scope, label: string, optionText: string): Promise<void> {
  const el = scope.locator('app-select').filter({ hasText: label });
  await el.getByRole('combobox').click();
  await el.getByRole('option', { name: optionText, exact: true }).click();
}

/** Read a toggle's checked state. */
export async function isToggleOn(sw: Locator): Promise<boolean> {
  return (await sw.getAttribute('aria-checked')) === 'true';
}

/** Ensure a toggle is in the desired state, clicking only if needed. */
export async function ensureToggle(sw: Locator, on: boolean): Promise<void> {
  if ((await isToggleOn(sw)) !== on) {
    await sw.click();
  }
}

/**
 * Ensure an app-accordion is expanded. Clicks the header only if `probe`
 * (an element inside the accordion body) is not already visible, so it works
 * regardless of the accordion's default state.
 */
export async function ensureAccordionExpanded(page: Page, header: string, probe: Locator): Promise<void> {
  if (!(await probe.first().isVisible().catch(() => false))) {
    await page.getByText(header, { exact: true }).click();
    await expect(probe.first()).toBeVisible({ timeout: 5_000 });
  }
}

/** Add a value to an app-chip-input (types + Enter). */
export async function addChip(scope: Scope, label: string, value: string): Promise<void> {
  const input = chipInput(scope, label);
  await input.fill(value);
  await input.press('Enter');
}

/** Fill the current-password dialog that sensitive actions open. */
export async function fillPasswordPrompt(
  page: Page,
  password: string = TEST_CONFIG.adminPassword,
): Promise<void> {
  const dialog = page.getByRole('dialog', { name: 'Password Required' });
  await expect(dialog).toBeVisible({ timeout: 5_000 });
  await textInput(dialog, 'Password').fill(password);
  await dialog.getByRole('button', { name: 'Continue' }).click();
  await expect(dialog).not.toBeVisible({ timeout: 5_000 });
}

/** Click Save Settings and assert the page's own config PUT succeeded. */
export async function saveSettings(page: Page, configName: string): Promise<void> {
  const put = page.waitForResponse(
    (r) => r.url().endsWith(`/api/configuration/${configName}`) && r.request().method() === 'PUT',
  );
  await page.getByRole('button', { name: /Save Settings|Saved!/ }).click();
  expect((await put).status()).toBeLessThan(300);
}

// --- Unsaved-changes navigation guard ---------------------------------------
// pendingChangesGuard shows a confirm alertdialog titled "Unsaved Changes"
// (buttons "Leave" / "Stay") when leaving a dirty settings route via a router
// link. Navigation goes through the sidebar link so the Angular guard fires
// (a full page.goto would bypass canDeactivate).

const GUARD = { name: 'Unsaved Changes' } as const;

/** Click a sidebar router link by its label. */
export function navLink(page: Page, label: string): Locator {
  return page.getByRole('link', { name: label, exact: true });
}

/**
 * Attempt to leave via the sidebar link and assert the unsaved-changes guard
 * appears, then stay on the page.
 */
export async function expectGuardOnLeave(page: Page, linkLabel = 'Dashboard'): Promise<void> {
  await navLink(page, linkLabel).click();
  const dialog = page.getByRole('alertdialog', { name: GUARD.name });
  await expect(dialog).toBeVisible({ timeout: 5_000 });
  await dialog.getByRole('button', { name: 'Stay', exact: true }).click();
  await expect(dialog).toBeHidden();
}

/**
 * Attempt to leave via the sidebar link and assert NO guard appears (the form
 * is not dirty), i.e. navigation proceeds. Returns having navigated away.
 */
export async function expectNoGuardOnLeave(page: Page, linkLabel = 'Dashboard'): Promise<void> {
  await navLink(page, linkLabel).click();
  await expect(page).toHaveURL(new RegExp(`/${linkLabel.toLowerCase()}`), { timeout: 5_000 });
  await expect(page.getByRole('alertdialog', { name: GUARD.name })).toHaveCount(0);
}

/** Collects the URL of every later POST whose URL contains `path`. */
export function recordPosts(page: Page, path: string): string[] {
  const urls: string[] = [];
  page.on('request', (request) => {
    if (request.method() === 'POST' && request.url().includes(path)) {
      urls.push(request.url());
    }
  });
  return urls;
}
