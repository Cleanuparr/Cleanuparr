import {
  existsSync,
  readdirSync,
  readFileSync,
  renameSync,
  rmSync,
  utimesSync,
  writeFileSync,
} from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { chmodIgnoringEPERM, mkdirShared, writeFileShared } from './shared-volume';

/** Plain files and folders created before any spec runs, so moving one keeps its Linux birth time. */

export const ORPHAN_FILES_VOLUME = resolve(__dirname, '..', '..', 'test-data', 'downloads');
export const ORPHAN_XDEV_VOLUME = resolve(__dirname, '..', '..', 'test-data', 'orphaned-xdev');

const POOL_DIR = '.cleanuparr-orphan-pool';
const FILE_COUNT = 320;
const FOLDER_COUNT = 160;
const MIN_AGE_MS = 60_500;

interface PoolManifest {
  agedAtMs: number;
}

const manifests = new Map<string, PoolManifest>();

function poolRoot(volume: string): string {
  return join(volume, POOL_DIR);
}

function resetPool(volume: string): PoolManifest {
  const root = poolRoot(volume);
  rmSync(root, { recursive: true, force: true });
  mkdirShared(join(root, 'files'));
  mkdirShared(join(root, 'folders'));

  for (let index = 0; index < FILE_COUNT; index++) {
    writeFileShared(join(root, 'files', `file-${String(index).padStart(3, '0')}.bin`), 'orphan');
  }

  for (let index = 0; index < FOLDER_COUNT; index++) {
    mkdirShared(join(root, 'folders', `folder-${String(index).padStart(3, '0')}`));
  }

  const manifest: PoolManifest = { agedAtMs: Date.now() };
  writeFileShared(join(root, 'pool.json'), JSON.stringify(manifest));
  manifests.set(volume, manifest);
  return manifest;
}

function manifestFor(volume: string): PoolManifest {
  const cached = manifests.get(volume);
  if (cached) {
    return cached;
  }

  const manifestPath = join(poolRoot(volume), 'pool.json');
  if (!existsSync(manifestPath)) {
    throw new Error(`Orphan pool for ${volume} was not prepared`);
  }

  const manifest = JSON.parse(readFileSync(manifestPath, 'utf8')) as PoolManifest;
  manifests.set(volume, manifest);
  return manifest;
}

async function waitUntilAged(agedAtMs: number): Promise<void> {
  const remaining = agedAtMs + MIN_AGE_MS - Date.now();
  if (remaining > 0) {
    await new Promise((resolvePromise) => setTimeout(resolvePromise, remaining));
  }
}

/** Recreates the pools once per run and resolves when each is older than a minute. */
export async function prepareOrphanPools(): Promise<void> {
  const created = [
    resetPool(ORPHAN_FILES_VOLUME),
    resetPool(ORPHAN_XDEV_VOLUME),
  ];
  await Promise.all(created.map((manifest) => waitUntilAged(manifest.agedAtMs)));
}

function takePoolEntry(volume: string, kind: 'files' | 'folders'): string {
  const directory = join(poolRoot(volume), kind);
  const [entry] = readdirSync(directory).sort();
  if (!entry) {
    throw new Error(`Orphan pool ${kind} for ${volume} is empty`);
  }

  return join(directory, entry);
}

function ensureParent(path: string): void {
  mkdirShared(dirname(path));
}

export function takeAgedFile(volume: string, targetPath: string, content?: string | Buffer): string {
  const manifest = manifestFor(volume);
  const source = takePoolEntry(volume, 'files');
  ensureParent(targetPath);
  rmSync(targetPath, { recursive: true, force: true });
  renameSync(source, targetPath);

  if (content !== undefined) {
    writeFileSync(targetPath, content);
    chmodIgnoringEPERM(targetPath, 0o666);
  }

  const seconds = manifest.agedAtMs / 1000;
  utimesSync(targetPath, seconds, seconds);
  return targetPath;
}

export function takeAgedDirectory(
  volume: string,
  targetPath: string,
  populate?: (directory: string) => void,
): string {
  const manifest = manifestFor(volume);
  const source = takePoolEntry(volume, 'folders');
  ensureParent(targetPath);
  rmSync(targetPath, { recursive: true, force: true });
  renameSync(source, targetPath);

  if (populate) {
    populate(targetPath);
  }

  const seconds = manifest.agedAtMs / 1000;
  utimesSync(targetPath, seconds, seconds);
  return targetPath;
}

export function agePoolEntry(volume: string, path: string): void {
  const manifest = manifestFor(volume);
  const seconds = manifest.agedAtMs / 1000;
  utimesSync(path, seconds, seconds);
}
