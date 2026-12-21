import { test as setup } from '@playwright/test';
import { restartAppAndWait } from '../helpers/test-lifecycle';

setup('reset app for api key env specs', async () => {
  await restartAppAndWait();
});
