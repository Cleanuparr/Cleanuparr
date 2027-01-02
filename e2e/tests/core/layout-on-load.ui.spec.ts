import type { Page } from '@playwright/test';
import { test, expect } from '../fixtures/base';

interface LayoutFrame {
  contentLeft: number;
  menuRight: number;
}

async function recordLayout(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const frames: LayoutFrame[] = [];
    (window as unknown as { layoutFrames: LayoutFrame[] }).layoutFrames = frames;
    const channel = new MessageChannel();
    channel.port1.onmessage = () => {
      const content = document.querySelector('.shell__main');
      const menu = document.querySelector('.sidebar');
      if (content && menu) {
        frames.push({
          contentLeft: Math.round(content.getBoundingClientRect().left),
          menuRight: Math.round(menu.getBoundingClientRect().right),
        });
      }
      requestAnimationFrame(tick);
    };
    // A message sent during a frame arrives after the browser painted it.
    const tick = (): void => channel.port2.postMessage(null);
    requestAnimationFrame(tick);
  });
}

async function distinctFrames(page: Page, from = 0): Promise<LayoutFrame[]> {
  return page.evaluate((start) => {
    const frames = (window as unknown as { layoutFrames: LayoutFrame[] }).layoutFrames.slice(start);
    return frames.filter((frame, i) => i === 0 || JSON.stringify(frame) !== JSON.stringify(frames[i - 1]));
  }, from);
}

async function frameCount(page: Page): Promise<number> {
  return page.evaluate(() => (window as unknown as { layoutFrames: LayoutFrame[] }).layoutFrames.length);
}

test.describe('Core: layout on load', () => {
  for (const { name, width, place, toggled } of [
    { name: 'phone', width: 390, place: { contentLeft: 0, menuRight: 0 }, toggled: { contentLeft: 0, menuRight: 260 } },
    { name: 'tablet', width: 900, place: { contentLeft: 64, menuRight: 64 }, toggled: { contentLeft: 260, menuRight: 260 } },
    { name: 'desktop', width: 1400, place: { contentLeft: 260, menuRight: 260 }, toggled: { contentLeft: 64, menuRight: 64 } },
  ]) {
    test.describe(name, () => {
      test.use({ viewport: { width, height: 844 } });

      test('the page opens in its final place and the menu still slides', async ({ authenticatedPage: page }) => {
        await recordLayout(page);
        await page.goto('/events');
        await expect.poll(() => frameCount(page), { timeout: 20_000 }).toBeGreaterThan(60);

        expect(await distinctFrames(page)).toEqual([place]);

        const before = await frameCount(page);
        await page.locator('.toolbar__menu-btn').click();
        await expect.poll(() => frameCount(page), { timeout: 20_000 }).toBeGreaterThan(before + 60);

        const frames = await distinctFrames(page, before);
        expect(frames.at(-1)).toEqual(toggled);
        expect(new Set(frames.map((frame) => frame.menuRight)).size).toBeGreaterThan(2);
        if (toggled.contentLeft !== place.contentLeft) {
          expect(new Set(frames.map((frame) => frame.contentLeft)).size).toBeGreaterThan(2);
        }
      });
    });
  }
});
