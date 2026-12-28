import type { Mapping, WireMockClient } from './wiremock-client';

/**
 * Convenience stub bundles for Sonarr/Radarr/Lidarr/Readarr/Whisparr.
 * Tests register only the stubs they need; defaults can be pulled in via {@link applyArrDefaults}.
 */

export interface ArrHealthStubOptions {
  apiKey?: string;
  status?: number;
  version?: string;
}

export function arrHealthStub(opts: ArrHealthStubOptions = {}): Mapping {
  return {
    request: {
      method: 'GET',
      urlPathPattern: '/api/v[0-9]+/system/status',
      ...(opts.apiKey
        ? { headers: { 'X-Api-Key': { equalTo: opts.apiKey } } }
        : {}),
    },
    response: {
      status: opts.status ?? 200,
      jsonBody: { version: opts.version ?? '4.0.0', appName: 'Sonarr' },
    },
  };
}

export function arrUnauthorizedStub(urlPathPattern = '/api/v3/.*'): Mapping {
  return {
    request: { method: 'ANY', urlPathPattern },
    response: { status: 401, jsonBody: { message: 'Unauthorized' } },
    priority: 10,
  };
}

export function arrEmptyQueueStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/queue' },
    response: {
      status: 200,
      jsonBody: { page: 1, pageSize: 50, totalRecords: 0, records: [] },
    },
  };
}

export interface QueueRecord {
  id: number;
  title: string;
  status: string;
  trackedDownloadStatus?: string;
  trackedDownloadState?: string;
  errorMessage?: string;
  downloadId: string;
  protocol?: string;
  estimatedCompletionTime?: string;
}

/**
 * Serves a queue page from a raw JSON body.
 *
 * WireMock writes a `jsonBody` with a JSON serializer, and the serializer drops
 * the decimal point of a whole number. A raw body keeps each number as written.
 * Sonarr v3 sends `sizeleft` as `4467066880.0`, and a test needs that exact
 * shape.
 */
export function arrRawQueueStub(body: string): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/queue' },
    response: {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
      body,
    },
  };
}

/** Same as {@link arrRawQueueStub}, but scoped to one `page` query value, for multi-page queue tests. */
export function arrRawQueuePageStub(page: number, body: string): Mapping {
  return {
    request: {
      method: 'GET',
      urlPath: '/api/v3/queue',
      queryParameters: { page: { equalTo: String(page) } },
    },
    response: {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
      body,
    },
  };
}

/** Accepts a queue item removal, so Cleanuparr records it as done and emits its event. */
export function arrQueueDeleteStub(): Mapping {
  return {
    request: { method: 'DELETE', urlPathPattern: '/api/v3/queue/.*' },
    response: { status: 200, jsonBody: {} },
  };
}

export function arrQueueStub(records: QueueRecord[]): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/queue' },
    response: {
      status: 200,
      jsonBody: {
        page: 1,
        pageSize: records.length,
        totalRecords: records.length,
        records,
      },
    },
  };
}

/** Answers every unstubbed arr request with an empty 200, lowest priority. */
export function arrCatchAllMapping(): Mapping {
  return {
    request: { method: 'ANY', urlPathPattern: '/api/v[0-9]+/.*' },
    response: { status: 200, jsonBody: {} },
    priority: 100,
  };
}

export interface DeleteCall {
  id: number;
  removeFromClient: boolean;
  blocklist: boolean;
}

/** Reads the queue DELETE calls an arr stub recorded, decoded from the request's query string. */
export async function readDeletes(arr: WireMockClient): Promise<DeleteCall[]> {
  const reqs = await arr.findRequests({ method: 'DELETE', urlPattern: '/api/v3/queue/.*' });
  return reqs.map((r) => {
    const parsed = new URL(`http://stub${r.url}`);
    return {
      id: Number(parsed.pathname.split('/').pop()),
      removeFromClient: parsed.searchParams.get('removeFromClient') === 'true',
      blocklist: parsed.searchParams.get('blocklist') === 'true',
    };
  });
}

