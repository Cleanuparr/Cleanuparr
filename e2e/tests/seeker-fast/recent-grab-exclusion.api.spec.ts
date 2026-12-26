import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import type { ArrType } from '../helpers/api/arr';
import type { Mapping } from '../helpers/mocks';
import { configureSeekerInstances, teardownSearchableInstances } from '../helpers/seeker-fast';

interface PreviewExclusion {
  name: string;
  reason: string;
}

interface Preview {
  funnel: {
    libraryItems: number;
    eligibleUnits: number;
    queuedUnits: number;
    recentlyGrabbedUnits: number;
    restingUnits: number;
    searchedUnits: number;
    remainingUnits: number;
  };
  nextUp: Array<{ name: string; reason: string; contentKind: string | null }>;
  excluded: PreviewExclusion[];
}

function queueStub(apiVersion: 'v1' | 'v3'): Mapping {
  return {
    request: { method: 'GET', urlPath: `/api/${apiVersion}/queue` },
    response: {
      status: 200,
      jsonBody: { page: 1, pageSize: 200, totalRecords: 0, records: [] },
    },
  };
}

function jsonArrayStub(path: string, body: unknown): Mapping {
  return {
    request: { method: 'GET', urlPath: path },
    response: { status: 200, jsonBody: body },
  };
}

async function createInstance(
  api: CleanuparrApi,
  type: ArrType,
  version: number,
  apiKey: string,
  overrides: Record<string, unknown>,
): Promise<string> {
  const created = await api.arr.createInstance(type, {
    name: `recent-grab-${type}-${Date.now()}`,
    url: TEST_CONFIG.mocks.arrUrl,
    apiKey,
    version,
    enabled: true,
  });
  expect(created.status).toBeLessThan(300);
  const instanceId = (await created.json()).id as string;
  await configureSeekerInstances(api, { [instanceId]: { recentGrabWindowHours: 24, ...overrides } });
  return instanceId;
}

async function getPreview(api: CleanuparrApi, instanceId: string): Promise<Preview> {
  const res = await api.seeker.getPreview(instanceId);
  expect(res.status, await res.clone().text()).toBe(200);
  return (await res.json()) as Preview;
}

function expectRecentGrabExclusion(preview: Preview, grabbedName: string, controlName: string): void {
  expect(preview.funnel).toMatchObject({
    eligibleUnits: 2,
    recentlyGrabbedUnits: 1,
    remainingUnits: 1,
    searchedUnits: 0,
  });
  const grabbed = preview.excluded.find((entry) => entry.name === grabbedName);
  expect(grabbed?.reason).toBe('RecentlyGrabbed');
  const nextNames = preview.nextUp.map((entry) => entry.name);
  expect(nextNames).toContain(controlName);
  expect(nextNames).not.toContain(grabbedName);
}

