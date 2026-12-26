import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { indexerMock } from '../helpers/live-arr';
import {
  CHAPTARR,
  LIDARR,
  SONARR,
  SPORTARR,
  SPORTARR_EVENTS,
  WHISPARR,
  WHISPARR2,
  arrangeInstance,
  firstSearchEvent,
  isolateSportarrGrabbableEvent,
  listSearchEvents,
  resetLiveArrState,
  restoreLibrary,
  restoreSportarrEvents,
  setSportarrEventsMonitored,
  snapshotLibrary,
  teardownInstances,
  triggerSeeker,
} from '../helpers/seeker-live';
import { grabbableRelease, torznabSearchStub, type TorznabSearchMode } from '../helpers/mocks/torznab-stubs';
import { triggerSeekerAndWait } from '../helpers/seeker-fast';

/**
 * The per-instance filters that decide whether the Seeker searches at all.
 *
 * Each test drives a real arr, so the library state comes from real API calls.
 * The teardown puts the library back, whatever a test did to it.
 */

const SKIP_TAG = 'e2e-seeker-skip';

/** A search event shows up within a second of the run, so this is generous. */
const SETTLE_MS = 20_000;

async function searchReturnsNothing(mode: TorznabSearchMode): Promise<void> {
  await indexerMock.resetAll();
  await indexerMock.stub(torznabSearchStub(mode, []));
}

async function expectControlSearch(api: import('../helpers/api').CleanuparrApi, controlId: string, targetId: string): Promise<void> {
  await triggerSeekerAndWait(api);
  await expect
    .poll(async () => (await listSearchEvents(api, controlId)).length, { timeout: SETTLE_MS })
    .toBeGreaterThan(0);
  expect(await listSearchEvents(api, targetId)).toHaveLength(0);
}

