import { useEffect, useRef, useState } from 'react';
import ForceGraph3D, { type ForceGraph3DInstance, type NodeObject } from '3d-force-graph';
import { CanvasTexture, Group, LinearFilter, Mesh, MeshLambertMaterial, type PerspectiveCamera, SphereGeometry, Sprite, SpriteMaterial, SRGBColorSpace, Vector3 } from 'three';
import { OBJECT_TYPE_COLORS } from '../../api/types';
import type { Arrangement } from './arrangements';
import { frame, placeNodes, type Point, type Walk, type WalkNode } from './dependencyWalk';

type GraphNode = NodeObject & WalkNode & { id: string };

/** Up to this many objects all show their name. Of more, only the nearest do and the others on hover. */
const MAX_LABELS = 40;
const LABELS_AMONG_MANY = 25;
const FLIGHT_MS = 800;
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
  const height = strong ? 0.032 : 0.026;
  sprite.scale.set((height * canvas.width) / canvas.height, height, 1);
  sprite.center.set(0.5, 0);
  sprite.renderOrder = 1;
  return sprite;
}

function createObject(node: GraphNode, showLabel: boolean): Group {
  const isCentre = node.level === 0;
  const radius = isCentre ? 9 : 5;
  const colour = OBJECT_TYPE_COLORS[node.type] ?? '#90a4ae';
  const group = new Group();
  group.add(new Mesh(
    new SphereGeometry(radius, 20, 14),
    new MeshLambertMaterial({ color: colour, emissive: colour, emissiveIntensity: isCentre ? 0.6 : 0.2 }),
  ));
  if (showLabel) {
    const label = createLabel(node.id.split('.').pop() ?? node.id, isCentre);
    label.position.y = radius + 2;
    group.add(label);
  }
  return group;
}

export function WalkGraph3D({ walk, arrangement, layoutVersion, onWalk, onHover, onArrange }: {
  walk: Walk;
  arrangement: Arrangement;
  /** Another number arranges the objects and the camera again. Moving an object does not. */
  layoutVersion: number;
  onWalk: (id: string) => void;
  onHover: (id: string | null) => void;
  onArrange: (id: string, place: Point) => void;
}) {
  const containerRef = useRef<HTMLDivElement>(null);
  const graphRef = useRef<ForceGraph3DInstance | null>(null);
  const handlersRef = useRef({ onWalk, onHover, onArrange });
  handlersRef.current = { onWalk, onHover, onArrange };
  const arrangementRef = useRef(arrangement);
  arrangementRef.current = arrangement;
  const draggedRef = useRef<{ id: string; from: Point } | null>(null);
  const [failed, setFailed] = useState(false);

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
      .linkColor((link) => (link as { inCycle?: boolean }).inCycle ? '#ff6b6b' : '#6fa8c9')
      .linkOpacity(0.5)
      .linkWidth(0.6)
      .linkDirectionalArrowLength(5)
      .linkDirectionalArrowRelPos(0.75)
      .cooldownTime(Infinity) // positions come from placeNodes, the simulation only moves the objects there
      .onNodeClick((node) => handlersRef.current.onWalk((node as GraphNode).id))
      .onNodeHover((node) => {
        container.style.cursor = node ? 'pointer' : 'grab';
        handlersRef.current.onHover(node ? (node as GraphNode).id : null);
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
          handlersRef.current.onWalk(node.id);
        }
      });
    (graph.controls() as { zoomToCursor: boolean }).zoomToCursor = true;
    graph.d3Force('charge', null);
    graph.d3Force('center', null);
    graphRef.current = graph;

    const observer = new ResizeObserver(() => graph.width(container.clientWidth).height(container.clientHeight));
    observer.observe(container);
    const stopFlying = enableFlying(graph, container);
    return () => {
      stopFlying();
      observer.disconnect();
      graph._destructor();
      graphRef.current = null;
    };
  }, []);

  useEffect(() => {
    const graph = graphRef.current;
    if (!graph) return;

    const places = placeNodes(walk.nodes);
    for (const [id, place] of Object.entries(arrangementRef.current)) if (places.has(id)) places.set(id, place);
    const previous = new Map((graph.graphData().nodes as GraphNode[]).map((n) => [n.id, n]));
    // New objects come out of the one that was clicked
    const origin = previous.get(walk.nodes[0].id);
    const nodes = walk.nodes.map((node): GraphNode => {
      const from = previous.get(node.id) ?? origin;
      return { ...node, x: from?.x ?? 0, y: from?.y ?? 0, z: from?.z ?? 0 };
    });
    const starts = nodes.map((n) => ({ x: n.x!, y: n.y!, z: n.z! }));

    const labelled = new Set(walk.nodes.slice(0, nodes.length <= MAX_LABELS ? MAX_LABELS : LABELS_AMONG_MANY).map((n) => n.id));
    graph.nodeThreeObject((node) => createObject(node as GraphNode, labelled.has((node as GraphNode).id)));
    graph.linkOpacity(walk.links.length > 150 ? 0.2 : 0.5);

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
      links: walk.links.map(({ from, to, inCycle }) => ({ source: from, target: to, inCycle })),
    });

    // Among many objects, stay close to the centre instead of showing everything tiny
    const near = walk.nodes.filter((n) => nodes.length <= 60 || Math.abs(n.level) <= 1).map((n) => places.get(n.id)!);
    const camera = graph.camera() as PerspectiveCamera;
    const { position, target } = frame(near, camera.fov, graph.width() / graph.height());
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

  if (failed) {
    return (
      <div className="h-full flex items-center justify-center text-sm text-text-muted">
        This computer cannot show 3D graphics. Use the Dep Explorer instead.
      </div>
    );
  }
  return <div ref={containerRef} className="absolute inset-0 overflow-hidden" />;
}
