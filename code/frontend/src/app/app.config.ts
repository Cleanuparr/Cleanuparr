import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideIcons } from '@ng-icons/core';
import { APP_ICONS } from './app.icons';

import { routes } from './app.routes';
import { APP_HTTP_INTERCEPTORS } from '@core/interceptors/app-interceptors';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(
      withInterceptors(APP_HTTP_INTERCEPTORS),
    ),
    provideIcons(APP_ICONS),
  ],
};
