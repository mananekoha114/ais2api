// ==UserScript==
// @name         ais2api Cookie Import
// @namespace    https://github.com/mananekoha114/ais2api
// @version      1.2.0
// @description  Import AI Studio accounts with explicit consent and clear results.
// @author       Mana Nekoha
// @license      MPL-2.0
// @match        https://aistudio.google.com/*
// @run-at       document-idle
// @noframes
// @grant        GM_cookie
// @grant        GM_xmlhttpRequest
// @grant        GM_registerMenuCommand
// @grant        GM_getValue
// @grant        GM_setValue
// @grant        GM_deleteValue
// @connect      localhost
// @connect      127.0.0.1
// @connect      *
// ==/UserScript==

// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
(function () {
  'use strict';
  if (location.protocol !== 'https:' || location.hostname !== 'aistudio.google.com' || window.top !== window.self) return;
  const VERSION = '1.2.0';
  const DEFAULT_SERVER = 'http://127.0.0.1:18451';
  const DEFAULT_TIMEOUT_SEC = 300;
  const MIN_TIMEOUT_SEC = 30;
  const MAX_TIMEOUT_SEC = 900;
  const FORBIDDEN_HEADERS = new Set([
    'authorization', 'content-type', 'cookie', 'host', 'origin', 'referer',
    'content-length', 'connection', 'transfer-encoding'
  ]);

  let busy = false, activeOrigin = null, storageFailed = false;
  let operation = null, ticker = null, activeCancel = null;

  const I18N = Object.freeze({
    'zh-CN': Object.freeze({
      panelAria: 'ais2api 账号导入',
      headerTitle: 'ais2api · 账号导入',
      langToggle: 'EN',
      langAria: '切换为英文界面',
      collapse: '收起',
      serviceLabel: '服务地址',
      keyLabel: '导入密钥',
      keyPlaceholder: '在管理页「服务配置」中设置',
      rememberLabel: '在此设备记住这个服务的密钥与反代请求头',
      checkBtn: '检查服务',
      forgetBtn: '清除密钥',
      configLink: '打开服务配置',
      memoryHint: '勾选后存入本机脚本管理器；Cookie 不会保存。',
      modeLabel: '导入范围',
      modeCurrent: '当前账号',
      modeAll: '批量识别账号',
      modeHintCurrent: '自动跟随点击导入时的页面账号；必要时可在高级设置中指定。',
      modeHintAll: '从第一个登录账号依次识别，受服务端扫描数量和时间上限限制。',
      advancedSummary: '高级设置',
      authLabel: '账号索引（留空时跟随当前页面）',
      authPlaceholder: '自动',
      emailLabel: '预期邮箱（可选，用于确认身份）',
      prefixLabel: '账号名称前缀（可选，最多 128 字符）',
      prefixPlaceholder: '例如 work-',
      timeoutLabel: '等待超时（秒，30–900）',
      headersLabel: '反代自定义请求头（可选，每行 Name: Value）',
      headersPlaceholder: 'CF-Access-Client-Id: ...\nCF-Access-Client-Secret: ...',
      sendCookiesLabel: '发送反代站点 Cookie（仅 HTTPS）',
      pushBusy: '请稍候…',
      pushCurrent: '读取并导入当前账号',
      pushAll: '读取并批量导入',
      cancelBtn: '取消',
      ready: '准备就绪。点击导入后才会读取 Cookie。',
      accountsLink: '打开账号列表',
      detailsSummary: '读取详情与错误摘要',
      cookieNotRead: '尚未读取 Cookie。',
      cookieHealthSkip: '此检查不读取 Cookie。',
      cookieReading: '正在读取 Cookie。',
      cookieFallback: '来源：document.cookie。域、路径、有效期和安全属性未知，无法判断分区，不包含 HttpOnly Cookie；不能保证认证完整。',
      cookieGM: (count, partitioned, expired) =>
        '来源：GM_cookie；读取 ' + count + ' 项；排除分区 ' + partitioned + ' 项、过期 ' + expired + ' 项。管理器仍可能限制 HttpOnly 读取。',
      skippedHost: '服务端跳过来源未知项',
      skippedPartition: '服务端跳过分区项',
      copyBtn: '复制诊断摘要',
      copyAria: '诊断摘要',
      copyOk: '已复制。摘要不含 Cookie、密钥、邮箱或服务端原文。',
      copyFallback: '自动复制不可用，请复制下方已选中的摘要。',
      note: '导入验证登录身份；生成能力请在服务中另行检查。',
      bubbleText: '导入',
      bubbleAria: '打开 ais2api 账号导入',
      menuOpen: '显示 ais2api 导入面板',
      storageReadFail: '无法读取已保存设置，请检查管理器存储权限；可在本页重新填写。',
      storageWriteFail: '设置保存或清除失败；请检查脚本管理器的存储权限。当前页面仍可导入。',
      storageNeedServer: '请先填写有效的服务地址。',
      storageNeedKey: '请先填写导入密钥，再选择记住。',
      storageInvalidHeaders: '自定义请求头格式无效或包含禁止的保留头，无法保存。',
      storageRemembered: '已记住此服务的导入密钥与反代请求头。',
      storageForgotKeepInput: '已取消记住；当前页面的输入仍保留。',
      storageCleared: '此服务的导入密钥与反代请求头已清除。',
      serviceChanged: '服务地址已更改，请检查服务或开始导入。',
      elapsedWaiting: sec => '已等待 ' + sec + ' 秒',
      elapsedDone: sec => '用时 ' + sec + ' 秒',
      invalidServer: '请输入完整 HTTPS 服务地址，或本机 / 局域网 / Tailscale 地址（可附带反代子路径），例如 127.0.0.1:18451 或 https://example.com/ais2api；不要附带 .. 路径段、查询、片段或 URL 凭据。',
      invalidKey: '请填写有效的导入密钥；不要使用管理密码或 API 密钥。',
      invalidIndex: '账号索引须为最多 10 位的非负整数，留空可自动识别。',
      invalidEmail: '预期邮箱过长，请检查输入。',
      invalidPrefix: '账号名称前缀过长或包含控制字符（最多 128 字符）。',
      invalidTimeout: '等待超时须为 30 到 900 之间的整数秒。',
      invalidHeaders: '自定义请求头格式无效或包含禁止的保留头（如 Authorization、Cookie、Host、Sec-*、Proxy-* 等）。',
      checkingService: '正在检查服务连接…',
      serviceAlive: '服务可连接。导入密钥和 Google 账号会在实际导入时校验。',
      serviceCheckFailed: '未能确认服务可连接。请检查服务是否启动、地址及管理器的跨域连接权限。此检查没有读取 Cookie。',
      serviceCheckError: '连接检查出现异常，请复制诊断摘要并检查脚本管理器。',
      serviceCheckCancelled: '已取消服务检查。',
      readingCookies: '正在读取当前登录 Cookie…',
      noCookies: '没有可导入 Cookie，请先登录 AI Studio 并检查管理器权限。尚未发送请求，密钥已保留。',
      waitingService: (count, limited) =>
        '已读取 ' + count + ' 项，等待服务校验账号…' + (limited ? '\n当前读取能力受限，详情中可查看原因。' : ''),
      importSuccess: (count, truncated) =>
        '成功导入 / 更新 ' + count + ' 个账号。' + (truncated ? '\n已达到服务端扫描数量或时间上限，可能还有账号未被识别。' : ''),
      rejectedUnknown: code =>
        '服务端拒绝了导入请求（错误码 ' + code + '），账号未保存。请复制诊断摘要并查看服务日志。',
      keyKeptSuffix: '\n密钥输入已保留。',
      importUnconfirmed: '未能确认导入结果，可能已经导入。请先打开账号列表核对，再决定是否重试；也可复制诊断摘要。',
      importCancelledDispatched: '已取消导入。请求已发出，可能已经导入，请先打开账号列表核对，再决定是否重试。',
      importCancelledBeforeSend: '已取消导入，尚未发送请求，密钥已保留。',
      importErrorDispatched: '导入结果尚未确认，请先核对账号列表并复制诊断摘要。',
      importErrorBeforeSend: '读取 Cookie 时出现异常，尚未发送请求。请检查管理器权限，密钥已保留。',
      failures: Object.freeze({
        cookie_browser_not_configured: '后端未配置浏览器，请在程序目录执行 ais2api doctor。',
        cookie_browser_launch: '后端浏览器启动失败，请在程序目录执行 ais2api doctor。',
        cookie_browser_timeout: '后端浏览器等待超时，请检查网络连接与 AI Studio 是否可访问。',
        cookie_browser_disconnected: '后端浏览器连接断开，请检查服务日志。',
        cookie_browser_incompatible: '后端未识别到已登录的 AI Studio 页面，请检查网络及网页适配情况。',
        cookie_import_disabled: '服务端未启用 Cookie 导入，请在服务配置中设置导入密钥。',
        cookie_import_authentication: '导入密钥错误。请填写 cookie_import_key，不是管理密码或生成接口的 api_key。',
        cookie_not_authenticated: 'Cookie 可能已过期或缺少认证项。请重新登录 AI Studio，并检查管理器的 Cookie 读取权限。',
        cookie_terms_required: 'AI Studio 要求此账号先同意服务条款。请先在正常浏览器中打开 AI Studio 同意条款，然后再重新导入。',
        identity_unverified: '无法确认账号身份，请检查当前页面账号、高级设置中的索引或预期邮箱。',
        cookie_region_blocked: '当前账号或服务地区无法访问 AI Studio。',
        cookie_account_unsupported: 'AI Studio 不支持此账号。',
        cookie_import_timeout: '服务端身份验证超时，请先核对账号列表，再决定是否重试。',
        queue_timeout: '导入排队超时，请稍后重试。',
        queue_full: '服务端导入队列已满，请稍后重试。',
        cookie_import_limit: 'Cookie 条数或数据大小超过服务端限制。',
        cookie_import_origin: '服务端拒绝此来源，请检查导入服务的来源配置。'
      })
    }),
    en: Object.freeze({
      panelAria: 'ais2api Account Import',
      headerTitle: 'ais2api · Account Import',
      langToggle: '中文',
      langAria: 'Switch to Chinese interface',
      collapse: 'Hide',
      serviceLabel: 'Service URL',
      keyLabel: 'Import Key',
      keyPlaceholder: 'Set in Management -> Configuration',
      rememberLabel: 'Remember this service key & proxy headers on this device',
      checkBtn: 'Check Service',
      forgetBtn: 'Clear Key',
      configLink: 'Open Configuration',
      memoryHint: 'Stored in your userscript manager when checked; cookies are never stored.',
      modeLabel: 'Import Scope',
      modeCurrent: 'Current Account',
      modeAll: 'Detect Multiple Accounts',
      modeHintCurrent: 'Follows the active page account when you click import; override in Advanced Settings if needed.',
      modeHintAll: 'Scans signed-in accounts starting from index 0, bounded by server account and time limits.',
      advancedSummary: 'Advanced Settings',
      authLabel: 'Account Index (blank = follow current page)',
      authPlaceholder: 'Auto',
      emailLabel: 'Expected Email (optional, verifies identity)',
      prefixLabel: 'Account Name Prefix (optional, max 128 chars)',
      prefixPlaceholder: 'e.g. work-',
      timeoutLabel: 'Request Timeout (seconds, 30–900)',
      headersLabel: 'Custom Reverse-Proxy Headers (optional, Name: Value per line)',
      headersPlaceholder: 'CF-Access-Client-Id: ...\nCF-Access-Client-Secret: ...',
      sendCookiesLabel: 'Send reverse-proxy cookies (HTTPS only)',
      pushBusy: 'Working…',
      pushCurrent: 'Read & Import Current Account',
      pushAll: 'Read & Batch Import',
      cancelBtn: 'Cancel',
      ready: 'Ready. Cookies are only read after you click Import.',
      accountsLink: 'Open Account List',
      detailsSummary: 'Read Details & Diagnostics',
      cookieNotRead: 'Cookies have not been read yet.',
      cookieHealthSkip: 'This check does not read cookies.',
      cookieReading: 'Reading cookies.',
      cookieFallback: 'Source: document.cookie. Domain, path, expiry, and security flags are unknown; partitioned cookies cannot be detected and HttpOnly cookies are omitted.',
      cookieGM: (count, partitioned, expired) =>
        'Source: GM_cookie; read ' + count + '; excluded ' + partitioned + ' partitioned, ' + expired + ' expired. Your manager may still restrict HttpOnly cookies.',
      skippedHost: 'Server skipped host-unknown cookies',
      skippedPartition: 'Server skipped partitioned cookies',
      copyBtn: 'Copy Diagnostics',
      copyAria: 'Diagnostic summary',
      copyOk: 'Copied. Summary excludes cookies, keys, emails, and raw server output.',
      copyFallback: 'Clipboard unavailable; copy the selected summary below.',
      note: 'Import verifies login identity only; verify generation separately in the service.',
      bubbleText: 'Import',
      bubbleAria: 'Open ais2api Account Import',
      menuOpen: 'Show ais2api Import Panel',
      storageReadFail: 'Failed to read saved settings; check your userscript manager storage permissions. You can still enter values on this page.',
      storageWriteFail: 'Failed to save or clear settings; check your userscript manager storage permissions. You can still import on this page.',
      storageNeedServer: 'Enter a valid service URL first.',
      storageNeedKey: 'Enter an import key before enabling Remember.',
      storageInvalidHeaders: 'Custom headers are invalid or contain a forbidden header; cannot save.',
      storageRemembered: 'Saved import key and proxy headers for this service.',
      storageForgotKeepInput: 'Stopped remembering; current page input is kept.',
      storageCleared: 'Cleared saved import key and proxy headers for this service.',
      serviceChanged: 'Service URL changed. Check service or start import.',
      elapsedWaiting: sec => 'Elapsed ' + sec + 's',
      elapsedDone: sec => 'Finished in ' + sec + 's',
      invalidServer: 'Enter a full HTTPS URL, or a localhost / LAN / Tailscale address (reverse-proxy subpaths allowed), e.g. 127.0.0.1:18451 or https://example.com/ais2api; no .. segments, query, hash, or URL credentials.',
      invalidKey: 'Enter a valid import key; do not use the admin password or inference API key.',
      invalidIndex: 'Account index must be a non-negative integer of up to 10 digits (or blank for auto).',
      invalidEmail: 'Expected email is too long.',
      invalidPrefix: 'Account name prefix is too long or contains control characters (max 128 chars).',
      invalidTimeout: 'Timeout must be an integer between 30 and 900 seconds.',
      invalidHeaders: 'Invalid custom headers or forbidden reserved header (e.g. Authorization, Cookie, Host, Sec-*, Proxy-*).',
      checkingService: 'Checking service connectivity…',
      serviceAlive: 'Service reachable. Import key and Google identity are verified during import.',
      serviceCheckFailed: 'Could not confirm service connectivity. Check the server status, URL, and manager @connect permissions. No cookies were read.',
      serviceCheckError: 'Unexpected error during connectivity check. Copy diagnostics and check your userscript manager.',
      serviceCheckCancelled: 'Service check cancelled.',
      readingCookies: 'Reading current AI Studio cookies…',
      noCookies: 'No cookies available to import. Sign in to AI Studio and check manager permissions. Nothing was sent; your key is kept.',
      waitingService: (count, limited) =>
        'Read ' + count + ' cookies; waiting for service verification…' + (limited ? '\nCookie read capability is limited; see details below.' : ''),
      importSuccess: (count, truncated) =>
        'Imported / updated ' + count + ' account(s).' + (truncated ? '\nServer scan count or time limit reached; additional accounts may remain.' : ''),
      rejectedUnknown: code =>
        'Service rejected the import (error code ' + code + '); no accounts were saved. Copy diagnostics and check server logs.',
      keyKeptSuffix: '\nImport key input is preserved.',
      importUnconfirmed: 'Could not confirm import outcome; accounts may already have been saved. Check the account list before retrying, or copy diagnostics.',
      importCancelledDispatched: 'Import cancelled. The request was already sent — please check the account list before retrying.',
      importCancelledBeforeSend: 'Import cancelled before sending; your key is preserved.',
      importErrorDispatched: 'Import outcome is unconfirmed; check the account list and copy diagnostics.',
      importErrorBeforeSend: 'Error reading cookies; nothing was sent. Check manager permissions; your key is preserved.',
      failures: Object.freeze({
        cookie_browser_not_configured: 'Backend browser is not configured. Run `ais2api doctor` in the program directory.',
        cookie_browser_launch: 'Failed to launch the backend browser. Run `ais2api doctor` in the program directory.',
        cookie_browser_timeout: 'Backend browser timed out. Check network connectivity and AI Studio reachability.',
        cookie_browser_disconnected: 'Backend browser disconnected. Check server logs.',
        cookie_browser_incompatible: 'Backend did not recognize a signed-in AI Studio page. Check network and page compatibility.',
        cookie_import_disabled: 'Cookie import is disabled on the server. Set `cookie_import_key` in Configuration.',
        cookie_import_authentication: 'Incorrect import key. Use `cookie_import_key`, not the admin password or inference `api_key`.',
        cookie_not_authenticated: 'Cookies may be expired or missing auth entries. Sign in to AI Studio again and check manager cookie permissions.',
        cookie_terms_required: 'AI Studio requires this account to accept its terms of service. Open AI Studio in a normal browser, accept the terms, and import again.',
        identity_unverified: 'Could not verify account identity. Check the active account, index, or expected email.',
        cookie_region_blocked: 'This account or server region cannot access AI Studio.',
        cookie_account_unsupported: 'AI Studio does not support this account.',
        cookie_import_timeout: 'Server verification timed out. Check the account list before deciding whether to retry.',
        queue_timeout: 'Import queue wait timed out. Please retry later.',
        queue_full: 'Server import queue is full. Please retry later.',
        cookie_import_limit: 'Cookie count or payload size exceeded server limits.',
        cookie_import_origin: 'Server rejected this origin. Check the service origin configuration.'
      })
    })
  });

  function readSetting(name, fallback) {
    try {
      return GM_getValue(name, fallback);
    } catch (_) { storageFailed = true; return fallback; }
  }
  function detectLang() {
    const saved = readSetting('lang', '');
    if (saved === 'zh-CN' || saved === 'en') return saved;
    const nav = typeof navigator === 'object' && navigator && typeof navigator.language === 'string'
      ? navigator.language.trim().toLowerCase() : '';
    if (!nav || nav.startsWith('zh')) return 'zh-CN';
    return 'en';
  }
  let lang = detectLang();
  function t(name) { return I18N[lang][name]; }

  function isPrivateIPv4(a, b) {
    return a === 127 || a === 10 || (a === 172 && b >= 16 && b <= 31) ||
      (a === 192 && b === 168) || (a === 169 && b === 254) || (a === 100 && b >= 64 && b <= 127);
  }
  function isLocalOrPrivateHost(hostname) {
    if (!hostname) return false;
    const host = hostname.toLowerCase();
    if (host === 'localhost') return true;
    const ipv4 = host.match(/^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/);
    if (ipv4) {
      const octets = ipv4.slice(1).map(Number);
      if (octets.some(n => n > 255)) return false;
      return isPrivateIPv4(octets[0], octets[1]);
    }
    if (host.startsWith('[') && host.endsWith(']')) {
      const inner = host.slice(1, -1);
      if (inner === '::1') return true;
      const mapped = inner.match(/^::ffff:([0-9a-f]{1,4}):([0-9a-f]{1,4})$/);
      if (mapped) {
        const hi = parseInt(mapped[1], 16);
        return isPrivateIPv4(hi >> 8, hi & 0xff);
      }
      const first = inner.match(/^([0-9a-f]{1,4}):/);
      if (first) {
        const word = parseInt(first[1], 16);
        if ((word & 0xffc0) === 0xfe80 || (word & 0xfe00) === 0xfc00) return true;
      }
    }
    return false;
  }
  function hasForbiddenPath(rawPath) {
    if (!rawPath) return false;
    for (const segment of rawPath.split('/')) {
      if (segment === '..') return true;
      let decoded;
      try { decoded = decodeURIComponent(segment); } catch (_) { return true; }
      if (decoded === '..' || decoded.includes('/') || decoded.includes('\\') || /[\x00-\x1f\x7f]/.test(decoded)) return true;
    }
    return false;
  }
  function serverURL(value) {
    let raw = String(value || '').trim();
    if (!raw || /[\\?#\x00-\x1f\x7f]/.test(raw)) throw new Error('invalid server');
    if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(raw)) {
      if (/^[a-z][a-z0-9+.-]*:(?!\d+(?:\/|$))/i.test(raw)) throw new Error('invalid server');
      raw = 'http://' + raw;
    }
    const schemeEnd = raw.indexOf('://') + 3;
    const pathStart = raw.indexOf('/', schemeEnd);
    const rawPath = pathStart >= 0 ? raw.slice(pathStart) : '';
    if (hasForbiddenPath(rawPath)) throw new Error('invalid path');
    const url = new URL(raw);
    if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password ||
        url.search || url.hash || hasForbiddenPath(url.pathname)) throw new Error('invalid server');
    if (url.protocol === 'http:' && !isLocalOrPrivateHost(url.hostname))
      throw new Error('HTTP requires local or private network');
    const basePath = url.pathname.replace(/\/+$/, '');
    return url.origin + basePath;
  }
  function inferUser(value) {
    const url = new URL(value);
    const candidate = url.searchParams.get('authuser') ?? (url.pathname.match(/\/u\/(\d+)(?:\/|$)/) || [])[1] ?? '0';
    return /^\d{1,10}$/.test(candidate) ? candidate : '0';
  }
  function validKey(value) {
    return typeof value === 'string' && value.length > 0 && value.length <= 4096 && !/[\s\x00-\x1f\x7f]/.test(value);
  }
  function parseCustomHeaders(raw) {
    const text = String(raw || '');
    if (text.includes('\r')) return { ok: false };
    const out = {};
    let count = 0;
    for (const rawLine of text.split('\n')) {
      if (!rawLine.trim()) continue;
      const colon = rawLine.indexOf(':');
      if (colon <= 0) return { ok: false };
      const name = rawLine.slice(0, colon).trim();
      const value = rawLine.slice(colon + 1).trim();
      if (!name || name.length > 128 || !/^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/.test(name)) return { ok: false };
      if (!value || value.length > 4096 || /[\x00-\x08\x0a-\x1f\x7f]/.test(value)) return { ok: false };
      const lower = name.toLowerCase();
      if (FORBIDDEN_HEADERS.has(lower) || lower.startsWith('sec-') || lower.startsWith('proxy-') || lower === '__proto__')
        return { ok: false };
      count++;
      if (count > 32) return { ok: false };
      Object.defineProperty(out, name, { value, enumerable: true, configurable: true, writable: true });
    }
    return { ok: true, headers: out };
  }
  function parseTimeoutSeconds(raw) {
    const text = String(raw ?? '').trim();
    if (!/^\d{1,4}$/.test(text)) return null;
    const sec = Number(text);
    if (!Number.isSafeInteger(sec) || sec < MIN_TIMEOUT_SEC || sec > MAX_TIMEOUT_SEC) return null;
    return sec;
  }
  function writeSetting(name, value) {
    try {
      if (value === null) {
        GM_deleteValue(name);
      } else {
        GM_setValue(name, value);
      }
      return true;
    } catch (_) {
      storageNotice.textContent = t('storageWriteFail');
      return false;
    }
  }

  const host = document.createElement('div');
  const root = host.attachShadow({ mode: 'closed' });
  const style = document.createElement('style');
  style.textContent = `:host{all:initial;position:fixed;z-index:2147483647;color-scheme:dark;font:14px/1.5 system-ui,sans-serif;color:#e9eef8}
*{box-sizing:border-box}[hidden]{display:none!important}
section{display:flex;flex-direction:column;overflow:hidden;background:#151c29;border:1px solid #41506a;border-radius:16px;box-shadow:0 12px 40px #0007}
header{display:flex;align-items:center;justify-content:space-between;gap:8px;padding:12px 16px;background:#202b3d;cursor:grab;touch-action:none;user-select:none}
header strong{font-size:15px}.header-actions{display:flex;align-items:center;gap:6px}
.body{padding:14px 16px;overflow:auto;overscroll-behavior:contain;min-height:0}
label{display:block;margin:10px 0 4px}input,select,textarea,button{font:inherit}
input:not([type=checkbox]),select,textarea{display:block;width:100%;min-width:0;margin-top:5px;padding:10px;border:1px solid #56647b;border-radius:8px;background:#0e1521;color:#f4f7fc}
input:focus,select:focus,textarea:focus,button:focus-visible,a:focus-visible,summary:focus-visible{outline:2px solid #9fbfff;outline-offset:2px}
input[type=checkbox]{width:18px;height:18px;margin:0;accent-color:#aac5ff}.check{display:flex;align-items:center;gap:8px}
button{cursor:pointer;border:1px solid #56647b;border-radius:8px;background:#29364b;color:#f4f7fc;padding:9px 12px;min-height:40px}
button:disabled,input:disabled,select:disabled,textarea:disabled{opacity:.55;cursor:default}
.primary{width:100%;margin-top:12px;background:#b6ceff;color:#101c35;border-color:#b6ceff;font-weight:650}
.cancel{width:100%;margin-top:8px;background:#3a2730;color:#ffd2d8;border-color:#8a4d5c}
.row{display:flex;align-items:center;flex-wrap:wrap;gap:8px;margin-top:10px}.row>*{flex:1}
header button{padding:4px 10px;min-height:30px;font-size:12px}
a{color:#bbd1ff;text-decoration:underline;text-underline-offset:3px}
p{margin:8px 0;overflow-wrap:anywhere}.muted{color:#b3bfd3;font-size:12px}.notice{color:#ffd694;font-size:12px}
.status{border-left:3px solid #89abeb;padding:8px 10px;background:#202b3d;border-radius:4px;white-space:pre-wrap}
.status[data-kind=success]{border-color:#90d6aa}.status[data-kind=error],.status[data-kind=unconfirmed]{border-color:#ffbf83}
details{margin-top:10px}summary{cursor:pointer;padding:5px 0}ul{padding:0;list-style:none;margin:8px 0}
li{padding:9px 0;border-bottom:1px solid #344158;overflow-wrap:anywhere}li strong,li span{display:block}
.bubble{width:52px;height:52px;border-radius:50%;background:#b6ceff;color:#101c35;box-shadow:0 6px 24px #0006;touch-action:none;font-weight:700}
textarea{resize:vertical;font-size:12px;min-height:80px}`;
  root.appendChild(style);
  function element(tag, text, parent, id) {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    if (id) node.id = 'ais2-' + id;
    parent.appendChild(node);
    return node;
  }
  function button(text, parent, id) {
    const node = element('button', text, parent, id); node.type = 'button'; return node;
  }
  const textBindings = [];
  function bindText(node, key) { textBindings.push([node, key]); return node; }

  const panel = element('section', '', root, 'panel');
  panel.tabIndex = -1;
  const header = element('header', '', panel);
  bindText(element('strong', '', header), 'headerTitle');
  const headerActions = element('div', '', header); headerActions.className = 'header-actions';
  const langBtn = button('', headerActions, 'lang');
  const collapse = button('', headerActions, 'collapse');
  const content = element('div', '', panel); content.className = 'body';
  function field(labelKey, type, parent, id, tag = 'input') {
    const wrap = element('label', '', parent);
    bindText(element('span', '', wrap), labelKey);
    const input = element(tag, '', wrap, id);
    if (tag === 'input') input.type = type;
    input.autocomplete = 'off'; input.spellcheck = false;
    return input;
  }
  const service = field('serviceLabel', 'text', content, 'service');
  service.value = readSetting('serverURL', DEFAULT_SERVER);
  service.placeholder = DEFAULT_SERVER;
  const key = field('keyLabel', 'password', content, 'key'); key.maxLength = 4096;
  const rememberLabel = element('label', '', content); rememberLabel.className = 'check';
  const remember = element('input', '', rememberLabel, 'remember'); remember.type = 'checkbox';
  bindText(element('span', '', rememberLabel), 'rememberLabel');
  const settingsRow = element('div', '', content); settingsRow.className = 'row';
  const check = button('', settingsRow, 'check');
  const forget = button('', settingsRow, 'forget');
  const configLink = bindText(element('a', '', content, 'config-link'), 'configLink');
  const storageNotice = element('p', '', content, 'storage-notice'); storageNotice.className = 'notice';
  const memoryHint = bindText(element('p', '', content), 'memoryHint'); memoryHint.className = 'muted';
  const modeLabel = element('label', '', content);
  bindText(element('span', '', modeLabel), 'modeLabel');
  const mode = element('select', '', modeLabel, 'mode');
  const currentOption = bindText(element('option', '', mode), 'modeCurrent'); currentOption.value = 'current';
  const allOption = bindText(element('option', '', mode), 'modeAll'); allOption.value = 'all';
  mode.value = 'current';
  const modeHint = element('p', '', content, 'mode-hint'); modeHint.className = 'muted';
  const advanced = element('details', '', content);
  bindText(element('summary', '', advanced), 'advancedSummary');
  const auth = field('authLabel', 'text', advanced, 'auth');
  auth.inputMode = 'numeric'; auth.maxLength = 10;
  const email = field('emailLabel', 'email', advanced, 'email'); email.maxLength = 320;
  const prefix = field('prefixLabel', 'text', advanced, 'prefix'); prefix.maxLength = 128;
  const timeoutInput = field('timeoutLabel', 'number', advanced, 'timeout');
  timeoutInput.min = String(MIN_TIMEOUT_SEC); timeoutInput.max = String(MAX_TIMEOUT_SEC);
  timeoutInput.step = '1'; timeoutInput.value = String(DEFAULT_TIMEOUT_SEC);
  const headersInput = field('headersLabel', '', advanced, 'headers', 'textarea');
  const sendCookiesLabel = element('label', '', advanced); sendCookiesLabel.className = 'check';
  const sendCookies = element('input', '', sendCookiesLabel, 'send-cookies'); sendCookies.type = 'checkbox';
  bindText(element('span', '', sendCookiesLabel), 'sendCookiesLabel');
  const push = button('', content, 'import'); push.className = 'primary';
  const cancelBtn = button('', content, 'cancel'); cancelBtn.className = 'cancel';
  cancelBtn.hidden = true; cancelBtn.disabled = true;
  const status = element('p', '', content, 'status');
  status.className = 'status'; status.setAttribute('role', 'status'); status.setAttribute('aria-live', 'polite');
  const elapsed = element('p', '', content, 'elapsed'); elapsed.className = 'muted';
  const accounts = element('ul', '', content, 'accounts');
  const accountsLink = bindText(element('a', '', content, 'accounts-link'), 'accountsLink');
  const detailPanel = element('details', '', content);
  bindText(element('summary', '', detailPanel), 'detailsSummary');
  const cookieInfo = element('p', '', detailPanel, 'cookie-info'); cookieInfo.className = 'muted';
  const copy = button('', detailPanel, 'copy'); copy.disabled = true;
  const copyNotice = element('p', '', detailPanel, 'copy-notice'); copyNotice.className = 'muted';
  const copyText = element('textarea', '', detailPanel, 'copy-text');
  copyText.readOnly = true; copyText.hidden = true;
  const note = bindText(element('p', '', content), 'note'); note.className = 'muted';
  const bubble = button('', root, 'bubble'); bubble.className = 'bubble';
  (document.body || document.documentElement).appendChild(host);
  for (const link of [configLink, accountsLink]) { link.target = '_blank'; link.rel = 'noopener noreferrer'; }

  function setStatus(message, kind = '') {
    status.textContent = message; status.setAttribute('data-kind', kind);
  }
  function keyName(baseURL) { return 'importKey:' + baseURL; }
  function headersKeyName(baseURL) { return 'proxyHeaders:' + baseURL; }
  function readScopedSetting(prefixName, baseURL) {
    const primary = readSetting(prefixName + baseURL, '');
    if (primary) return primary;
    // Backward read fallback to old origin key when baseURL has no subpath.
    try {
      const origin = new URL(baseURL).origin;
      if (origin === baseURL) return readSetting(prefixName + origin, '');
    } catch (_) { /* ignore */ }
    return '';
  }
  function isHttpsBase(baseURL) {
    return typeof baseURL === 'string' && baseURL.startsWith('https://');
  }
  function applyLanguage() {
    for (const [node, name] of textBindings) node.textContent = t(name);
    panel.setAttribute('aria-label', t('panelAria'));
    langBtn.textContent = t('langToggle');
    langBtn.setAttribute('aria-label', t('langAria'));
    collapse.textContent = t('collapse');
    check.textContent = t('checkBtn');
    forget.textContent = t('forgetBtn');
    cancelBtn.textContent = t('cancelBtn');
    copy.textContent = t('copyBtn');
    copyText.setAttribute('aria-label', t('copyAria'));
    bubble.textContent = t('bubbleText');
    bubble.setAttribute('aria-label', t('bubbleAria'));
    key.placeholder = t('keyPlaceholder');
    auth.placeholder = t('authPlaceholder');
    prefix.placeholder = t('prefixPlaceholder');
    headersInput.placeholder = t('headersPlaceholder');
    if (!operation) {
      setStatus(t('ready'));
      cookieInfo.textContent = t('cookieNotRead');
    }
    if (storageFailed && !storageNotice.textContent) storageNotice.textContent = t('storageReadFail');
    updateControls();
    updateElapsed();
  }
  function syncService() {
    if (busy) return activeOrigin;
    let baseURL = null;
    try { baseURL = serverURL(service.value); } catch (_) { /* An unfinished address has no credential scope. */ }
    if (baseURL !== activeOrigin) {
      key.value = ''; headersInput.value = ''; remember.checked = false; sendCookies.checked = false;
      accounts.replaceChildren();
      if (baseURL) {
        const savedKey = readScopedSetting('importKey:', baseURL);
        if (validKey(savedKey)) { key.value = savedKey; remember.checked = true; }
        const savedHeaders = readScopedSetting('proxyHeaders:', baseURL);
        if (typeof savedHeaders === 'string' && savedHeaders) headersInput.value = savedHeaders;
      }
      activeOrigin = baseURL;
    }
    if (!isHttpsBase(baseURL)) sendCookies.checked = false;
    sendCookies.disabled = busy || !isHttpsBase(baseURL);
    for (const [link, path] of [[configLink, '/config'], [accountsLink, '/accounts']]) {
      link.hidden = !baseURL;
      if (baseURL) link.href = baseURL + path; else link.removeAttribute('href');
    }
    if (storageFailed) storageNotice.textContent = t('storageReadFail');
    return baseURL;
  }
  function saveKey() {
    const baseURL = syncService();
    if (!baseURL) { remember.checked = false; storageNotice.textContent = t('storageNeedServer'); return; }
    if (remember.checked && !validKey(key.value.trim())) {
      remember.checked = false; storageNotice.textContent = t('storageNeedKey'); return;
    }
    const rawHeaders = headersInput.value.trim();
    if (remember.checked && rawHeaders && !parseCustomHeaders(rawHeaders).ok) {
      remember.checked = false; storageNotice.textContent = t('storageInvalidHeaders'); return;
    }
    if (remember.checked) {
      if (!writeSetting(keyName(baseURL), key.value.trim())) { remember.checked = false; return; }
      if (rawHeaders) {
        if (!writeSetting(headersKeyName(baseURL), rawHeaders)) { remember.checked = false; return; }
      } else if (readSetting(headersKeyName(baseURL), null) !== null) {
        if (!writeSetting(headersKeyName(baseURL), null)) { remember.checked = false; return; }
      }
      storageNotice.textContent = t('storageRemembered');
    } else {
      const okKey = writeSetting(keyName(baseURL), null);
      const okHeaders = okKey ? writeSetting(headersKeyName(baseURL), null) : false;
      if (okKey && okHeaders) storageNotice.textContent = t('storageForgotKeepInput');
    }
  }
  langBtn.addEventListener('click', () => {
    lang = lang === 'zh-CN' ? 'en' : 'zh-CN';
    writeSetting('lang', lang);
    applyLanguage();
    resize();
  });
  service.addEventListener('input', () => {
    if (busy) return;
    syncService();
    operation = null; copy.disabled = true; copyText.hidden = true; copyNotice.textContent = ''; elapsed.textContent = '';
    cookieInfo.textContent = t('cookieNotRead');
    setStatus(t('serviceChanged'));
  });
  service.addEventListener('change', () => {
    const baseURL = syncService();
    if (baseURL && !busy) { service.value = baseURL; writeSetting('serverURL', baseURL); }
  });
  remember.addEventListener('change', saveKey);
  key.addEventListener('change', () => { if (remember.checked && !busy) saveKey(); });
  headersInput.addEventListener('change', () => { if (remember.checked && !busy) saveKey(); });
  forget.addEventListener('click', () => {
    if (busy) return;
    const baseURL = syncService(); key.value = ''; headersInput.value = ''; remember.checked = false;
    if (baseURL && writeSetting(keyName(baseURL), null) && writeSetting(headersKeyName(baseURL), null))
      storageNotice.textContent = t('storageCleared');
  });
  function updateControls() {
    for (const node of [service, key, remember, forget, mode, push, check, prefix, timeoutInput, headersInput])
      node.disabled = busy;
    const all = mode.value === 'all';
    auth.disabled = busy || all; email.disabled = busy || all;
    sendCookies.disabled = busy || !isHttpsBase(activeOrigin);
    cancelBtn.hidden = !busy; cancelBtn.disabled = !busy;
    modeHint.textContent = all ? t('modeHintAll') : t('modeHintCurrent');
    push.textContent = busy ? t('pushBusy') : all ? t('pushAll') : t('pushCurrent');
  }
  mode.addEventListener('change', updateControls);
  cancelBtn.addEventListener('click', () => {
    if (!busy || typeof activeCancel !== 'function') return;
    const fn = activeCancel; activeCancel = null;
    fn();
  });
  syncService(); applyLanguage();

  function place(position) {
    const view = window.visualViewport;
    const xOffset = view ? view.offsetLeft : 0, yOffset = view ? view.offsetTop : 0;
    const width = view ? view.width : window.innerWidth, height = view ? view.height : window.innerHeight;
    panel.style.maxHeight = Math.max(80, height - 16) + 'px';
    panel.style.width = Math.max(80, Math.min(360, width - 16)) + 'px';
    const rect = host.getBoundingClientRect();
    const valid = position && Number.isFinite(position.x) && Number.isFinite(position.y);
    const x = valid ? position.x : xOffset + width - rect.width - 16;
    const y = valid ? position.y : yOffset + height - rect.height - 16;
    host.style.left = Math.max(xOffset + 8, Math.min(x, xOffset + width - rect.width - 8)) + 'px';
    host.style.top = Math.max(yOffset + 8, Math.min(y, yOffset + height - rect.height - 8)) + 'px';
  }
  function position() { return { x: parseFloat(host.style.left), y: parseFloat(host.style.top) }; }
  function setOpen(open, persist = true) {
    const previous = position();
    panel.hidden = !open; bubble.hidden = open;
    if (persist) writeSetting('panelOpen', open);
    place(previous);
    if (persist) (open ? panel : bubble).focus({ preventScroll: true });
  }
  setOpen(readSetting('panelOpen', true) !== false, false);
  place(readSetting('panelPosition', null));
  collapse.addEventListener('click', () => setOpen(false));
  let drag = null, suppressClick = false;
  for (const handle of [header, bubble]) handle.addEventListener('pointerdown', event => {
    if (event.button !== 0 || (handle === header && event.target.closest('button'))) return;
    drag = { id: event.pointerId, x: event.clientX, y: event.clientY, start: position(), moved: false, handle };
    suppressClick = false;
    event.preventDefault();
  });
  window.addEventListener('pointermove', event => {
    if (!drag || drag.id !== event.pointerId) return;
    const dx = event.clientX - drag.x, dy = event.clientY - drag.y;
    if (Math.abs(dx) + Math.abs(dy) > 6) drag.moved = true;
    if (drag.moved) { place({ x: drag.start.x + dx, y: drag.start.y + dy }); event.preventDefault(); }
  }, { passive: false });
  function endDrag(event) {
    if (!drag || drag.id !== event.pointerId) return;
    suppressClick = drag.moved && drag.handle === bubble;
    if (drag.moved) writeSetting('panelPosition', position());
    drag = null;
  }
  window.addEventListener('pointerup', endDrag);
  window.addEventListener('pointercancel', endDrag);
  bubble.addEventListener('click', () => {
    if (suppressClick) { suppressClick = false; return; }
    setOpen(true);
  });
  const resize = () => place(position());
  window.addEventListener('resize', resize);
  if (window.visualViewport) {
    window.visualViewport.addEventListener('resize', resize);
    window.visualViewport.addEventListener('scroll', resize);
  }
  if (typeof ResizeObserver === 'function') new ResizeObserver(resize).observe(panel);
  if (typeof GM_registerMenuCommand === 'function') GM_registerMenuCommand(t('menuOpen'), () => setOpen(true));

  function collect(currentURL) {
    return new Promise((resolve, reject) => {
      let complete = false;
      activeCancel = () => {
        if (complete) return;
        complete = true; clearTimeout(timer);
        resolve({ cancelled: true });
      };
      const fallback = () => {
        if (complete) return;
        complete = true; clearTimeout(timer); activeCancel = null;
        // Header compatibility mode cannot recover cookie scope or attributes.
        try { resolve({ cookies: document.cookie }); }
        catch (_) { reject(new Error('cookie read failed')); }
      };
      const timer = setTimeout(fallback, 4000);
      try {
        GM_cookie.list({ url: currentURL }, (records, error) => {
          if (complete) return;
          try {
            if (error || !Array.isArray(records)) { fallback(); return; }
            const cookies = []; let partitioned = 0; let expired = 0;
            for (const record of records) {
              if (!record || typeof record !== 'object') continue;
              if (record.partitionKey != null || record.partitionKeyOpaque === true || record.partitioned === true || record.firstPartyDomain) { partitioned++; continue; }
              const expiry = record.expirationDate ?? record.expiry ?? record.expires;
              if (typeof expiry === 'number' && expiry > 0 && expiry <= Date.now() / 1000) { expired++; continue; }
              if (typeof record.name !== 'string' || typeof record.value !== 'string') continue;
              // Explicit fields avoid transferring manager-internal metadata.
              const out = { name: record.name, value: record.value, domain: record.domain || location.hostname, path: record.path || '/' };
              if (record.hostOnly === true) out.domain = out.domain.replace(/^\.+/, '');
              for (const property of ['secure', 'httpOnly'])
                if (record[property] !== undefined) out[property] = record[property];
              const sameSites = { strict: 'Strict', lax: 'Lax', none: 'None', no_restriction: 'None' };
              const sameSite = String(record.sameSite).toLowerCase();
              if (Object.prototype.hasOwnProperty.call(sameSites, sameSite)) out.sameSite = sameSites[sameSite];
              if (record.session !== true && typeof expiry === 'number' && Number.isFinite(expiry)) out.expires = expiry;
              cookies.push(out);
            }
            complete = true; clearTimeout(timer); activeCancel = null;
            resolve({ cookies, partitioned, expired });
          } catch (_) { fallback(); }
        });
      } catch (_) { fallback(); }
    });
  }
  function requestJSON(url, token, payload, timeout, options = {}) {
    return new Promise(resolve => {
      let request = null, settled = false;
      const done = result => {
        if (settled) return;
        settled = true; clearTimeout(timer); activeCancel = null;
        resolve(result);
      };
      activeCancel = () => {
        try { if (request && typeof request.abort === 'function') request.abort(); } catch (_) { /* ignore */ }
        done({ kind: 'cancelled', code: 'cancelled' });
      };
      // Tampermonkey's fetch mode may ignore its own timeout option.
      const timer = setTimeout(() => {
        done({ kind: 'unconfirmed', code: 'timeout' });
        try { if (request && typeof request.abort === 'function') request.abort(); } catch (_) { /* Outcome remains unconfirmed. */ }
      }, timeout);
      const headers = {};
      if (options.headers) {
        for (const [hName, hVal] of Object.entries(options.headers)) headers[hName] = hVal;
      }
      if (payload) {
        headers['Content-Type'] = 'application/json';
        headers.Authorization = 'Bearer ' + token;
      }
      const anonymous = !(options.sendCookies === true && url.startsWith('https://'));
      try {
        request = GM_xmlhttpRequest({
          method: payload ? 'POST' : 'GET', url, anonymous, redirect: 'error', timeout, headers,
          ...(payload ? { data: JSON.stringify(payload) } : {}),
          onload: response => {
            const http = Number.isInteger(response.status) && response.status >= 100 && response.status <= 599 ? response.status : 0;
            if (response.finalUrl && response.finalUrl !== url) { done({ kind: 'unconfirmed', code: 'redirect', http }); return; }
            try {
              if (typeof response.responseText !== 'string' || response.responseText.length > 1024 * 1024) throw new Error('invalid response');
              const data = JSON.parse(response.responseText);
              if (http !== 200) {
                const reason = data && data.error && data.error.reason;
                // ais2api answers with a reason only before saving, so any
                // reason code is a definite rejection, known or not.
                if (typeof reason === 'string' && /^[a-z_]{1,64}$/.test(reason))
                  done({ kind: 'rejected', code: reason, http });
                else done({ kind: 'unconfirmed', code: 'http_error', http });
                return;
              }
              done({ kind: 'ok', data, http });
            } catch (_) { done({ kind: 'unconfirmed', code: 'invalid_response', http }); }
          },
          onerror: () => done({ kind: 'unconfirmed', code: 'network' }),
          ontimeout: () => done({ kind: 'unconfirmed', code: 'timeout' }),
          onabort: () => done({ kind: 'unconfirmed', code: 'aborted' })
        });
      } catch (_) { done({ kind: 'unconfirmed', code: 'request_error' }); }
    });
  }
  function validResult(result) {
    if (!result || !Number.isSafeInteger(result.imported_count) || result.imported_count < 1 || result.imported_count > 32 ||
        !Array.isArray(result.accounts) || result.accounts.length !== result.imported_count ||
        !result.accounts.every(account => account && ['id', 'name', 'email'].every(field => typeof account[field] === 'string' && account[field].length > 0 && account[field].length <= 4096)) ||
        result.verification !== 'browser_identity_only' || result.generation_verified !== false) return false;
    const details = result.details;
    if (details === undefined) return true;
    if (!details || typeof details !== 'object' || Array.isArray(details)) return false;
    if (details.truncated !== undefined && typeof details.truncated !== 'boolean') return false;
    if (details.verified !== undefined && details.verified !== result.imported_count) return false;
    return ['attempted', 'verified', 'skipped_host_cookies', 'skipped_partition_cookies'].every(field =>
      details[field] === undefined || (Number.isSafeInteger(details[field]) && details[field] >= 0));
  }
  function updateElapsed() {
    if (operation) {
      const sec = Math.max(0, Math.floor((Date.now() - operation.started) / 1000));
      elapsed.textContent = busy ? t('elapsedWaiting')(sec) : t('elapsedDone')(sec);
    }
  }
  function begin(action) {
    operation = { action, phase: 'started', code: '', started: Date.now(), duration_ms: 0, http: 0 };
    busy = true; accounts.replaceChildren(); copyText.hidden = true; copyNotice.textContent = ''; copy.disabled = true;
    cookieInfo.textContent = action === 'health' ? t('cookieHealthSkip') : t('cookieNotRead');
    updateControls(); updateElapsed(); ticker = setInterval(updateElapsed, 1000);
  }
  function finish() {
    clearInterval(ticker); ticker = null; activeCancel = null;
    operation.duration_ms = Math.max(0, Date.now() - operation.started);
    busy = false;
    copy.disabled = false; updateControls(); updateElapsed(); resize();
  }
  function notSent(action, code, message) {
    operation = { action, phase: 'not_sent', code, started: Date.now(), duration_ms: 0, http: 0 };
    accounts.replaceChildren(); copy.disabled = false; copyText.hidden = true; copyNotice.textContent = '';
    cookieInfo.textContent = t('cookieNotRead'); updateElapsed(); setStatus(message, 'error');
  }
  function destination(action) {
    const baseURL = syncService();
    if (!baseURL) { notSent(action, 'invalid_server', t('invalidServer')); return null; }
    service.value = baseURL; writeSetting('serverURL', baseURL);
    return baseURL;
  }
  check.addEventListener('click', async () => {
    if (busy) return;
    const baseURL = destination('health'); if (!baseURL) return;
    const parsedHeaders = parseCustomHeaders(headersInput.value);
    if (!parsedHeaders.ok) { notSent('health', 'invalid_headers', t('invalidHeaders')); return; }
    const allowCookies = sendCookies.checked && isHttpsBase(baseURL);
    begin('health'); operation.phase = 'checking_service';
    setStatus(t('checkingService'));
    try {
      const result = await requestJSON(baseURL + '/health', '', null, 10000, {
        headers: parsedHeaders.headers, sendCookies: allowCookies
      });
      operation.http = result.http || 0;
      if (result.kind === 'cancelled') {
        operation.phase = 'cancelled'; operation.code = 'cancelled';
        setStatus(t('serviceCheckCancelled'));
      } else if (result.kind === 'ok' && result.data && result.data.status === 'alive') {
        operation.phase = 'complete'; operation.code = 'service_alive';
        setStatus(t('serviceAlive'), 'success');
      } else {
        operation.phase = 'failed'; operation.code = result.code || 'invalid_response';
        setStatus(t('serviceCheckFailed'), 'error');
      }
    } catch (_) {
      operation.phase = 'failed'; operation.code = 'unexpected';
      setStatus(t('serviceCheckError'), 'error');
    } finally { finish(); }
  });
  push.addEventListener('click', async () => {
    if (busy) return;
    const baseURL = destination('import'); if (!baseURL) return;
    const token = key.value.trim();
    if (!validKey(token)) { notSent('import', 'invalid_key', t('invalidKey')); return; }
    const all = mode.value === 'all', selected = auth.value.trim();
    if (!all && selected && !/^\d{1,10}$/.test(selected)) { notSent('import', 'invalid_index', t('invalidIndex')); return; }
    if (!all && email.value.trim().length > 320) { notSent('import', 'invalid_email', t('invalidEmail')); return; }
    const namePrefix = prefix.value.trim();
    if (namePrefix.length > 128 || /[\x00-\x1f\x7f]/.test(namePrefix)) { notSent('import', 'invalid_prefix', t('invalidPrefix')); return; }
    const timeoutSec = parseTimeoutSeconds(timeoutInput.value);
    if (timeoutSec === null) { notSent('import', 'invalid_timeout', t('invalidTimeout')); return; }
    const parsedHeaders = parseCustomHeaders(headersInput.value);
    if (!parsedHeaders.ok) { notSent('import', 'invalid_headers', t('invalidHeaders')); return; }
    const allowCookies = sendCookies.checked && isHttpsBase(baseURL);
    const currentURL = location.href;
    const payload = all ? {} : { auth_user: selected || inferUser(currentURL) };
    if (!all && email.value.trim()) payload.email = email.value.trim();
    if (namePrefix) payload.name_prefix = namePrefix;
    if (remember.checked) saveKey();
    begin('import'); operation.phase = 'reading_cookies';
    setStatus(t('readingCookies')); cookieInfo.textContent = t('cookieReading');
    let dispatched = false;
    try {
      const gathered = await collect(currentURL);
      if (gathered && gathered.cancelled) {
        operation.phase = 'cancelled'; operation.code = 'cancelled';
        cookieInfo.textContent = t('cookieNotRead');
        setStatus(t('importCancelledBeforeSend')); return;
      }
      const structured = Array.isArray(gathered.cookies);
      const count = structured ? gathered.cookies.length : gathered.cookies.trim() ? gathered.cookies.split(';').filter(pair => pair.trim()).length : 0;
      cookieInfo.textContent = !structured
        ? t('cookieFallback')
        : t('cookieGM')(count, gathered.partitioned, gathered.expired);
      if (!count) {
        operation.phase = 'not_sent'; operation.code = 'no_cookies';
        setStatus(t('noCookies'), 'error'); return;
      }
      payload.cookies = gathered.cookies;
      operation.phase = 'waiting_for_service';
      setStatus(t('waitingService')(count, !structured));
      dispatched = true;
      const result = await requestJSON(baseURL + '/api/accounts/probe-import', token, payload, timeoutSec * 1000, {
        headers: parsedHeaders.headers, sendCookies: allowCookies
      });
      operation.http = result.http || 0;
      if (result.kind === 'cancelled') {
        operation.phase = 'cancelled'; operation.code = 'cancelled';
        setStatus(t('importCancelledDispatched'), 'unconfirmed');
      } else if (result.kind === 'ok' && validResult(result.data)) {
        operation.phase = 'complete'; operation.code = 'imported';
        const data = result.data;
        for (const account of data.accounts) {
          const row = element('li', '', accounts);
          element('strong', account.email, row); element('span', account.name, row).className = 'muted';
        }
        const details = data.details || {};
        setStatus(t('importSuccess')(data.imported_count, Boolean(details.truncated)), 'success');
        for (const [fieldName, labelKey] of [['skipped_host_cookies', 'skippedHost'], ['skipped_partition_cookies', 'skippedPartition']])
          if (details[fieldName]) cookieInfo.textContent += ' ' + t(labelKey) + (lang === 'zh-CN' ? '：' : ': ') + details[fieldName] + (lang === 'zh-CN' ? '。' : '.');
      } else if (result.kind === 'rejected') {
        operation.phase = 'rejected'; operation.code = result.code;
        const failureMessages = t('failures');
        const message = Object.prototype.hasOwnProperty.call(failureMessages, result.code)
          ? failureMessages[result.code]
          : t('rejectedUnknown')(result.code);
        setStatus(message + t('keyKeptSuffix'), 'error');
      } else {
        operation.phase = 'unconfirmed'; operation.code = result.code || 'invalid_response';
        setStatus(t('importUnconfirmed'), 'unconfirmed');
      }
    } catch (_) {
      operation.phase = dispatched ? 'unconfirmed' : 'not_sent'; operation.code = 'unexpected';
      setStatus(dispatched ? t('importErrorDispatched') : t('importErrorBeforeSend'), 'error');
    } finally { finish(); }
  });
  copy.addEventListener('click', async () => {
    if (!operation || busy) return;
    // Only locally assigned, allowlisted fields leave this panel.
    const report = JSON.stringify({ script_version: VERSION, action: operation.action, phase: operation.phase,
      code: operation.code, http_status: operation.http, duration_ms: operation.duration_ms }, null, 2);
    copyText.value = report;
    try {
      await navigator.clipboard.writeText(report);
      copyText.hidden = true; copyNotice.textContent = t('copyOk');
    } catch (_) {
      copyText.hidden = false; copyText.focus(); copyText.select();
      copyNotice.textContent = t('copyFallback');
    }
  });
})();
