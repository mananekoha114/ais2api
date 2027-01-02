import { describe, expect, it } from 'vitest'
import {
  accountBackendSummary,
  accountProxySummary,
  accountState,
  cooldownReason,
  exhaustedModels,
  failoverPolicyLabel,
  formatTokensWan,
  proxyStatusMeta,
  quotaCell,
  quotaProblem,
  quotaResetText,
  quotaSourceText,
  tierBadge,
} from './accounts'
import type { ProxyPoolStatus } from '../api/types'
import { formatRelative, formatTime, formatTimestamp } from './format'

// The backend stores INT64_MAX as the deadline of permission cooldowns; after
// JSON parsing it is far outside the JavaScript Date range.
const FOREVER = JSON.parse('9223372036854775807') as number
const NOW = 1_800_000_000

describe('indefinite cooldown deadlines', () => {
  it('formats without throwing', () => {
    expect(formatTimestamp(FOREVER)).toBe('无限期')
    expect(formatTime(FOREVER)).toBe('无限期')
    expect(formatRelative(FOREVER, NOW)).toBe('无限期')
  })

  it('marks a global permission cooldown as needing manual recovery', () => {
    const state = accountState({ id: 'a', failures: [{ model: '*', until: FOREVER, count: 1 }] }, NOW)
    expect(state).toMatchObject({ tone: 'critical', available: false, text: '权限受限' })
  })

  it('keeps timed quota cooldowns as ordinary cooldowns', () => {
    expect(accountState({ id: 'a', failures: [{ model: '*', until: NOW + 3600, count: 0 }] }, NOW)).toMatchObject({
      tone: 'caution',
      available: false,
    })
    expect(accountState({ id: 'a', failures: [{ model: 'gemini-pro', until: NOW + 60, count: 0 }] }, NOW)).toMatchObject({
      available: true,
      text: '1 个模型冷却',
    })
    expect(accountState({ id: 'a', failures: [{ model: '*', until: NOW - 1, count: 2 }] }, NOW).available).toBe(true)
  })

  it('tells the owner to accept pending AI Studio terms', () => {
    const failures = [{ model: '*', until: NOW + 3600, count: 1, kind: 'terms_required' }]
    expect(accountState({ id: 'a', failures }, NOW)).toMatchObject({ tone: 'critical', available: false, text: '需同意条款' })
    expect(cooldownReason('terms_required')).toBe('需同意条款')
    expect(cooldownReason('something_new')).toBe('something_new')
  })
})

describe('accountBackendSummary', () => {
  it('shows effective backend and temporary 6-hour switch state for auto accounts', () => {
    expect(accountBackendSummary({ id: 'a', backend: 'camoufox', effective_backend: 'camoufox' }, NOW).text).toBe('Camoufox')
    expect(accountBackendSummary({ id: 'a', backend: 'auto', effective_backend: 'camoufox' }, NOW).text).toBe('自动（Firefox）（Camoufox）')
    const switched = accountBackendSummary(
      { id: 'a', backend: 'auto', effective_backend: 'spidermonkey', backend_switched_until: NOW + 3600 },
      NOW,
    )
    expect(switched.text).toBe('自动（Firefox） → SpiderMonkey')
    expect(switched.title).toContain('已临时切换至 SpiderMonkey')
    expect(
      accountBackendSummary(
        { id: 'a', backend: 'auto', effective_backend: 'camoufox', backend_switched_until: NOW - 1 },
        NOW,
      ).text,
    ).toBe('自动（Firefox）（Camoufox）')
  })
})

describe('subscription tier badge', () => {
  it('names confirmed tiers and notes the plus allowance', () => {
    expect(tierBadge({ id: 'a', benefit_tier: 'ultra' })).toMatchObject({ text: 'Ultra', known: true })
    expect(tierBadge({ id: 'a', benefit_tier: 'plus' }).title).toContain('额度与 Free 相同')
    expect(tierBadge({ id: 'a', benefit_tier: 'free' }).text).toBe('Free')
  })

  it('stays unknown until a page confirms the tier', () => {
    expect(tierBadge({ id: 'a' })).toMatchObject({ text: '等级未知', known: false })
    expect(tierBadge({ id: 'a', benefit_tier: '' }).known).toBe(false)
  })
})

