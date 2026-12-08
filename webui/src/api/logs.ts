import { ApiError, api, rawRequest } from './client'
import type { LogLevel, LogPage, RawLogPage } from './types'

export type LogBatch = LogPage | RawLogPage

export const isRaw = (batch: LogBatch): batch is RawLogPage => 'encoding' in batch

export interface LogQueryOptions {
  source?: string
  cursor?: string
  limit?: number
  tail?: number
  tail_bytes?: number
  min_level?: LogLevel
  events?: string | string[]
  request_id?: string
  account_id?: string
  q?: string
}

/** Builds query params for `/logs` and `/logs/stream`, enforcing contract mutual exclusions. */
export function buildLogQuery(options: LogQueryOptions): Record<string, string | number | undefined> {
  const events = Array.isArray(options.events) ? options.events.filter(Boolean).join(',') : options.events
  const hasExplicitCursor = options.cursor !== undefined && options.cursor !== '' && options.cursor !== '0'
  const isJournal = !options.source
  const useTail = isJournal && !hasExplicitCursor && options.tail !== undefined
  const useTailBytes = !isJournal && !hasExplicitCursor && options.tail_bytes !== undefined
  return {
    source: options.source || undefined,
    cursor: !useTail && !useTailBytes && options.cursor !== undefined && options.cursor !== '' ? options.cursor : undefined,
    limit: options.limit,
    tail: useTail ? options.tail : undefined,
    tail_bytes: useTailBytes ? options.tail_bytes : undefined,
    min_level: options.min_level || undefined,
    events: events || undefined,
    request_id: options.request_id || undefined,
    account_id: options.account_id || undefined,
    q: options.q || undefined,
  }
}

export async function readLogs(options: LogQueryOptions & { signal?: AbortSignal } = {}): Promise<LogBatch> {
  return api.get<LogBatch>('/logs', {
    query: buildLogQuery(options),
    signal: options.signal,
  })
}

export interface ReadLogStreamOptions extends LogQueryOptions {
  cursor?: string
  signal: AbortSignal
  onOpen?: () => void
  onBatch: (batch: LogBatch, cursor: string) => void
}

/**
 * Reads `/logs/stream` with an authenticated fetch (EventSource cannot send an
 * Authorization header). SSE frames may be split across network chunks, so
 * input is buffered until a blank line. Resolves with the last handled cursor
 * when the server closes the stream.
 */
export async function readLogStream(options: ReadLogStreamOptions): Promise<string> {
  let cursor = options.cursor ?? ''
  const hasExplicitCursor = cursor !== '' && cursor !== '0'
  const isJournal = !options.source
  const useTail = isJournal && !hasExplicitCursor && options.tail !== undefined
  const useTailBytes = !isJournal && !hasExplicitCursor && options.tail_bytes !== undefined

  const headers: Record<string, string> = { Accept: 'text/event-stream' }
  if (!useTail && !useTailBytes && cursor !== '') headers['Last-Event-ID'] = cursor

  const query = buildLogQuery({
    ...options,
    cursor: undefined,
    limit: options.limit ?? 500,
    tail: useTail ? options.tail : undefined,
    tail_bytes: useTailBytes ? options.tail_bytes : undefined,
  })

  const response = await rawRequest('GET', '/logs/stream', {
    query,
    headers,
    signal: options.signal,
  })
  if (!response.body) throw new ApiError('浏览器不支持流式读取', 0, 'stream_unsupported')
  options.onOpen?.()
  const reader = response.body.getReader()
  const decoder = new TextDecoder()
  let buffered = ''
  try {
    for (;;) {
      const { value, done } = await reader.read()
      buffered += done ? decoder.decode() : decoder.decode(value, { stream: true })
      buffered = buffered.replace(/\r\n/g, '\n')
      let end: number
      while ((end = buffered.indexOf('\n\n')) >= 0) {
        const frame = buffered.slice(0, end)
        buffered = buffered.slice(end + 2)
        let id: string | undefined
        let event = 'message'
        const data: string[] = []
        for (const line of frame.split('\n')) {
          if (line.startsWith('id:')) id = line.slice(3).trim()
          else if (line.startsWith('event:')) event = line.slice(6).trim()
          else if (line.startsWith('data:')) data.push(line.slice(5).replace(/^ /, ''))
        }
        if (event === 'logs' && data.length) {
          const batch = JSON.parse(data.join('\n')) as LogBatch
          const next = id ?? batch.next_cursor
          options.onBatch(batch, next)
          cursor = next
        }
      }
      if (done) return cursor
    }
  } finally {
    await reader.cancel().catch(() => {})
    reader.releaseLock()
  }
}

/** Base64 → bytes without going through a lossy string decode. */
export function base64ToBytes(data: string): Uint8Array {
  const binary = atob(data)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}
