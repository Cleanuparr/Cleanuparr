import type { Mapping } from './wiremock-client';

/**
 * Convenience stub bundles for qBittorrent / Transmission / Deluge / uTorrent / rTorrent / SABnzbd / aMule.
 * The stubs simulate authentication handshakes and torrent listings.
 */

export function qbitVersionStub(version = '5.0.0'): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v2/app/version' },
    response: { status: 200, body: version, headers: { 'Content-Type': 'text/plain' } },
  };
}

export function qbitLoginOkStub(sid = 'test-sid'): Mapping {
  return {
    request: { method: 'POST', urlPath: '/api/v2/auth/login' },
    response: {
      status: 200,
      body: 'Ok.',
      headers: { 'Content-Type': 'text/plain', 'Set-Cookie': `SID=${sid}; Path=/` },
    },
  };
}

export function qbitTorrentsStub(torrents: Array<Record<string, unknown>> = []): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
    response: { status: 200, jsonBody: torrents },
  };
}

/**
 * The health check probes this endpoint for an API-key client, since logging in with an
 * API key returns 403. Real qBittorrent 5.2 answers plain text "0"/"1".
 */
export function qbitSpeedLimitsModeStub(apiKey: string): Mapping {
  return {
    request: {
      method: 'GET',
      urlPath: '/api/v2/transfer/speedLimitsMode',
      headers: { Authorization: { equalTo: `Bearer ${apiKey}` } },
    },
    response: { status: 200, body: '0', headers: { 'Content-Type': 'text/plain' } },
    priority: 1,
  };
}

/** Real qBittorrent rejects a Bearer token that doesn't match the configured API key with 403. */
export function qbitRejectedApiKeyStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v2/transfer/speedLimitsMode' },
    response: { status: 403, body: 'Forbidden' },
  };
}

export function delugeLoginStub(sessionCookie = 'test-deluge'): Mapping {
  return {
    request: {
      method: 'POST',
      urlPath: '/json',
      bodyPatterns: [{ matchesJsonPath: '$.method' }],
    },
    response: {
      status: 200,
      jsonBody: { id: 1, result: true, error: null },
      headers: { 'Set-Cookie': `_session_id=${sessionCookie}; Path=/` },
    },
  };
}

/**
 * µTorrent flow:
 *  1. GET /gui/token.html → HTML body containing `<div id="token">…</div>` plus
 *     a `Set-Cookie: GUID=…` header.
 *  2. GET /gui/?list=1&token=… → JSON `{"torrents":[]}` to satisfy
 *     {@link UTorrentResponseParser.ParseTorrentList}.
 */
export function utorrentStubs(token = 'utorrent-token', guid = 'test-guid'): Mapping[] {
  return [
    {
      request: { method: 'GET', urlPath: '/gui/token.html' },
      response: {
        status: 200,
        body: `<html><div id='token' style='display:none;'>${token}</div></html>`,
        headers: {
          'Content-Type': 'text/html',
          'Set-Cookie': `GUID=${guid}; Path=/`,
        },
      },
    },
    {
      request: { method: 'GET', urlPath: '/gui/' },
      response: {
        status: 200,
        jsonBody: { torrents: [], torrentc: '0', label: [] },
        headers: { 'Content-Type': 'application/json' },
      },
    },
  ];
}

export interface SabQueueSlotStub {
  nzo_id: string;
  filename?: string;
  status?: string;
  cat?: string;
}

export function sabQueueStub(slots: SabQueueSlotStub[] = [], kbpersec = '0.00', paused = false): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'queue' } } },
    response: {
      status: 200,
      jsonBody: {
        queue: {
          paused,
          kbpersec,
          slots: slots.map((s) => ({ filename: s.nzo_id, status: 'Downloading', cat: '*', ...s })),
        },
      },
    },
  };
}

export function sabQueueWithoutSlotsStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'queue' } } },
    response: {
      status: 200,
      jsonBody: { queue: { paused: false, kbpersec: '0.00' } },
    },
  };
}

export function sabHistoryWithoutSlotsStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'history' } } },
    response: {
      status: 200,
      jsonBody: { history: {} },
    },
  };
}

