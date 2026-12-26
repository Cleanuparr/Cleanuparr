import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  queueDeletes,
  setupQueueCheckEnvironment,
  stubQbitMock,
  uniqueHash,
} from '../helpers/queue-check';
import { ArrStubs } from '../helpers/mocks';
import { farFutureCron, test, expect } from '../fixtures/base';

const MALFORMED_ID = 7601;
const CONTROL_ID = 7602;

let token: string;
let admin: CleanuparrApi;
let baseline: Record<string, unknown>;

async function setQueueCleaner(): Promise<void> {
  const res = await admin.queueCleaner.updateConfig({
    ...baseline,
    cronExpression: farFutureCron(),
    useAdvancedScheduling: true,
    ignoredDownloads: [],
    processNoContentId: false,
    downloadingMetadataMaxStrikes: 0,
    errored: { ...(baseline.errored as Record<string, unknown>), maxStrikes: 0 },
    failedImport: { ...(baseline.failedImport as Record<string, unknown>), maxStrikes: 0 },
  });
  expect(res.ok, `queue cleaner config update: ${res.status} ${await res.text()}`).toBe(true);
}

test.describe.serial('QueueCleaner: arr response tolerance', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baseline = await admin.queueCleaner.getJsonConfig();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-tolerance-${Date.now()}` });
  });

  test.afterEach(async () => {
    await admin.queueCleaner.updateConfig(baseline);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('missing fields and explicit nulls do not stop the job', async ({ mocks }) => {
    const malformedHash = uniqueHash();
    const controlHash = uniqueHash();

    await stubQbitMock(mocks.downloadClient, [
      {
        hash: controlHash,
        name: 'tolerant-control',
        progress: 0.5,
        files: [{ name: 'video.mkv', priority: 0 }],
      },
    ]);
    await ArrStubs.applyArrDefaults(mocks.arr);
    await mocks.arr.stub({
      ...ArrStubs.arrRawQueueStub(
        JSON.stringify({
          page: 1,
          pageSize: 2,
          totalRecords: 2,
          records: [
            {
              id: MALFORMED_ID,
              downloadId: malformedHash,
              seriesId: null,
              episodeId: null,
              title: null,
              status: null,
              trackedDownloadStatus: null,
              trackedDownloadState: null,
              protocol: null,
              sizeLeft: null,
              series: { images: null },
              unknownField: { nested: true },
            },
            {
              id: CONTROL_ID,
              downloadId: controlHash,
              seriesId: 1,
              episodeId: 1,
              title: 'tolerant-control',
              status: 'downloading',
              trackedDownloadStatus: 'ok',
              trackedDownloadState: 'downloading',
              protocol: 'torrent',
              size: 1024,
              sizeleft: 0,
            },
          ],
        }),
      ),
      priority: 1,
    });
    await mocks.arr.stub({ ...ArrStubs.arrQueueDeleteStub(), priority: 1 });
    await setQueueCleaner();

    await runJob(token, 'QueueCleaner');

    await expect
      .poll(async () => (await queueDeletes(mocks.arr)).some((call) => call.id === CONTROL_ID), {
        message: 'the control record was never removed after the malformed record',
        timeout: 30_000,
      })
      .toBe(true);
    expect((await queueDeletes(mocks.arr)).some((call) => call.id === MALFORMED_ID)).toBe(false);
  });
});