describe('daily quota formatting', () => {
  it('shows tokens in units of 万 and cells as used / limit', () => {
    expect(formatTokensWan(6)).toBe('6')
    expect(formatTokensWan(12_345)).toBe('1.2 万')
    expect(formatTokensWan(15_000_000)).toBe('1,500 万')
    expect(quotaCell(4, 50)).toBe('4 / 50')
    expect(quotaCell(4, null)).toBe('4')
    expect(quotaCell(150_000, 5_000_000, formatTokensWan)).toBe('15 万 / 500 万')
  })

  it('lists spent models and the next reset', () => {
    const account = {
      id: 'a',
      daily_usage: [
        { model: 'm-a', requests: 50, tokens: 0, request_limit: 50, token_limit: 1000, exhausted: true },
        { model: 'm-b', requests: 1, tokens: 0, request_limit: null, token_limit: null, exhausted: false },
      ],
    }
    expect(exhaustedModels(account).map((row) => row.model)).toEqual(['m-a'])
    expect(exhaustedModels({ id: 'b' })).toEqual([])
    expect(quotaResetText(undefined, NOW)).toBe('')
    expect(quotaResetText(NOW + 7200, NOW)).toBe(`下次重置 ${formatTimestamp(NOW + 7200)}（2 小时后）`)
  })

  it('describes where the quota table came from', () => {
    const status = {
      refreshing: false,
      error: '',
      source: { url: '', fetched_at: 0, attempted_at: 0, error: '', published_at: '2026-11-23T00:00:00Z', models: 10, embedded: true },
      models: {},
    }
    expect(quotaSourceText(null)).toBe('正在读取额度数据…')
    expect(quotaSourceText(status)).toBe(
      `数据版本 ${formatTimestamp(Date.parse('2026-11-23T00:00:00Z') / 1000)} · 10 个模型 · 内置快照 · 尚未联网检查`,
    )
    // A failed download is reported from the source; the request and service errors come first.
    expect(quotaProblem(null)).toBe('')
    expect(quotaProblem(status)).toBe('')
    const failed = { ...status, source: { ...status.source, error: 'quota_http_404', attempted_at: NOW } }
    expect(quotaProblem(failed)).toBe('quota_http_404')
    expect(quotaProblem({ ...failed, error: 'quota_snapshot_invalid' })).toBe('quota_snapshot_invalid')
    expect(quotaProblem(failed, '网络错误')).toBe('网络错误')
    expect(quotaSourceText({ ...status, source: { ...status.source, embedded: false, fetched_at: NOW, attempted_at: NOW } })).toContain(
      `GitHub 获取于 ${formatTimestamp(NOW)} · 上次检查 ${formatTimestamp(NOW)}`,
    )
  })
})

