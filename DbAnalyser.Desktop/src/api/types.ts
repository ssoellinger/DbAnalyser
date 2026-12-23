// ── Analysis Result ──────────────────────────────────────────────────────────

export interface AnalysisResult {
  databaseName: string;
  analyzedAt: string;
  schema: DatabaseSchema | null;
  profiles: TableProfile[] | null;
  relationships: RelationshipMap | null;
  qualityIssues: QualityIssue[] | null;
  usageAnalysis: UsageAnalysis | null;
  indexRecommendations: IndexRecommendation[] | null;
  /** Why index usage or suggestions are missing. */
  indexingNotice?: string | null;
  indexInventory: IndexInventoryItem[] | null;
  isServerMode: boolean;
  databases: string[];
  failedDatabases: DatabaseError[];
}

export interface DatabaseError {
  databaseName: string;
  error: string;
}

// ── Schema ──────────────────────────────────────────────────────────────────

export interface DatabaseSchema {
  databaseName: string;
  tables: TableInfo[];
  views: ViewInfo[];
  storedProcedures: StoredProcedureInfo[];
  functions: FunctionInfo[];
  triggers: TriggerInfo[];
  synonyms: SynonymInfo[];
  sequences: SequenceInfo[];
  userDefinedTypes: UserDefinedTypeInfo[];
  jobs: JobInfo[];
}

export interface TableInfo {
  schemaName: string;
  tableName: string;
  databaseName?: string;
  fullName: string;
  columns: ColumnInfo[];
  indexes: IndexInfo[];
  foreignKeys: ForeignKeyInfo[];
}

export interface ColumnInfo {
  name: string;
  dataType: string;
  maxLength: number | null;
  precision: number | null;
  scale: number | null;
  isNullable: boolean;
  isPrimaryKey: boolean;
  isIdentity: boolean;
  isComputed: boolean;
  defaultValue: string | null;
  ordinalPosition: number;
}

export interface IndexInfo {
  name: string;
  type: string;
  isUnique: boolean;
  isClustered: boolean;
  columns: string[];
  includedColumns?: string[] | null;
  /** Condition of an index on only some of the rows. */
  filter?: string | null;
}

export interface ForeignKeyInfo {
  name: string;
  fromSchema: string;
  fromTable: string;
  fromColumn: string;
  toSchema: string;
  toTable: string;
  toColumn: string;
  deleteRule: string;
  updateRule: string;
  fromDatabase?: string;
  toDatabase?: string;
}

export interface ViewInfo {
  schemaName: string;
  viewName: string;
  databaseName?: string;
  fullName: string;
  definition: string;
  columns: ColumnInfo[];
}

export interface StoredProcedureInfo {
  schemaName: string;
  procedureName: string;
  databaseName?: string;
  fullName: string;
  definition: string;
  lastModified: string | null;
}

export interface FunctionInfo {
  schemaName: string;
  functionName: string;
  databaseName?: string;
  fullName: string;
  functionType: string;
  definition: string;
  lastModified: string | null;
}

export interface TriggerInfo {
  schemaName: string;
  triggerName: string;
  databaseName?: string;
  fullName: string;
  parentTable: string;
  parentFullName: string;
  triggerType: string;
  triggerEvents: string;
  isEnabled: boolean;
  definition: string;
}

export interface SynonymInfo {
  schemaName: string;
  synonymName: string;
  databaseName?: string;
  fullName: string;
  baseObjectName: string;
}

export interface SequenceInfo {
  schemaName: string;
  sequenceName: string;
  databaseName?: string;
  fullName: string;
  dataType: string;
  currentValue: number;
  increment: number;
  minValue: number;
  maxValue: number;
  isCycling: boolean;
}

export interface UserDefinedTypeInfo {
  schemaName: string;
  typeName: string;
  databaseName?: string;
  fullName: string;
  baseType: string;
  isTableType: boolean;
  isNullable: boolean;
  maxLength: number | null;
  definition?: string | null;
}

export interface JobInfo {
  jobName: string;
  description: string;
  isEnabled: boolean;
  steps: JobStepInfo[];
  lastRunDate: string | null;
  scheduleDescription: string | null;
  definition?: string | null;
}

export interface JobStepInfo {
  stepId: number;
  stepName: string;
  subsystemType: string;
  databaseName: string | null;
  command: string;
}

// ── Profiling ───────────────────────────────────────────────────────────────

export interface TableProfile {
  schemaName: string;
  tableName: string;
  databaseName?: string;
  fullName: string;
  rowCount: number;
  isTooLarge?: boolean;
  columnProfiles: ColumnProfile[];
}

export interface ColumnProfile {
  columnName: string;
  dataType: string;
  totalCount: number;
  nullCount: number;
  /** Missing for types whose values are not counted. */
  distinctCount?: number | null;
  minValue: string | null;
  maxValue: string | null;
  nullPercentage: number;
}

// ── Relationships ───────────────────────────────────────────────────────────

export interface RelationshipMap {
  explicitRelationships: ForeignKeyInfo[];
  implicitRelationships: ImplicitRelationship[];
  dependencies: TableDependency[];
  viewDependencies: ObjectDependency[];
}

