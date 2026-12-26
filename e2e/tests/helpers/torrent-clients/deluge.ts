import { TorrentClientDriver, pollUntilOk } from './types';

/**
 * Deluge driver (Web UI JSON-RPC at /json).
 *
 * Auth flow:
 *   - POST { method: 'auth.login', params: [password] } — sets session cookie
 *   - POST { method: 'web.connected' } — true once Web UI is connected to a daemon
 *   - POST { method: 'web.connect', params: [host_id] } — pick the first
 *     daemon if Web UI isn't connected yet
 *
 * Default linuxserver/deluge web password is `deluge`.
 */
export class DelugeDriver implements TorrentClientDriver {
  readonly typeName = 'Deluge' as const;
  readonly cleanuparrHost: string;
  readonly username = '';
  readonly password: string;
  private readonly directJson: string;
  private cookie: string | null = null;
  private requestId = 1;

  constructor(host = 'http://localhost:8112', password = 'deluge') {
    this.cleanuparrHost = host;
    this.password = password;
    this.directJson = `${host.replace(/\/$/, '')}/json`;
  }

  async ready(): Promise<void> {
    await pollUntilOk(
      async () => {
        const res = await fetch(this.directJson, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ method: 'auth.login', params: [this.password], id: this.requestId++ }),
        });
        if (!res.ok) return false;
        const setCookie = res.headers.get('set-cookie');
        if (setCookie) this.cookie = setCookie.split(';')[0];
        const body = await res.json();
        return body.result === true;
      },
      { label: 'Deluge Web UI' },
    );

    // Ensure Web UI is bound to the local daemon. On a fresh install the
    // Web UI starts unconnected and `core.*` calls fail until we connect.
    const connected = await this.call<boolean>('web.connected', []);
    if (!connected) {
      const hosts = await this.call<Array<Array<string>>>('web.get_hosts', []);
      const firstHost = hosts?.[0]?.[0];
      if (!firstHost) {
        throw new Error('Deluge Web UI has no daemon to connect to (web.get_hosts returned empty)');
      }
      await this.call('web.connect', [firstHost]);
      const connectedAfter = await this.call<boolean>('web.connected', []);
      if (!connectedAfter) {
        throw new Error('Deluge Web UI is not connected to a daemon after web.connect');
      }
    }
  }

  /**
   * Disconnects the Web UI from the daemon.
   *
   * A new Web UI starts in this state. The Web UI goes to this state again when
   * the daemon restarts. Each `core.*` call fails until a client connects the
   * Web UI to the daemon with `web.get_hosts` and `web.connect`. Use `ready()`
   * to connect the Web UI again.
   */
  async disconnectWebUi(): Promise<void> {
    await this.call('web.disconnect', []);
  }

  async isWebUiConnected(): Promise<boolean> {
    return this.call<boolean>('web.connected', []);
  }

  private async call<T>(method: string, params: unknown[]): Promise<T> {
    const res = await fetch(this.directJson, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: JSON.stringify({ method, params, id: this.requestId++ }),
    });
    if (!res.ok) {
      throw new Error(`Deluge ${method} failed: ${res.status} ${await res.text()}`);
    }
    const body = await res.json();
    if (body.error) {
      throw new Error(`Deluge ${method} error: ${JSON.stringify(body.error)}`);
    }
    return body.result as T;
  }

  async addTorrent({ metainfo, savePath, name }: { metainfo: Buffer; savePath: string; name: string; infoHash: string }): Promise<void> {
    const filename = `${name}.torrent`;
    const b64 = metainfo.toString('base64');
    await this.call('core.add_torrent_file', [
      filename,
      b64,
      {
        download_location: savePath,
        add_paused: true,
        seed_mode: true, // skip hash check — treat as already complete
      },
    ]);
  }

  /**
   * Add a started, complete (seed_mode) torrent and assign it a label.
   * Enables the Label plugin and creates the label if needed.
   */
  async addSeedingTorrent({
    metainfo,
    savePath,
    category,
    name,
    seedMode = true,
  }: {
    metainfo: Buffer;
    savePath: string;
    category: string;
    name: string;
    infoHash: string;
    seedMode?: boolean;
  }): Promise<void> {
    await this.ensureLabel(category);
    const hash = await this.call<string>('core.add_torrent_file', [
      `${name}.torrent`,
      metainfo.toString('base64'),
      {
        download_location: savePath,
        add_paused: false,
        seed_mode: seedMode,
      },
    ]);
    await this.call('label.set_torrent', [hash, category]);
  }

  private async ensureLabel(label: string): Promise<void> {
    await this.call('core.enable_plugin', ['Label']);
    try {
      await this.call('label.add', [label]);
    } catch {
      // label already exists — ignore
    }
  }

  /** Gives one status field of the torrent, or undefined. */
  private async getTorrentField(infoHash: string, field: string): Promise<string | undefined> {
    const result = await this.call<Record<string, Record<string, string | undefined>>>(
      'core.get_torrents_status',
      [{ id: [infoHash] }, [field]],
    );
    return result?.[infoHash]?.[field] || undefined;
  }

  /** Gives the state of the torrent, for example "Seeding". */
  getTorrentState(infoHash: string): Promise<string | undefined> {
    return this.getTorrentField(infoHash, 'state');
  }

  /** Returns the torrent's Label-plugin label, or undefined. */
  getTorrentLabel(infoHash: string): Promise<string | undefined> {
    return this.getTorrentField(infoHash, 'label');
  }

  async isStopped(infoHash: string): Promise<boolean> {
    return (await this.getTorrentState(infoHash)) === 'Paused';
  }

  async deleteTorrent(infoHash: string): Promise<void> {
    // remove_torrent signature: (torrent_id, remove_data: bool)
    await this.call('core.remove_torrent', [infoHash, false]);
  }

  async clearAllTorrents(): Promise<void> {
    const all = await this.listTorrents();
    for (const t of all) {
      await this.call('core.remove_torrent', [t.hash, false]);
    }
  }

  async listTorrents(): Promise<Array<{ hash: string; name: string }>> {
    const result = await this.call<Record<string, { name: string }>>('core.get_torrents_status', [{}, ['name']]);
    return Object.entries(result ?? {}).map(([hash, info]) => ({ hash, name: info.name }));
  }

  async getFilePriorities(infoHash: string): Promise<number[]> {
    const result = await this.call<Record<string, { file_priorities: number[] }>>(
      'core.get_torrents_status',
      [{ id: [infoHash] }, ['file_priorities']],
    );
    return result?.[infoHash]?.file_priorities ?? [];
  }

  /** Adds a magnet unstopped, so Deluge keeps fetching its metadata. */
  async addMagnet({ magnetUri, savePath }: { magnetUri: string; savePath: string }): Promise<void> {
    await this.call('core.add_torrent_magnet', [magnetUri, { download_location: savePath, add_paused: false }]);
  }

  async setFilePriorities(infoHash: string, priorities: number[]): Promise<void> {
    await this.call('core.set_torrent_options', [[infoHash], { file_priorities: priorities }]);
  }

  async getTorrentFileTreePriorities(infoHash: string): Promise<number[]> {
    type TreeNode = { type?: string; priority?: number; contents?: Record<string, TreeNode> };
    const root = await this.call<TreeNode | null>('web.get_torrent_files', [infoHash]);
    const priorities: number[] = [];
    const walk = (nodes: Record<string, TreeNode> | undefined): void => {
      for (const node of Object.values(nodes ?? {})) {
        if (node.type === 'file') {
          priorities.push(Number(node.priority ?? 0));
        } else if (node.type === 'dir') {
          walk(node.contents);
        }
      }
    };
    walk(root?.contents);
    return priorities;
  }
}
