import { computed, effect, inject, ResourceRef, Signal, untracked, WritableSignal } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { Observable } from 'rxjs';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { isPasswordPromptCancelled } from '@core/interceptors/password-required.interceptor';
import { DirtyTracker, mergeSaved, SAVED_FLASH_MS } from '@shared/utils/dirty-tracker.util';
import { DeferredLoader } from '@shared/utils/loading.util';
import { generateCronExpression, JobSchedule, ScheduleFields } from '@shared/utils/schedule.util';

export interface SettingsResourceOptions<T, P> {
  /** Reactive params for the load call; re-runs the load whenever they change. */
  params?: () => P;
  load: (params: P) => Observable<T>;
  /** Prefixes the backend message when the load fails. Evaluated lazily, at error time. */
  errorMessage: string | (() => string);
}

export interface SettingsResource<T> {
  resource: ResourceRef<T | undefined>;
  loader: DeferredLoader;
  loadError: Signal<boolean>;
  retry: () => void;
}

/**
 * Wraps an rxResource with the deferred-spinner loading state and error toast
 * shared by every settings page: a `DeferredLoader` driven by the resource's
 * loading state, a `loadError` flag, and a `retry()` that reloads.
 *
 * Must be called from an injection context (e.g. a component constructor).
 */
export function createSettingsResource<T, P = void>(
  options: SettingsResourceOptions<T, P>,
): SettingsResource<T> {
  const toast = inject(ToastService);

  const resource: ResourceRef<T | undefined> = options.params
    ? rxResource({ params: options.params, stream: ({ params }) => options.load(params) })
    : rxResource({ stream: () => options.load(undefined as P) });

  const loader = new DeferredLoader();
  const loadError = computed(() => !!resource.error());

  effect(() => {
    const err = resource.error();
    if (err) {
      const message = options.errorMessage;
      toast.error(`${typeof message === 'function' ? untracked(message) : message}: ${err.message}`);
    }
  });

  effect(() => {
    if (resource.isLoading()) {
      loader.start();
    } else {
      loader.stop();
    }
  });

  return {
    resource,
    loader,
    loadError,
    retry: () => resource.reload(),
  };
}

/** Shows the basic schedule in the cron field when advanced scheduling is switched on and that schedule has changed. */
export function syncCronOnAdvancedSwitch<T extends ScheduleFields>(model: WritableSignal<T>, tracker: DirtyTracker<T>): void {
  const advanced = computed(() => model().useAdvancedScheduling);
  let shown: JobSchedule | undefined;
  let seenSave: T | undefined;
  let wasAdvanced = false;
  effect(() => {
    const isAdvanced = advanced();
    const saved = tracker.lastSaved();
    if (!saved) {
      return;
    }
    untracked(() => {
      const basic = basicSchedule(model());
      // A save in basic mode also replaces the hidden cron field.
      if (!shown || (!wasAdvanced && saved !== seenSave)) {
        shown = basicSchedule(saved);
      }
      if (isAdvanced) {
        if (!wasAdvanced && (basic.every !== shown.every || basic.type !== shown.type)) {
          model.update((m) => ({ ...m, cronExpression: generateCronExpression(basic) }));
        }
        shown = basic;
      }
      seenSave = saved;
      wasAdvanced = isAdvanced;
    });
  });
}

function basicSchedule(fields: ScheduleFields): JobSchedule {
  return { every: fields.scheduleEvery, type: fields.scheduleUnit };
}

/** Applies a successful save to the form, keeping edits made while the request was in flight. */
export function applySavedModel<T extends object>(
  model: WritableSignal<T>,
  tracker: DirtyTracker<T>,
  typed: T,
  saved: T,
): void {
  model.update((current) => mergeSaved(current, typed, saved));
  tracker.markSaved(saved);
}

export interface SettingsSaveOptions {
  request: Observable<unknown>;
  toast: ToastService;
  saving: WritableSignal<boolean>;
  saved: WritableSignal<boolean>;
  successMessage: string;
  onSaved: () => void;
}

/**
 * Runs a settings save: flags `saving`, flashes `saved` and toasts the outcome.
 */
export function saveSettings(options: SettingsSaveOptions): void {
  const { request, toast, saving, saved } = options;
  saving.set(true);
  request.subscribe({
    next: () => {
      toast.success(options.successMessage);
      saving.set(false);
      saved.set(true);
      setTimeout(() => saved.set(false), SAVED_FLASH_MS);
      options.onSaved();
    },
    error: (err: ApiError) => {
      if (!isPasswordPromptCancelled(err)) {
        toast.error(err.message);
      }
      saving.set(false);
    },
  });
}