export interface SabHistorySlotStub {
  nzo_id: string;
  name?: string;
  status?: string;
  storage?: string;
  fail_message?: string;
  category?: string;
}

export function sabHistoryStub(slots: SabHistorySlotStub[] = []): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'history' } } },
    response: {
      status: 200,
      jsonBody: {
        history: {
          slots: slots.map((s) => ({ name: s.nzo_id, status: 'Completed', storage: '', fail_message: '', ...s })),
        },
      },
    },
  };
}

export function sabUnreachableStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api' },
    response: { status: 500 },
  };
}

/** A 200 response with no `queue`/`history` key at all: version drift or a proxy rewrite. */
export function sabEmptyBodyStub(mode: 'queue' | 'history'): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: mode } } },
    response: { status: 200, jsonBody: {} },
  };
}

export function sabGetConfigStub(downloadDir: string): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'get_config' } } },
    response: { status: 200, jsonBody: { config: { misc: { download_dir: downloadDir } } } },
  };
}

export function sabGetConfigErrorStub(): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'get_config' } } },
    response: { status: 500 },
  };
}

/** Real SABnzbd rejects `mode=queue` (and any other authenticated mode) for a wrong apikey with HTTP 403 plain text. */
export function sabRejectedApiKeyStub(apiKey: string): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'queue' }, apikey: { equalTo: apiKey } } },
    response: { status: 403, body: 'API Key Incorrect' },
    priority: 1,
  };
}

/** A proxy error page that echoes the request URL, including the api key. */
export function sabErrorPageEchoingApiKeyStub(echoedApiKey: string): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api', queryParameters: { mode: { equalTo: 'queue' } } },
    response: {
      status: 403,
      body: `Request failed: /api?mode=queue&output=json&apikey=${echoedApiKey}`,
      headers: { 'Content-Type': 'text/plain' },
    },
    priority: 1,
  };
}

/**
 * Transmission CSRF handshake: 409 with a session id, then success on a retry carrying it.
 */
export function transmissionSessionGetStubs(sessionId = 'transmission-session'): Mapping[] {
  return [
    {
      request: {
        method: 'POST',
        urlPath: '/transmission/rpc',
        headers: { 'X-Transmission-Session-Id': { equalTo: sessionId } },
      },
      response: {
        status: 200,
        jsonBody: { result: 'success', arguments: {} },
      },
      priority: 1,
    },
    {
      request: { method: 'POST', urlPath: '/transmission/rpc' },
      response: {
        status: 409,
        headers: { 'X-Transmission-Session-Id': sessionId },
      },
    },
  ];
}

export function rtorrentXmlRpcStub(): Mapping {
  return {
    request: { method: 'POST', urlPath: '/RPC2' },
    response: {
      status: 200,
      body: '<?xml version="1.0"?><methodResponse><params><param><value><string>0.9.8</string></value></param></params></methodResponse>',
      headers: { 'Content-Type': 'text/xml' },
    },
  };
}


export function amuleHealthStub(ecConnected = true, snapshotReady = true): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v1/health' },
    response: { status: 200, jsonBody: { status: 'ok', ec_connected: ecConnected, snapshot_ready: snapshotReady } },
  };
}

/** amuleapi answers while amuled is unreachable, so only the health call tells the two apart. */
export function amuleNotConnectedStub(): Mapping {
  return amuleHealthStub(false, true);
}

export function amuleVersionStub(version = '3.2.0'): Mapping {
  return {
    request: { method: 'GET', urlPath: '/api/v1/version' },
    response: { status: 200, jsonBody: { amuleapi_version: version } },
  };
}

export function amuleLoginOkStub(token = 'amule-test-token'): Mapping {
  return {
    request: { method: 'POST', urlPath: '/api/v1/auth/login' },
    response: {
      status: 200,
      jsonBody: { token, role: 'admin', expires_at: Math.floor(Date.now() / 1000) + 86_400, session_id: 'e2e' },
    },
  };
}

export function amuleLoginRejectedStub(): Mapping {
  return {
    request: { method: 'POST', urlPath: '/api/v1/auth/login' },
    response: {
      status: 401,
      jsonBody: { error: { code: 'invalid_credentials', message: 'password does not match any configured role' } },
    },
  };
}