export interface ImplicitRelationship {
  fromSchema: string;
  fromTable: string;
  fromColumn: string;
  toSchema: string;
  toTable: string;
  toColumn: string;
  confidence: number;
  reason: string;
  fromDatabase?: string;
  toDatabase?: string;
}

export interface TableDependency {
  schemaName: string;
  tableName: string;
  databaseName?: string;
  fullName: string;
  objectType: string;
  externalDatabase: string | null;
  isExternal: boolean;
  dependsOn: string[];
  referencedBy: string[];
  transitiveImpact: string[];
  directConnections: number;
  importanceScore: number;
}

export interface ObjectDependency {
  fromSchema: string;
  fromName: string;
  fromType: string;
  toSchema: string;
  toName: string;
  toType: string;
  toDatabase: string | null;
  detectedVia: string | null;
  isCrossDatabase: boolean;
  toFullName: string;
  fromDatabase?: string;
  fromFullName: string;
}

// ── Quality ─────────────────────────────────────────────────────────────────

export type IssueSeverity = 'info' | 'warning' | 'error';

export interface QualityIssue {
  category: string;
  severity: IssueSeverity;
  objectName: string;
  description: string;
  recommendation: string | null;
}

// ── Usage ────────────────────────────────────────────────────────────────────

export type UsageLevel = 'active' | 'low' | 'unused' | 'unknown';

export interface ObjectUsage {
  objectName: string;
  objectType: string;
  databaseName?: string;
  usageLevel: UsageLevel;
  score: number;
  evidence: string[];
}

export interface UsageAnalysis {
  serverStartTime: string | null;
  serverUptimeDays: number | null;
  notice?: string | null;
  objects: ObjectUsage[];
}

// ── Indexing ─────────────────────────────────────────────────────────────────

export interface IndexRecommendation {
  category: string;
  severity: string;
  schemaName: string;
  tableName: string;
  description: string;
  recommendation: string | null;
  impactScore: number | null;
  equalityColumns: string | null;
  inequalityColumns: string | null;
  includeColumns: string | null;
  indexName: string | null;
  userSeeks: number | null;
  userScans: number | null;
  userLookups: number | null;
  userUpdates: number | null;
  databaseName?: string;
}

export interface IndexInventoryItem {
  schemaName: string;
  tableName: string;
  indexName: string;
  indexType: string;
  isUnique: boolean;
  isClustered: boolean;
  columns: string;
  /** Counts are missing when the database does not keep them or the user may not read them. */
  userSeeks?: number | null;
  userScans?: number | null;
  userLookups?: number | null;
  userUpdates?: number | null;
  sizeKB: number;
  databaseName?: string;
}

// ── Save / Open (.dba) ─────────────────────────────────────────────────────

export interface DbaFile {
  version: 1;
  savedAt: string;
  appVersion: string;
  metadata: {
    serverName: string | null;
    databaseName: string | null;
    isServerMode: boolean;
    /** Missing in files of older versions. */
    providerType?: string;
    analyzerStatus: Record<AnalyzerName, AnalyzerStatus>;
  };
  result: AnalysisResult;
}

// ── Analyzer Names ──────────────────────────────────────────────────────────

export type AnalyzerName = 'schema' | 'profiling' | 'relationships' | 'quality' | 'usage' | 'indexing';

export type AnalyzerStatus = 'idle' | 'loading' | 'loaded' | 'error';

// ── API DTOs ────────────────────────────────────────────────────────────────

export interface ConnectResult {
  sessionId: string;
  databaseName: string | null;
  isServerMode: boolean;
  serverName: string | null;
}

export interface AnalysisProgress {
  step: string;
  current: number;
  total: number;
  status: string;
  percentage: number;
}

// ── AI ───────────────────────────────────────────────────────────────────────

export interface AiProviderConfig {
  type: 'anthropic' | 'openai';
  baseUrl: string;
  model: string;
  apiKey: string;
}

export interface AiMessage {
  role: 'user' | 'assistant';
  content: string;
}

// ── Query Execution ─────────────────────────────────────────────────────────

export interface QueryResultSet {
  columns: string[];
  rows: (string | number | boolean | null)[][];
  totalRowsReturned: number;
  truncated: boolean;
  /** Positions of the columns with binary values, which are written as 0x00FF. */
  binaryColumns?: number[] | null;
  /** Positions of the columns with numbers that are too long for JavaScript, which are written as text. */
  longNumberColumns?: number[] | null;
}

export interface QueryResponse {
  resultSets: QueryResultSet[];
  elapsedMs: number;
  error?: string | null;
  messages?: string[] | null;
  executionPlan?: string | null;
}

export interface QueryHistoryEntry {
  sql: string;
  executedAt: string;
  elapsedMs: number;
  rowCount: number;
  error?: string | null;
  database?: string | null;
}

// ── Object type colors (matching HTML report) ───────────────────────────────

export const OBJECT_TYPE_COLORS: Record<string, string> = {
  Table: '#e94560',
  View: '#4ecca3',
  Procedure: '#f0a500',
  Function: '#bb86fc',
  Trigger: '#ff7043',
  Synonym: '#78909c',
  Sequence: '#42a5f5',
  Type: '#ab47bc',
  Job: '#26a69a',
  External: '#ff6b6b',
};
