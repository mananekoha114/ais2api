// Shapes returned by the ais2api management API (schemas/management.openapi.json).
// Most responses allow additional properties, so every field is optional unless
// the backend guarantees it.

export interface ApiErrorBody {
  error?: { code?: number | string; message?: string; status?: string; reason?: string; type?: string }
}

export interface Status {
  running?: boolean
  version?: string
  build_mode?: 'release' | 'dev'
  logging_healthy?: boolean
  pending_logs?: number
  uptime_seconds?: number
  active?: boolean
  active_generation_account_id?: string | null
  queued?: number
  connections?: number
  ready?: boolean
  /** What this installation still uses that a later release removes. */
  deprecations?: Deprecation[]
  verification?: string
  debug_logging_active?: boolean
  debug_logging_remaining_seconds?: number
}

/** Deprecated compatibility field; currently always empty. */
export interface Deprecation {
  code: string
  default_backend?: boolean
  accounts?: boolean
}

export interface Cooldown {
  model: string
  until: number
  count: number
  /** Why the account cooled down: auth, permission_temporary, login_expired, terms_required, … */
  kind?: string
}

export interface Account {
  id: string
  name?: string
  email?: string
  auth_user?: string
  disabled?: boolean
  expired?: boolean
  failures?: Cooldown[]
  /** A Firefox identity is saved for the current seed. */
  firefox_identity?: boolean
  /** Stored browser backend; empty only before the account settles. */
  backend?: AccountBackend | ''
  /** Gateway currently serving the account. */
  effective_backend?: 'camoufox' | 'spidermonkey' | ''
  /** Unix seconds until an automatic 6-hour failover switch expires. */
  backend_switched_until?: number
  /** Stored per-account browser identity; empty timezone/locale follow the host. */
  fingerprint?: { seed: number; timezone: string; locale: string }
  /** Subscription tier the account's page last confirmed; empty until known. */
  benefit_tier?: BenefitTier | ''
  /** Unix seconds of that confirmation; 0 when unknown. */
  benefit_tier_at?: number
  /** Today's (Pacific quota day) estimate: the tier's limited models, then any other model used today. */
  daily_usage?: DailyUsage[]
  /** Bound proxy pool entry id (or reserved 'direct'/'global' when pinned), or empty string when unbound. */
  proxy_id?: string
  /** True when proxy_id was explicitly pinned by the administrator; false for automatic sticky assignment or unbound accounts. */
  proxy_pinned?: boolean
  /** Effective proxy target currently serving this account ('direct', 'global', a pool entry id, or ''). */
  effective_proxy_id?: string
  /** Effective proxy routing and health state for this account. */
  proxy_status?: AccountProxyStatus
}

export type ProxyFailoverPolicy = 'strict' | 'sticky_failover'

export type ProxyNodeHealthStatus = 'unknown' | 'healthy' | 'degraded' | 'unhealthy' | 'disabled'

export type AccountProxyStatus =
  | 'direct'
  | 'global'
  | 'unassigned'
  | 'unknown'
  | 'healthy'
  | 'degraded'
  | 'unhealthy'
  | 'disabled'
  | 'missing'

export interface ProxyPoolEntry {
  id: string
  name: string
  url: string
  enabled: boolean
  relay: boolean | null
}

export interface ProxyPoolConfig {
  enabled?: boolean
  failover_policy?: ProxyFailoverPolicy
  health_check_interval_seconds?: number
  health_check_timeout_seconds?: number
  health_check_url?: string
  failure_threshold?: number
  recovery_seconds?: number
  proxies?: ProxyPoolEntry[]
}

export interface ProxyNodeStatus {
  id: string
  name: string
  url_redacted: string
  has_credentials: boolean
  enabled: boolean
  relay: boolean | null
  status: ProxyNodeHealthStatus
  consecutive_failures: number
  last_checked_at: number
  last_success_at: number
  last_latency_ms: number
  unhealthy_until: number
  last_error: string
  bound_accounts: number
}

export interface ProxyPoolStatus {
  enabled: boolean
  failover_policy: ProxyFailoverPolicy
  health_check_interval_seconds: number
  proxies: ProxyNodeStatus[]
}

export interface ProxyPoolDiagnosticsSummary {
  enabled: boolean
  failover_policy: ProxyFailoverPolicy
  count: number
  enabled_count: number
  healthy_count: number
  unhealthy_count: number
}

/** One model's use during the current Pacific quota day. */
export interface DailyUsage {
  model: string
  requests: number
  tokens: number
  /** Null when the tier has no known limit for the model. */
  request_limit: number | null
  token_limit: number | null
  /** A daily 429 or the estimate says the allowance is spent; such accounts are tried last. */
  exhausted: boolean
}

