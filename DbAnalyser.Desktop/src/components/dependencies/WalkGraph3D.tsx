import { useEffect, useRef, useState } from 'react';
import ForceGraph3D, { type ForceGraph3DInstance, type NodeObject } from '3d-force-graph';
import { CanvasTexture, Group, LinearFilter, Mesh, MeshLambertMaterial, type PerspectiveCamera, SphereGeometry, Sprite, SpriteMaterial, SRGBColorSpace, Vector3 } from 'three';
import { OBJECT_TYPE_COLORS } from '../../api/types';
import type { Arrangement } from './arrangements';
import { labelOffset, placeLabels, type LabelledObject, type Side } from './labels';
import { frame, placeNodes, type Point, type Walk, type WalkNode } from './dependencyWalk';

type GraphNode = NodeObject & WalkNode & { id: string };
type Link = Walk['links'][number];

/** How strongly something is drawn that has nothing to do with the selected object. */
const DIMMED = 0.1;

const FLIGHT_MS = 800;
/** Height of a name on the screen in pixels, whatever the size of the window. */
const LABEL_HEIGHT = 20;
const STRONG_LABEL_HEIGHT = 25;
/** Part of the way that a name fades in or out per frame. */
const LABEL_FADE = 0.2;
/** A shorter move is a click with an unsteady hand. */
const MIN_DRAG_PIXELS = 5;

/** Right, up and forward for each key, by its position on the keyboard. */
const FLY_KEYS: Record<string, [number, number, number]> = {
  KeyW: [0, 0, 1], ArrowUp: [0, 0, 1],
  KeyS: [0, 0, -1], ArrowDown: [0, 0, -1],
  KeyA: [-1, 0, 0], ArrowLeft: [-1, 0, 0],
  KeyD: [1, 0, 0], ArrowRight: [1, 0, 0],
  KeyE: [0, 1, 0], KeyQ: [0, -1, 0],
};
const FLY_SPEED = 180; // per second

/** Moves the camera while keys are held. Returns the clean-up. */
function enableFlying(graph: ForceGraph3DInstance, container: HTMLElement): () => void {
  const held = new Set<string>();
  let fast = false;
  let animation = 0;
  let last = 0;

  const fly = (now: number) => {
    const seconds = Math.min(0.1, (now - last) / 1000);
    last = now;
    const camera = graph.camera();
    const target = (graph.controls() as { target: Vector3 }).target;
    const forward = target.clone().sub(camera.position).normalize();
    const right = forward.clone().cross(camera.up).normalize();
    const direction = new Vector3();
    for (const key of held) {
      const [x, y, z] = FLY_KEYS[key];
      direction.addScaledVector(right, x).addScaledVector(camera.up, y).addScaledVector(forward, z);
    }
    direction.normalize().multiplyScalar(FLY_SPEED * seconds * (fast ? 3 : 1));
    graph.cameraPosition(camera.position.clone().add(direction), target.clone().add(direction));
    animation = held.size > 0 ? requestAnimationFrame(fly) : 0;
  };
  const onKeyDown = (e: KeyboardEvent) => {
    fast = e.shiftKey;
    if (!(e.code in FLY_KEYS) || e.ctrlKey || e.metaKey || e.altKey) return;
    if ((e.target as HTMLElement).closest?.('input, select, textarea, [contenteditable]')) return;
    e.preventDefault();
    held.add(e.code);
    if (!animation) {
      last = performance.now();
      animation = requestAnimationFrame(fly);
    }
  };
  const onKeyUp = (e: KeyboardEvent) => {
    fast = e.shiftKey;
    held.delete(e.code);
  };
  const release = () => held.clear();
  // The keys should work after a click into the picture, also if a field was in use before
  const leaveField = () => (document.activeElement as HTMLElement | null)?.blur();

  window.addEventListener('keydown', onKeyDown);
  window.addEventListener('keyup', onKeyUp);
  window.addEventListener('blur', release);
  container.addEventListener('pointerdown', leaveField, true);
  return () => {
    cancelAnimationFrame(animation);
    window.removeEventListener('keydown', onKeyDown);
    window.removeEventListener('keyup', onKeyUp);
    window.removeEventListener('blur', release);
    container.removeEventListener('pointerdown', leaveField, true);
  };
}

