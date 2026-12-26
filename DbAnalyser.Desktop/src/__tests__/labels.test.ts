import { describe, expect, it } from 'vitest';
import { labelBox, placeLabels, type LabelledObject } from '../components/dependencies/labels';

const object = (id: string, x: number, y: number, more: Partial<LabelledObject> = {}): LabelledObject =>
  ({ id, x, y, radius: 8, width: 100, height: 18, ...more });
const picture = { width: 800, height: 600 };

describe('placeLabels', () => {
  it('puts a name above its object when there is space', () => {
    expect(placeLabels([object('A', 400, 300)], picture).get('A')).toBe('above');
  });

  it('moves a name to a free side instead of drawing over another name or object', () => {
    const objects = [object('A', 400, 300), object('B', 430, 300)];
    const sides = placeLabels(objects, picture);
    expect(sides.get('A')).toBe('above');
    expect(sides.get('B')).toBe('below');
  });

  it('never lets names cover each other or an object, also when there are many', () => {
    const objects = Array.from({ length: 60 }, (_, i) => object(`T${i}`, 250 + (i * 37) % 300, 200 + (i * 53) % 200));
    const sides = placeLabels(objects, picture);
    const boxes = objects.filter((o) => sides.has(o.id)).map((o) => labelBox(o, sides.get(o.id)!));
    const overlap = (a: typeof boxes[number], b: typeof boxes[number]) =>
      a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom;

    expect(boxes.length).toBeGreaterThan(5);
    expect(boxes.length).toBeLessThan(60);
    expect(boxes.some((a, i) => boxes.slice(i + 1).some((b) => overlap(a, b)))).toBe(false);
    const balls = objects.map((o) => ({ left: o.x - 8, right: o.x + 8, top: o.y - 8, bottom: o.y + 8 }));
    expect(boxes.some((a) => balls.some((b) => overlap(a, b)))).toBe(false);
  });

  it('gives the first objects the space and always shows a name that must be there', () => {
    const crowd = [object('A', 400, 300), ...[[0, -20], [0, 20], [60, 0], [-60, 0]].map(([x, y], i) => object(`B${i}`, 400 + x, 300 + y))];
    expect(placeLabels(crowd, picture).has('A')).toBe(false);
    expect(placeLabels([{ ...crowd[0], isRequired: true }, ...crowd.slice(1)], picture).get('A')).toBe('above');
  });

  it('leaves a name on its side while it is free, so that it does not jump', () => {
    expect(placeLabels([object('A', 400, 300, { side: 'right' })], picture).get('A')).toBe('right');
  });

  it('keeps names inside the picture', () => {
    expect(placeLabels([object('A', 400, 10)], picture).get('A')).toBe('below');
    expect(placeLabels([object('A', 5, 300)], picture).get('A')).toBe('right');
  });

  it('keeps names away from objects without a name', () => {
    expect(placeLabels([object('A', 400, 300), object('B', 400, 280, { width: 0 })], picture)).toEqual(new Map([['A', 'below']]));
  });
});