export type AccountBackend = 'auto' | 'camoufox' | 'spidermonkey'

/** Subscription tiers GetAiStudioBenefitTier names. */
export type BenefitTier = 'free' | 'plus' | 'pro' | 'ultra'

/** Daily Playground allowance of one tier for one model. */
export interface TierLimit {
  requests: number
  tokens: number
}

/** GET /quotas and POST /quotas/refresh. */
export interface QuotaStatus {
  refreshing: boolean
  offline?: boolean
  error: string
  source: {
    url: string
    fetched_at: number
    attempted_at: number
    error: string
    published_at: string
    models: number
    /** Never downloaded: the build's embedded snapshot is in use. */
    embedded: boolean
    /** Configured with an empty URL so remote refreshes are disabled. */
    offline?: boolean
  }
  /** Effective table; a tier missing from `tiers` has no known limit, null cannot use the model. */
  models: Record<string, { origin: 'catalog' | 'config'; tiers: Partial<Record<BenefitTier, TierLimit | null>> }>
}

/** GET/PATCH /accounts/{id}/fingerprint and POST .../regenerate. */
export interface FingerprintView {
  seed: number
  platform: string
  backend: AccountBackend
  /** Gateway that serves the account now. */
  effective_backend: 'camoufox' | 'spidermonkey'
  /** Unix seconds until an automatic 6-hour failover switch expires. */
  backend_switched_until?: number
  identity: 'firefox'
  firefox_identity_saved: boolean
  /** Whether this build includes the experimental SpiderMonkey backend. */
  spidermonkey_available?: boolean
  /** Stored overrides; empty means "follow this computer". */
  timezone: string
  locale: string
  effective_timezone: string
  effective_locale: string
  host_timezone: string
  host_locale: string
}

export interface Rotation {
  preferred_account_id?: string | null
  next_account_id?: string | null
  active_generation_account_id?: string | null
  accounts?: Account[]
  /** Unix seconds of the next daily quota reset (midnight Pacific time). */
  quota_resets_at?: number
}

export interface Operation<R = Record<string, unknown>> {
  operation_id: string
  status: 'queued' | 'done' | 'failed'
  result?: R
  error?: { status?: number; code?: string; message?: string }
}

export interface ProbeResult {
  account_id: string
  status?: string
  email?: string
  ready?: boolean
  login?: boolean
  identityAmbiguous?: boolean
  regionBlocked?: boolean
  error?: { status?: number; code?: string; message?: string }
}

export interface Model {
  name?: string
  displayName?: string
  description?: string
  source?: string
  inputTokenLimit?: number
  outputTokenLimit?: number
  supportedGenerationMethods?: string[]
  [key: string]: unknown
}

export interface ModelCatalog {
  models: Model[]
  source: 'saved' | 'configured' | 'none'
  account_id: string | null
  saved_at: number | null
}

