import { create } from 'zustand';
import type { HubConnection } from '@microsoft/signalr';
import type { AnalysisResult, AnalysisProgress, AnalyzerName, AnalyzerStatus, DbaFile } from '../api/types';
import { api, createSignalRConnection, onProgress } from '../api/client';

export interface ConnectionHistoryEntry {
  server: string;
  port: string;
  database: string;
  authMode: 'windows' | 'sql';
  providerType: string;
  timestamp: string;
  /** Missing in entries of older versions, which always trusted the certificate. */
  trustCertificate?: boolean;
  encryptedUsername?: string;
  encryptedPassword?: string;
}

const ALL_ANALYZERS: AnalyzerName[] = ['schema', 'profiling', 'relationships', 'quality', 'usage', 'indexing'];

// Which result fields map to which analyzer
function analyzerStatusFromResult(result: AnalysisResult | null): Record<AnalyzerName, AnalyzerStatus> {
  if (!result) return { schema: 'idle', profiling: 'idle', relationships: 'idle', quality: 'idle', usage: 'idle', indexing: 'idle' };
  return {
    schema: result.schema ? 'loaded' : 'idle',
    profiling: result.profiles ? 'loaded' : 'idle',
    relationships: result.relationships ? 'loaded' : 'idle',
    quality: result.qualityIssues ? 'loaded' : 'idle',
    usage: result.usageAnalysis ? 'loaded' : 'idle',
    indexing: result.indexRecommendations ? 'loaded' : 'idle',
  };
}

/** After an error PostgreSQL only allows to roll back, which is shown as failed. */
export interface OpenTransaction { database: string; hasFailed?: boolean }

interface AppState {
  // Connection
  sessionId: string | null;
  databaseName: string | null;
  isServerMode: boolean;
  serverName: string | null;
  providerType: string;
  isConnecting: boolean;
  connectionError: string | null;

  // Analysis
  result: AnalysisResult | null;
  progress: AnalysisProgress | null;

  // Per-analyzer status
  analyzerStatus: Record<AnalyzerName, AnalyzerStatus>;
  analyzerErrors: Record<string, string | null>;
  analyzerAbortControllers: Record<string, AbortController | null>;

  // SignalR
  signalRConnection: HubConnection | null;
  signalRConnectionId: string | null;

  // File session
  isFileSession: boolean;
  loadedFilePath: string | null;

  /** The open transaction of the query editor. It lives on when another page is opened. */
  transaction: OpenTransaction | null;

  // UI
  sidebarCollapsed: boolean;
  searchOpen: boolean;
  detailPanelObject: string | null;
  detailPanelObjectType: string | null;
  aiPendingPrompt: string | null;
  aiExplainEnabled: boolean;

  // History
  connectionHistory: ConnectionHistoryEntry[];

  // Actions
  initSignalR: () => Promise<void>;
  setTransaction: (transaction: OpenTransaction | null) => void;
  setConnecting: (isConnecting: boolean) => void;
  setConnected: (sessionId: string, databaseName: string | null, isServerMode?: boolean, serverName?: string | null, providerType?: string) => void;
  setConnectionError: (error: string | null) => void;
  setProgress: (progress: AnalysisProgress | null) => void;
  setResult: (result: AnalysisResult) => void;
  mergeResult: (incoming: AnalysisResult) => void;
  runAnalyzer: (name: AnalyzerName, force?: boolean, database?: string) => Promise<void>;
  cancelAnalyzer: (name: AnalyzerName) => void;
  loadFromFile: (data: DbaFile, filePath: string) => void;
  disconnect: () => void;
  toggleSidebar: () => void;
  toggleSearch: () => void;
  openDetailPanel: (fullName: string, objectType: string) => void;
  closeDetailPanel: () => void;
  setAiPendingPrompt: (prompt: string | null) => void;
  toggleAiExplain: () => void;
  addToHistory: (fields: { server: string; port: string; database: string; authMode: 'windows' | 'sql'; username: string; password: string; trustCertificate?: boolean }, providerType: string) => Promise<void>;
  loadHistory: () => void;
}

