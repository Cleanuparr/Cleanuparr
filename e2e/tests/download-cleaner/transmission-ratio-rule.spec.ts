import { loginAndGetToken, createDownloadClient, runJob } from '../helpers/app-api';
import {
  CleanerConfigSnapshot,
  addSeedingRule,
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import { WireMockClient, type Mapping } from '../helpers/mocks/wiremock-client';
import { TEST_CONFIG } from '../helpers/test-config';
import { test, expect } from '@playwright/test';

const SESSION_ID = 'ratio-session';

function transmissionTorrent(
  id: number,
  hashString: string,
  name: string,
  uploadRatio: number | string,
  uploadedEver: number,
  downloadedEver: number,
): Record<string, unknown> {
  return {
    id,
    hashString,
    name,
    status: 6,
    uploadRatio,
    uploadedEver,
    downloadedEver,
    downloadDir: '/downloads/ratio-rule',
    secondsSeeding: 100,
    isFinished: true,
    isPrivate: false,
    totalSize: 1024,
    labels: [],
    trackers: [],
    trackerStats: [],
    rateDownload: 0,
    eta: 0,
  };
}

test.describe.serial('Transmission seeding ratio rule', () => {
  const dlc = new WireMockClient(TEST_CONFIG.mocks.downloadClientAdminUrl);
  let token: string;
  let previousCleaner: CleanerConfigSnapshot | undefined;
  let clientId: string | undefined;
  let ruleId: string | undefined;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
    await dlc.waitReady();
    await dlc.resetAll();
  });

  test.afterEach(async ({}, testInfo) => {
    await runCleanup(testInfo, [
      () => deleteRule(token, ruleId),
      () => deleteClient(token, clientId),
      () => dlc.resetAll(),
    ]);
    clientId = undefined;
    ruleId = undefined;
  });

  test.afterAll(async ({}, testInfo) => {
    await runCleanup(testInfo, [() => restoreDownloadCleaner(token, previousCleaner)]);
  });

  test('uses the reported ratio and leaves a below-ratio control alone', async () => {
    test.setTimeout(120_000);

    const torrents = [
      // The control goes first, so the job has judged it by the time 101 stops
      transmissionTorrent(102, 'b'.repeat(40), 'ratio-control', 0.1, 2048, 1024),
      transmissionTorrent(101, 'a'.repeat(40), 'ratio-match', 1.0, 0, 1024),
    ];
    const mappings: Mapping[] = [
      {
        request: {
          method: 'POST',
          urlPath: '/transmission/rpc',
          headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
        },
        response: {
          status: 200,
          jsonBody: { result: 'success', arguments: { torrents } },
        },
        priority: 1,
      },
      {
        request: { method: 'POST', urlPath: '/transmission/rpc' },
        response: {
          status: 409,
          headers: { 'X-Transmission-Session-Id': SESSION_ID },
        },
        priority: 10,
      },
    ];
    await dlc.stubMany(mappings);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'Transmission ratio mock e2e',
      typeName: 'Transmission',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      urlBase: 'transmission',
      username: 'transmission',
      password: 'transmission',
    });
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;
    ruleId = await addSeedingRule(token, clientId!, {
      name: 'transmission ratio mock rule',
      categories: ['ratio-rule'],
      maxRatio: 0.5,
      maxSeedTime: -1,
      action: 'Stop',
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    const stopIds = async (): Promise<number[]> => {
      const requests = await dlc.findRequests({ method: 'POST', urlPath: '/transmission/rpc' });
      const ids: number[] = [];
      for (const request of requests) {
        if (!request.body?.includes('"torrent-stop"')) {
          continue;
        }
        const body = JSON.parse(request.body) as { arguments?: { ids?: Array<number | string> } };
        for (const id of body.arguments?.ids ?? []) {
          ids.push(Number(id));
        }
      }
      return ids;
    };
    await expect
      .poll(stopIds, { message: 'the above-ratio torrent was never stopped', timeout: 30_000 })
      .toContain(101);
    const ids = await stopIds();
    expect(ids, 'the below-ratio control was stopped').not.toContain(102);
  });

  test('keeps non-finite ratios when max ratio is zero', async () => {
    test.setTimeout(120_000);

    const torrents = [
      transmissionTorrent(103, 'c'.repeat(40), 'ratio-nan', 'NaN', 0, 1024),
      transmissionTorrent(104, 'd'.repeat(40), 'ratio-infinite', 'Infinity', 0, 1024),
      transmissionTorrent(101, 'e'.repeat(40), 'ratio-control', 1.0, 2048, 1024),
    ];
    const mappings: Mapping[] = [
      {
        request: {
          method: 'POST',
          urlPath: '/transmission/rpc',
          headers: { 'X-Transmission-Session-Id': { equalTo: SESSION_ID } },
        },
        response: {
          status: 200,
          jsonBody: { result: 'success', arguments: { torrents } },
        },
        priority: 1,
      },
      {
        request: { method: 'POST', urlPath: '/transmission/rpc' },
        response: {
          status: 409,
          headers: { 'X-Transmission-Session-Id': SESSION_ID },
        },
        priority: 10,
      },
    ];
    await dlc.stubMany(mappings);

    const createRes = await createDownloadClient(token, {
      enabled: true,
      name: 'Transmission ratio mock e2e',
      typeName: 'Transmission',
      host: TEST_CONFIG.mocks.downloadClientUrl,
      urlBase: 'transmission',
      username: 'transmission',
      password: 'transmission',
    });
    expect(createRes.status).toBeLessThan(300);
    clientId = (await createRes.json()).id;
    ruleId = await addSeedingRule(token, clientId!, {
      name: 'transmission non-finite ratio rule',
      categories: ['ratio-rule'],
      maxRatio: 0,
      maxSeedTime: -1,
      action: 'Stop',
      deleteSourceFiles: false,
    });

    await runJob(token, 'DownloadCleaner');

    const stopIds = async (): Promise<number[]> => {
      const requests = await dlc.findRequests({ method: 'POST', urlPath: '/transmission/rpc' });
      const ids: number[] = [];
      for (const request of requests) {
        if (!request.body?.includes('"torrent-stop"')) {
          continue;
        }
        const body = JSON.parse(request.body) as { arguments?: { ids?: Array<number | string> } };
        for (const id of body.arguments?.ids ?? []) {
          ids.push(Number(id));
        }
      }
      return ids;
    };
    await expect
      .poll(stopIds, { message: 'the above-ratio control was never stopped', timeout: 30_000 })
      .toContain(101);
    const ids = await stopIds();
    expect(ids, 'the NaN-ratio torrent was stopped').not.toContain(103);
    expect(ids, 'the infinite-ratio torrent was stopped').not.toContain(104);
  });
});