export function arrCommandTriggerStub(commandId = 1, delayMs = 0): Mapping {
  return {
    request: { method: 'POST', urlPath: '/api/v3/command' },
    response: {
      status: 201,
      jsonBody: { id: commandId, name: 'AutomaticSearch', status: 'queued' },
      ...(delayMs > 0 ? { fixedDelayMilliseconds: delayMs } : {}),
    },
  };
}

/** Refuses a ManualImport the way an arr does when it will not accept the payload. */
export function arrManualImportRefusedStub(status = 400): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/api/v3/command',
      bodyPatterns: [{ matchesJsonPath: "$[?(@.Name == 'ManualImport')]" }],
    },
    response: { status, jsonBody: { message: 'Invalid request' } },
    priority: 1,
  };
}

export function arrCommandCompletedStub(commandId: number, status = 'completed'): Mapping {
  return {
    request: { method: 'GET', urlPath: `/api/v3/command/${commandId}` },
    response: { status: 200, jsonBody: { id: commandId, status } },
  };
}

/** Serves the command list that SeekerCommandMonitor polls. An absent command is a forgotten command. */
export function arrCommandListStub(commands: Array<{ id: number; status: string }>): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/command' },
    response: { status: 200, jsonBody: commands },
  };
}

export function arrCommandNotFoundStub(commandId: number): Mapping {
  return {
    request: { method: 'GET', urlPath: `/api/v3/command/${commandId}` },
    response: { status: 404, jsonBody: { message: 'Not Found' } },
  };
}

export interface SearchableMovie {
  id: number;
  title: string;
  monitored?: boolean;
  hasFile?: boolean;
  status?: string;
  qualityProfileId?: number;
  tags?: number[];
  digitalRelease?: string;
}

/** Serves the Radarr library. Defaults make each movie a proactive search candidate. */
export function arrMoviesStub(movies: SearchableMovie[]): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/movie' },
    response: {
      status: 200,
      jsonBody: movies.map((movie) => ({
        monitored: true,
        hasFile: false,
        status: 'released',
        qualityProfileId: 1,
        tags: [],
        digitalRelease: '2020-01-01T00:00:00Z',
        ...movie,
      })),
    },
  };
}

/** Serves one page of a Radarr wanted list. */
export function arrWantedStub(kind: 'missing' | 'cutoff', records: Array<{ id: number }>): Mapping {
  return {
    request: { method: 'GET', urlPath: `/api/v3/wanted/${kind}` },
    response: {
      status: 200,
      jsonBody: { page: 1, pageSize: records.length, totalRecords: records.length, records },
    },
  };
}

export function arrQualityProfilesStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/qualityprofile' },
    response: { status: 200, jsonBody: [{ id: 1, name: 'Any', cutoff: 1, items: [] }] },
  };
}

export function arrTagsStub(tags: Array<{ id: number; label: string }> = []): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/tag' },
    response: { status: 200, jsonBody: tags },
  };
}

export function arrCustomFormatsStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v3/customformat' },
    response: { status: 200, jsonBody: [] },
  };
}

/** Serves the files an arr found for a download, with the reasons it refuses to import them. */
export function arrManualImportStub(downloadId: string, candidates: Array<Record<string, unknown>>): Mapping {
  return {
    request: {
      method: 'GET',
      urlPath: '/api/v3/manualimport',
      queryParameters: { downloadId: { equalTo: downloadId } },
    },
    response: { status: 200, jsonBody: candidates },
  };
}

/**
 * Serves the count of imports the arr recorded for a download, which is how a force import is confirmed.
 *
 * Zero is an arr that imported nothing.
 */
export function arrHistoryStub(totalRecords = 0, downloadId?: string): Mapping {
  return {
    request: {
      method: 'GET',
      urlPath: '/api/v3/history',
      ...(downloadId ? { queryParameters: { downloadId: { equalTo: downloadId } } } : {}),
    },
    response: {
      status: 200,
      jsonBody: { page: 1, pageSize: 1, totalRecords, records: [] },
    },
  };
}

export async function applyArrDefaults(arr: WireMockClient): Promise<void> {
  await arr.stubMany([
    arrHealthStub(),
    arrEmptyQueueStub(),
    arrTagsStub(),
    arrCustomFormatsStub(),
    arrHistoryStub(),
  ]);
}
