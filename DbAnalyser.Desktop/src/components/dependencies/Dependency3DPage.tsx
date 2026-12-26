import { useMemo, useState } from 'react';
import { useStore } from '../../hooks/useStore';
import { useAnalyzer } from '../../hooks/useAnalyzer';
import { useObjectNavigation } from '../../hooks/useObjectNavigation';
import { AnalyzerLoader } from '../shared/AnalyzerLoader';
import { OBJECT_TYPE_COLORS } from '../../api/types';
import { loadArrangement, saveArrangement } from './arrangements';
import { buildAdjacency, buildImpact, buildWalk, type WalkNode } from './dependencyWalk';
import { WalkGraph3D } from './WalkGraph3D';

const shortName = (fullName: string) => fullName.split('.').pop() ?? fullName;

function Dot({ type }: { type: string }) {
  return <span className="w-2 h-2 rounded-full flex-shrink-0" style={{ backgroundColor: OBJECT_TYPE_COLORS[type] ?? '#90a4ae' }} />;
}

function ImpactGroup({ title, nodes, selected, onSelect }: {
  title: string;
  nodes: WalkNode[];
  selected: string | null;
  onSelect: (id: string) => void;
}) {
  if (nodes.length === 0) return null;
  return (
    <section>
      <h3 className="text-xs font-semibold text-text-primary mb-1">{title} ({nodes.length})</h3>
      <ul>
        {nodes.map(({ id, type, level }) => (
          <li key={id}>
            <button
              title={`${id} (${type}, ${-level} step${level === -1 ? '' : 's'} away)`}
              onClick={() => onSelect(id)}
              className={`w-full flex items-center gap-2 px-1.5 py-1 rounded text-left text-xs hover:bg-bg-hover ${id === selected ? 'bg-bg-hover text-text-primary' : 'text-text-secondary'}`}
            >
              <Dot type={type} />
              <span className="truncate">{shortName(id)}</span>
              <span className="ml-auto text-text-muted">{-level}</span>
            </button>
          </li>
        ))}
      </ul>
    </section>
  );
}