export interface StatRecord {
  account: string
  model: string
  success: number
  failure: number
  usage?: Record<string, unknown>
}
export interface UsageTotal {
  success: number
  failure: number
  priced: number
  unpriced: number
  amount_nano: number
  known_amount_nano: number
  partially_priced: number
  usage: Record<string, number>
}
export interface UsageGroup extends UsageTotal { account: string; model: string }
export interface UsageSummary {
  records: UsageGroup[]
  totals: UsageTotal
  legacy_records: StatRecord[]
  scope: 'lifetime' | 'filtered'
  since: number
  detail_since: number
}
/** One UTC-aligned server bucket; only non-empty buckets are returned. */
export interface UsageBucket extends UsageTotal { start: number }
export interface UsageTimeseries {
  bucket_seconds: 900 | 1800 | 3600
  from: number
  to: number
  since: number
  detail_since: number
  buckets: UsageBucket[]
}
export interface PriceQuote {
  model: string
  source: string
  fetched_at: number
  currency: 'USD'
  supported: boolean
  tiers: { above_tokens: number; input_pico: number | null; output_pico: number | null; cache_pico: number | null }[]
}
export interface RequestCost {
  status: 'priced' | 'unpriced'
  reason: string
  amount_nano: number | null
  currency: 'USD'
  quote?: Partial<PriceQuote>
  above_tokens?: number
  lines?: { kind: string; tokens: number; rate_pico: number | null; amount_nano: number }[]
}
export interface RequestEstimate extends RequestCost {
  known_amount_nano: number | null
  unpriced_attempts: number
}
export type RequestStatus = 'queued' | 'running' | 'finishing' | 'succeeded' | 'failed' | 'cancelled' | 'interrupted'
export interface RequestRecord {
  id: string
  endpoint: 'chat_completions' | 'responses' | 'messages' | 'gemini'
  created_at: number
  ended_at: number | null
  model: string
  requested_model: string
  account: string
  stream: boolean
  status: RequestStatus
  http_status: number | null
  generation_completed: boolean
  delivery_completed: boolean
  error: string
  finish_reason: string
  queue_ms: number | null
  first_token_ms: number | null
  generation_ms: number | null
  duration_ms: number | null
  initial_prompt_tokens?: number
  usage: Record<string, number>
  cost: RequestEstimate
  attempt_count: number
}
export interface RequestDetail extends Omit<RequestRecord, 'attempt_count'> {
  settings: Record<string, number | boolean | string | Record<string, number | boolean | string>>
  attempts: {
    kind?: 'initial' | 'retry' | 'continuation' | 'continuation_retry'
    account: string; started_at: number; ended_at: number | null; completed: boolean
    finish_reason: string; error: string; usage: Record<string, number>; cost: RequestCost
  }[]
}
export interface RequestPage {
  records: RequestRecord[]
  total: number
  snapshot: number
  next_cursor: number | null
  since: number
  detail_since: number
}
export interface PriceStatus {
  currency: 'USD'
  refreshing: boolean
  offline?: boolean
  error: string
  sources: {
    source: string
    url: string
    fetched_at: number
    attempted_at: number
    error: string
    models: number
    // ISO 8601 time the catalog was scraped from Google's pricing page.
    published_at: string
    // Never downloaded yet: prices come from the snapshot built into this version.
    embedded: boolean
    // Configured with an empty URL so remote refreshes are disabled.
    offline?: boolean
  }[]
}

export interface Key {
  id: string
  name?: string
  created?: number
  source?: 'config' | 'managed' | string
}

export interface KeyList {
  source?: string
  configured?: boolean
  config_key_configured?: boolean
  keys: Key[]
}

export interface KeyCreated {
  id: string
  name: string
  secret: string
  created: number
}

export type SafetyThreshold =
  | 'OFF'
  | 'BLOCK_NONE'
  | 'BLOCK_ONLY_HIGH'
  | 'BLOCK_MEDIUM_AND_ABOVE'
  | 'BLOCK_LOW_AND_ABOVE'
  | 'UNSET'

export interface DownloadsConfig {
  github_mirror?: string
}

export interface CatalogsConfig {
  pricing_url?: string
  quota_url?: string
}

export interface Limits {
  request_bytes?: number
  object_bytes?: number
  relay_bytes?: number
  queue_size?: number
  queue_seconds?: number
  response_header_seconds?: number
  generation_seconds?: number
  stream_idle_seconds?: number
  max_attempts?: number
  max_continuation_retries?: number
  max_connections?: number
  http_read_seconds?: number
  admission_memory_bytes?: number
  tool_registry_size?: number
}

export interface CooldownConfig {
  enabled?: boolean
  rate_limit_minute_seconds?: number
  rate_limit_model_seconds?: number
  rate_limit_day_seconds?: number
  daily_reset_cooldown_enabled?: boolean
  permission_seconds?: number
  auth_seconds?: number
  terms_seconds?: number
  respect_retry_after?: boolean
  probe_interval_seconds?: number
  congestion_window_seconds?: number
}

export type LogLevel = 'debug' | 'info' | 'warn' | 'error'

export type HttpAuditMode = 'off' | 'errors' | 'all'

export interface LoggingConfig {
  level?: LogLevel
  http_audit?: HttpAuditMode
  rotate_mb?: number
  keep_files?: number
  mirror_to_service_log?: boolean
}

export interface DebugLoggingState {
  active: boolean
  started_at_ms: number
  expires_at_ms: number
  duration_seconds: number
  remaining_seconds: number
  effective_level: LogLevel
  configured_level: LogLevel
  effective_http_audit: HttpAuditMode
  configured_http_audit: HttpAuditMode
}

export type DebugLoggingRequest =
  | { enabled: true; duration_minutes: number; duration_seconds?: never }
  | { enabled: true; duration_seconds: number; duration_minutes?: never }
  | { enabled: true; duration_minutes?: never; duration_seconds?: never }
  | { enabled: false; duration_minutes?: never; duration_seconds?: never }

