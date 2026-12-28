import { TorrentClientDriver, pollUntilOk } from './types';

/**
 * Transmission driver (transmission-rpc protocol).
 *
 * Transmission requires a CSRF-style session id obtained by issuing any RPC
 * call and reading the `X-Transmission-Session-Id` header from the 409
 * response, then replaying with that header. The id is refreshed transparently
 * on each request.
 *
 * Compose wires linuxserver/transmission with USER=transmission /
 * PASS=transmission, which gates the RPC endpoint behind basic auth.
 */
export class TransmissionDriver implements TorrentClientDriver {
  readonly typeName = 'Transmission' as const;
  readonly cleanuparrHost: string;
  readonly username: string;
  readonly password: string;
  private readonly directRpc: string;
  private sessionId = '';

  constructor(host = 'http://localhost:9091/transmission', username = 'transmission', password = 'transmission') {
    this.cleanuparrHost = host;
    this.username = username;
    this.password = password;
    this.directRpc = `${host.replace(/\/$/, '')}/rpc`;
  }

  async ready(): Promise<void> {
    await pollUntilOk(
      async () => {
        try {
          await this.call('session-get', {});
          return true;
        } catch {
          return false;
        }
      },
      { label: 'Transmission RPC' },
    );
  }

  private authHeader(): string {
    return 'Basic ' + Buffer.from(`${this.username}:${this.password}`).toString('base64');
  }

  private async call(method: string, args: Record<string, unknown>): Promise<any> {
    const send = async () => {
      return fetch(this.directRpc, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Authorization': this.authHeader(),
          'X-Transmission-Session-Id': this.sessionId,
        },
        body: JSON.stringify({ method, arguments: args }),
      });
    };
    let res = await send();
    if (res.status === 409) {
      this.sessionId = res.headers.get('x-transmission-session-id') ?? '';
      res = await send();
    }
    if (!res.ok) {
      throw new Error(`Transmission ${method} failed: ${res.status} ${await res.text()}`);
    }
    const body = await res.json();
    if (body.result !== 'success') {
      throw new Error(`Transmission ${method} non-success: ${body.result}`);
    }
    return body.arguments;
  }

  async addTorrent({ metainfo, savePath, infoHash }: { metainfo: Buffer; savePath: string; name: string; infoHash: string }): Promise<void> {
    await this.call('torrent-add', {
      metainfo: metainfo.toString('base64'),
      'download-dir': savePath,
      paused: true,
    });
    // The torrent is added in a paused, unverified state. Transmission will
    // try to verify on resume; it is never resumed, so it stays in stopped/
    // queued state with savePath populated, which is enough for the cleaner
    // to pick it up via GetAllTorrentsLite.
    void infoHash;
  }

  /**
   * Add a started torrent whose complete data is already on disk under `savePath`.
   * Transmission's "category" (as Cleanuparr sees it) is the last segment of the
   * download dir, so `savePath` should end with the desired source category.
   */
  async addSeedingTorrent({ metainfo, savePath }: { metainfo: Buffer; savePath: string; category: string; infoHash: string }): Promise<void> {
    await this.call('torrent-add', {
      metainfo: metainfo.toString('base64'),
      'download-dir': savePath,
      paused: false,
    });
  }

  /** Adds a magnet unpaused, so Transmission keeps fetching its metadata. */
  async addMagnet({ magnetUri, savePath }: { magnetUri: string; savePath: string }): Promise<void> {
    await this.call('torrent-add', {
      filename: magnetUri,
      'download-dir': savePath,
      paused: false,
    });
  }

  /** Returns the torrent's labels (Transmission's tag equivalent). */
  async getTorrentLabels(infoHash: string): Promise<string[]> {
    const args = await this.call('torrent-get', { ids: [infoHash], fields: ['hashString', 'labels'] });
    const t = (args.torrents ?? [])[0];
    return (t?.labels ?? []) as string[];
  }

  /** Returns the torrent's current download directory (changes when category mode relocates it). */
  async getTorrentDownloadDir(infoHash: string): Promise<string | undefined> {
    const args = await this.call('torrent-get', { ids: [infoHash], fields: ['hashString', 'downloadDir'] });
    const t = (args.torrents ?? [])[0];
    return t?.downloadDir as string | undefined;
  }

  /**
   * Transmission's local-error state.
   * `error` is 0 none, 1 tracker warning, 2 tracker error, 3 local error.
   */
  async getError(infoHash: string): Promise<{ error: number; errorString: string }> {
    const args = await this.call('torrent-get', { ids: [infoHash], fields: ['hashString', 'error', 'errorString'] });
    const t = (args.torrents ?? [])[0];
    return { error: Number(t?.error ?? 0), errorString: String(t?.errorString ?? '') };
  }

  /**
   * Re-checks the torrent's data against its pieces.
   * With the data gone this sets `error` to 3, which is how a spec reaches the errored state.
   */
  async verifyTorrent(infoHash: string): Promise<void> {
    await this.call('torrent-verify', { ids: [infoHash] });
  }

  /** Transmission reports status 0 (TR_STATUS_STOPPED) for a stopped torrent. */
  async isStopped(infoHash: string): Promise<boolean> {
    const args = await this.call('torrent-get', { ids: [infoHash], fields: ['hashString', 'status'] });
    const t = (args.torrents ?? [])[0];
    return t?.status === 0;
  }

  async deleteTorrent(infoHash: string): Promise<void> {
    await this.call('torrent-remove', {
      ids: [infoHash],
      'delete-local-data': false,
    });
  }

  async clearAllTorrents(deleteData = false): Promise<void> {
    const all = await this.listTorrents();
    if (all.length === 0) return;
    await this.call('torrent-remove', {
      ids: all.map((t) => t.hash),
      'delete-local-data': deleteData,
    });
  }

  async listTorrents(): Promise<Array<{ hash: string; name: string }>> {
    const args = await this.call('torrent-get', { fields: ['hashString', 'name'] });
    return (args.torrents ?? []).map((t: { hashString: string; name: string }) => ({ hash: t.hashString, name: t.name }));
  }

  /** Maps fileStats.wanted to 0/1 like the other drivers. */
  async getFilePriorities(infoHash: string): Promise<number[]> {
    const args = await this.call('torrent-get', { ids: [infoHash], fields: ['hashString', 'fileStats'] });
    const t = (args.torrents ?? [])[0];
    const stats: Array<{ wanted: boolean }> = t?.fileStats ?? [];
    return stats.map((f) => (f.wanted ? 1 : 0));
  }

  async setFilesUnwanted(infoHash: string, fileIndexes: number[]): Promise<void> {
    await this.call('torrent-set', { ids: [infoHash], 'files-unwanted': fileIndexes });
  }

  async getTorrentInfo(infoHash: string): Promise<{
    status?: number;
    eta?: number;
    rateDownload?: number;
    uploadRatio?: number;
  }> {
    const args = await this.call('torrent-get', {
      ids: [infoHash],
      fields: ['status', 'eta', 'rateDownload', 'uploadRatio'],
    });
    const t = (args.torrents ?? [])[0] ?? {};
    return {
      status: t.status,
      eta: t.eta,
      rateDownload: t.rateDownload,
      uploadRatio: t.uploadRatio,
    };
  }
}