function Dependency3DInner() {
  const rels = useStore((s) => s.result!.relationships!);
  const { openDetail, openInCode } = useObjectNavigation();
  const [path, setPath] = useState<string[]>([]);
  const [depth, setDepth] = useState(2);
  const [query, setQuery] = useState('');
  const [hovered, setHovered] = useState<string | null>(null);
  const [selected, setSelected] = useState<string | null>(null);
  const [showImpact, setShowImpact] = useState(false);
  const [layoutVersion, setLayoutVersion] = useState(0);
  const [moves, setMoves] = useState(0);
  const database = useStore((s) => [s.serverName, s.databaseName].filter(Boolean).join('/'));

  const adjacency = useMemo(() => buildAdjacency(rels.dependencies, rels.viewDependencies), [rels]);
  const connections = (name: string) => (adjacency.uses.get(name)?.size ?? 0) + (adjacency.usedBy.get(name)?.size ?? 0);
  const names = useMemo(
    () => [...adjacency.types.keys()].sort((a, b) => connections(b) - connections(a)),
    [adjacency],
  );

  // Start at the object with the most connections, also when another database was loaded meanwhile
  const known = path.filter((name) => adjacency.types.has(name));
  const trail = known.length > 0 ? known : [names[0]];
  const centre = trail[trail.length - 1];
  const impact = useMemo(() => showImpact ? buildImpact(adjacency, centre) : null, [adjacency, centre, showImpact]);
  const nearby = useMemo(() => buildWalk(adjacency, centre, depth), [adjacency, centre, depth]);
  const walk = impact ?? nearby;

  const arrangement = useMemo(() => loadArrangement(database, centre), [database, centre, moves]);
  const arrange = (next: typeof arrangement) => {
    saveArrangement(database, centre, next);
    setMoves((m) => m + 1);
  };

  const suggestions = query.trim()
    ? names.filter((n) => n.toLowerCase().includes(query.trim().toLowerCase())).slice(0, 15)
    : [];
  const goTo = (next: string[]) => {
    setHovered(null);
    setSelected(null);
    setPath(next);
  };
  const walkTo = (name: string) => {
    if (name !== centre) goTo([...trail, name]);
  };
  const startAt = (name: string) => {
    setQuery('');
    goTo([name]);
  };
  const current = selected && adjacency.types.has(selected) ? selected : centre;
  const toggleImpact = () => {
    if (!showImpact) walkTo(current);
    setSelected(null);
    setShowImpact(!showImpact);
  };

  const shown = hovered ?? current;
  const shownType = adjacency.types.get(shown) ?? 'Unknown';
  const types = [...new Set(walk.nodes.map((n) => n.type))];
  const canOpenDetail = ['Table', 'View'].includes(adjacency.types.get(current) ?? '');
  const button = 'px-2 py-1 text-xs rounded border border-border bg-bg-card text-text-secondary hover:text-text-primary hover:bg-bg-hover disabled:opacity-40 disabled:pointer-events-none';

  return (
    <div className="flex flex-col gap-3 h-[calc(100vh-104px)] overflow-hidden">
      <div className="flex items-center gap-4 shrink-0">
        <h2 className="text-lg font-semibold text-text-primary">3D Explorer</h2>
        <div className="relative flex-1 max-w-md">
          <input
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && suggestions.length > 0) startAt(suggestions[0]);
              if (e.key === 'Escape') setQuery('');
            }}
            placeholder="Start at another object..."
            className="w-full bg-bg-card border border-border rounded px-3 py-1.5 text-sm text-text-primary placeholder:text-text-muted focus:border-accent focus:outline-none"
          />
          {suggestions.length > 0 && (
            <div className="absolute top-full left-0 right-0 mt-1 bg-bg-card border border-border rounded shadow-lg z-10 max-h-60 overflow-y-auto">
              {suggestions.map((name) => (
                <button key={name} onClick={() => startAt(name)} className="w-full flex items-center gap-2 px-3 py-2 text-left hover:bg-bg-hover text-sm">
                  <Dot type={adjacency.types.get(name)!} />
                  <span className="text-text-primary truncate">{name}</span>
                  <span className="ml-auto text-xs text-text-muted">{connections(name)} conn</span>
                </button>
              ))}
            </div>
          )}
        </div>
        <label className="flex items-center gap-1.5 text-xs text-text-secondary">
          Depth:
          <select value={depth} disabled={showImpact} title={showImpact ? 'What breaks? always shows all steps' : undefined} onChange={(e) => setDepth(Number(e.target.value))} className="bg-bg-card border border-border rounded px-2 py-1 text-xs text-text-primary">
            {[1, 2, 3, 4, 5].map((d) => <option key={d} value={d}>{d} step{d > 1 ? 's' : ''}</option>)}
          </select>
        </label>
      </div>

      <div className="flex items-center gap-2 shrink-0 min-w-0">
        <button className={button} disabled={trail.length < 2} onClick={() => goTo(trail.slice(0, -1))}>← Back</button>
        <nav aria-label="Path" className="flex items-center gap-1 text-xs overflow-x-auto min-w-0 flex-1 whitespace-nowrap">
          {trail.map((name, i) => (
            <span key={i} className="flex items-center gap-1">
              {i > 0 && <span className="text-text-muted">→</span>}
              <button
                title={name}
                onClick={() => goTo(trail.slice(0, i + 1))}
                className={i === trail.length - 1 ? 'font-semibold text-text-primary' : 'text-accent hover:text-accent-hover'}
              >
                {shortName(name)}
              </button>
            </span>
          ))}
        </nav>
        <button
          className={`${button} ${showImpact ? '!text-severity-warning !border-severity-warning' : ''}`}
          title={`Show everything that a change of ${current} can reach`}
          aria-pressed={showImpact}
          onClick={toggleImpact}
        >
          What breaks?
        </button>
        <button className={button} title={`Make ${current} the centre`} disabled={current === centre} onClick={() => walkTo(current)}>Go there</button>
        <button className={button} title="Bring all objects back into the picture" onClick={() => setLayoutVersion((v) => v + 1)}>Fit view</button>
        <button
          className={button}
          title="Put the objects you moved back to their automatic place"
          disabled={Object.keys(arrangement).length === 0}
          onClick={() => { arrange({}); setLayoutVersion((v) => v + 1); }}
        >
          Reset layout
        </button>
        <button className={button} disabled={!canOpenDetail} onClick={() => openDetail(current)}>Details</button>
        <button className={button} onClick={() => openInCode(current)}>Open in Code</button>
      </div>

      <div className="flex-1 min-h-0 flex gap-3">
      <div className="flex-1 min-w-0 border border-border rounded-lg relative overflow-hidden">
        <WalkGraph3D
          walk={walk}
          selected={selected}
          showImpact={showImpact}
          arrangement={arrangement}
          layoutVersion={layoutVersion}
          onSelect={setSelected}
          onWalk={walkTo}
          onHover={setHovered}
          onArrange={(id, place) => arrange({ ...arrangement, [id]: place })}
        />
        <div className="absolute top-3 left-3 pointer-events-none bg-bg-card/90 border border-border rounded px-3 py-2 text-xs text-text-secondary space-y-0.5">
          {impact ? (
            <>
              <p>What a change of <b>{shortName(centre)}</b> can reach</p>
              {impact.mayBreak.length > 0 && <p style={{ color: 'rgb(255, 180, 84)' }}>Orange lines: used in code</p>}
              {impact.onlyKey.length > 0 && <p>Grey lines: only a foreign key</p>}
            </>
          ) : (
            <>
              <p>↑ Above: what <b>{shortName(centre)}</b> uses ({adjacency.uses.get(centre)?.size ?? 0})</p>
              <p>↓ Below: what depends on it ({adjacency.usedBy.get(centre)?.size ?? 0})</p>
              {walk.links.some((l) => l.inCycle) && <p className="text-severity-error">Red lines: objects that depend on each other</p>}
            </>
          )}
          {walk.hidden > 0 && <p className="text-severity-warning">{walk.hidden} more objects are not shown.{impact ? ' The list has all of them.' : depth > 1 && ' Reduce the depth.'}</p>}
        </div>
        <div className="absolute bottom-3 left-3 pointer-events-none bg-bg-card/90 border border-border rounded px-3 py-2 text-xs">
          <p className="flex items-center gap-2 text-text-primary font-medium"><Dot type={shownType} />{shown}</p>
          <p className="text-text-muted">
            {shownType} · uses {adjacency.uses.get(shown)?.size ?? 0} · used by {adjacency.usedBy.get(shown)?.size ?? 0}
          </p>
        </div>
      </div>
      {impact && (
        <aside aria-label="What breaks?" className="w-64 shrink-0 border border-border rounded-lg bg-bg-card p-3 flex flex-col gap-3 text-xs">
          <div className="flex-1 min-h-0 overflow-y-auto space-y-3">
            {impact.mayBreak.length + impact.onlyKey.length === 0 && (
              <p className="text-text-secondary">Nothing in this database is known to use {shortName(centre)}.</p>
            )}
            <ImpactGroup title="May break" nodes={impact.mayBreak} selected={selected} onSelect={setSelected} />
            <ImpactGroup title="Only a foreign key" nodes={impact.onlyKey} selected={selected} onSelect={setSelected} />
          </div>
          <p className="text-text-muted">
            The number is how many steps it is away. SQL that is put together at run time and programs outside the database may be missing here.
          </p>
        </aside>
      )}
      </div>

      <div className="flex flex-wrap items-center gap-x-6 gap-y-1 shrink-0 text-xs text-text-muted">
        <p className="flex gap-3">
          {types.map((type) => <span key={type} className="flex items-center gap-1"><Dot type={type} />{type}</span>)}
        </p>
        <p className="ml-auto">Object: hover for its name, click to select, double-click to go there, drag to move · Picture: drag to rotate, right drag to shift, wheel to zoom · WASD, QE to fly (Shift: faster)</p>
      </div>
    </div>
  );
}

export default function Dependency3DPage() {
  const { status, error, progress, refresh } = useAnalyzer('relationships');
  const rels = useStore((s) => s.result?.relationships);

  return (
    <AnalyzerLoader status={status} error={error} onRefresh={refresh} analyzerName="relationships" progress={progress}>
      {rels && rels.dependencies.length > 0 ? (
        <Dependency3DInner />
      ) : (
        <p className="text-text-muted">No dependency data available.</p>
      )}
    </AnalyzerLoader>
  );
}
