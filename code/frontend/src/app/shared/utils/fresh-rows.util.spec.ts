import { signal } from '@angular/core';
import { freshRowKeys } from './fresh-rows.util';

describe('freshRowKeys', () => {
  function setup(initial: string[], maxFresh?: number) {
    const items = signal(initial);
    const fresh = freshRowKeys(() => items(), (item) => item, maxFresh);
    fresh();
    return { items, fresh };
  }

  it('is empty on the first read', () => {
    expect(setup(['a', 'b']).fresh().size).toBe(0);
  });

  it('flags rows added alongside surviving ones', () => {
    const { items, fresh } = setup(['a', 'b']);

    items.set(['c', 'a', 'b']);

    expect([...fresh()]).toEqual(['c']);
  });

  it('ignores a wholesale replacement', () => {
    const { items, fresh } = setup(['a', 'b']);

    items.set(['x', 'y']);

    expect(fresh().size).toBe(0);
  });

  it('ignores a burst larger than the cap', () => {
    const { items, fresh } = setup(['a'], 2);

    items.set(['x', 'y', 'z', 'a']);

    expect(fresh().size).toBe(0);
  });

  it('clears once nothing new arrives', () => {
    const { items, fresh } = setup(['a']);
    items.set(['b', 'a']);
    fresh();

    items.set(['b', 'a']);
    expect(fresh().size).toBe(0);

    items.set(['b', 'a', 'c']);

    expect([...fresh()]).toEqual(['c']);
  });
});