test.describe('Seeker: recent grab exclusion on mocked history', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('Lidarr skips the grabbed album and previews the control', async ({ api, mocks }) => {
    const stubs: Mapping[] = [
      queueStub('v1'),
      jsonArrayStub('/api/v1/tag', []),
      jsonArrayStub('/api/v1/artist', [
        {
          id: 1,
          artistName: 'E2E Artist',
          monitored: true,
          tags: [],
          qualityProfileId: 1,
          added: '2020-01-01T00:00:00Z',
          status: 'continuing',
        },
      ]),
      jsonArrayStub('/api/v1/wanted/missing', {
        page: 1,
        pageSize: 1000,
        totalRecords: 2,
        records: [
          { id: 501, title: 'Grabbed Album', artistId: 1, monitored: true, releaseDate: '2015-01-05T00:00:00Z' },
          { id: 502, title: 'Control Album', artistId: 1, monitored: true, releaseDate: '2015-01-05T00:00:00Z' },
        ],
      }),
      jsonArrayStub('/api/v1/history/since', [{ albumId: 501 }]),
    ];
    await mocks.arr.stubMany(stubs);

    const instanceId = await createInstance(api, 'lidarr', 3, 'e2e-recent-grab-lidarr', {});
    try {
      const preview = await getPreview(api, instanceId);
      expectRecentGrabExclusion(
        preview,
        'E2E Artist - Grabbed Album',
        'E2E Artist - Control Album',
      );
    } finally {
      await api.arr.deleteInstance('lidarr', instanceId);
    }
  });

  test('Chaptarr skips the grabbed book and previews the control', async ({ api, mocks }) => {
    const stubs: Mapping[] = [
      queueStub('v1'),
      jsonArrayStub('/api/v1/tag', []),
      jsonArrayStub('/api/v1/author', [
        {
          id: 11,
          authorName: 'E2E Author',
          monitored: true,
          audiobookTags: [],
          ebookTags: [],
          added: '2020-01-01T00:00:00Z',
        },
      ]),
      jsonArrayStub('/api/v1/wanted/missing', {
        page: 1,
        pageSize: 1000,
        totalRecords: 2,
        records: [
          {
            id: 601,
            title: 'Grabbed Book',
            authorId: 11,
            monitored: true,
            mediaType: 'Ebook',
            releaseDate: '2015-01-05T00:00:00Z',
          },
          {
            id: 602,
            title: 'Control Book',
            authorId: 11,
            monitored: true,
            mediaType: 'Ebook',
            releaseDate: '2015-01-05T00:00:00Z',
          },
        ],
      }),
      jsonArrayStub('/api/v1/history/since', [{ bookId: 601 }]),
    ];
    await mocks.arr.stubMany(stubs);

    const instanceId = await createInstance(api, 'chaptarr', 0.9, 'e2e-recent-grab-chaptarr', {});
    try {
      const preview = await getPreview(api, instanceId);
      expectRecentGrabExclusion(
        preview,
        'E2E Author - Grabbed Book (Ebook)',
        'E2E Author - Control Book (Ebook)',
      );
    } finally {
      await api.arr.deleteInstance('chaptarr', instanceId);
    }
  });

  test('Whisparr v2 skips the grabbed scene and previews the control', async ({ api, mocks }) => {
    const stubs: Mapping[] = [
      queueStub('v3'),
      jsonArrayStub('/api/v3/tag', []),
      jsonArrayStub('/api/v3/series', [
        {
          id: 900,
          title: 'E2E Site',
          qualityProfileId: 1,
          monitored: true,
          tags: [],
          added: '2020-01-01T00:00:00Z',
          status: 'continuing',
          seriesType: 'standard',
          seasons: [],
        },
      ]),
      jsonArrayStub('/api/v3/wanted/missing', {
        page: 1,
        pageSize: 1000,
        totalRecords: 2,
        records: [
          {
            id: 910,
            seriesId: 900,
            seasonNumber: 2019,
            episodeNumber: 1,
            title: 'Scene One',
            monitored: true,
            airDateUtc: '2019-01-01T00:00:00Z',
            hasFile: false,
            episodeFileId: 0,
          },
          {
            id: 911,
            seriesId: 900,
            seasonNumber: 2019,
            episodeNumber: 2,
            title: 'Scene Two',
            monitored: true,
            airDateUtc: '2019-01-02T00:00:00Z',
            hasFile: false,
            episodeFileId: 0,
          },
        ],
      }),
      jsonArrayStub('/api/v3/history/since', [
        { seriesId: 900, episodeId: 910, episode: { seasonNumber: 2019 } },
      ]),
    ];
    await mocks.arr.stubMany(stubs);

    const instanceId = await createInstance(api, 'whisparr', 2, 'e2e-recent-grab-whisparr2', {
      sonarrSearchMode: 'Episode',
    });
    try {
      const preview = await getPreview(api, instanceId);
      expectRecentGrabExclusion(preview, 'E2E Site 2019-01-01', 'E2E Site 2019-01-02');
    } finally {
      await api.arr.deleteInstance('whisparr', instanceId);
    }
  });

  test('Sportarr skips the grabbed event and previews the control', async ({ api, mocks }) => {
    const stubs: Mapping[] = [
      queueStub('v3'),
      jsonArrayStub('/api/v3/tag', []),
      jsonArrayStub('/api/v3/series', [
        {
          id: 900,
          title: 'E2E League',
          qualityProfileId: 1,
          monitored: true,
          tags: [],
          added: '2020-01-01T00:00:00Z',
          status: 'continuing',
          seriesType: 'standard',
          seasons: [],
        },
      ]),
      jsonArrayStub('/api/wanted/missing', {
        events: [
          {
            id: 1001,
            title: 'Event Target',
            leagueId: 900,
            seasonNumber: 2025,
            episodeNumber: 1,
            eventDate: '2024-01-01T00:00:00Z',
            monitored: true,
            hasFile: false,
            status: 'Released',
          },
          {
            id: 1002,
            title: 'Event Control',
            leagueId: 900,
            seasonNumber: 2025,
            episodeNumber: 2,
            eventDate: '2024-01-02T00:00:00Z',
            monitored: true,
            hasFile: false,
            status: 'Released',
          },
        ],
        totalRecords: 2,
      }),
      jsonArrayStub('/api/v3/history', {
        records: [
          { episodeId: 1001, eventType: 'grabbed', date: new Date().toISOString() },
        ],
      }),
    ];
    await mocks.arr.stubMany(stubs);

    const instanceId = await createInstance(api, 'sportarr', 4, 'e2e-recent-grab-sportarr', {});
    try {
      const preview = await getPreview(api, instanceId);
      expectRecentGrabExclusion(preview, 'E2E League - Event Target', 'E2E League - Event Control');
    } finally {
      await api.arr.deleteInstance('sportarr', instanceId);
    }
  });
});
