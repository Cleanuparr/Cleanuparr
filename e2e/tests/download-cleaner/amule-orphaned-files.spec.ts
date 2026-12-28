import { existsSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { test, expect } from '@playwright/test';
import {
  loginAndGetToken,
  createDownloadClient,
  listDownloadClients,
  deleteDownloadClient,
  getDownloadCleanerConfig,
  updateDownloadCleanerConfig,
  updateOrphanedFilesConfig,
  runJob,
} from '../helpers/app-api';
import { AmuleDriver } from '../helpers/torrent-clients/amule';
import { mkdirShared, writeFileShared } from '../helpers/shared-volume';
import { ORPHAN_FILES_VOLUME, agePoolEntry, takeAgedFile } from '../helpers/orphan-pool';

const HOST_DOWNLOADS = join(__dirname, '..', '..', 'test-data', 'downloads');
const HOST_AMULE = join(HOST_DOWNLOADS, 'amule');
const HOST_ORPHANED = join(HOST_DOWNLOADS, 'amule-orphaned');
const APP_AMULE = '/e2e-downloads/amule';
const APP_ORPHANED = '/e2e-downloads/amule-orphaned';

test.describe.serial('aMule orphaned files claims its temp and incoming directories', () => {
  const amule = new AmuleDriver();
  let token: string;
  let originalCleaner: Record<string, unknown>;
  let clientId: string | undefined;
  const createdFiles: string[] = [];

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await amule.ready();
    await amule.clearAll();
    for (const client of await listDownloadClients(token)) {
      await deleteDownloadClient(token, client.id);
    }
    originalCleaner = await (await getDownloadCleanerConfig(token)).json();
    await updateDownloadCleanerConfig(token, {
      enabled: true,
      cronExpression: '0 0 0 1 1 ?',
      useAdvancedScheduling: true,
      ignoredDownloads: [],
    });
    mkdirShared(join(HOST_AMULE, 'temp'));
    mkdirShared(join(HOST_AMULE, 'incoming'));
    mkdirShared(HOST_ORPHANED);
  });

  test.afterAll(async () => {
    if (clientId) {
      await deleteDownloadClient(token, clientId).catch(() => undefined);
    }
    for (const file of createdFiles) {
      rmSync(file, { recursive: true, force: true });
    }
    rmSync(HOST_ORPHANED, { recursive: true, force: true });
    await updateDownloadCleanerConfig(token, originalCleaner).catch(() => undefined);
    await amule.clearAll().catch(() => undefined);
  });

  test('leaves files in temp and incoming while moving an unclaimed orphan', async () => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const tempFile = join(HOST_AMULE, 'temp', `partial-${suffix}.part`);
    const incomingFile = join(HOST_AMULE, 'incoming', `finished-${suffix}.bin`);
    const orphanName = `loose-${suffix}.bin`;
    const orphanFile = join(HOST_AMULE, orphanName);
    createdFiles.push(tempFile, incomingFile, orphanFile, join(HOST_ORPHANED, orphanName));

    writeFileShared(tempFile, 'partial');
    writeFileShared(incomingFile, 'finished');
    takeAgedFile(ORPHAN_FILES_VOLUME, orphanFile, 'orphan');
    agePoolEntry(ORPHAN_FILES_VOLUME, join(HOST_AMULE, 'temp'));
    agePoolEntry(ORPHAN_FILES_VOLUME, join(HOST_AMULE, 'incoming'));

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'aMule orphaned files e2e',
      typeName: 'Amule',
      host: amule.cleanuparrHost,
      password: amule.password,
      downloadDirectorySource: '/downloads',
      downloadDirectoryTarget: APP_AMULE,
    });
    expect(createRes.status, `createDownloadClient: ${createRes.status}`).toBeLessThan(300);
    const id = (await createRes.json()).id as string;
    clientId = id;

    const ofc = await updateOrphanedFilesConfig(token, id, {
      enabled: true,
      scanDirectories: [APP_AMULE],
      orphanedDirectory: APP_ORPHANED,
      excludePatterns: [],
      minFileAgeHours: 0,
      purgeAfterHours: null,
    });
    expect(ofc.ok, `updateOrphanedFilesConfig: ${ofc.status}`).toBe(true);

    await runJob(token, 'DownloadCleaner');

    await expect
      .poll(() => existsSync(join(HOST_ORPHANED, orphanName)), {
        message: 'the unclaimed orphan was not moved',
        timeout: 30_000,
        intervals: [500],
      })
      .toBe(true);
    expect(existsSync(orphanFile)).toBe(false);
    expect(existsSync(tempFile), 'the aMule temp directory was not claimed').toBe(true);
    expect(existsSync(incomingFile), 'the aMule incoming directory was not claimed').toBe(true);
  });
});
