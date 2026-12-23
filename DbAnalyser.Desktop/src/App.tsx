import { lazy, Suspense } from 'react';
import { Routes, Route, Navigate, useLocation } from 'react-router-dom';
import { useStore } from './hooks/useStore';
import { AppShell } from './components/layout/AppShell';
import { ErrorBoundary } from './components/layout/ErrorBoundary';
import { ConnectionPage } from './components/connect/ConnectionPage';
import { DashboardPage } from './components/dashboard/DashboardPage';
import { DependenciesPage } from './components/dependencies/DependenciesPage';
import { ErdPage } from './components/erd/ErdPage';
import { LineagePage } from './components/lineage/LineagePage';
import { SchemaPage } from './components/schema/SchemaPage';
import { ProfilingPage } from './components/profiling/ProfilingPage';
import { RelationshipsPage } from './components/relationships/RelationshipsPage';
import { QualityPage } from './components/quality/QualityPage';
import { IndexingPage } from './components/indexing/IndexingPage';
import { UsagePage } from './components/usage/UsagePage';
import { AiPage } from './components/ai/AiPage';
import { CodePage } from './components/code/CodePage';
import { CodeSearchPage } from './components/code/CodeSearchPage';
import { QueryPage } from './components/query/QueryPage';
import { DependencyExplorerPage } from './components/dependencies/DependencyExplorerPage';

// Loads the 3D library only when it is needed
const Dependency3DPage = lazy(() => import('./components/dependencies/Dependency3DPage'));

export default function App() {
  const sessionId = useStore((s) => s.sessionId);
  const { pathname } = useLocation();

  if (!sessionId) {
    return <ConnectionPage />;
  }

  return (
    <AppShell>
      <ErrorBoundary resetKey={pathname}>
      <Routes>
        <Route path="/" element={<Navigate to="/dashboard" replace />} />
        <Route path="/dashboard" element={<DashboardPage />} />
        <Route path="/dependencies" element={<DependenciesPage />} />
        <Route path="/dep-explorer" element={<DependencyExplorerPage />} />
        <Route path="/dep-3d" element={<Suspense fallback={<p className="text-text-muted">Loading 3D view...</p>}><Dependency3DPage /></Suspense>} />
        <Route path="/erd" element={<ErdPage />} />
        <Route path="/lineage" element={<LineagePage />} />
        <Route path="/schema" element={<SchemaPage />} />
        <Route path="/profiling" element={<ProfilingPage />} />
        <Route path="/relationships" element={<RelationshipsPage />} />
        <Route path="/quality" element={<QualityPage />} />
        <Route path="/indexing" element={<IndexingPage />} />
        <Route path="/usage" element={<UsagePage />} />
        <Route path="/code" element={<CodePage />} />
        <Route path="/code-search" element={<CodeSearchPage />} />
        <Route path="/query" element={<QueryPage />} />
        <Route path="/ai" element={<AiPage />} />
      </Routes>
      </ErrorBoundary>
    </AppShell>
  );
}