test.describe('Seeker monitored-only filters on Sonarr', () => {
  /**
   * Every episode in the seeded season is aired and fileless, so every one of
   * them is a "missing" gap. Unmonitoring all of them (never just S01E01,
   * whose id doubles as the series id and would hide an id mix-up) removes
   * the only gap from the monitored=true list; it only reappears once
   * monitoredOnly is off and the Seeker also reads the monitored=false list.
   */

  let library: Array<Record<string, unknown>> = [];
  let episodeIds: number[] = [];

  test.beforeEach(async () => {
    await resetLiveArrState();
    library = await snapshotLibrary(SONARR);
    await indexerMock.stub(torznabSearchStub(SONARR.searchMode, []));

    const episodes = await SONARR.arr.get<Array<{ id: number }>>(`/api/v3/episode?seriesId=${SONARR.itemId}`);
    episodeIds = episodes.map((episode) => episode.id);
    await SONARR.arr.put('/api/v3/episode/monitor', { episodeIds, monitored: false });
  });

  test.afterEach(async ({ api }) => {
    await teardownInstances(api);
    await SONARR.arr.put('/api/v3/episode/monitor', { episodeIds, monitored: true });
    await restoreLibrary(SONARR, library);
    await resetLiveArrState();
  });

  test('skips the season while its only gap is unmonitored', async ({ api }) => {
    await searchReturnsNothing(SONARR.searchMode);
    const skipTagId = await SONARR.arr.ensureTag(SKIP_TAG);
    for (const other of library.filter((series) => series.id !== SONARR.itemId)) {
      await SONARR.arr.put(`/api/v3/series/${other.id}`, { ...other, tags: [skipTagId] });
    }

    const instanceId = await arrangeInstance(api, SONARR, {
      instance: { monitoredOnly: true },
      config: { useRoundRobin: false },
    });
    const controlId = await arrangeInstance(api, SONARR, {
      instance: { monitoredOnly: false, skipTags: [SKIP_TAG] },
      config: { useRoundRobin: false },
    });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('searches the season once monitoredOnly lets the unmonitored gap count', async ({ api }) => {
    // The seed's unmonitored specials series would count too.
    const skipTagId = await SONARR.arr.ensureTag(SKIP_TAG);
    for (const other of library.filter((series) => series.id !== SONARR.itemId)) {
      await SONARR.arr.put(`/api/v3/series/${other.id}`, { ...other, tags: [skipTagId] });
    }

    const instanceId = await arrangeInstance(api, SONARR, {
      instance: { monitoredOnly: false, skipTags: [SKIP_TAG], sonarrSearchMode: 'Season' },
    });
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toBe(`${SONARR.seededTitle} S01`);
  });
});

test.describe('Seeker candidate filters on Whisparr v3', () => {
  let library: Array<Record<string, unknown>> = [];

  async function mutateWhisparrMovie(mutate: (movie: Record<string, unknown>) => Record<string, unknown>): Promise<void> {
    const movie = await WHISPARR.arr.get<Record<string, unknown>>(`/api/v3/movie/${WHISPARR.itemId}`);
    await WHISPARR.arr.put(`/api/v3/movie/${WHISPARR.itemId}`, mutate({ ...movie }));
  }

  test.beforeEach(async () => {
    await resetLiveArrState();
    library = await snapshotLibrary(WHISPARR);
    await indexerMock.stubMany(grabbableRelease(WHISPARR.searchMode, WHISPARR.release, WHISPARR.category).mappings);
  });

  test.afterEach(async ({ api }) => {
    await teardownInstances(api);
    await restoreLibrary(WHISPARR, library);
    await resetLiveArrState();
  });

  test('searches the seeded movie when nothing filters it out', async ({ api }) => {
    const instanceId = await arrangeInstance(api, WHISPARR);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toContain(WHISPARR.seededTitle);
  });

  test('skips a movie carrying a skipped tag', async ({ api }) => {
    const tagId = await WHISPARR.arr.ensureTag(SKIP_TAG);
    await searchReturnsNothing(WHISPARR.searchMode);
    const instanceId = await arrangeInstance(api, WHISPARR, {
      instance: { skipTags: [SKIP_TAG] },
      config: { useRoundRobin: false },
    });

    await mutateWhisparrMovie((movie) => ({ ...movie, tags: [tagId] }));
    const controlId = await arrangeInstance(api, WHISPARR, { config: { useRoundRobin: false } });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('skips an unmonitored movie when monitoredOnly is on', async ({ api }) => {
    await searchReturnsNothing(WHISPARR.searchMode);
    const instanceId = await arrangeInstance(api, WHISPARR, {
      instance: { monitoredOnly: true },
      config: { useRoundRobin: false },
    });

    await mutateWhisparrMovie((movie) => ({ ...movie, monitored: false }));
    const controlId = await arrangeInstance(api, WHISPARR, {
      instance: { monitoredOnly: false },
      config: { useRoundRobin: false },
    });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('searches a movie released long ago at the longest grace period', async ({ api }) => {
    const instanceId = await arrangeInstance(api, WHISPARR, { config: { postReleaseGraceHours: 72 } });
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);
  });
});

test.describe('Seeker candidate filters on Whisparr v2', () => {
  let library: Array<Record<string, unknown>> = [];
  let scenes: Array<{ id: number; monitored: boolean }> = [];

  test.beforeEach(async () => {
    await resetLiveArrState();
    library = await snapshotLibrary(WHISPARR2);
    scenes = await WHISPARR2.arr.get<Array<{ id: number; monitored: boolean }>>(
      `/api/v3/episode?seriesId=${WHISPARR2.itemId}`,
    );
    await indexerMock.stub(torznabSearchStub(WHISPARR2.searchMode, []));
  });

  test.afterEach(async ({ api }) => {
    await teardownInstances(api);
    for (const monitored of [true, false]) {
      const episodeIds = scenes.filter((scene) => scene.monitored === monitored).map((scene) => scene.id);
      if (episodeIds.length > 0) {
        await WHISPARR2.arr.put('/api/v3/episode/monitor', { episodeIds, monitored });
      }
    }
    await restoreLibrary(WHISPARR2, library);
    await resetLiveArrState();
  });

  test('searches the seeded site when nothing filters it out', async ({ api }) => {
    const instanceId = await arrangeInstance(api, WHISPARR2);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toContain(WHISPARR2.seededTitle);
  });

  test('skips a site carrying a skipped tag', async ({ api }) => {
    const tagId = await WHISPARR2.arr.ensureTag(SKIP_TAG);
    const instanceId = await arrangeInstance(api, WHISPARR2, {
      instance: { skipTags: [SKIP_TAG] },
      config: { useRoundRobin: false },
    });

    const site = await WHISPARR2.arr.get<Record<string, unknown>>(`/api/v3/series/${WHISPARR2.itemId}`);
    await WHISPARR2.arr.put(`/api/v3/series/${WHISPARR2.itemId}`, { ...site, tags: [tagId] });
    const controlId = await arrangeInstance(api, WHISPARR2, { config: { useRoundRobin: false } });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('skips the site while every scene is unmonitored and monitoredOnly is on', async ({ api }) => {
    const instanceId = await arrangeInstance(api, WHISPARR2, {
      instance: { monitoredOnly: true },
      config: { useRoundRobin: false },
    });

    await WHISPARR2.arr.put('/api/v3/episode/monitor', { episodeIds: scenes.map((scene) => scene.id), monitored: false });
    const controlId = await arrangeInstance(api, WHISPARR2, {
      instance: { monitoredOnly: false },
      config: { useRoundRobin: false },
    });
    await expectControlSearch(api, controlId, instanceId);
  });
});

test.describe('Seeker candidate filters on Lidarr', () => {
  let library: Array<Record<string, unknown>> = [];
  let albums: Array<Record<string, unknown>> = [];

  async function mutateLidarrArtist(mutate: (artist: Record<string, unknown>) => Record<string, unknown>): Promise<void> {
    const artist = await LIDARR.arr.get<Record<string, unknown>>(`/api/v1/artist/${LIDARR.itemId}`);
    await LIDARR.arr.put(`/api/v1/artist/${LIDARR.itemId}`, mutate({ ...artist }));
  }

  test.beforeEach(async () => {
    await resetLiveArrState();
    library = await snapshotLibrary(LIDARR);
    albums = await LIDARR.arr.get<Array<Record<string, unknown>>>(`/api/v1/album?artistId=${LIDARR.itemId}`);
    await indexerMock.stubMany(grabbableRelease(LIDARR.searchMode, LIDARR.release, LIDARR.category).mappings);
  });

  test.afterEach(async ({ api }) => {
    await teardownInstances(api);
    await restoreLibrary(LIDARR, library);
    for (const album of albums) {
      await LIDARR.arr.put(`/api/v1/album/${album.id}`, album);
    }
    await resetLiveArrState();
  });

  test('searches the seeded album when nothing filters it out', async ({ api }) => {
    const instanceId = await arrangeInstance(api, LIDARR);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toContain(TEST_CONFIG.liveArr.seededAlbumTitle);
  });

  test('skips an artist carrying a skipped tag', async ({ api }) => {
    const tagId = await LIDARR.arr.ensureTag(SKIP_TAG);
    await searchReturnsNothing(LIDARR.searchMode);
    const instanceId = await arrangeInstance(api, LIDARR, {
      instance: { skipTags: [SKIP_TAG] },
      config: { useRoundRobin: false },
    });

    await mutateLidarrArtist((artist) => ({ ...artist, tags: [tagId] }));
    const controlId = await arrangeInstance(api, LIDARR, { config: { useRoundRobin: false } });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('skips an unmonitored album when monitoredOnly is on', async ({ api }) => {
    await searchReturnsNothing(LIDARR.searchMode);
    const instanceId = await arrangeInstance(api, LIDARR, {
      instance: { monitoredOnly: true },
      config: { useRoundRobin: false },
    });

    for (const album of albums) {
      await LIDARR.arr.put(`/api/v1/album/${album.id}`, { ...album, monitored: false });
    }
    const controlId = await arrangeInstance(api, LIDARR, {
      instance: { monitoredOnly: false },
      config: { useRoundRobin: false },
    });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('searches an album released long ago at the longest grace period', async ({ api }) => {
    const instanceId = await arrangeInstance(api, LIDARR, { config: { postReleaseGraceHours: 72 } });
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);
  });
});

test.describe('Seeker candidate filters on Chaptarr', () => {
  const AUDIOBOOK_ROW_ID = 2;
  const EBOOK_ROW_ID = 10;

  let library: Array<Record<string, unknown>> = [];

  async function setSideTags(audiobookTags: number[], ebookTags: number[]): Promise<void> {
    const author = await CHAPTARR.arr.get<Record<string, unknown>>(`/api/v1/author/${CHAPTARR.itemId}`);
    await CHAPTARR.arr.put(`/api/v1/author/${CHAPTARR.itemId}`, { ...author, audiobookTags, ebookTags });
  }

  async function setRowsMonitored(monitored: boolean): Promise<void> {
    await CHAPTARR.arr.put('/api/v1/book/monitor', { bookIds: [AUDIOBOOK_ROW_ID, EBOOK_ROW_ID], monitored });
  }

  test.beforeEach(async () => {
    await resetLiveArrState();
    library = await snapshotLibrary(CHAPTARR);
    await indexerMock.stubMany(grabbableRelease(CHAPTARR.searchMode, CHAPTARR.release, CHAPTARR.category).mappings);
  });

  test.afterEach(async ({ api }) => {
    await teardownInstances(api);
    await restoreLibrary(CHAPTARR, library);
    await setRowsMonitored(true);
    await resetLiveArrState();
  });

  test('searches the seeded book when nothing filters it out', async ({ api }) => {
    const instanceId = await arrangeInstance(api, CHAPTARR);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toContain(TEST_CONFIG.liveArr.seededBookTitle);
  });

  test('searches only the ebook row when the audiobook side carries a skipped tag', async ({ api }) => {
    const tagId = await CHAPTARR.arr.ensureTag(SKIP_TAG);
    const instanceId = await arrangeInstance(api, CHAPTARR, { instance: { skipTags: [SKIP_TAG] } });

    await setSideTags([tagId], []);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toMatch(/\(Ebook\)$/);
  });

  test('skips the book when both sides carry a skipped tag', async ({ api }) => {
    const tagId = await CHAPTARR.arr.ensureTag(SKIP_TAG);
    await searchReturnsNothing(CHAPTARR.searchMode);
    const instanceId = await arrangeInstance(api, CHAPTARR, {
      instance: { skipTags: [SKIP_TAG] },
      config: { useRoundRobin: false },
    });

    await setSideTags([tagId], [tagId]);
    const controlId = await arrangeInstance(api, CHAPTARR, { config: { useRoundRobin: false } });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('skips unmonitored rows when monitoredOnly is on', async ({ api }) => {
    await searchReturnsNothing(CHAPTARR.searchMode);
    const instanceId = await arrangeInstance(api, CHAPTARR, {
      instance: { monitoredOnly: true },
      config: { useRoundRobin: false },
    });

    await setRowsMonitored(false);
    const controlId = await arrangeInstance(api, CHAPTARR, {
      instance: { monitoredOnly: false },
      config: { useRoundRobin: false },
    });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('searches a book released long ago at the longest grace period', async ({ api }) => {
    const instanceId = await arrangeInstance(api, CHAPTARR, { config: { postReleaseGraceHours: 72 } });
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);
  });
});

// A PUT on a league also sets the monitored flag of its events, so no spec writes the library back.
test.describe('Seeker candidate filters on Sportarr', () => {
  test.beforeEach(async () => {
    await resetLiveArrState();
    await indexerMock.stubMany(grabbableRelease(SPORTARR.searchMode, SPORTARR.release, SPORTARR.category).mappings);
  });

  test.afterEach(async ({ api }) => {
    await teardownInstances(api);
    await restoreSportarrEvents();
    await resetLiveArrState();
  });

  test('searches the one monitored missing event', async ({ api }) => {
    await isolateSportarrGrabbableEvent();
    const instanceId = await arrangeInstance(api, SPORTARR);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toContain('UFC Fight Night 232 Allen vs Craig');
  });

  test('searches an event of an unmonitored league', async ({ api }) => {
    await setSportarrEventsMonitored(
      [SPORTARR_EVENTS.missing, SPORTARR_EVENTS.belowCutoff, SPORTARR_EVENTS.grabbable],
      false,
    );
    const instanceId = await arrangeInstance(api, SPORTARR);
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);

    const event = await firstSearchEvent(api, instanceId);
    expect(event?.itemTitle).toContain('Bellator 301');
  });

  test('skips every event once none is monitored', async ({ api }) => {
    await indexerMock.resetAll();
    await indexerMock.stubMany([
      torznabSearchStub(SPORTARR.searchMode, []),
      torznabSearchStub(SONARR.searchMode, []),
    ]);
    await setSportarrEventsMonitored(
      [
        SPORTARR_EVENTS.missing,
        SPORTARR_EVENTS.belowCutoff,
        SPORTARR_EVENTS.grabbable,
        SPORTARR_EVENTS.inUnmonitoredLeague,
      ],
      false,
    );
    const instanceId = await arrangeInstance(api, SPORTARR, { config: { useRoundRobin: false } });
    const controlId = await arrangeInstance(api, SONARR, { config: { useRoundRobin: false } });
    await expectControlSearch(api, controlId, instanceId);
  });

  test('searches an event released long ago at the longest grace period', async ({ api }) => {
    const instanceId = await arrangeInstance(api, SPORTARR, { config: { postReleaseGraceHours: 72 } });
    await triggerSeeker(api);

    await expect.poll(async () => (await listSearchEvents(api, instanceId)).length, { timeout: SETTLE_MS }).toBe(1);
  });
});
