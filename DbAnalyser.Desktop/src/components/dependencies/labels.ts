export type Side = 'above' | 'below' | 'right' | 'left';

/** An object as it is seen in the picture, in pixels. */
export interface LabelledObject {
  id: string;
  x: number;
  y: number;
  radius: number;
  /** Size of the name. A width of 0 is an object without a name, which others still must not cover. */
  width: number;
  height: number;
  /** Where the name is now. */
  side?: Side;
  /** Shown even if it covers something. */
  isRequired?: boolean;
}

interface Box { left: number; right: number; top: number; bottom: number }

const SIDES: Side[] = ['above', 'below', 'right', 'left'];
const GAP = 3;

/** From the middle of an object to the middle of its name. */
export function labelOffset({ radius, width, height }: Pick<LabelledObject, 'radius' | 'width' | 'height'>, side: Side): { x: number; y: number } {
  switch (side) {
    case 'above': return { x: 0, y: -(radius + GAP + height / 2) };
    case 'below': return { x: 0, y: radius + GAP + height / 2 };
    case 'right': return { x: radius + GAP + width / 2, y: 0 };
    case 'left': return { x: -(radius + GAP + width / 2), y: 0 };
  }
}

export function labelBox(object: LabelledObject, side: Side): Box {
  const offset = labelOffset(object, side);
  const [x, y] = [object.x + offset.x, object.y + offset.y];
  return { left: x - object.width / 2, right: x + object.width / 2, top: y - object.height / 2, bottom: y + object.height / 2 };
}

const overlap = (a: Box, b: Box) => a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom;

/**
 * Finds a side for each name where it covers no other name and no object. Names without such a place are
 * left out. The first objects choose first.
 */
export function placeLabels(objects: LabelledObject[], picture: { width: number; height: number }): Map<string, Side> {
  const taken: Box[] = objects.map(({ x, y, radius }) => ({ left: x - radius, right: x + radius, top: y - radius, bottom: y + radius }));
  const sides = new Map<string, Side>();
  for (const object of objects) {
    if (object.width === 0) continue;
    const isFree = (side: Side) => {
      const box = labelBox(object, side);
      return box.left >= 0 && box.top >= 0 && box.right <= picture.width && box.bottom <= picture.height
        && !taken.some((other) => overlap(box, other));
    };
    const side = (object.side && isFree(object.side) ? object.side : SIDES.find(isFree)) ?? (object.isRequired ? 'above' : undefined);
    if (!side) continue;
    sides.set(object.id, side);
    taken.push(labelBox(object, side));
  }
  return sides;
}