function createLabel(text: string, strong: boolean): Sprite {
  const canvas = document.createElement('canvas');
  const context = canvas.getContext('2d')!;
  const font = `${strong ? 'bold ' : ''}28px 'Segoe UI', sans-serif`;
  context.font = font;
  canvas.width = Math.ceil(context.measureText(text).width) + 16;
  canvas.height = 38;
  context.font = font; // resizing resets it
  context.fillStyle = 'rgba(10, 14, 26, 0.75)';
  context.fillRect(0, 0, canvas.width, canvas.height);
  context.fillStyle = strong ? '#ffffff' : '#d0d6e0';
  context.textBaseline = 'middle';
  context.fillText(text, 8, canvas.height / 2);

  const texture = new CanvasTexture(canvas);
  texture.colorSpace = SRGBColorSpace;
  texture.minFilter = LinearFilter; // sharper than mipmaps at this size
  texture.generateMipmaps = false;
  // Names stay readable at any distance and when another object is in front of them
  const sprite = new Sprite(new SpriteMaterial({ map: texture, depthTest: false, transparent: true, sizeAttenuation: false }));
  sprite.material.opacity = 0; // arrangeLabels finds a place for it and shows it
  sprite.visible = false;
  sprite.userData = { aspect: canvas.width / canvas.height, height: strong ? STRONG_LABEL_HEIGHT : LABEL_HEIGHT };
  sprite.renderOrder = 1;
  // three.js also hits what is not visible, so a hidden name would take the clicks meant for what is behind it
  sprite.raycast = (raycaster, hits) => { if (sprite.visible) Sprite.prototype.raycast.call(sprite, raycaster, hits); };
  return sprite;
}

function createObject(node: GraphNode): Group {
  const isCentre = node.level === 0;
  const colour = OBJECT_TYPE_COLORS[node.type] ?? '#90a4ae';
  const group = new Group();
  group.add(new Mesh(
    new SphereGeometry(isCentre ? 9 : 5, 20, 14),
    new MeshLambertMaterial({ color: colour, emissive: colour, emissiveIntensity: isCentre ? 0.6 : 0.2 }),
  ));
  return group;
}

/** Changes how an object looks without creating it again, so that it stays where it is. */
function styleObject(group: Group, node: WalkNode, look: { dimmed: boolean; selected: boolean; label: boolean }) {
  const [ball, label] = group.children as [Mesh<SphereGeometry, MeshLambertMaterial>, Sprite | undefined];
  const opacity = look.dimmed ? DIMMED : node.onlyKey ? 0.5 : 1;
  if (ball.material.transparent !== opacity < 1) {
    ball.material.transparent = opacity < 1;
    ball.material.needsUpdate = true;
  }
  ball.material.opacity = opacity;
  ball.scale.setScalar(look.selected ? 1.5 : 1);
  group.userData = { wantsLabel: look.label, isDimmed: look.dimmed, isSelected: look.selected, isCentre: node.level === 0 };
  if (!label && look.label) group.add(createLabel(node.id.split('.').pop() ?? node.id, node.level === 0));
}

/** Puts every name where it covers nothing, as seen from the camera. Names without space are hidden. */
function arrangeLabels(groups: Map<string, Group>, camera: PerspectiveCamera, picture: { width: number; height: number }, hovered: string | null) {
  const focalLength = picture.height / 2 / Math.tan((camera.fov * Math.PI) / 360);
  const seen: (LabelledObject & { group: Group; distance: number })[] = [];
  for (const [id, group] of groups) {
    const [ball, label] = group.children as [Mesh<SphereGeometry>, Sprite | undefined];
    const { wantsLabel, isDimmed, isSelected, isCentre } = group.userData;
    const place = group.position.clone().applyMatrix4(camera.matrixWorldInverse);
    const distance = -place.z;
    const isVisible = distance > camera.near;
    if (label && !(wantsLabel && isVisible)) {
      label.visible = false;
      label.material.opacity = 0;
      label.userData.side = undefined;
    }
    if (!isVisible || (isDimmed && !wantsLabel)) continue;
    const height = label && wantsLabel ? label.userData.height : 0;
    seen.push({
      id, group, distance, height,
      x: picture.width / 2 + (place.x / distance) * focalLength,
      y: picture.height / 2 - (place.y / distance) * focalLength,
      radius: (ball.geometry.parameters.radius * ball.scale.x / distance) * focalLength,
      width: label ? height * label.userData.aspect : 0,
      side: label?.userData.side,
      isRequired: isCentre || isSelected || id === hovered,
    });
  }
  // Names that are there already stay, so that they do not flicker while the picture turns
  const rank = (o: typeof seen[number]) => (o.isRequired ? 0 : o.side ? 1 : 2);
  seen.sort((a, b) => rank(a) - rank(b) || a.distance - b.distance);

  const sides = placeLabels(seen, picture);
  for (const object of seen) {
    const label = object.group.children[1] as Sprite | undefined;
    if (!label || object.width === 0) continue;
    const side = sides.get(object.id);
    label.userData.side = side;
    const { opacity } = label.material;
    label.material.opacity = side ? Math.min(1, opacity + LABEL_FADE) : Math.max(0, opacity - LABEL_FADE);
    label.visible = label.material.opacity > 0;
    label.scale.set(object.width / focalLength, object.height / focalLength, 1);
    if (side) label.userData.shownAt = side;
    // The sprite sits in the middle of the object and is moved by its anchor, which is in parts of its own size
    const offset = labelOffset(object, (label.userData.shownAt as Side | undefined) ?? 'above');
    label.center.set(0.5 - offset.x / object.width, 0.5 + offset.y / object.height);
  }
}

