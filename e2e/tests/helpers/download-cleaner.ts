import { expect, type TestInfo } from '@playwright/test';
import { resolve } from 'node:path';
import {
  createDownloadClient,
  createSeedingRule,
  deleteDownloadClient,
  deleteSeedingRule,
  getDownloadCleanerConfig,
  getGeneralConfig,
  listDownloadClients,
  updateDownloadCleanerConfig,
  updateGeneralConfig,
} from './app-api';
import { CleanuparrApi } from './api';
import { mkdirShared } from './shared-volume';
import { farFutureCron } from './test-config';
import { QBittorrentDriver } from './torrent-clients/qbittorrent';
import { buildFolderTorrent, GeneratedTorrent, resetDirectory } from './torrent-fixtures';

export const HOST_DOWNLOADS = resolve(__dirname, '..', '..', 'test-data', 'downloads');
export const DEAD_ANNOUNCE = 'https://tracker.invalid/announce';

export interface CleanerConfigSnapshot {
  enabled: boolean;
  cronExpression: string;
  useAdvancedScheduling: boolean;
  ignoredDownloads: string[];
}

export interface EventRow {
  itemHash?: string;
  isDryRun?: boolean;
  oldCategory?: string;
  newCategory?: string;
  deleteReason?: string;
  cleanReason?: string;
}

export interface SeedingRuleOptions {
  name: string;
  categories: string[];
  trackerPatterns?: string[];
  tagsAny?: string[];
  tagsAll?: string[];
  privacyType?: 'Public' | 'Private' | 'Both';
  maxRatio?: number;
  minSeedTime?: number;
  maxSeedTime?: number;
  minSeeders?: number;
  maxInactiveDays?: number;
  action?: 'Delete' | 'Stop';
  deleteSourceFiles?: boolean;
  priority?: number;
}

export interface AddSeedingOptions {
  hostSavePath: string;
  clientSavePath: string;
  name: string;
  category: string;
  announce?: string;
  tags?: string[];
  isPrivate?: boolean;
}

export async function requireOk(request: Promise<Response>, action: string, allowMissing = false): Promise<void> {
  const res = await request;
  if (!res.ok && !(allowMissing && res.status === 404)) {
    throw new Error(`${action}: ${res.status} ${await res.text()}`);
  }
}

export async function clearDownloadClients(token: string): Promise<void> {
  for (const client of await listDownloadClients(token)) {
    await deleteClient(token, client.id);
  }
}

export async function deleteClient(token: string, clientId: string | undefined): Promise<void> {
  if (clientId) {
    await requireOk(deleteDownloadClient(token, clientId), 'deleteDownloadClient', true);
  }
}

export async function prepareQBit(qbit: QBittorrentDriver, hostDir: string): Promise<void> {
  mkdirShared(hostDir);
  await qbit.ready();
  await qbit.clearAllTorrents();
}

export async function createCleanerQBitClient(
  token: string,
  qbit: QBittorrentDriver,
  name: string,
  options: { remapTarget?: string } = {},
): Promise<string> {
  const res = await createDownloadClient(token, {
    enabled: true,
    name,
    typeName: qbit.typeName,
    host: qbit.cleanuparrHost,
    username: qbit.username ?? '',
    password: qbit.password ?? '',
    ...(options.remapTarget
      ? { downloadDirectorySource: '/downloads', downloadDirectoryTarget: options.remapTarget }
      : {}),
  });
  expect(res.status, `createDownloadClient: ${res.status}`).toBeGreaterThanOrEqual(200);
  expect(res.status, `createDownloadClient: ${res.status}`).toBeLessThan(300);
  return (await res.json()).id as string;
}

export async function resetQBitWorkspace(qbit: QBittorrentDriver, hostDir: string): Promise<void> {
  await qbit.clearAllTorrents();
  resetDirectory(hostDir);
  mkdirShared(hostDir);
}

export async function enableDownloadCleaner(token: string): Promise<CleanerConfigSnapshot> {
  const current = await (await getDownloadCleanerConfig(token)).json();
  const snapshot: CleanerConfigSnapshot = {
    enabled: current.enabled,
    cronExpression: current.cronExpression || '0 0 * * * ?',
    useAdvancedScheduling: current.useAdvancedScheduling ?? false,
    ignoredDownloads: current.ignoredDownloads ?? [],
  };
  await updateCleanerIgnoredDownloads(token, []);
  return snapshot;
}

export async function restoreDownloadCleaner(
  token: string,
  snapshot: CleanerConfigSnapshot | undefined,
): Promise<void> {
  if (!snapshot) {
    return;
  }
  await requireOk(updateDownloadCleanerConfig(token, { ...snapshot }), 'restoreDownloadCleaner');
}

