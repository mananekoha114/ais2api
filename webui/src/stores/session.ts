import { computed, reactive } from 'vue'

const STORAGE_KEY = 'ais2api.session'

interface Persisted {
  baseUrl: string
  adminKey: string
}

export const session = reactive({
  /** Backend origin, e.g. http://127.0.0.1:18451. Empty = same origin. */
  baseUrl: '',
  adminKey: '',
  remember: false,
  /** Set when the backend rejected the stored key, shown on the sign-in page. */
  expiredReason: '',
  /**
   * The service still uses the default management password, so every route
   * except the password change is refused. Derived from the server (auth check
   * or a 403 admin_password_change_required), never persisted.
   */
  mustChangePassword: false,
})

type StorageKind = 'local' | 'session'

function getStorage(kind: StorageKind): Storage | null {
  try {
    return kind === 'local' ? globalThis.localStorage : globalThis.sessionStorage
  } catch {
    return null
  }
}

function readStorage(kind: StorageKind, key: string): string | null {
  try {
    return getStorage(kind)?.getItem(key) ?? null
  } catch {
    return null
  }
}

function writeStorage(kind: StorageKind, key: string, value: string): void {
  try {
    getStorage(kind)?.setItem(key, value)
  } catch {
    /* ignore restricted or full Web Storage */
  }
}

function removeStorage(kind: StorageKind, key: string): void {
  try {
    getStorage(kind)?.removeItem(key)
  } catch {
    /* ignore restricted Web Storage */
  }
}

function parseValidBaseUrl(value: unknown): string {
  if (typeof value !== 'string') return ''
  const trimmed = value.trim()
  if (!trimmed) return ''
  try {
    const url = new URL(trimmed)
    if (url.protocol !== 'http:' && url.protocol !== 'https:') return ''
    return url.origin
  } catch {
    return ''
  }
}

function load() {
  for (const [kind, remember] of [
    ['local', true],
    ['session', false],
  ] as const) {
    const raw = readStorage(kind, STORAGE_KEY)
    if (!raw) continue
    try {
      const value = JSON.parse(raw) as Partial<Persisted>
      if (!value || typeof value !== 'object') {
        removeStorage(kind, STORAGE_KEY)
        continue
      }
      session.baseUrl = parseValidBaseUrl(value.baseUrl)
      session.adminKey = typeof value.adminKey === 'string' ? value.adminKey : ''
      session.remember = remember
      return
    } catch {
      removeStorage(kind, STORAGE_KEY)
    }
  }
}
load()

// The last backend address is remembered even after signing out, so the
// sign-in form can prefill it.
const LAST_URL_KEY = 'ais2api.lastBaseUrl'
export const lastBaseUrl = (): string => readStorage('local', LAST_URL_KEY) ?? ''

export const isSignedIn = computed(() => session.adminKey.length > 0)

export function normalizeBaseUrl(value: string): string {
  const trimmed = value.trim()
  if (!trimmed) return ''
  const url = new URL(/^https?:\/\//i.test(trimmed) ? trimmed : `http://${trimmed}`)
  return url.origin
}

export function signIn(baseUrl: string, adminKey: string, remember: boolean) {
  session.baseUrl = baseUrl
  session.adminKey = adminKey
  session.remember = remember
  session.expiredReason = ''
  const payload = JSON.stringify({ baseUrl, adminKey } satisfies Persisted)
  removeStorage('local', STORAGE_KEY)
  removeStorage('session', STORAGE_KEY)
  writeStorage(remember ? 'local' : 'session', STORAGE_KEY, payload)
  writeStorage('local', LAST_URL_KEY, baseUrl)
}

export function signOut(reason = '') {
  session.adminKey = ''
  session.expiredReason = reason
  session.mustChangePassword = false
  removeStorage('local', STORAGE_KEY)
  removeStorage('session', STORAGE_KEY)
}

/** Human-readable backend label for the title bar. */
export const backendLabel = computed(() => {
  if (session.baseUrl) {
    try {
      return new URL(session.baseUrl).host || session.baseUrl
    } catch {
      return session.baseUrl
    }
  }
  return `${location.host}（同源）`
})