export const useStore = create<AppState>((set, get) => ({
  sessionId: null,
  databaseName: null,
  isServerMode: false,
  serverName: null,
  providerType: 'sqlserver',
  isConnecting: false,
  connectionError: null,
  result: null,
  progress: null,
  analyzerStatus: { schema: 'idle', profiling: 'idle', relationships: 'idle', quality: 'idle', usage: 'idle', indexing: 'idle' },
  analyzerErrors: {},
  analyzerAbortControllers: {},
  signalRConnection: null,
  signalRConnectionId: null,
  isFileSession: false,
  loadedFilePath: null,
  transaction: null,
  sidebarCollapsed: false,
  searchOpen: false,
  detailPanelObject: null,
  detailPanelObjectType: null,
  aiPendingPrompt: null,
  aiExplainEnabled: false,
  connectionHistory: [],

  initSignalR: async () => {
    // Stop any existing connection
    const existing = get().signalRConnection;
    if (existing) {
      try { await existing.stop(); } catch { /* ignore */ }
    }

    const connection = createSignalRConnection();

    // Listen for progress events
    onProgress(connection, (progress) => {
      console.log('[SignalR] progress:', progress);
      get().setProgress(progress);
    });

    try {
      await connection.start();
      console.log('[SignalR] connected, connectionId:', connection.connectionId);
      set({ signalRConnection: connection, signalRConnectionId: connection.connectionId });
    } catch (err) {
      console.warn('SignalR connection failed, progress updates will be unavailable:', err);
      window.electronAPI?.log.warn('SignalR connection failed:', err instanceof Error ? err.message : String(err));
      set({ signalRConnection: null, signalRConnectionId: null });
    }
  },

  setTransaction: (transaction) => set({ transaction }),
  setConnecting: (isConnecting) => set({ isConnecting, connectionError: null }),
  setConnected: (sessionId, databaseName, isServerMode = false, serverName = null, providerType = 'sqlserver') => {
    const key = `dbanalyser-ai-explain-${(serverName ?? '').replace(/[^a-zA-Z0-9]/g, '_')}`;
    let aiExplainEnabled = false;
    try { const raw = localStorage.getItem(key); if (raw) aiExplainEnabled = JSON.parse(raw); } catch {}
    set({ sessionId, databaseName, isServerMode, serverName, providerType, isConnecting: false, connectionError: null, aiExplainEnabled, transaction: null });
  },
  setConnectionError: (error) => set({ connectionError: error, isConnecting: false }),
  setProgress: (progress) => set({ progress }),

  setResult: (result) =>
    set({
      result,
      progress: null,
      analyzerStatus: analyzerStatusFromResult(result),
    }),

  mergeResult: (incoming) => {
    const existing = get().result;
    const merged: AnalysisResult = existing ? {
      databaseName: incoming.databaseName || existing.databaseName,
      analyzedAt: incoming.analyzedAt || existing.analyzedAt,
      schema: incoming.schema ?? existing.schema,
      profiles: incoming.profiles ?? existing.profiles,
      relationships: incoming.relationships ?? existing.relationships,
      qualityIssues: incoming.qualityIssues ?? existing.qualityIssues,
      usageAnalysis: incoming.usageAnalysis ?? existing.usageAnalysis,
      indexRecommendations: incoming.indexRecommendations ?? existing.indexRecommendations,
      indexingNotice: incoming.indexRecommendations ? incoming.indexingNotice : existing.indexingNotice,
      indexInventory: incoming.indexInventory ?? existing.indexInventory,
      isServerMode: incoming.isServerMode || existing.isServerMode,
      databases: incoming.databases?.length ? incoming.databases : existing.databases,
      failedDatabases: incoming.failedDatabases ?? existing.failedDatabases,
    } : incoming;
    const newStatus = analyzerStatusFromResult(merged);
    const currentStatus = get().analyzerStatus;
    const controllers = get().analyzerAbortControllers;
    // Keep 'loading' only for analyzers that still have an active request. One that failed or was cancelled
    // stays so, because an idle one would start again by itself
    for (const key of ALL_ANALYZERS) {
      if (currentStatus[key] === 'loading' && controllers[key] != null) {
        newStatus[key] = 'loading';
      } else if (currentStatus[key] === 'error' && newStatus[key] === 'idle') {
        newStatus[key] = 'error';
      }
    }
    set({
      result: merged,
      analyzerStatus: newStatus,
    });
  },

  runAnalyzer: async (name, force, database) => {
    const { sessionId, signalRConnectionId, isFileSession } = get();
    if (!sessionId || isFileSession) return;

    // Abort any previous in-flight request for this analyzer
    const prev = get().analyzerAbortControllers[name];
    if (prev) prev.abort();

    const controller = new AbortController();

    console.log('[runAnalyzer]', name, 'signalRConnectionId:', signalRConnectionId, 'database:', database);

    set((s) => ({
      analyzerStatus: { ...s.analyzerStatus, [name]: 'loading' as AnalyzerStatus },
      analyzerErrors: { ...s.analyzerErrors, [name]: null },
      analyzerAbortControllers: { ...s.analyzerAbortControllers, [name]: controller },
      progress: null,
    }));

    try {
      const result = await api.runAnalyzer(sessionId, name, force, signalRConnectionId ?? undefined, database, controller.signal);
      set((s) => ({ analyzerAbortControllers: { ...s.analyzerAbortControllers, [name]: null } }));
      get().mergeResult(result);
    } catch (err) {
      if (err instanceof DOMException && err.name === 'AbortError') {
        // Not if a newer request has replaced this one. An idle analyzer would start again by itself
        if (get().analyzerAbortControllers[name] === controller) {
          set((s) => ({
            analyzerStatus: { ...s.analyzerStatus, [name]: (s.result && analyzerStatusFromResult(s.result)[name] === 'loaded' ? 'loaded' : 'error') as AnalyzerStatus },
            analyzerErrors: { ...s.analyzerErrors, [name]: 'Cancelled.' },
            analyzerAbortControllers: { ...s.analyzerAbortControllers, [name]: null },
            progress: null,
          }));
        }
        return;
      }
      const message = err instanceof Error ? err.message : 'Analysis failed';
      window.electronAPI?.log.error(`Analyzer '${name}' failed:`, message);
      set((s) => ({
        analyzerStatus: { ...s.analyzerStatus, [name]: 'error' as AnalyzerStatus },
        analyzerErrors: { ...s.analyzerErrors, [name]: message },
        analyzerAbortControllers: { ...s.analyzerAbortControllers, [name]: null },
      }));
    }
  },

  cancelAnalyzer: (name) => {
    const controller = get().analyzerAbortControllers[name];
    if (controller) controller.abort();
  },

  loadFromFile: (data, filePath) => {
    // Abort any in-flight work
    const controllers = get().analyzerAbortControllers;
    Object.values(controllers).forEach((c) => c?.abort());
    const connection = get().signalRConnection;
    if (connection) {
      connection.stop().catch(() => { /* ignore */ });
    }

    set({
      sessionId: 'file-session',
      databaseName: data.metadata.databaseName,
      isServerMode: data.metadata.isServerMode,
      serverName: data.metadata.serverName,
      providerType: data.metadata.providerType ?? 'sqlserver',
      isConnecting: false,
      connectionError: null,
      result: data.result,
      progress: null,
      analyzerStatus: data.metadata.analyzerStatus,
      analyzerErrors: {},
      analyzerAbortControllers: {},
      signalRConnection: null,
      signalRConnectionId: null,
      isFileSession: true,
      loadedFilePath: filePath,
    });
  },

  disconnect: () => {
    // Abort all in-flight analyzers
    const controllers = get().analyzerAbortControllers;
    Object.values(controllers).forEach((c) => c?.abort());

    const connection = get().signalRConnection;
    if (connection) {
      connection.stop().catch(() => { /* ignore */ });
    }
    set({
      sessionId: null,
      databaseName: null,
      isServerMode: false,
      serverName: null,
      providerType: 'sqlserver',
      result: null,
      progress: null,
      signalRConnection: null,
      signalRConnectionId: null,
      isFileSession: false,
      loadedFilePath: null,
      transaction: null,
      analyzerStatus: { schema: 'idle', profiling: 'idle', relationships: 'idle', quality: 'idle', usage: 'idle', indexing: 'idle' },
      analyzerErrors: {},
      analyzerAbortControllers: {},
    });
  },

  toggleSidebar: () => set((s) => ({ sidebarCollapsed: !s.sidebarCollapsed })),
  toggleSearch: () => set((s) => ({ searchOpen: !s.searchOpen })),
  openDetailPanel: (fullName, objectType) => set({ detailPanelObject: fullName, detailPanelObjectType: objectType }),
  closeDetailPanel: () => set({ detailPanelObject: null, detailPanelObjectType: null }),
  setAiPendingPrompt: (prompt) => set({ aiPendingPrompt: prompt }),
  toggleAiExplain: () => {
    const { aiExplainEnabled, serverName } = get();
    const next = !aiExplainEnabled;
    const key = `dbanalyser-ai-explain-${(serverName ?? '').replace(/[^a-zA-Z0-9]/g, '_')}`;
    try { localStorage.setItem(key, JSON.stringify(next)); } catch {}
    set({ aiExplainEnabled: next });
  },

  addToHistory: async (fields, providerType) => {
    // Encrypt credentials via Electron's safeStorage (OS credential store)
    let encryptedUsername: string | undefined;
    let encryptedPassword: string | undefined;
    if (fields.username) {
      encryptedUsername = (await window.electronAPI?.encrypt(fields.username)) ?? undefined;
    }
    if (fields.password) {
      encryptedPassword = (await window.electronAPI?.encrypt(fields.password)) ?? undefined;
    }

    const entry: ConnectionHistoryEntry = {
      server: fields.server,
      port: fields.port,
      database: fields.database,
      authMode: fields.authMode,
      providerType,
      timestamp: new Date().toISOString(),
      trustCertificate: fields.trustCertificate,
      encryptedUsername,
      encryptedPassword,
    };
    const dedupeKey = `${entry.server}|${entry.port}|${entry.database}|${entry.providerType}|${entry.authMode}`;
    const history = [entry, ...get().connectionHistory.filter(
      (h) => `${h.server}|${h.port}|${h.database}|${h.providerType}|${h.authMode}` !== dedupeKey
    )];
    set({ connectionHistory: history });
    try {
      localStorage.setItem('dbanalyser-history', JSON.stringify(history));
    } catch { /* ignore */ }
  },

  loadHistory: () => {
    try {
      const raw = localStorage.getItem('dbanalyser-history');
      if (raw) {
        const parsed = JSON.parse(raw) as Record<string, unknown>[];
        // Migration: discard old-format entries that stored connectionString
        const migrated = parsed.filter((h) => !('connectionString' in h)) as unknown as ConnectionHistoryEntry[];
        if (migrated.length !== parsed.length) {
          localStorage.setItem('dbanalyser-history', JSON.stringify(migrated));
        }
        set({ connectionHistory: migrated });
      }
    } catch { /* ignore */ }
  },
}));