export interface Config {
  version?: number
  bind?: string
  port?: number
  api_key?: string
  cookie_import_key?: string
  cookie_import_max_accounts?: number
  cookie_import_timeout_seconds?: number
  data_dir?: string
  default_account_backend?: AccountBackend | string
  browser_executable?: string
  proxy?: string
  browser_proxy_relay?: boolean
  headless?: boolean
  ignore_unsupported_parameters?: boolean
  search_model_drop_functions?: boolean
  expose_search_variants?: boolean
  default_safety_threshold?: SafetyThreshold | string
  continuation_retry_enabled?: boolean
  browser_idle_seconds?: number
  backend_failover_seconds?: number
  nonstream_keepalive_seconds?: number
  request_retention_days?: number
  model_aliases?: Record<string, string>
  configured_models?: Array<string | Record<string, unknown>>
  model_defaults?: Record<string, unknown>
  /** Per-model replacements of the tier quota catalog. */
  tier_quotas?: Record<string, Partial<Record<BenefitTier, TierLimit | null>>>
  limits?: Limits
  cooldown?: CooldownConfig
  logging?: LoggingConfig
  downloads?: DownloadsConfig
  catalogs?: CatalogsConfig
  proxy_pool?: ProxyPoolConfig
  admin_key?: string
  admin_http_enabled?: boolean
  admin_origins?: string[]
  api_origins?: string[]
}

export type ConfigPatch = Config

export interface ConfigView {
  config: Config
  saved_config?: Config
  config_file: string
  restart_required: boolean
}

export interface ConfigSaved {
  saved: boolean
  applied: boolean
  restart_required: boolean
}

export type LogSourceKind = 'service' | 'browser' | 'raw_journal'

export interface LogSource {
  id: string
  bytes: number
  modified?: number
  kind?: LogSourceKind
}

export interface JournalEntry {
  cursor: string
  record: Record<string, unknown> & {
    timestamp?: number
    event?: string
    id?: string
    level?: LogLevel | string
  }
}

export interface LogPage {
  entries: JournalEntry[]
  next_cursor: string
  has_more: boolean
  oldest_cursor?: string
}

export interface RawLogPage {
  source: string
  cursor?: string
  next_cursor: string
  has_more: boolean
  truncated_head?: boolean
  encoding: 'base64'
  data: string
}

export interface Capabilities {
  api_version?: string
  logs?: {
    tail_mode?: boolean
    server_filter?: boolean
    push?: boolean
    [key: string]: unknown
  }
  [key: string]: unknown
}

/** Per-backend counters: totals since `since`, plus the last 7 UTC days and today (`last_at` in Unix seconds). */
export interface BackendEventCount {
  total: number
  last_7_days: number
  today: number
  last_at: number
}

/** GET /diagnostics → events. Cleared together with the usage statistics. */
export interface BackendEvents {
  /** Unix seconds of the last statistics reset. */
  since?: number
  backends?: Record<string, Record<string, BackendEventCount>>
}

/** GET /diagnostics → browser: safe adapter state, never page data or cookies. */
export interface BrowserDiagnostics {
  status?: string
  phase?: string
  bridgeSource?: string
  bridgeSha256?: string
  running?: boolean
  isolatedContext?: boolean
  templateCaptured?: boolean
  modelDiscovery?: 'not_loaded' | 'live_rpc' | string
  chunkBytes?: number
  /** Last cookie write-back result: saved | unchanged | failed | not_attempted. */
  cookieRefresh?: string
  /** Identity the running browser process was launched with. */
  fingerprint?: { seed: number; platform: string; timezone: string; locale: string } | null
  /** How the browser reaches the configured proxy, and the relay's latest upstream failure. */
  proxy?: { mode: 'none' | 'direct' | 'relay' | string; relayError?: string }
}

/** GET /diagnostics → runtime: sanitized engine and model availability (no filesystem paths). */
export interface RuntimeSummary {
  build_mode: 'release' | 'dev'
  browser_configured: boolean
  browser_exists: boolean
  backends_needed: Array<'camoufox' | 'spidermonkey' | string>
  fpgen_model: {
    tag: string
    source: 'embedded' | 'setup' | string
    state: string
  }
  camoufox: {
    source: '' | 'bundle' | 'setup' | 'browser_executable' | string
    pinned: string | null
    state: string
    setup_needed: boolean
  }
  spidermonkey: {
    available: boolean
    state: string
    setup_needed: boolean
  }
}

/** GET /diagnostics response payload. */
export interface DiagnosticsResponse {
  version?: string
  build_mode?: 'release' | 'dev'
  status?: Status
  config?: ConfigView
  stats?: { records?: unknown[] }
  logs?: { sources?: LogSource[] }
  browser?: BrowserDiagnostics
  runtime?: RuntimeSummary
  events?: BackendEvents
  proxy_pool?: ProxyPoolDiagnosticsSummary
  debug_logging?: DebugLoggingState
  google_verified?: boolean
}
