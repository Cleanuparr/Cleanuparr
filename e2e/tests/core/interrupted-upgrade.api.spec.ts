import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { test, expect } from '@playwright/test';
import { appImage } from '../helpers/test-lifecycle';

const CONTAINER_PORT = '11011';
const HEALTH_TIMEOUT_MS = 60_000;
const DATABASES = ['cleanuparr.db', 'events.db', 'users.db'] as const;
const SQLITE_FILE = /^(?:cleanuparr|events|users)\.db(?:-wal|-shm)?$/;

// This migration is empty in all three databases, so it can run twice.
const RERUNNABLE_SUFFIX = '_ConvertDatesToDateTimeOffset';

function docker(...args: string[]): string {
  return execFileSync('docker', args, {
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', 'pipe'],
  }).trim();
}

function tryDocker(...args: string[]): void {
  try {
    docker(...args);
  } catch {
    // cleanup is best effort
  }
}

function startContainer(name: string, volume: string): void {
  docker(
    'run',
    '-d',
    '--name',
    name,
    '-v',
    `${volume}:/config`,
    '-p',
    `127.0.0.1::${CONTAINER_PORT}`,
    '-e',
    `PORT=${CONTAINER_PORT}`,
    '-e',
    'PUID=1000',
    '-e',
    'PGID=1000',
    appImage(),
  );
}

