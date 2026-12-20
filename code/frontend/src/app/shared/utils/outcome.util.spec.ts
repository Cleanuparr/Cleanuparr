import { OUTCOMES, Outcome } from './outcome.util';

describe('OUTCOMES', () => {
  const outcomes = Object.keys(OUTCOMES) as Outcome[];

  it('gives every outcome its own icon so shape separates them without color', () => {
    const icons = outcomes.map((o) => OUTCOMES[o].icon);

    expect(new Set(icons).size).toBe(outcomes.length);
  });

  it('points every outcome at a named tone token', () => {
    for (const outcome of outcomes) {
      expect(OUTCOMES[outcome].color).toBe(`var(--outcome-${outcome})`);
    }
  });
});