describe('proxy pool summary helpers', () => {
  const poolEnabled: ProxyPoolStatus = {
    enabled: true,
    failover_policy: 'sticky_failover',
    health_check_interval_seconds: 300,
    proxies: [
      {
        id: 'us-1',
        name: 'US West',
        url_redacted: 'http://***@proxy-us.example.com:8080',
        has_credentials: true,
        enabled: true,
        relay: null,
        status: 'healthy',
        consecutive_failures: 0,
        last_checked_at: NOW,
        last_success_at: NOW,
        last_latency_ms: 42,
        unhealthy_until: 0,
        last_error: '',
        bound_accounts: 2,
      },
      {
        id: 'jp-1',
        name: '',
        url_redacted: 'socks5://proxy-jp.example.com:1080',
        has_credentials: false,
        enabled: true,
        relay: true,
        status: 'healthy',
        consecutive_failures: 0,
        last_checked_at: NOW,
        last_success_at: NOW,
        last_latency_ms: 65,
        unhealthy_until: 0,
        last_error: '',
        bound_accounts: 1,
      },
    ],
  }

  const poolDisabled: ProxyPoolStatus = {
    ...poolEnabled,
    enabled: false,
  }

  it('maps proxy node health states and failover policies', () => {
    expect(proxyStatusMeta('healthy')).toEqual({ tone: 'success', text: '健康' })
    expect(proxyStatusMeta('degraded')).toEqual({ tone: 'caution', text: '降级' })
    expect(proxyStatusMeta('unhealthy')).toEqual({ tone: 'critical', text: '不可用' })
    expect(proxyStatusMeta('missing')).toEqual({ tone: 'critical', text: '节点缺失' })
    expect(proxyStatusMeta('disabled')).toEqual({ tone: 'neutral', text: '已禁用' })
    expect(failoverPolicyLabel('strict')).toBe('严格单 IP 绑定')
    expect(failoverPolicyLabel('sticky_failover')).toBe('粘性故障切换')
  })

  it('stays hidden when proxy fields are absent or pool is disabled on unpinned global accounts', () => {
    expect(accountProxySummary({ id: 'a' }, poolEnabled)).toBeNull()
    expect(
      accountProxySummary(
        { id: 'a', proxy_id: '', proxy_pinned: false, effective_proxy_id: 'global', proxy_status: 'global' },
        poolDisabled,
      ),
    ).toBeNull()
  })

  it('formats pinned, auto, unhealthy, failover, direct, and global proxy exits', () => {
    expect(
      accountProxySummary(
        { id: 'a', proxy_id: 'us-1', proxy_pinned: false, effective_proxy_id: 'us-1', proxy_status: 'healthy' },
        poolEnabled,
      ),
    ).toMatchObject({ tone: 'success', label: 'US West (us-1)', tag: '自动', statusTag: '', isFailover: false })

    expect(
      accountProxySummary(
        { id: 'b', proxy_id: 'us-1', proxy_pinned: true, effective_proxy_id: 'us-1', proxy_status: 'unhealthy' },
        poolEnabled,
      ),
    ).toMatchObject({ tone: 'critical', label: 'US West (us-1)', tag: '固定', statusTag: '不可用', isFailover: false })

    const failover = accountProxySummary(
      { id: 'c', proxy_id: 'us-1', proxy_pinned: true, effective_proxy_id: 'jp-1', proxy_status: 'healthy' },
      poolEnabled,
    )
    expect(failover).toMatchObject({
      tone: 'success',
      label: 'US West (us-1) → jp-1',
      tag: '故障切换',
      statusTag: '',
      isFailover: true,
    })

    expect(
      accountProxySummary(
        { id: 'd', proxy_id: 'direct', proxy_pinned: true, effective_proxy_id: 'direct', proxy_status: 'direct' },
        poolDisabled,
      ),
    ).toMatchObject({ tone: 'neutral', label: '直连', tag: '固定', isFailover: false })

    expect(
      accountProxySummary(
        { id: 'e', proxy_id: 'global', proxy_pinned: true, effective_proxy_id: 'global', proxy_status: 'global' },
        poolEnabled,
      ),
    ).toMatchObject({ tone: 'neutral', label: '全局代理', tag: '固定', isFailover: false })

    expect(
      accountProxySummary(
        { id: 'f', proxy_id: '', proxy_pinned: false, effective_proxy_id: '', proxy_status: 'unassigned' },
        poolEnabled,
      ),
    ).toMatchObject({ tone: 'neutral', label: '未分配', tag: '自动', isFailover: false })

    // Even when /proxies failed to load (poolStatus === null), falling back to global
    // while bound to a pool entry means the pool is disabled, never sticky failover.
    expect(
      accountProxySummary(
        { id: 'g', proxy_id: 'us-1', proxy_pinned: true, effective_proxy_id: 'global', proxy_status: 'global' },
        null,
      ),
    ).toMatchObject({
      tone: 'neutral',
      label: '全局代理',
      tag: '池未启用 · 已绑定 us-1',
      isFailover: false,
    })
  })
})
