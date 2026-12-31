import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import {
  applyArrDefaults,
  arrCommandTriggerStub,
  arrMoviesStub,
  arrQualityProfilesStub,
  arrWantedStub,
} from '../helpers/mocks/arr-stubs';
import type { MockServers } from '../helpers/mocks';
import {
  COMMAND_ID,
  arrStubForApiKey,
  configureSeekerInstances,
  createRadarrInstance,
  requestApiKey,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

interface ArrInstanceEntry {
  arrInstanceId: string;
  lastProcessedAt: string | null;
}

async function seekerInstanceEntries(api: CleanuparrApi): Promise<ArrInstanceEntry[]> {
  const config = await (await api.seeker.getConfig()).json();
  return config.instances as ArrInstanceEntry[];
}

async function stageInstance(
  api: CleanuparrApi,
  mocks: MockServers,
  options: { name: string; apiKey: string; movies: Array<{ id: number; title: string }> },
): Promise<string> {
  await mocks.arr.stubMany([
    arrStubForApiKey(arrMoviesStub(options.movies), options.apiKey),
    arrStubForApiKey(
      arrWantedStub('missing', options.movies.map((movie) => ({ id: movie.id }))),
      options.apiKey,
    ),
    arrStubForApiKey(arrWantedStub('cutoff', []), options.apiKey),
    arrStubForApiKey(arrQualityProfilesStub(), options.apiKey),
  ]);

  return createRadarrInstance(api, { name: options.name, apiKey: options.apiKey });
}

test.describe('Seeker: instance scheduling', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('skips an instance switched off in Seeker settings while searching another', async ({ api, mocks }) => {
    test.setTimeout(120_000);

    const keyOff = 'e2e-scheduling-off';
    const keyOn = 'e2e-scheduling-on';
    const offMovie = { id: 611, title: 'Disabled Instance Movie' };
    const onMovie = { id: 612, title: 'Enabled Instance Movie' };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub(arrCommandTriggerStub(COMMAND_ID));
    const offId = await stageInstance(api, mocks, { name: 'E2E Radarr seeker off', apiKey: keyOff, movies: [offMovie] });
    const onId = await stageInstance(api, mocks, { name: 'E2E Radarr seeker on', apiKey: keyOn, movies: [onMovie] });

    await configureSeekerInstances(api, { [offId]: { enabled: false }, [onId]: {} });

    await triggerSeekerAndWait(api);

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);
    expect(requestApiKey(commands[0])).toBe(keyOn);
    expect(commands[0].body ?? '').toContain(String(onMovie.id));

    await waitForSearchEvent(api, onId, onMovie.title);
    expect(await listSearchEvents(api, offId)).toHaveLength(0);
    const movieReads = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/movie' });
    expect(movieReads.length).toBeGreaterThan(0);
    expect(movieReads.every((request) => requestApiKey(request) === keyOn)).toBe(true);

    await configureSeekerInstances(api, { [offId]: { enabled: true }, [onId]: {} });
    await mocks.arr.resetRequests();

    await triggerSeekerAndWait(api);

    const secondCommands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(secondCommands).toHaveLength(1);
    expect(requestApiKey(secondCommands[0])).toBe(keyOff);
    expect(secondCommands[0].body ?? '').toContain(String(offMovie.id));
    await waitForSearchEvent(api, offId, offMovie.title);
  });

  test('round robin picks the instance processed least recently over four runs', async ({ api, mocks }) => {
    test.setTimeout(180_000);

    const instances = {
      a: {
        apiKey: 'e2e-scheduling-a',
        name: 'E2E Radarr round robin A',
        movies: [
          { id: 621, title: 'Round Robin A1' },
          { id: 622, title: 'Round Robin A2' },
        ],
      },
      b: {
        apiKey: 'e2e-scheduling-b',
        name: 'E2E Radarr round robin B',
        movies: [
          { id: 631, title: 'Round Robin B1' },
          { id: 632, title: 'Round Robin B2' },
        ],
      },
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub(arrCommandTriggerStub(COMMAND_ID));
    const ids = {
      a: await stageInstance(api, mocks, instances.a),
      b: await stageInstance(api, mocks, instances.b),
    };

    await configureSeekerInstances(
      api,
      { [ids.a]: {}, [ids.b]: {} },
      { useRoundRobin: true, proactiveSearchEnabled: true },
    );

    const eventCount = async (id: string): Promise<number> => (await listSearchEvents(api, id)).length;
    const searchedOrder: string[] = [];

    for (let run = 1; run <= 4; run++) {
      const entries = await seekerInstanceEntries(api);
      const aEntry = entries.find((entry) => entry.arrInstanceId === ids.a)!;
      const bEntry = entries.find((entry) => entry.arrInstanceId === ids.b)!;
      const aAt = aEntry.lastProcessedAt ? Date.parse(aEntry.lastProcessedAt) : null;
      const bAt = bEntry.lastProcessedAt ? Date.parse(bEntry.lastProcessedAt) : null;

      let expected: 'a' | 'b' | undefined;
      if (aAt === null && bAt === null) {
        expected = undefined;
      } else if (aAt === null || (bAt !== null && aAt < bAt)) {
        expected = 'a';
      } else if (bAt === null || aAt > bAt) {
        expected = 'b';
      } else {
        throw new Error(`run ${run}: both instances share lastProcessedAt ${aEntry.lastProcessedAt}`);
      }

      const before = { a: await eventCount(ids.a), b: await eventCount(ids.b) };
      await mocks.arr.resetRequests();
      await triggerSeekerAndWait(api);

      const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
      expect(commands, `run ${run}: expected one search command`).toHaveLength(1);
      const searchedKey = requestApiKey(commands[0]);
      const searched = searchedKey === instances.a.apiKey ? 'a' : searchedKey === instances.b.apiKey ? 'b' : undefined;
      expect(searched, `run ${run}: unknown api key ${searchedKey}`).toBeDefined();
      if (expected) {
        expect(searched, `run ${run}: least recently processed instance was ${expected}`).toBe(expected);
      }

      const chosen = searched as 'a' | 'b';
      const other = chosen === 'a' ? 'b' : 'a';
      expect(
        instances[chosen].movies.some((movie) => (commands[0].body ?? '').includes(String(movie.id))),
        `run ${run}: command was not for a ${chosen} movie`,
      ).toBe(true);
      expect(await eventCount(ids[chosen]), `run ${run}: ${chosen} did not record one search`).toBe(before[chosen] + 1);
      expect(await eventCount(ids[other]), `run ${run}: ${other} received a search`).toBe(before[other]);

      const afterEntries = await seekerInstanceEntries(api);
      const chosenAfter = afterEntries.find((entry) => entry.arrInstanceId === ids[chosen])!.lastProcessedAt;
      const otherAfter = afterEntries.find((entry) => entry.arrInstanceId === ids[other])!.lastProcessedAt;
      expect(chosenAfter, `run ${run}: lastProcessedAt was not recorded`).not.toBeNull();
      if (otherAfter !== null) {
        expect(Date.parse(chosenAfter!)).toBeGreaterThan(Date.parse(otherAfter));
      }

      searchedOrder.push(chosen);
    }

    expect(searchedOrder[0]).not.toBe(searchedOrder[1]);
    expect(searchedOrder[2]).toBe(searchedOrder[0]);
    expect(searchedOrder[3]).toBe(searchedOrder[1]);
    expect([...searchedOrder].sort()).toEqual(['a', 'a', 'b', 'b']);
  });
});
