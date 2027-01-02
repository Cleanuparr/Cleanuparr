import { HiddenFieldRule, isNumberInRange, restoreHiddenFields } from './hidden-field-restore.util';

interface Model {
  visible: boolean;
  value: number | null;
}

const rule: HiddenFieldRule<Model> = {
  isVisible: (model) => model.visible,
  isValid: (model) => isNumberInRange(model.value, 0, 10),
  restore: (model, saved) => ({ ...model, value: saved.value }),
};

describe('restoreHiddenFields', () => {
  it('restores a hidden invalid value from the saved model', () => {
    const model: Model = { visible: false, value: 99 };
    const saved: Model = { visible: false, value: 4 };

    const restored = restoreHiddenFields(model, saved, [rule]);

    expect(restored).not.toBe(model);
    expect(restored.value).toBe(4);
    expect(restored.visible).toBe(false);
  });

  it('leaves visible fields and valid hidden fields untouched', () => {
    const visible: Model = { visible: true, value: 99 };
    const validHidden: Model = { visible: false, value: 7 };
    const saved: Model = { visible: false, value: 4 };

    expect(restoreHiddenFields(visible, saved, [rule])).toBe(visible);
    expect(restoreHiddenFields(validHidden, saved, [rule])).toBe(validHidden);
  });

  it('leaves the model alone when the saved value is invalid too', () => {
    const model: Model = { visible: false, value: 99 };
    const saved: Model = { visible: false, value: 50 };

    expect(restoreHiddenFields(model, saved, [rule])).toBe(model);
  });

  it('leaves the model alone without a saved model', () => {
    const model: Model = { visible: false, value: 99 };

    expect(restoreHiddenFields(model, undefined, [rule])).toBe(model);
  });
});

describe('isNumberInRange', () => {
  it('accepts numbers inside the range and rejects null and out of range values', () => {
    expect(isNumberInRange(0, 0, 10)).toBe(true);
    expect(isNumberInRange(10, 0, 10)).toBe(true);
    expect(isNumberInRange(-1, 0, 10)).toBe(false);
    expect(isNumberInRange(11, 0, 10)).toBe(false);
    expect(isNumberInRange(null, 0, 10)).toBe(false);
    expect(isNumberInRange(undefined, 0, 10)).toBe(false);
    expect(isNumberInRange(Number.NaN, 0, 10)).toBe(false);
  });
});