export function WalkGraph3D({ walk, selected, showImpact, arrangement, layoutVersion, onSelect, onWalk, onHover, onArrange }: {
  walk: Walk;
  /** Stands out together with everything it is linked to. */
  selected: string | null;
  /** Colours the links by what a change does instead of by cycles. */
  showImpact: boolean;
  arrangement: Arrangement;
  /** Another number arranges the objects and the camera again. Moving an object does not. */
  layoutVersion: number;
  onSelect: (id: string | null) => void;
  onWalk: (id: string) => void;
  onHover: (id: string | null) => void;
  onArrange: (id: string, place: Point) => void;
}) {
  const containerRef = useRef<HTMLDivElement>(null);
  const graphRef = useRef<ForceGraph3DInstance | null>(null);
  const handlersRef = useRef({ onSelect, onWalk, onHover, onArrange });
  handlersRef.current = { onSelect, onWalk, onHover, onArrange };
  const arrangementRef = useRef(arrangement);
  arrangementRef.current = arrangement;
  const draggedRef = useRef<{ id: string; from: Point } | null>(null);
  const hoveredRef = useRef<string | null>(null);
  const groupsRef = useRef(new Map<string, Group>());
  const [failed, setFailed] = useState(false);

  const linked = new Set(walk.links.flatMap(({ from, to }) => from === selected ? [to] : to === selected ? [from] : []));
  const hasSelection = walk.nodes.some((n) => n.id === selected);
  const styleNode = (group: Group, node: WalkNode) => {
    const dimmed = hasSelection && node.id !== selected && !linked.has(node.id);
    // Which of the names really have space is up to arrangeLabels
    styleObject(group, node, { dimmed, selected: node.id === selected, label: !dimmed });
  };
  const styleNodeRef = useRef(styleNode);
  styleNodeRef.current = styleNode;

  useEffect(() => {
    const container = containerRef.current!;
    let graph: ForceGraph3DInstance;
    try {
      graph = new ForceGraph3D(container, { controlType: 'orbit' });
    } catch {
      setFailed(true); // no WebGL
      return;
    }
    graph
      .backgroundColor('#0a0e1a')
      .showNavInfo(false)
      .nodeLabel(() => '') // the built-in tooltip would render names as HTML
      .linkOpacity(1) // is part of each colour instead
      .nodeThreeObject((node) => {
        const group = createObject(node as GraphNode);
        groupsRef.current.set((node as GraphNode).id, group);
        styleNodeRef.current(group, node as GraphNode);
        return group;
      })
      .linkDirectionalArrowRelPos(0.75)
      .cooldownTime(Infinity) // positions come from placeNodes, the simulation only moves the objects there
      .onNodeClick((node) => handlersRef.current.onSelect((node as GraphNode).id))
      .onBackgroundClick(() => handlersRef.current.onSelect(null))
      .onNodeHover((node) => {
        container.style.cursor = node ? 'pointer' : 'grab';
        hoveredRef.current = node ? (node as GraphNode).id : null;
        handlersRef.current.onHover(hoveredRef.current);
      });
    graph
      .onNodeDrag((dragged, translate) => {
        const node = dragged as GraphNode;
        draggedRef.current ??= { id: node.id, from: { x: node.x! - translate.x, y: node.y! - translate.y, z: node.z! - translate.z } };
      })
      .onNodeDragEnd((dragged) => {
        const node = dragged as GraphNode;
        const from = draggedRef.current?.from;
        draggedRef.current = null;
        const place = { x: node.x!, y: node.y!, z: node.z! };
        const [before, after] = [from ?? place, place].map((p) => graph.graph2ScreenCoords(p.x, p.y, p.z));
        if (Math.hypot(after.x - before.x, after.y - before.y) >= MIN_DRAG_PIXELS) {
          handlersRef.current.onArrange(node.id, place);
        } else {
          if (from) [node.fx, node.fy, node.fz] = [from.x, from.y, from.z];
          handlersRef.current.onSelect(node.id);
        }
      });
    (graph.controls() as { zoomToCursor: boolean }).zoomToCursor = true;
    graph.d3Force('charge', null);
    graph.d3Force('center', null);
    graphRef.current = graph;

    const observer = new ResizeObserver(() => graph.width(container.clientWidth).height(container.clientHeight));
    observer.observe(container);
    const stopFlying = enableFlying(graph, container);
    let labelling = 0;
    const label = () => {
      const picture = { width: container.clientWidth, height: container.clientHeight };
      if (picture.width > 0 && picture.height > 0) arrangeLabels(groupsRef.current, graph.camera() as PerspectiveCamera, picture, hoveredRef.current);
      labelling = requestAnimationFrame(label);
    };
    labelling = requestAnimationFrame(label);
    const onDoubleClick = () => { if (hoveredRef.current) handlersRef.current.onWalk(hoveredRef.current); };
    container.addEventListener('dblclick', onDoubleClick);
    return () => {
      stopFlying();
      cancelAnimationFrame(labelling);
      container.removeEventListener('dblclick', onDoubleClick);
      observer.disconnect();
      graph._destructor();
      graphRef.current = null;
    };
  }, []);

  useEffect(() => {
    const graph = graphRef.current;
    if (!graph) return;

    const places = placeNodes(walk.nodes, walk.links);
    for (const [id, place] of Object.entries(arrangementRef.current)) if (places.has(id)) places.set(id, place);
    const previous = new Map((graph.graphData().nodes as GraphNode[]).map((n) => [n.id, n]));
    // New objects come out of the one that was clicked
    const origin = previous.get(walk.nodes[0].id);
    const nodes = walk.nodes.map((node): GraphNode => {
      const from = previous.get(node.id) ?? origin;
      return { ...node, x: from?.x ?? 0, y: from?.y ?? 0, z: from?.z ?? 0 };
    });
    const starts = nodes.map((n) => ({ x: n.x!, y: n.y!, z: n.z! }));

    groupsRef.current.clear();
    graph.nodeThreeObject(graph.nodeThreeObject()); // creates the objects of the new walk

    const flight = matchMedia('(prefers-reduced-motion: reduce)').matches ? 0 : FLIGHT_MS;
    const move = (progress: number) => {
      const eased = 1 - (1 - progress) ** 3;
      nodes.forEach((node, i) => {
        if (node.id === draggedRef.current?.id) return;
        const target = places.get(node.id)!;
        node.fx = starts[i].x + (target.x - starts[i].x) * eased;
        node.fy = starts[i].y + (target.y - starts[i].y) * eased;
        node.fz = starts[i].z + (target.z - starts[i].z) * eased;
      });
    };
    move(flight ? 0 : 1);
    graph.graphData({
      nodes,
      links: walk.links.map((link) => ({ ...link, source: link.from, target: link.to })),
    });

    // Among many objects, stay close to the centre instead of showing everything tiny
    const near = walk.nodes.filter((n) => nodes.length <= 60 || Math.abs(n.level) <= 1).map((n) => places.get(n.id)!);
    const camera = graph.camera() as PerspectiveCamera;
    const { position, target } = frame(near, camera.fov, containerRef.current!.clientWidth / containerRef.current!.clientHeight);
    graph.cameraPosition(position, target, flight);

    let animation = 0;
    const start = performance.now();
    const step = (now: number) => {
      const progress = flight ? Math.min(1, Math.max(0, (now - start) / flight)) : 1;
      move(progress);
      if (progress < 1) animation = requestAnimationFrame(step);
    };
    animation = requestAnimationFrame(step);
    return () => cancelAnimationFrame(animation);
  }, [walk, layoutVersion]);

  useEffect(() => {
    for (const node of walk.nodes) {
      const group = groupsRef.current.get(node.id);
      if (group) styleNodeRef.current(group, node); // the others get it when they are created
    }
    const keys = new Set(walk.nodes.filter((n) => n.onlyKey).map((n) => n.id));
    const usual = walk.links.length > 150 ? 0.2 : 0.5;
    const touches = ({ from, to }: Link) => from === selected || to === selected;
    graphRef.current
      ?.linkColor((l) => {
        const link = l as unknown as Link;
        const rgb = showImpact
          ? (keys.has(link.from) ? '144, 164, 174' : '255, 180, 84')
          : (link.inCycle ? '255, 107, 107' : '111, 168, 201');
        return `rgba(${rgb}, ${!hasSelection ? usual : touches(link) ? 0.9 : 0.06})`;
      })
      .linkWidth((l) => hasSelection && touches(l as unknown as Link) ? 1.2 : 0.6)
      .linkDirectionalArrowLength((l) => hasSelection && !touches(l as unknown as Link) ? 0 : 5);
  }, [walk, selected, showImpact]);

  if (failed) {
    return (
      <div className="h-full flex items-center justify-center text-sm text-text-muted">
        This computer cannot show 3D graphics. Use the Dep Explorer instead.
      </div>
    );
  }
  return <div ref={containerRef} className="absolute inset-0 overflow-hidden" />;
}