export async function updateCleanerIgnoredDownloads(token: string, ignoredDownloads: string[]): Promise<void> {
  await requireOk(
    updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: farFutureCron(),
      useAdvancedScheduling: true,
      ignoredDownloads,
    }),
    'updateDownloadCleanerConfig',
  );
}

export async function snapshotGeneralConfig(token: string): Promise<Record<string, unknown>> {
  return getGeneralConfig(token);
}

export async function applyGeneralConfig(
  token: string,
  base: Record<string, unknown>,
  changes: Record<string, unknown>,
): Promise<void> {
  await updateGeneralConfig(token, { ...base, ...changes });
}

export async function restoreGeneralConfig(
  token: string,
  snapshot: Record<string, unknown> | undefined,
): Promise<void> {
  if (!snapshot) {
    return;
  }
  await updateGeneralConfig(token, snapshot);
}

export async function addSeedingRule(
  token: string,
  clientId: string,
  options: SeedingRuleOptions,
): Promise<string> {
  const res = await createSeedingRule(token, clientId, {
    name: options.name,
    categories: options.categories,
    trackerPatterns: options.trackerPatterns ?? [],
    tagsAny: options.tagsAny ?? [],
    tagsAll: options.tagsAll ?? [],
    privacyType: options.privacyType ?? 'Both',
    maxRatio: options.maxRatio ?? -1,
    minSeedTime: options.minSeedTime ?? 0,
    maxSeedTime: options.maxSeedTime ?? 0,
    minSeeders: options.minSeeders ?? 0,
    maxInactiveDays: options.maxInactiveDays ?? -1,
    action: options.action ?? 'Delete',
    deleteSourceFiles: options.deleteSourceFiles ?? true,
    ...(options.priority !== undefined ? { priority: options.priority } : {}),
  });
  expect(res.status, `createSeedingRule ${options.name}: ${res.status}`).toBe(201);
  return (await res.json()).id as string;
}

export async function addSeedingTorrent(
  qbit: QBittorrentDriver,
  options: AddSeedingOptions,
): Promise<GeneratedTorrent> {
  const fx = buildFolderTorrent(
    options.hostSavePath,
    options.name,
    32_768,
    options.announce ?? DEAD_ANNOUNCE,
    options.isPrivate ?? true,
  );
  await qbit.addSeedingTorrent({
    metainfo: fx.metainfo,
    savePath: options.clientSavePath,
    category: options.category,
    infoHash: fx.infoHash,
  });
  await expect
    .poll(() => qbit.getState(fx.infoHash), {
      message: `${options.name} never started seeding`,
      timeout: 30_000,
      intervals: [500],
    })
    .toMatch(/^(uploading|stalledUP|forcedUP)$/);

  const tags = options.tags ?? [];
  for (const tag of tags) {
    await qbit.addTag(fx.infoHash, tag);
  }
  if (tags.length > 0) {
    await expect
      .poll(async () => (await qbit.getTorrentTags(fx.infoHash)).map((t) => t.toLowerCase()).sort((a, b) => a.localeCompare(b)), {
        message: `${options.name} tags never appeared`,
        timeout: 15_000,
        intervals: [500],
      })
      .toEqual(tags.map((t) => t.toLowerCase()).sort((a, b) => a.localeCompare(b)));
  }
  return fx;
}

export async function isTorrentPresent(qbit: QBittorrentDriver, infoHash: string): Promise<boolean> {
  const want = infoHash.toLowerCase();
  return (await qbit.listTorrents()).some((t) => t.hash.toLowerCase() === want);
}

export async function eventsFor(api: CleanuparrApi, eventType: string, infoHash: string): Promise<EventRow[]> {
  const res = await api.events.list({ eventType, page: 1, pageSize: 500 });
  expect(res.status, 'events query failed').toBe(200);
  const body = (await res.json()) as { items?: EventRow[] };
  const want = infoHash.toLowerCase();
  return (body.items ?? []).filter((e) => (e.itemHash ?? '').toLowerCase() === want);
}

export async function countEvents(api: CleanuparrApi, eventType: string, infoHash: string): Promise<number> {
  return (await eventsFor(api, eventType, infoHash)).length;
}

export async function deleteRule(token: string, ruleId: string | undefined): Promise<void> {
  if (ruleId) {
    await requireOk(deleteSeedingRule(token, ruleId), 'deleteSeedingRule', true);
  }
}

export async function runCleanup(testInfo: TestInfo, steps: Array<() => Promise<unknown>>): Promise<void> {
  const errors: unknown[] = [];
  for (const step of steps) {
    try {
      await step();
    } catch (error) {
      errors.push(error);
    }
  }
  if (errors.length === 0) {
    return;
  }
  if (testInfo.errors.length > 0) {
    console.error('cleanup failed after a failed test', ...errors);
    return;
  }
  throw errors.length === 1 ? errors[0] : new AggregateError(errors, 'cleanup failed');
}