function containerPort(name: string): number {
  const lines = docker('port', name, `${CONTAINER_PORT}/tcp`).split('\n');
  const line = lines.find((entry) => entry.startsWith('127.0.0.1:')) ?? lines[0];
  const port = Number(line.slice(line.lastIndexOf(':') + 1));

  if (!Number.isInteger(port)) {
    throw new Error(`Could not read host port for ${name}: ${lines.join(', ')}`);
  }

  return port;
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function waitForLog(name: string, text: string, timeoutMs: number): Promise<void> {
  const deadline = Date.now() + timeoutMs;

  while (Date.now() < deadline) {
    try {
      if (docker('logs', name).includes(text)) {
        return;
      }
    } catch {
      // container may not have produced output yet
    }

    await delay(100);
  }

  throw new Error(`Container ${name} did not log "${text}" within ${timeoutMs}ms`);
}

async function waitHealthy(name: string, port: number, timeoutMs = HEALTH_TIMEOUT_MS): Promise<void> {
  const deadline = Date.now() + timeoutMs;

  while (Date.now() < deadline) {
    try {
      const response = await fetch(`http://127.0.0.1:${port}/health`);

      if (response.ok) {
        return;
      }
    } catch {
      // still starting
    }

    await delay(200);
  }

  let logs = '';
  try {
    logs = docker('logs', name);
  } catch {
    // container may already be gone
  }

  throw new Error(`Container ${name} was not healthy within ${timeoutMs}ms\n${logs}`);
}

function copyFromContainer(name: string, source: string, destination: string): void {
  try {
    docker('cp', `${name}:${source}`, destination);
  } catch {
    // SQLite journal files only exist while the database keeps them open
  }
}

function copyDatabasesOut(name: string, directory: string): void {
  for (const file of DATABASES) {
    for (const suffix of ['', '-wal', '-shm']) {
      copyFromContainer(name, `/config/${file}${suffix}`, path.join(directory, `${file}${suffix}`));
    }
  }
}

function restoreDatabases(name: string, volume: string, directory: string): void {
  docker(
    'run',
    '--rm',
    '-v',
    `${volume}:/config`,
    '--entrypoint',
    'sh',
    appImage(),
    '-c',
    'rm -f /config/*.db /config/*.db-wal /config/*.db-shm',
  );

  for (const entry of fs.readdirSync(directory)) {
    if (SQLITE_FILE.test(entry)) {
      docker('cp', path.join(directory, entry), `${name}:/config/${entry}`);
    }
  }

  docker(
    'run',
    '--rm',
    '-v',
    `${volume}:/config`,
    '--entrypoint',
    'chown',
    appImage(),
    '-R',
    '1000:1000',
    '/config',
  );
}

function plantInterruptedUpgrade(directory: string): { file: string; id: string }[] {
  const removed: { file: string; id: string }[] = [];

  for (const file of DATABASES) {
    const dbPath = path.join(directory, file);

    if (!fs.existsSync(dbPath)) {
      throw new Error(`Database file was not copied out: ${dbPath}`);
    }

    const db = new DatabaseSync(dbPath);

    try {
      db.exec(`
        CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
          "Timestamp" TEXT NOT NULL
        );
        INSERT OR REPLACE INTO "__EFMigrationsLock" ("Id", "Timestamp")
        VALUES (1, '2026-01-01T00:00:00.0000000+00:00');
      `);

      const history = db
        .prepare("SELECT COUNT(*) AS present FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory'")
        .get() as { present: number };

      if (history.present === 0) {
        continue;
      }

      const rows = db
        .prepare('SELECT migration_id AS id FROM "__EFMigrationsHistory"')
        .all() as { id: string }[];

      for (const row of rows) {
        if (!row.id.endsWith(RERUNNABLE_SUFFIX)) {
          continue;
        }

        const result = db.prepare('DELETE FROM "__EFMigrationsHistory" WHERE migration_id = ?').run(row.id);

        if (Number(result.changes) > 0) {
          removed.push({ file, id: row.id });
        }
      }
    } finally {
      db.close();
    }
  }

  return removed;
}

function readAppliedMigrations(directory: string): { file: string; id: string }[] {
  const applied: { file: string; id: string }[] = [];

  for (const file of DATABASES) {
    const dbPath = path.join(directory, file);

    if (!fs.existsSync(dbPath)) {
      continue;
    }

    const db = new DatabaseSync(dbPath);

    try {
      const history = db
        .prepare("SELECT COUNT(*) AS present FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory'")
        .get() as { present: number };

      if (history.present === 0) {
        continue;
      }

      const rows = db
        .prepare('SELECT migration_id AS id FROM "__EFMigrationsHistory"')
        .all() as { id: string }[];

      for (const row of rows) {
        applied.push({ file, id: row.id });
      }
    } finally {
      db.close();
    }
  }

  return applied;
}

function removeContainer(name: string, volume: string): void {
  tryDocker('rm', '-f', name);
  tryDocker('volume', 'rm', '-f', volume);
}

test.describe('Core: interrupted upgrade recovery', () => {
  test('reports an interrupted upgrade after a leftover lock and reruns a safe migration', async () => {
    test.setTimeout(90_000);

    const name = `cleanuparr-interrupted-${randomUUID().slice(0, 8)}`;
    const volume = `${name}-config`;
    const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'cleanuparr-interrupted-'));

    try {
      startContainer(name, volume);
      await waitHealthy(name, containerPort(name));
      docker('stop', name);

      copyDatabasesOut(name, directory);
      const removed = plantInterruptedUpgrade(directory);
      expect(removed.map((row) => row.file)).toEqual([...DATABASES]);
      restoreDatabases(name, volume, directory);

      docker('start', name);
      // docker picks a new random host port on every start
      await waitHealthy(name, containerPort(name));

      const logs = docker('logs', name).toLowerCase();
      expect(logs).toContain('interrupted');

      docker('stop', name);
      const afterDirectory = path.join(directory, 'after');
      fs.mkdirSync(afterDirectory);
      copyDatabasesOut(name, afterDirectory);
      expect(readAppliedMigrations(afterDirectory)).toEqual(expect.arrayContaining(removed));
    } finally {
      removeContainer(name, volume);
      fs.rmSync(directory, { recursive: true, force: true });
    }
  });

  test('waits while another process holds the upgrade lock', async () => {
    test.setTimeout(120_000);

    const name = `cleanuparr-lock-${randomUUID().slice(0, 8)}`;
    const holder = `${name}-holder`;
    const volume = `${name}-config`;

    try {
      startContainer(name, volume);
      await waitHealthy(name, containerPort(name));
      docker('stop', name);

      docker(
        'run',
        '-d',
        '--name',
        holder,
        '--user',
        '1000:1000',
        '-v',
        `${volume}:/config`,
        '--entrypoint',
        'sh',
        appImage(),
        '-c',
        "flock /config/upgrade.lock sh -c 'echo held; exec sleep 300'",
      );
      await waitForLog(holder, 'held', 10_000);

      docker('start', name);
      const port = containerPort(name);
      await expect(waitHealthy(name, port, 10_000)).rejects.toThrow('was not healthy');
      expect(docker('inspect', '--format', '{{.State.Running}}', name)).toBe('true');

      tryDocker('rm', '-f', holder);
      await waitHealthy(name, port);
    } finally {
      tryDocker('rm', '-f', holder);
      removeContainer(name, volume);
    }
  });

  test('starts healthy after kills during the first startup', async () => {
    test.setTimeout(90_000);

    for (const delayMs of [200, 700, 1400, 2200]) {
      const name = `cleanuparr-kill-${randomUUID().slice(0, 8)}`;
      const volume = `${name}-config`;

      try {
        startContainer(name, volume);
        await delay(delayMs);
        docker('kill', name);
        docker('wait', name);
        docker('start', name);
        const port = containerPort(name);
        await waitHealthy(name, port);
        const response = await fetch(`http://127.0.0.1:${port}/health`);
        expect(response.ok).toBe(true);
      } finally {
        removeContainer(name, volume);
      }
    }
  });
});
