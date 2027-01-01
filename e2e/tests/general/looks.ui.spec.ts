import type { Page } from '@playwright/test';
import { test, expect } from '../fixtures/base';
import { chipInput, ensureAccordionExpanded, ensureToggle, toggle } from '../helpers/ui';

const LOOKS = [
  'clear-glass',
  'accent-light',
  'accent-edges',
  'cool-slate',
  'classic',
  'retro',
  'christmas',
  'terminal',
  'paper',
  'midnight',
  'blueprint',
  'halloween',
  'high-contrast',
] as const;

const NEW_LOOKS = [
  'classic',
  'retro',
  'christmas',
  'terminal',
  'paper',
  'midnight',
  'blueprint',
  'halloween',
  'high-contrast',
] as const;

interface Rgba {
  r: number;
  g: number;
  b: number;
  a: number;
}

interface ComputedColors {
  color: string;
  backgroundColor: string;
  backgroundImage: string;
}

function alphaValue(value: string | undefined): number {
  if (value === undefined) {
    return 1;
  }
  return value.endsWith('%') ? Number(value.slice(0, -1)) / 100 : Number(value);
}

function parseColor(value: string): Rgba {
  const trimmed = value.trim();
  if (trimmed === 'transparent') {
    return { r: 0, g: 0, b: 0, a: 0 };
  }
  const rgb = /^rgba?\(\s*([\d.]+)(?:,\s*|\s+)([\d.]+)(?:,\s*|\s+)([\d.]+)(?:\s*[,/]\s*([\d.]+%?))?\s*\)$/i.exec(trimmed);
  if (rgb) {
    return { r: Number(rgb[1]), g: Number(rgb[2]), b: Number(rgb[3]), a: alphaValue(rgb[4]) };
  }
  const srgb = /^color\(srgb\s+([\d.]+)\s+([\d.]+)\s+([\d.]+)(?:\s*\/\s*([\d.]+%?))?\s*\)$/i.exec(trimmed);
  if (srgb) {
    return {
      r: Number(srgb[1]) * 255,
      g: Number(srgb[2]) * 255,
      b: Number(srgb[3]) * 255,
      a: alphaValue(srgb[4]),
    };
  }
  const hex = /^#([0-9a-f]{6})$/i.exec(trimmed);
  if (hex) {
    const packed = parseInt(hex[1], 16);
    return { r: (packed >> 16) & 0xff, g: (packed >> 8) & 0xff, b: packed & 0xff, a: 1 };
  }
  throw new Error(`Unsupported color: ${value}`);
}

function firstGradientColor(image: string): Rgba {
  const tokens = image.match(/rgba?\([^)]*\)|color\([^)]*\)|#[0-9a-f]{3,8}/gi) ?? [];
  for (const token of tokens) {
    try {
      return parseColor(token);
    } catch {
      continue;
    }
  }
  throw new Error(`No color found in gradient: ${image}`);
}

function blendOver(foreground: Rgba, background: Rgba): Rgba {
  const alpha = foreground.a + background.a * (1 - foreground.a);
  if (alpha === 0) {
    return { r: 0, g: 0, b: 0, a: 0 };
  }
  return {
    r: (foreground.r * foreground.a + background.r * background.a * (1 - foreground.a)) / alpha,
    g: (foreground.g * foreground.a + background.g * background.a * (1 - foreground.a)) / alpha,
    b: (foreground.b * foreground.a + background.b * background.a * (1 - foreground.a)) / alpha,
    a: alpha,
  };
}

