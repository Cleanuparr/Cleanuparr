import { TorrentClientDriver, pollUntilOk } from './types';

/**
 * Driver for the qBittorrent WebUI v2 API.
 *
 * Requests come from 127.0.0.1 under `network_mode: host`, so login is skipped.
 * Setting `username` and `password` makes the driver log in anyway.
 */
/**
 * qBittorrent 5.x names the stopped states `stopped*`.
 * 4.x and earlier name them `paused*`.
 */
const STOPPED_STATES = new Set(['stoppedUP', 'stoppedDL', 'pausedUP', 'pausedDL']);

export class QBittorrentDriver implements TorrentClientDriver {
  readonly typeName = 'qBittorrent' as const;
  readonly cleanuparrHost: string;
  readonly username?: string;
  readonly password?: string;
  private readonly directHost: string;
  private cookie: string | null = null;

  constructor(host = 'http://localhost:8090', username = 'admin', password = 'adminadmin') {
    this.cleanuparrHost = host;
    this.directHost = host;
    this.username = username;
    this.password = password;
  }

  async ready(): Promise<void> {
    await pollUntilOk(
      async () => {
        const res = await fetch(`${this.directHost}/api/v2/app/version`, {
          headers: this.cookie ? { Cookie: this.cookie } : undefined,
        });
        return res.ok || res.status === 403;
      },
      { label: 'qBittorrent WebUI' },
    );
    if (this.username && this.password) {
      await this.login();
    }
  }

