import { test as setup } from '@playwright/test';
import { prepareOrphanPools } from '../helpers/orphan-pool';
import { restartAppAndWait } from '../helpers/test-lifecycle';

setup('reset app for download-cleaner specs', async () => {
  // The orphaned files pools must be over a minute old before the specs run.
  setup.setTimeout(150_000);
  const orphanPoolsReady = prepareOrphanPools();
  await restartAppAndWait();
  await orphanPoolsReady;
});