function relativeLuminance(color: Rgba): number {
  const channel = (value: number): number => {
    const normalized = value / 255;
    return normalized <= 0.04045 ? normalized / 12.92 : ((normalized + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(color.r) + 0.7152 * channel(color.g) + 0.0722 * channel(color.b);
}

function resolveBackground(style: ComputedColors, behind: Rgba): Rgba {
  const layer = style.backgroundImage.includes('gradient(')
    ? firstGradientColor(style.backgroundImage)
    : parseColor(style.backgroundColor);
  return blendOver(layer, behind);
}

function contrastRatio(foreground: string, background: Rgba): number {
  const fg = blendOver(parseColor(foreground), background);
  const first = relativeLuminance(fg);
  const second = relativeLuminance(background);
  const lighter = Math.max(first, second);
  const darker = Math.min(first, second);
  return (lighter + 0.05) / (darker + 0.05);
}

function hasOwnBackground(style: ComputedColors): boolean {
  return style.backgroundImage.includes('gradient(') || parseColor(style.backgroundColor).a > 0;
}

async function readStyles(page: Page, selector: string): Promise<ComputedColors & { backdropFilter: string }> {
  return page.evaluate((target) => {
    const element = document.querySelector(target);
    if (!element) {
      throw new Error(`Missing element: ${target}`);
    }
    const style = getComputedStyle(element);
    return {
      color: style.color,
      backgroundColor: style.backgroundColor,
      backgroundImage: style.backgroundImage,
      backdropFilter: style.backdropFilter,
    };
  }, selector);
}

async function enableSave(page: Page): Promise<void> {
  await toggle(page, 'Display Support Banner').click();
  const save = page.getByRole('button', { name: 'Save Settings' });
  await expect(save).toBeEnabled();
  // The glow on an enabled save button never ends, so wait for the color transitions only.
  await save.evaluate((element) => Promise.allSettled(
    element.getAnimations().filter((animation) => animation instanceof CSSTransition).map((transition) => transition.finished),
  ));
}

async function assertContrasts(page: Page, label: string): Promise<void> {
  const data = await page.evaluate(() => {
    const grab = (element: Element): ComputedColors => {
      const style = getComputedStyle(element);
      return {
        color: style.color,
        backgroundColor: style.backgroundColor,
        backgroundImage: style.backgroundImage,
      };
    };
    const sidebar = document.querySelector('.sidebar');
    const section = document.querySelector('.sidebar__section-label');
    const title = document.querySelector('.page-header__title');
    const card = document.querySelector('.card');
    const button = document.querySelector('.btn--primary:not(:disabled)');
    const items = Array.from(document.querySelectorAll('.sidebar__item'));
    if (!sidebar || !section || !title || !card || !button || items.length === 0) {
      throw new Error('Missing contrast targets');
    }
    const cardBody = card.querySelector('.card__body') ?? card;
    return {
      ground: grab(document.body),
      sidebar: grab(sidebar),
      items: items.map((item) => ({ style: grab(item), text: item.textContent?.trim() ?? '' })),
      section: grab(section),
      title: grab(title),
      card: grab(card),
      cardBody: grab(cardBody),
      button: grab(button),
    };
  });

  const ground = parseColor(data.ground.backgroundColor);
  const sidebarBackground = resolveBackground(data.sidebar, ground);

  for (const item of data.items) {
    const background = hasOwnBackground(item.style)
      ? resolveBackground(item.style, sidebarBackground)
      : sidebarBackground;
    expect(contrastRatio(item.style.color, background), `${label}: menu entry ${item.text}`)
      .toBeGreaterThanOrEqual(4.5);
  }

  expect(contrastRatio(data.section.color, sidebarBackground), `${label}: section label`)
    .toBeGreaterThanOrEqual(4.5);
  expect(contrastRatio(data.title.color, ground), `${label}: page title`)
    .toBeGreaterThanOrEqual(4.5);

  const cardBackground = resolveBackground(data.card, ground);
  expect(contrastRatio(data.cardBody.color, cardBackground), `${label}: card text`)
    .toBeGreaterThanOrEqual(4.5);

  const buttonBackground = resolveBackground(data.button, ground);
  expect(contrastRatio(data.button.color, buttonBackground), `${label}: primary button`)
    .toBeGreaterThanOrEqual(4.5);
}

async function assertHoverContrast(page: Page, label: string): Promise<void> {
  const ground = parseColor((await readStyles(page, 'body')).backgroundColor);
  const sidebar = resolveBackground(await readStyles(page, '.sidebar'), ground);
  for (const selector of ['.sidebar__item:not(.sidebar__item--active)', '.sidebar__item--active', '.sidebar__logout']) {
    const target = page.locator(selector).first();
    await target.hover();
    // A color read during the hover transition is a mix of both states
    await target.evaluate((element) => Promise.all(element.getAnimations().map((animation) => animation.finished)));
    const style = await readStyles(page, selector);
    expect(contrastRatio(style.color, resolveBackground(style, sidebar)), `${label}: hovered ${selector}`)
      .toBeGreaterThanOrEqual(4.5);
  }
  await page.mouse.move(0, 0);
}

async function mockStrikeRow(page: Page): Promise<void> {
  await page.route(/\/api\/strikes(\?|$)/, (route) => route.fulfill({
    json: {
      items: [{
        downloadItemId: 'item-1',
        downloadId: '0123456789abcdef0123456789abcdef01234567',
        title: 'Readable strike',
        isMarkedForRemoval: true,
        isRemoved: false,
        isReturning: false,
        hasDryRunStrikes: false,
        totalStrikes: 3,
        strikesByType: { FailedImport: 1, SlowSpeed: 1, Stalled: 1 },
        latestStrikeAt: '2026-12-30T10:00:00Z',
        firstStrikeAt: '2026-12-30T09:00:00Z',
        strikes: [],
      }],
      page: 1,
      pageSize: 50,
      totalCount: 1,
      totalPages: 1,
    },
  }));
}

async function setStored(page: Page, key: string, value: string): Promise<void> {
  await page.evaluate(({ storageKey, storageValue }) => {
    localStorage.setItem(storageKey, storageValue);
  }, { storageKey: key, storageValue: value });
  await page.reload();
}

async function logoAccentColor(page: Page): Promise<Rgba> {
  const color = await page.evaluate(() => {
    const probe = document.createElement('div');
    probe.style.color = 'var(--logo-accent)';
    document.body.appendChild(probe);
    const value = getComputedStyle(probe).color;
    probe.remove();
    return value;
  });
  return parseColor(color);
}

test.describe('General: looks', () => {
  test('a chosen look survives a reload', async ({ authenticatedPage }) => {
    await authenticatedPage.goto('/settings/appearance');
    await expect(
      authenticatedPage.getByRole('heading', { name: 'Appearance', exact: true }),
    ).toBeVisible();

    const html = authenticatedPage.locator('html');
    await expect(html).toHaveAttribute('data-look', 'accent-light');

    const coolSlate = authenticatedPage.getByRole('button', { name: 'Cool slate', exact: true });
    await expect(coolSlate).toHaveAttribute('aria-pressed', 'false');
    await coolSlate.click();
    await expect(html).toHaveAttribute('data-look', 'cool-slate');
    await expect(coolSlate).toHaveAttribute('aria-pressed', 'true');
    expect(
      await authenticatedPage.evaluate(() => localStorage.getItem('cleanuparr-look')),
    ).toBe('cool-slate');

    await authenticatedPage.reload();
    await expect(html).toHaveAttribute('data-look', 'cool-slate');
    await expect(
      authenticatedPage.getByRole('button', { name: 'Cool slate', exact: true }),
    ).toHaveAttribute('aria-pressed', 'true');
  });

  test('ground, menu and modal differ between looks', async ({ authenticatedPage }) => {
    await authenticatedPage.goto('/settings/download-clients');

    const grounds = new Set<string>();
    const menus = new Set<string>();
    const modals = new Set<string>();

    for (const look of LOOKS) {
      await setStored(authenticatedPage, 'cleanuparr-look', look);
      await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);

      await authenticatedPage.getByRole('button', { name: 'Add Client', exact: true }).click();
      await expect(authenticatedPage.locator('.modal')).toBeVisible();

      const snapshot = await authenticatedPage.evaluate(() => {
        const active = document.querySelector('.sidebar__item--active');
        const sidebar = document.querySelector('.sidebar');
        const modal = document.querySelector('.modal');
        if (!active || !sidebar || !modal) {
          throw new Error('Missing look targets');
        }
        const activeStyle = getComputedStyle(active);
        const sidebarStyle = getComputedStyle(sidebar);
        const modalStyle = getComputedStyle(modal);
        const rootStyle = getComputedStyle(document.documentElement);
        return {
          ground: `${getComputedStyle(document.body).backgroundColor}|${rootStyle.getPropertyValue('--radius-lg')}|${rootStyle.getPropertyValue('--font-family')}`,
          menu: `${activeStyle.backgroundColor}|${activeStyle.backgroundImage}|${activeStyle.borderRadius}|${activeStyle.outlineStyle}|${sidebarStyle.backgroundColor}|${sidebarStyle.backgroundImage}`,
          modal: `${modalStyle.backgroundColor}|${modalStyle.backgroundImage}|${modalStyle.border}`,
        };
      });

      grounds.add(snapshot.ground);
      menus.add(snapshot.menu);
      modals.add(snapshot.modal);
    }

    expect(grounds.size).toBe(LOOKS.length);
    expect(menus.size).toBe(LOOKS.length);
    expect(modals.size).toBe(LOOKS.length);
  });

  test('text reaches 4.5:1 in every look and theme', async ({ authenticatedPage }) => {
    await authenticatedPage.goto('/settings/general');

    for (const look of LOOKS) {
      for (const theme of ['dark', 'light'] as const) {
        await authenticatedPage.evaluate(({ selectedLook, selectedTheme }) => {
          localStorage.setItem('cleanuparr-look', selectedLook);
          localStorage.setItem('cleanuparr-theme', selectedTheme);
        }, { selectedLook: look, selectedTheme: theme });
        await authenticatedPage.reload();

        const html = authenticatedPage.locator('html');
        await expect(html).toHaveAttribute('data-look', look);
        await expect(html).toHaveAttribute('data-theme', theme);
        await expect(authenticatedPage.getByRole('heading', { name: 'General Settings', exact: true })).toBeVisible();
        await enableSave(authenticatedPage);

        await assertContrasts(authenticatedPage, `${look} ${theme}`);
        await assertHoverContrast(authenticatedPage, `${look} ${theme}`);
      }
    }
  });

  test('the active menu entry and buttons stay readable with a bright custom accent', async ({ authenticatedPage }) => {
    await authenticatedPage.evaluate(() => {
      localStorage.setItem('cleanuparr-accent', 'custom');
      localStorage.setItem('cleanuparr-custom-accent', '#ffffe6');
    });

    for (const look of LOOKS) {
      for (const theme of ['dark', 'light'] as const) {
        await authenticatedPage.evaluate(({ selectedLook, selectedTheme }) => {
          localStorage.setItem('cleanuparr-look', selectedLook);
          localStorage.setItem('cleanuparr-theme', selectedTheme);
        }, { selectedLook: look, selectedTheme: theme });
        await authenticatedPage.goto('/settings/general');
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', theme);
        await enableSave(authenticatedPage);
        await assertContrasts(authenticatedPage, `bright accent ${look} ${theme}`);
      }
    }
  });

  test('text reaches 4.5:1 with a very dark custom accent in every look', async ({ authenticatedPage }) => {
    await authenticatedPage.evaluate(() => {
      localStorage.setItem('cleanuparr-accent', 'custom');
      localStorage.setItem('cleanuparr-custom-accent', '#000000');
    });

    for (const look of LOOKS) {
      for (const theme of ['dark', 'light'] as const) {
        await authenticatedPage.evaluate(({ selectedLook, selectedTheme }) => {
          localStorage.setItem('cleanuparr-look', selectedLook);
          localStorage.setItem('cleanuparr-theme', selectedTheme);
        }, { selectedLook: look, selectedTheme: theme });
        await authenticatedPage.goto('/settings/general');
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', theme);
        await enableSave(authenticatedPage);
        await assertContrasts(authenticatedPage, `dark accent ${look} ${theme}`);
      }
    }
  });

  test('text on accent colored controls stays readable with a bright custom accent', async ({ authenticatedPage }) => {
    await authenticatedPage.evaluate(() => {
      localStorage.setItem('cleanuparr-accent', 'custom');
      localStorage.setItem('cleanuparr-custom-accent', '#fde68a');
    });
    const white: Rgba = { r: 255, g: 255, b: 255, a: 1 };

    await authenticatedPage.goto('/settings/queue-cleaner');
    await ensureToggle(toggle(authenticatedPage, 'Enabled'), true);
    const addRule = authenticatedPage.getByRole('button', { name: 'Add Slow Rule' });
    await ensureAccordionExpanded(authenticatedPage, 'Slow Download Rules', addRule);
    await addRule.click();
    const unit = '.size-unit-btn--active';
    await expect(authenticatedPage.locator(unit).first()).toBeVisible();
    const unitStyle = await readStyles(authenticatedPage, unit);
    expect(contrastRatio(unitStyle.color, resolveBackground(unitStyle, white)), 'size unit').toBeGreaterThanOrEqual(4.5);

    await authenticatedPage.setViewportSize({ width: 390, height: 844 });
    await authenticatedPage.goto('/settings/general');
    await chipInput(authenticatedPage, 'Ignored Downloads').fill('pattern');
    const add = authenticatedPage.locator('.chip-add').first();
    await add.hover();
    await add.evaluate((element) => Promise.all(element.getAnimations().map((animation) => animation.finished)));
    const addStyle = await readStyles(authenticatedPage, '.chip-add');
    expect(contrastRatio(addStyle.color, resolveBackground(addStyle, white)), 'chip add button').toBeGreaterThanOrEqual(4.5);
  });

  test('the open phone menu hides the dimmed page in every look and theme', async ({ authenticatedPage }) => {
    await authenticatedPage.setViewportSize({ width: 390, height: 844 });
    await authenticatedPage.goto('/settings/general');

    for (const look of LOOKS) {
      for (const theme of ['dark', 'light'] as const) {
        await authenticatedPage.evaluate(({ selectedLook, selectedTheme }) => {
          localStorage.setItem('cleanuparr-look', selectedLook);
          localStorage.setItem('cleanuparr-theme', selectedTheme);
        }, { selectedLook: look, selectedTheme: theme });
        await authenticatedPage.reload();
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', theme);

        await authenticatedPage.locator('.toolbar__menu-btn').click();
        await expect(authenticatedPage.locator('.sidebar')).toHaveClass(/sidebar--mobile-open/);

        const sidebar = await readStyles(authenticatedPage, '.sidebar');
        expect(parseColor(sidebar.backgroundColor).a, `${look} ${theme}`).toBe(1);
        expect(sidebar.backdropFilter, `${look} ${theme}`).toBe('none');
      }
    }
  });

  test('performance mode makes overlay surfaces opaque in every look', async ({ authenticatedPage }) => {
    await authenticatedPage.evaluate(() => localStorage.setItem('cleanuparr-performance-mode', 'true'));
    await authenticatedPage.setViewportSize({ width: 390, height: 844 });

    for (const look of LOOKS) {
      await authenticatedPage.evaluate((selectedLook) => {
        localStorage.setItem('cleanuparr-look', selectedLook);
      }, look);

      await authenticatedPage.goto('/settings/download-clients');
      await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
      await expect(authenticatedPage.locator('html')).toHaveAttribute('data-performance-mode', 'true');
      await authenticatedPage.getByRole('button', { name: 'Add Client', exact: true }).click();
      await expect(authenticatedPage.locator('.modal')).toBeVisible();
      const modal = await readStyles(authenticatedPage, '.modal');
      expect(parseColor(modal.backgroundColor).a, `${look} modal`).toBe(1);
      expect(modal.backdropFilter, `${look} modal`).toBe('none');

      await authenticatedPage.goto('/seeker-stats?tab=quality');
      await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
      await authenticatedPage.getByRole('button', { name: /Filters/ }).click();
      await expect(authenticatedPage.locator('.drawer')).toBeVisible();
      const drawer = await readStyles(authenticatedPage, '.drawer');
      expect(parseColor(drawer.backgroundColor).a, `${look} drawer`).toBe(1);
      expect(drawer.backdropFilter, `${look} drawer`).toBe('none');

      await authenticatedPage.goto('/settings/general');
      await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
      await authenticatedPage.locator('.toolbar__menu-btn').click();
      const sidebar = authenticatedPage.locator('.sidebar');
      await expect(sidebar).toHaveClass(/sidebar--mobile-open/);
      const sidebarStyle = await readStyles(authenticatedPage, '.sidebar');
      expect(parseColor(sidebarStyle.backgroundColor).a, `${look} sidebar`).toBe(1);
      expect(sidebarStyle.backdropFilter, `${look} sidebar`).toBe('none');
    }

    await authenticatedPage.evaluate(() => {
      localStorage.setItem('cleanuparr-look', 'christmas');
      localStorage.setItem('cleanuparr-theme', 'dark');
    });
    await authenticatedPage.goto('/settings/general');
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', 'christmas');
    await expect(authenticatedPage.locator('.shell__main')).toBeVisible();
    const snow = await authenticatedPage.evaluate(() => {
      const main = document.querySelector('.shell__main');
      if (!main) {
        throw new Error('Missing shell main');
      }
      const style = getComputedStyle(main, '::before');
      return { display: style.display, animationName: style.animationName };
    });
    expect(snow.display).toBe('none');
    expect(snow.animationName).toBe('none');

    await authenticatedPage.evaluate(() => localStorage.setItem('cleanuparr-look', 'terminal'));
    await authenticatedPage.goto('/settings/general');
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', 'terminal');
    await expect(authenticatedPage.locator('.page-header__title')).toBeVisible();
    const cursor = await authenticatedPage.evaluate(() => {
      const title = document.querySelector('.page-header__title');
      if (!title) {
        throw new Error('Missing page title');
      }
      return getComputedStyle(title, '::after').animationName;
    });
    expect(cursor).toBe('none');
  });

  test('logo accent uses the SVG purple for default and follows blue', async ({ authenticatedPage }) => {
    await authenticatedPage.goto('/settings/appearance');
    await expect(
      authenticatedPage.getByRole('heading', { name: 'Appearance', exact: true }),
    ).toBeVisible();

    await authenticatedPage.getByRole('button', { name: 'Dark', exact: true }).click();
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', 'dark');
    const darkDefault = await logoAccentColor(authenticatedPage);
    expect(darkDefault).toMatchObject({ r: 66, g: 0, b: 119, a: 1 });

    await authenticatedPage.getByRole('button', { name: 'Light', exact: true }).click();
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', 'light');
    const lightDefault = await logoAccentColor(authenticatedPage);
    expect(lightDefault).toMatchObject({ r: 66, g: 0, b: 119, a: 1 });

    await authenticatedPage.getByRole('button', { name: 'Blue', exact: true }).click();
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-accent', 'blue');
    const lightBlue = await logoAccentColor(authenticatedPage);
    expect(lightBlue).toMatchObject({ r: 29, g: 78, b: 216, a: 1 });

    await authenticatedPage.getByRole('button', { name: 'Dark', exact: true }).click();
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', 'dark');
    const darkBlue = await logoAccentColor(authenticatedPage);
    expect(darkBlue).toMatchObject({ r: 96, g: 165, b: 250, a: 1 });
  });

  test('pages do not scroll sideways at 360 px in the new looks', async ({ authenticatedPage }) => {
    await authenticatedPage.setViewportSize({ width: 360, height: 800 });

    for (const look of NEW_LOOKS) {
      for (const theme of ['dark', 'light'] as const) {
        await authenticatedPage.evaluate(({ selectedLook, selectedTheme }) => {
          localStorage.setItem('cleanuparr-look', selectedLook);
          localStorage.setItem('cleanuparr-theme', selectedTheme);
        }, { selectedLook: look, selectedTheme: theme });

        for (const route of ['/settings/general', '/settings/appearance']) {
          await authenticatedPage.goto(route);
          await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
          await expect(authenticatedPage.locator('html')).toHaveAttribute('data-theme', theme);
          await expect(authenticatedPage.locator('.shell__content-inner')).toBeVisible();

          const overflow = () => authenticatedPage.evaluate(() => {
            const targets: [string, Element | null][] = [
              ['html', document.documentElement],
              ['body', document.body],
              ['.shell__content', document.querySelector('.shell__content')],
              ['.shell__content-inner', document.querySelector('.shell__content-inner')],
            ];
            return targets.flatMap(([name, element]) => {
              if (!element) {
                throw new Error(`Missing overflow target: ${name}`);
              }
              const excess = element.scrollWidth - element.clientWidth;
              return excess > 1 ? [`${name} ${excess}px`] : [];
            });
          });

          await expect.poll(overflow, { message: `${look} ${theme} ${route}` }).toEqual([]);
        }
      }
    }
  });

  test('a save button that cannot be used looks different in every look', async ({ authenticatedPage }) => {
    for (const look of LOOKS) {
      for (const theme of ['dark', 'light'] as const) {
        await authenticatedPage.evaluate(({ selectedLook, selectedTheme }) => {
          localStorage.setItem('cleanuparr-look', selectedLook);
          localStorage.setItem('cleanuparr-theme', selectedTheme);
        }, { selectedLook: look, selectedTheme: theme });
        await authenticatedPage.goto('/settings/general');
        await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);

        const save = authenticatedPage.getByRole('button', { name: 'Save Settings' });
        const colors = () => save.evaluate((element) => {
          const style = getComputedStyle(element);
          return {
            color: style.color,
            backgroundColor: style.backgroundColor,
            outline: style.outlineStyle === 'none' ? style.backgroundColor : style.outlineColor,
          };
        });
        await expect(save).toBeDisabled();
        const disabled = await colors();
        const background = parseColor(disabled.backgroundColor);
        expect(contrastRatio(disabled.color, background), `${look} ${theme}`).toBeGreaterThanOrEqual(2);
        const ground = parseColor((await readStyles(authenticatedPage, 'body')).backgroundColor);
        const edges = [disabled.backgroundColor, disabled.outline].map((color) => contrastRatio(color, ground));
        expect(Math.max(...edges), `${look} ${theme}: button on page`).toBeGreaterThanOrEqual(1.4);

        await enableSave(authenticatedPage);
        await expect.poll(colors, { message: `${look} ${theme}` }).not.toEqual(disabled);
      }
    }
  });

  test('only the glass looks show a frosted patch behind the save button', async ({ authenticatedPage }) => {
    for (const look of LOOKS) {
      await authenticatedPage.evaluate((selectedLook) => {
        localStorage.setItem('cleanuparr-look', selectedLook);
      }, look);
      await authenticatedPage.goto('/settings/general');
      await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', look);
      const patch = await authenticatedPage.locator('.form-actions > *').first()
        .evaluate((element) => getComputedStyle(element, '::before').display);
      expect(patch !== 'none', look).toBe(!NEW_LOOKS.some((flat) => flat === look));
    }
  });

  test('text and filters outside the cards stay readable in every look and theme', async ({ authenticatedPage }) => {
    const pages = [
      { route: '/events', targets: ['.page-header__title', '.event-count'] },
      { route: '/logs?jobRunId=pw-run', targets: ['.page-header__title', '.log-count', '.active-filter', '.export-menu__item'] },
      { route: '/strikes', targets: ['.page-header__title', '.strike-count', '.paginator__info', '.badge'] },
      {
        route: '/seeker-stats',
        targets: ['.tabs__tab', '.stats-bar__label', '.stats-bar__value', '.toolbar__filters .select-label'],
      },
    ];

    await mockStrikeRow(authenticatedPage);
    await authenticatedPage.emulateMedia({ reducedMotion: 'reduce' });
    for (const { route, targets } of pages) {
      await authenticatedPage.goto(route);
      if (targets.includes('.export-menu__item')) {
        await authenticatedPage.getByRole('button', { name: 'Actions', exact: true }).click();
      }
      if (targets.includes('.tabs__tab')) {
        await authenticatedPage.locator('.tabs__tab').last().hover();
        await authenticatedPage.locator('.toolbar__filters .select-trigger').first().focus();
      }
      for (const target of targets) {
        await expect(authenticatedPage.locator(target).first()).toBeVisible();
      }

      let firstLook: { backgroundColor: string; borderBottomWidth: string; boxShadow: string } | undefined;
      for (const look of LOOKS) {
        for (const theme of ['dark', 'light'] as const) {
          const poor = () => authenticatedPage.evaluate(({ selectedLook, selectedTheme, selectors }) => {
            document.documentElement.dataset.look = selectedLook;
            document.documentElement.dataset.theme = selectedTheme;
            const context = Object.assign(document.createElement('canvas'), { width: 1, height: 1 })
              .getContext('2d', { willReadFrequently: true })!;
            const luminance = (colors: string[]): number => {
              context.clearRect(0, 0, 1, 1);
              for (const color of colors) {
                context.fillStyle = color;
                context.fillRect(0, 0, 1, 1);
              }
              const [red, green, blue] = Array.from(context.getImageData(0, 0, 1, 1).data, (value) => {
                const part = value / 255;
                return part <= 0.04045 ? part / 12.92 : ((part + 0.055) / 1.055) ** 2.4;
              });
              return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
            };
            return Array.from(document.querySelectorAll(selectors.join(','))).flatMap((element) => {
              const layers: string[] = [];
              for (let node: Element | null = element; node; node = node.parentElement) {
                layers.unshift(getComputedStyle(node).backgroundColor);
              }
              const background = luminance(layers);
              const text = luminance([...layers, getComputedStyle(element).color]);
              const ratio = (Math.max(background, text) + 0.05) / (Math.min(background, text) + 0.05);
              return ratio < 4.5 ? [`${element.className} ${ratio.toFixed(2)}`] : [];
            });
          }, { selectedLook: look, selectedTheme: theme, selectors: targets });
          await expect.poll(poor, { message: `${look} ${theme} ${route}` }).toEqual([]);

          const filters = await authenticatedPage.locator('.toolbar:has(.toolbar__filters)').evaluate((element) => {
            const { backgroundColor, borderBottomWidth, boxShadow } = getComputedStyle(element);
            return { backgroundColor, borderBottomWidth, boxShadow };
          });
          firstLook ??= filters;
          expect.soft(parseColor(filters.backgroundColor).a, `${look} ${theme} ${route}: filter bar`).toBe(0);
          expect.soft(filters, `${look} ${theme} ${route}: filter bar`).toEqual(firstLook);
        }
      }
    }
  });

  test('a hovered export menu entry stands out in Retro', async ({ authenticatedPage }) => {
    await authenticatedPage.emulateMedia({ reducedMotion: 'reduce' });
    for (const theme of ['dark', 'light']) {
      await setStored(authenticatedPage, 'cleanuparr-look', 'retro');
      await setStored(authenticatedPage, 'cleanuparr-theme', theme);
      await authenticatedPage.goto('/logs');
      await authenticatedPage.getByRole('button', { name: 'Actions', exact: true }).click();
      const entry = authenticatedPage.locator('.export-menu__item').first();
      await entry.hover();
      const colors = () => entry.evaluate((element) => ({
        entry: getComputedStyle(element).backgroundColor,
        menu: getComputedStyle(element.closest('.export-menu')!).backgroundColor,
        text: getComputedStyle(element).color,
      }));
      await expect.poll(async () => {
        const { entry: hovered, menu } = await colors();
        return hovered === menu;
      }, { message: theme }).toBe(false);
      const { entry: hovered, menu, text } = await colors();
      expect(contrastRatio(text, parseColor(hovered)), theme).toBeGreaterThanOrEqual(4.5);

      const clear = authenticatedPage.locator('.export-menu__item--danger');
      const textColor = await clear.evaluate((element) => getComputedStyle(element).color);
      await clear.hover();
      await expect(clear, theme).toHaveCSS('color', textColor);
      await expect(clear, theme).not.toHaveCSS('background-color', menu);
      await expect(clear, theme).not.toHaveCSS('background-color', 'rgba(0, 0, 0, 0)');
    }
  });

  test('the label of a focused field stays readable on cards in Retro', async ({ authenticatedPage }) => {
    await authenticatedPage.emulateMedia({ reducedMotion: 'reduce' });
    for (const theme of ['dark', 'light']) {
      await setStored(authenticatedPage, 'cleanuparr-look', 'retro');
      await setStored(authenticatedPage, 'cleanuparr-theme', theme);
      await authenticatedPage.goto('/settings/general');
      await expect(authenticatedPage.locator('.card app-select').first()).toBeVisible();
      const card = parseColor((await readStyles(authenticatedPage, '.card')).backgroundColor);
      for (const [field, control, label] of [
        ['app-select', '.select-trigger', '.select-label'],
        ['app-number-input', 'input', '.number-label'],
      ]) {
        const target = authenticatedPage.locator(`.card ${field}:has(${label})`).first();
        await target.locator(control).focus();
        const ratio = () => target.locator(label)
          .evaluate((element) => getComputedStyle(element).color)
          .then((color) => contrastRatio(color, card));
        await expect.poll(ratio, { message: `${theme} ${field}` }).toBeGreaterThanOrEqual(4.5);
      }
    }
  });

  test('wrapped instance card buttons stay on the right', async ({ authenticatedPage }) => {
    await authenticatedPage.route(/\/api\/seeker\/search-stats\/summary/, (route) => route.fulfill({
      json: {
        totalSearchesAllTime: 5,
        searchesLast7Days: 5,
        searchesLast30Days: 5,
        uniqueItemsSearched: 5,
        pendingReplacementSearches: 0,
        enabledInstances: 1,
        perInstanceStats: [{
          instanceId: 'sonarr-1',
          instanceName: 'Sonarr Main',
          instanceType: 'Sonarr',
          instanceVersion: 4,
          itemsTracked: 10,
          totalSearchCount: 5,
          lastSearchedAt: '2026-12-30T10:00:00Z',
          lastProcessedAt: '2026-12-30T10:00:00Z',
          currentCycleId: 'cycle-0001',
          cycleItemsSearched: 3,
          cycleItemsTotal: 8,
          cycleStartedAt: '2026-12-29T09:00:00Z',
          cycleItemsRemaining: 5,
          cycleCompletedAt: null,
          lastCycleStartedAt: null,
          lastCycleCompletedAt: null,
          funnel: null,
        }],
      },
    }));
    await authenticatedPage.setViewportSize({ width: 320, height: 800 });
    await authenticatedPage.goto('/seeker-stats');
    const actions = authenticatedPage.locator('.instance-card__actions');
    await expect(actions).toBeVisible();
    // The closing menu squeezes the page right after loading
    await expect.poll(async () => (await authenticatedPage.locator('.instance-card__footer').boundingBox())?.width)
      .toBeGreaterThan(220);

    const gaps = () => actions.evaluate((element) => {
      const buttons = Array.from(element.querySelectorAll('button'), (button) => button.getBoundingClientRect());
      const right = element.getBoundingClientRect().right;
      return { rows: new Set(buttons.map((box) => box.top)).size, gaps: buttons.map((box) => Math.round(right - box.right)) };
    });
    // Some looks have narrow letters, so both buttons would fit on one row
    await authenticatedPage.addStyleTag({ content: '.instance-card__actions { width: 150px; }' });
    for (const look of LOOKS) {
      await authenticatedPage.evaluate((selected) => { document.documentElement.dataset.look = selected; }, look);
      await expect.poll(gaps, { message: look }).toEqual({ rows: 2, gaps: [0, 0] });
    }
  });

  test('the login page shows the logo in every look', async ({ browser }) => {
    const context = await browser.newContext({ storageState: { cookies: [], origins: [] } });
    try {
      const page = await context.newPage();
      await page.goto('/auth/login');
      for (const look of LOOKS) {
        await page.evaluate((selectedLook) => {
          document.documentElement.dataset.look = selectedLook;
        }, look);
        await expect(page.locator('.auth-layout__logo'), look).toBeVisible();
      }
    } finally {
      await context.close();
    }
  });

  test('falling snow stops with reduced motion', async ({ authenticatedPage }) => {
    await authenticatedPage.evaluate(() => {
      localStorage.setItem('cleanuparr-look', 'christmas');
      localStorage.setItem('cleanuparr-theme', 'dark');
    });
    await authenticatedPage.goto('/settings/general');
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', 'christmas');
    await expect(authenticatedPage.locator('.shell__main')).toBeVisible();

    const running = await authenticatedPage.evaluate(() => {
      const main = document.querySelector('.shell__main');
      if (!main) {
        throw new Error('Missing shell main');
      }
      const style = getComputedStyle(main, '::before');
      return { display: style.display, animationName: style.animationName };
    });
    expect(running.display).not.toBe('none');
    expect(running.animationName).toBe('snow-fall');

    await authenticatedPage.emulateMedia({ reducedMotion: 'reduce' });
    await authenticatedPage.reload();
    await expect(authenticatedPage.locator('html')).toHaveAttribute('data-look', 'christmas');
    await expect(authenticatedPage.locator('.shell__main')).toBeVisible();

    const stopped = await authenticatedPage.evaluate(() => {
      const main = document.querySelector('.shell__main');
      if (!main) {
        throw new Error('Missing shell main');
      }
      const style = getComputedStyle(main, '::before');
      return {
        animationName: style.animationName,
        animationDuration: style.animationDuration,
      };
    });
    expect(stopped.animationName === 'none' || parseFloat(stopped.animationDuration) === 0).toBe(true);
  });
});