  private async login(): Promise<void> {
    const body = new URLSearchParams({ username: this.username!, password: this.password! });
    const res = await fetch(`${this.directHost}/api/v2/auth/login`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: body.toString(),
    });
    // Version 4.x answers 200 with "Ok." or "Fails.", so res.ok proves nothing.
    // Version 5.2 answers 204 with an empty body.
    const responseBody = (await res.text()).trim();
    if (!res.ok || (responseBody !== '' && responseBody !== 'Ok.')) {
      throw new Error(`qBittorrent login failed: ${res.status} ${responseBody}`);
    }
    const cookie = res.headers.get('set-cookie');
    if (cookie) {
      // Strip flags — Node's fetch returns the full header
      this.cookie = cookie.split(';')[0];
    }
  }

  async addTorrent({ metainfo, savePath }: { metainfo: Buffer; savePath: string; name: string; infoHash: string }): Promise<void> {
    await this.postAdd(this.torrentForm(metainfo), { savePath, started: false, skipChecking: true }, 'add');
  }

  /** Adds a categorised torrent that seeds at once, with the hash check skipped. */
  async addSeedingTorrent({ metainfo, savePath, category }: { metainfo: Buffer; savePath: string; category: string; infoHash: string }): Promise<void> {
    await this.postAdd(this.torrentForm(metainfo), { savePath, category, started: true, skipChecking: true }, 'add (seeding)');
  }

  /**
   * Add a started torrent whose data is absent, so it stalls with everything left.
   * An *arr reports it as an active download.
   *
   * The hash check is deliberately not skipped.
   * Skipping it marks the torrent complete, and then nothing is left to download.
   */
  async addStalledTorrent({ metainfo, savePath, category }: { metainfo: Buffer; savePath: string; category: string }): Promise<void> {
    await this.postAdd(this.torrentForm(metainfo), { savePath, category, started: true, skipChecking: false }, 'add (stalled)');
  }

  /** Adds a magnet unstopped, so qBittorrent keeps fetching its metadata. */
  async addMagnet({ magnetUri, savePath, category }: { magnetUri: string; savePath: string; category: string }): Promise<void> {
    const form = new FormData();
    form.append('urls', magnetUri);
    await this.postAdd(form, { savePath, category, started: true, skipChecking: false }, 'add (magnet)');
  }

  private torrentForm(metainfo: Buffer): FormData {
    const form = new FormData();
    form.append('torrents', new Blob([new Uint8Array(metainfo)]), 'torrent.torrent');
    return form;
  }

  private async postAdd(
    form: FormData,
    { savePath, category, started, skipChecking }: { savePath: string; category?: string; started: boolean; skipChecking: boolean },
    label: string,
  ): Promise<void> {
    form.append('savepath', savePath);
    form.append('stopped', String(!started));
    form.append('paused', String(!started));
    form.append('skip_checking', String(skipChecking));
    form.append('autoTMM', 'false');
    if (category) {
      form.append('category', category);
    }
    const res = await fetch(`${this.directHost}/api/v2/torrents/add`, {
      method: 'POST',
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
      body: form,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent ${label} failed: ${res.status} ${await res.text()}`);
    }
  }

  /** The torrent's raw qBittorrent state string, or undefined when it is gone. */
  async getState(infoHash: string): Promise<string | undefined> {
    const res = await fetch(`${this.directHost}/api/v2/torrents/info?hashes=${infoHash.toLowerCase()}`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent info failed: ${res.status} ${await res.text()}`);
    }
    const torrents = (await res.json()) as Array<{ state?: string }>;
    return torrents[0]?.state;
  }

  /**
   * Change a torrent's display name without touching files on disk.
   */
  async renameTorrent(infoHash: string, name: string): Promise<void> {
    const body = new URLSearchParams({ hash: infoHash.toLowerCase(), name });
    const res = await fetch(`${this.directHost}/api/v2/torrents/rename`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent rename failed: ${res.status} ${await res.text()}`);
    }
  }

  /** Forces a tracker announce using the logged-in session cookie. */
  async reannounce(infoHash: string): Promise<void> {
    const body = new URLSearchParams({ hashes: infoHash.toLowerCase() });
    const res = await fetch(`${this.directHost}/api/v2/torrents/reannounce`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent reannounce failed: ${res.status} ${await res.text()}`);
    }
  }

  /** Returns the torrent's category, or undefined if not found. */
  async getTorrentCategory(infoHash: string): Promise<string | undefined> {
    const t = await this.getTorrent(infoHash);
    return t?.category;
  }

  /** Returns the torrent's tags (comma-separated in qBit). */
  async getTorrentTags(infoHash: string): Promise<string[]> {
    const t = await this.getTorrent(infoHash);
    return (t?.tags ?? '').split(',').map((s) => s.trim()).filter((s) => s.length > 0);
  }

  async addTag(infoHash: string, tag: string): Promise<void> {
    const body = new URLSearchParams({ hashes: infoHash.toLowerCase(), tags: tag });
    const res = await fetch(`${this.directHost}/api/v2/torrents/addTags`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent addTags failed: ${res.status} ${await res.text()}`);
    }
  }

  private async getTorrent(infoHash: string): Promise<{ category?: string; tags?: string; state?: string } | undefined> {
    const res = await fetch(`${this.directHost}/api/v2/torrents/info?hashes=${infoHash.toLowerCase()}`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent info failed: ${res.status}`);
    }
    const items: Array<{ hash: string; category?: string; tags?: string; state?: string }> = await res.json();
    return items.find((t) => t.hash.toLowerCase() === infoHash.toLowerCase());
  }

  /** Bypasses the active-torrent queue limits so the torrent announces right away. */
  async forceStart(infoHash: string): Promise<void> {
    const body = new URLSearchParams({ hashes: infoHash.toLowerCase(), value: 'true' });
    const res = await fetch(`${this.directHost}/api/v2/torrents/setForceStart`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent force start failed: ${res.status}`);
    }
  }

  /** Tracker statuses as qBittorrent reports them: 2 is Working, 4 is Not working. */
  async getTrackerStatuses(infoHash: string): Promise<Array<{ url: string; status: number }>> {
    const res = await fetch(`${this.directHost}/api/v2/torrents/trackers?hash=${infoHash.toLowerCase()}`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent trackers failed: ${res.status}`);
    }
    return (await res.json()) as Array<{ url: string; status: number }>;
  }

  /** The swarm seed count (`num_complete`, which the app reads as TotalSeeds). */
  async getSwarmSeeds(infoHash: string): Promise<number | undefined> {
    const res = await fetch(`${this.directHost}/api/v2/torrents/info?hashes=${infoHash.toLowerCase()}`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent info failed: ${res.status}`);
    }
    const items = (await res.json()) as Array<{ num_complete?: number }>;
    return items[0]?.num_complete;
  }

  async isStopped(infoHash: string): Promise<boolean> {
    const t = await this.getTorrent(infoHash);
    return STOPPED_STATES.has(t?.state ?? '');
  }

  async deleteTorrent(infoHash: string): Promise<void> {
    const body = new URLSearchParams({ hashes: infoHash, deleteFiles: 'false' });
    const res = await fetch(`${this.directHost}/api/v2/torrents/delete`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent delete failed: ${res.status} ${await res.text()}`);
    }
  }

  async clearAllTorrents(): Promise<void> {
    const all = await this.listTorrents();
    if (all.length === 0) return;
    const body = new URLSearchParams({
      hashes: all.map((t) => t.hash).join('|'),
      deleteFiles: 'false',
    });
    const res = await fetch(`${this.directHost}/api/v2/torrents/delete`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent clear failed: ${res.status}`);
    }
  }

  async listTorrents(): Promise<Array<{ hash: string; name: string }>> {
    const res = await fetch(`${this.directHost}/api/v2/torrents/info`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent list failed: ${res.status}`);
    }
    const items: Array<{ hash: string; name: string }> = await res.json();
    return items.map((t) => ({ hash: t.hash, name: t.name }));
  }

  async getFilePriorities(infoHash: string): Promise<number[]> {
    const res = await fetch(`${this.directHost}/api/v2/torrents/files?hash=${infoHash.toLowerCase()}`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent files failed: ${res.status}`);
    }
    const items: Array<{ priority: number }> = await res.json();
    return items.map((f) => f.priority);
  }

  async setFilePriority(infoHash: string, fileIndex: number, priority: number): Promise<void> {
    const body = new URLSearchParams({
      hash: infoHash.toLowerCase(),
      id: String(fileIndex),
      priority: String(priority),
    });
    const res = await fetch(`${this.directHost}/api/v2/torrents/filePrio`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent filePrio failed: ${res.status} ${await res.text()}`);
    }
  }

  async getExcludedFileNames(): Promise<string> {
    const res = await fetch(`${this.directHost}/api/v2/app/preferences`, {
      headers: this.cookie ? { Cookie: this.cookie } : undefined,
    });
    if (!res.ok) {
      throw new Error(`qBittorrent preferences failed: ${res.status}`);
    }
    const prefs = (await res.json()) as { excluded_file_names?: string };
    return prefs.excluded_file_names ?? '';
  }

  async setExcludedFileNames(value: string): Promise<void> {
    await this.setPreferences({ excluded_file_names: value });
  }

  /** With the bypass on, a login from localhost succeeds whatever the password. */
  async setLocalAuthBypass(enabled: boolean): Promise<void> {
    await this.setPreferences({ bypass_local_auth: enabled, bypass_auth_subnet_whitelist_enabled: enabled });
  }

  private async setPreferences(prefs: Record<string, unknown>): Promise<void> {
    const body = new URLSearchParams({ json: JSON.stringify(prefs) });
    const res = await fetch(`${this.directHost}/api/v2/app/setPreferences`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        ...(this.cookie ? { Cookie: this.cookie } : {}),
      },
      body: body.toString(),
    });
    if (!res.ok) {
      throw new Error(`qBittorrent setPreferences failed: ${res.status}`);
    }
  }
}
