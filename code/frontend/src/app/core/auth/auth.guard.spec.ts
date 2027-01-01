import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, signal, WritableSignal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, CanActivateFn, provideRouter, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { firstValueFrom, isObservable, Observable, of } from 'rxjs';
import { ACCESS_TOKEN_KEY, AuthService, REFRESH_TOKEN_KEY } from './auth.service';
import { ROUTES } from '@shared/routes';
import { authGuard, loginGuard, setupIncompleteGuard } from './auth.guard';

@Component({ template: '', changeDetection: ChangeDetectionStrategy.OnPush })
class EmptyComponent {}

describe('auth guards', () => {
  interface AuthStub {
    isLoading: WritableSignal<boolean>;
    isSetupComplete: WritableSignal<boolean>;
    isAuthenticated: WritableSignal<boolean>;
  }

  interface SetupOptions {
    loading?: boolean;
    setupComplete?: boolean;
    authenticated?: boolean;
  }

  const route = {} as ActivatedRouteSnapshot;
  const state = {} as RouterStateSnapshot;

  function setup(options: SetupOptions = {}): AuthStub {
    const auth: AuthStub = {
      isLoading: signal(options.loading ?? false),
      isSetupComplete: signal(options.setupComplete ?? true),
      isAuthenticated: signal(options.authenticated ?? true),
    };

    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthService, useValue: auth }],
    });

    return auth;
  }

  function invoke(guard: CanActivateFn): boolean | UrlTree | Observable<boolean | UrlTree> {
    const result = TestBed.runInInjectionContext(() => guard(route, state));
    return result as boolean | UrlTree | Observable<boolean | UrlTree>;
  }

  function target(guard: CanActivateFn): string {
    const result = invoke(guard);
    return String(result);
  }

  describe('authGuard', () => {
    it('redirects to setup when setup is incomplete', () => {
      setup({ setupComplete: false });

      expect(target(authGuard)).toBe('/auth/setup');
    });

    it('redirects to login when setup is complete but the user is signed out', () => {
      setup({ authenticated: false });

      expect(target(authGuard)).toBe(ROUTES.login);
    });

    it('allows an authenticated user through', () => {
      setup();

      expect(invoke(authGuard)).toBe(true);
    });
  });

  describe('setupIncompleteGuard', () => {
    it('redirects to login once setup is complete', () => {
      setup();

      expect(target(setupIncompleteGuard)).toBe(ROUTES.login);
    });

    it('allows access while setup is incomplete', () => {
      setup({ setupComplete: false });

      expect(invoke(setupIncompleteGuard)).toBe(true);
    });
  });

  describe('loginGuard', () => {
    it('redirects to setup when setup is incomplete', () => {
      setup({ setupComplete: false });

      expect(target(loginGuard)).toBe('/auth/setup');
    });

    it('redirects an already authenticated user to the dashboard', () => {
      setup();

      expect(target(loginGuard)).toBe(ROUTES.dashboard);
    });

    it('allows a signed out user to reach the login page', () => {
      setup({ authenticated: false });

      expect(invoke(loginGuard)).toBe(true);
    });
  });

  describe('logging out from a page with unsaved changes', () => {
    async function openPage(mayLeave: boolean) {
      const askToLeave = vi.fn(() => mayLeave);
      const posts: string[] = [];
      const http = {
        get: () => of({ setupCompleted: true, plexLinked: false }),
        post: (url: string) => {
          posts.push(url);
          return of({});
        },
      };
      TestBed.configureTestingModule({
        providers: [
          provideRouter([
            { path: 'settings', component: EmptyComponent, canDeactivate: [askToLeave] },
            { path: 'auth/login', component: EmptyComponent, canActivate: [loginGuard] },
            { path: 'dashboard', component: EmptyComponent },
          ]),
          { provide: HttpClient, useValue: http },
        ],
      });
      const payload = btoa(JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600 }));
      localStorage.setItem(ACCESS_TOKEN_KEY, `header.${payload}.signature`);
      localStorage.setItem(REFRESH_TOKEN_KEY, 'stored-refresh');

      const auth = TestBed.inject(AuthService);
      auth.checkStatus().subscribe();
      const router = TestBed.inject(Router);
      await router.navigateByUrl('/settings');
      const settled = async (): Promise<void> => {
        await vi.waitFor(() => expect(router.currentNavigation()).toBeNull());
      };
      return { auth, router, posts, settled, askToLeave };
    }

    afterEach(() => {
      TestBed.inject(AuthService).endSession();
      localStorage.clear();
    });

    it('keeps the session when the user stays', async () => {
      const { auth, router, posts, settled, askToLeave } = await openPage(false);

      auth.requestLogout();
      await settled();

      expect(askToLeave).toHaveBeenCalledOnce();
      expect(router.url).toBe('/settings');
      expect(auth.isAuthenticated()).toBe(true);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('stored-refresh');
      expect(posts).not.toContain('/api/auth/logout');
    });

    it('ends the session when the user leaves', async () => {
      const { auth, router, posts, settled, askToLeave } = await openPage(true);

      auth.requestLogout();
      await settled();

      expect(askToLeave).toHaveBeenCalledOnce();
      expect(router.url).toBe(ROUTES.login);
      expect(auth.isAuthenticated()).toBe(false);
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(posts).toContain('/api/auth/logout');
    });

    it('sends a signed in user who opens the login page back to the dashboard', async () => {
      const { auth, router } = await openPage(true);

      await router.navigateByUrl(ROUTES.login);

      expect(router.url).toBe(ROUTES.dashboard);
      expect(auth.isAuthenticated()).toBe(true);
    });
  });

  describe('while the initial auth check is running', () => {
    it('defers the decision until loading completes', async () => {
      const auth = setup({ loading: true, authenticated: false });

      const result = invoke(authGuard);
      if (!isObservable(result)) {
        throw new Error('expected the guard to wait for the auth check');
      }
      const decision = firstValueFrom(result);

      auth.isAuthenticated.set(true);
      auth.isLoading.set(false);
      TestBed.tick();

      expect(await decision).toBe(true);
    });

    it('emits a redirect when the auth check resolves to a signed out user', async () => {
      const auth = setup({ loading: true, authenticated: false });

      const result = invoke(authGuard);
      if (!isObservable(result)) {
        throw new Error('expected the guard to wait for the auth check');
      }
      const decision = firstValueFrom(result);

      auth.isLoading.set(false);
      TestBed.tick();

      expect(String(await decision)).toBe(ROUTES.login);
    });
  });
});
