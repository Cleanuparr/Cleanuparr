/** One field or field group that must fall back to its saved value while hidden and invalid. */
export interface HiddenFieldRule<T> {
  /** True while the field is rendered. */
  isVisible: (model: T) => boolean;
  /** True when the field's own validation accepts the model. */
  isValid: (model: T) => boolean;
  /** Returns the model with the field reset to its last saved value. */
  restore: (model: T, saved: T) => T;
}

/**
 * Replaces hidden fields whose value fails their own check with the last saved value.
 * Leaves the model alone when the saved value is invalid too.
 */
export function restoreHiddenFields<T>(
  model: T,
  saved: T | undefined,
  rules: readonly HiddenFieldRule<T>[],
): T {
  if (!saved) {
    return model;
  }
  let restored = model;
  for (const rule of rules) {
    if (rule.isVisible(restored) || rule.isValid(restored)) {
      continue;
    }
    const candidate = rule.restore(restored, saved);
    if (rule.isValid(candidate)) {
      restored = candidate;
    }
  }
  return restored;
}

/** Mirrors the required/min/max checks on numeric inputs. */
export function isNumberInRange(value: number | null | undefined, min: number, max: number): boolean {
  return typeof value === 'number' && Number.isFinite(value) && value >= min && value <= max;
}
