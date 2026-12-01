import { test, expect } from '@playwright/test';
import { join, resolve } from 'node:path';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  updateDownloadCleanerConfig,
  getDownloadCleanerConfig,
  createSeedingRule,
  updateUnlinkedConfig,
  triggerJob,
} from '../helpers/app-api';
import { RTorrentDriver } from '../helpers/torrent-clients/rtorrent';
import { buildFolderTorrent, chmodIgnoringEPERM, resetDirectory } from '../helpers/torrent-fixtures';
import { mkdirShared } from '../helpers/shared-volume';

const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
const RTORRENT_DOWNLOADS = join(HOST_DOWNLOADS, 'rtorrent');
const CLIENT_DOWNLOADS = '/downloads';
const CATEGORY = 'sonarr';
const TARGET = 'cleanuparr-unlinked';
const FLOOD_LABEL = 'TrackerName%20API,example,sonarr';
const MANUAL_LABEL = 'manual,sonarr';

const rtorrent = new RTorrentDriver();

function sleep(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}

// The label is set after the load, because a comma breaks the load command quoting.
async function addSeeding(name: string, label: string): Promise<{ infoHash: string }> {
  const fx = buildFolderTorrent(RTORRENT_DOWNLOADS, name, 32_768);
  await rtorrent.addSeedingTorrent({
    metainfo: fx.metainfo,
    savePath: CLIENT_DOWNLOADS,
    category: 'pending',
    name: fx.name,
    infoHash: fx.infoHash,
  });
  await rtorrent.setLabel(fx.infoHash, label);

  const start = Date.now();
  while (Date.now() - start < 30_000) {
    if (
      (await rtorrent.getState(fx.infoHash)) === 1 &&
      (await rtorrent.getComplete(fx.infoHash)) === 1 &&
      (await rtorrent.getLabel(fx.infoHash)) === label
    ) {
      return fx;
    }
    await sleep(500);
  }
  throw new Error(`torrent ${fx.infoHash} did not reach seeding with label ${label}`);
}

async function stillPresent(infoHash: string): Promise<boolean> {
  const present = (await rtorrent.listTorrents()).map((t) => t.hash.toLowerCase());
  return present.includes(infoHash.toLowerCase());
}

async function runCleaner(token: string): Promise<void> {
  const trig = await triggerJob(token, 'DownloadCleaner');
  expect(trig.ok, `triggerJob: ${trig.status}`).toBe(true);
  await sleep(10_000); // The job waits 10 s for the Arr queue sync.
}

test.describe.serial('rTorrent Flood tags', () => {
  let token: string;
  let clientId: string | undefined;

  async function createClient(useFloodTags: boolean): Promise<string> {
    const res = await createDownloadClient(token, {
      enabled: true,
      name: `rTorrent flood tags e2e (${useFloodTags})`,
      typeName: rtorrent.typeName,
      host: rtorrent.cleanuparrHost,
      username: rtorrent.username,
      password: rtorrent.password,
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: '/e2e-downloads/rtorrent',
      useFloodTags,
    });
    expect(res.ok, `createDownloadClient: ${res.status}`).toBe(true);
    clientId = (await res.json()).id as string;
    return clientId;
  }

  async function reset(): Promise<void> {
    await rtorrent.clearAllTorrents();
    for (const c of await listDownloadClients(token)) {
      await deleteDownloadClient(token, c.id);
    }
    clientId = undefined;
  }

  test.beforeAll(async () => {
    test.setTimeout(120_000);

    token = await loginAndGetToken();

    const dc = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: dc.cronExpression || '0 0 * * * ?',
      useAdvancedScheduling: dc.useAdvancedScheduling ?? false,
      ignoredDownloads: [],
    });

    mkdirShared(HOST_DOWNLOADS);
    resetDirectory(RTORRENT_DOWNLOADS);
    chmodIgnoringEPERM(RTORRENT_DOWNLOADS, 0o777);
    await rtorrent.ready();
    await reset();
  });

  test.afterAll(async () => {
    await reset().catch(() => {});
  });

  test.beforeEach(async () => {
    await reset();
  });

  test('a seeding rule matches a Flood tag and removes the torrent', async () => {
    test.setTimeout(180_000);

    const fx = await addSeeding('flood-rule', FLOOD_LABEL);
    const id = await createClient(true);
    const ruleRes = await createSeedingRule(token, id, {
      name: 'flood tag rule',
      categories: [CATEGORY],
      trackerPatterns: [],
      tagsAny: [],
      tagsAll: [],
      privacyType: 'Both',
      maxRatio: -1,
      minSeedTime: 0,
      maxSeedTime: 0,
      minSeeders: 0,
      maxInactiveDays: -1,
      deleteSourceFiles: true,
    });
    expect(ruleRes.status).toBe(201);

    await runCleaner(token);

    await expect
      .poll(() => stillPresent(fx.infoHash), {
        message: 'torrent survived the cleanup cycle (Flood tag did not match the rule)',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(false);
  });

  test('a seeding rule ignores tags when Flood tags are off', async () => {
    test.setTimeout(180_000);

    const fx = await addSeeding('manual-rule', MANUAL_LABEL);
    const control = await addSeeding('manual-rule-control', CATEGORY);
    const id = await createClient(false);
    const ruleRes = await createSeedingRule(token, id, {
      name: 'plain label rule',
      categories: [CATEGORY],
      trackerPatterns: [],
      tagsAny: [],
      tagsAll: [],
      privacyType: 'Both',
      maxRatio: -1,
      minSeedTime: 0,
      maxSeedTime: 0,
      minSeeders: 0,
      maxInactiveDays: -1,
      deleteSourceFiles: true,
    });
    expect(ruleRes.status).toBe(201);

    await runCleaner(token);

    // The control's removal proves the run evaluated this category.
    await expect
      .poll(() => stillPresent(control.infoHash), {
        message: 'the plain label control survived the cleanup cycle',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(false);
    expect(await stillPresent(fx.infoHash)).toBe(true);
    expect(await rtorrent.getLabel(fx.infoHash)).toBe(MANUAL_LABEL);
  });

  test('unlinked appends the target tag once', async () => {
    test.setTimeout(240_000);

    const fx = await addSeeding('flood-unlinked', 'example,sonarr');
    const id = await createClient(true);
    const cfg = await updateUnlinkedConfig(token, id, {
      enabled: true,
      targetCategory: TARGET,
      useTag: false,
      ignoredRootDirs: [],
      categories: [CATEGORY],
    });
    expect(cfg.ok, `updateUnlinkedConfig: ${cfg.status}`).toBe(true);

    await runCleaner(token);

    await expect
      .poll(() => rtorrent.getLabel(fx.infoHash), {
        message: 'the target tag was not appended',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(`example,sonarr,${TARGET}`);

    const control = await addSeeding('flood-unlinked-control', CATEGORY);
    await runCleaner(token);

    // The control's new tag proves the second run processed unlinked downloads.
    await expect
      .poll(() => rtorrent.getLabel(control.infoHash), {
        message: 'the second run never tagged the control',
        timeout: 60_000,
        intervals: [1_000],
      })
      .toBe(`${CATEGORY},${TARGET}`);
    expect(await rtorrent.getLabel(fx.infoHash)).toBe(`example,sonarr,${TARGET}`);
  });
});
