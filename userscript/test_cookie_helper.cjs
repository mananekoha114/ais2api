// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Mana Nekoha (mananekoha114)
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require('node:path').join(__dirname, 'ais2api-cookie.user.js'), 'utf8');

function setup(options = {}) {
  const nodes = [], requests = [], stored = [], timers = new Map(), events = {}, menus = [], copied = [];
  const storage = options.storage || new Map();
  let serial = 0, cookieReads = 0, gmReads = 0, now = Date.now(), aborts = 0;
  class Node {
    constructor(tag) {
      this.tag = tag; this.children = []; this.value = ''; this.listeners = {};
      this.style = {}; this.attributes = {}; this.hidden = false; this.disabled = false;
      this.checked = false; this._text = '';
      nodes.push(this);
    }
    appendChild(node) { node.parentNode = this; this.children.push(node); return node; }
    attachShadow() { return new Node('shadow'); }
    addEventListener(event, fn) { (this.listeners[event] ||= []).push(fn); }
    setAttribute(name, value) { this.attributes[name] = String(value); }
    getAttribute(name) { return this.attributes[name]; }
    removeAttribute(name) { delete this.attributes[name]; if (name === 'href') delete this.href; }
    replaceChildren(...children) { this._text = ''; this.children = []; children.forEach(child => this.appendChild(child)); }
    set textContent(value) { this._text = String(value); this.children = []; }
    get textContent() { return this._text + this.children.map(child => child.textContent).join(''); }
    focus() { this.focused = true; }
    select() { this.selected = true; }
    closest(tag) { return this.tag === tag ? this : this.parentNode?.closest(tag); }
    getBoundingClientRect() {
      const panel = nodes.find(node => node.id === 'ais2-panel');
      const width = panel && !panel.hidden ? parseFloat(panel.style.width) || 360 : 52;
      const height = panel && !panel.hidden ? Math.min(700, parseFloat(panel.style.maxHeight) || 700) : 52;
      const x = parseFloat(this.style.left) || 0, y = parseFloat(this.style.top) || 0;
      return { x, y, left: x, top: y, right: x + width, bottom: y + height, width, height };
    }
  }
  const body = new Node('body');
  const document = {
    body, createElement: tag => new Node(tag),
    get cookie() {
      cookieReads++;
      if (options.cookieThrow) throw new Error('PRIVATE COOKIE ERROR');
      return options.cookie ?? 'fallback=synthetic; empty=';
    }
  };
  const context = {
    URL, document, location: new URL(options.url || 'https://aistudio.google.com/u/2/prompts/new'),
    innerWidth: options.width || 400, innerHeight: options.height || 800,
    Date: class extends Date { static now() { return now; } },
    setTimeout: (fn, ms) => { const id = ++serial; timers.set(id, { fn, ms, repeat: false }); return id; },
    clearTimeout: id => timers.delete(id),
    setInterval: (fn, ms) => { const id = ++serial; timers.set(id, { fn, ms, repeat: true }); return id; },
    clearInterval: id => timers.delete(id),
    addEventListener: (event, fn) => (events[event] ||= []).push(fn),
    navigator: {
      ...(options.language !== undefined ? { language: options.language } : {}),
      clipboard: { async writeText(value) { if (options.clipboardFail) throw new Error('blocked'); copied.push(value); } }
    },
    GM_getValue: (name, fallback) => {
      if (options.readFail) throw new Error('blocked');
      return storage.has(name) ? structuredClone(storage.get(name)) : fallback;
    },
    GM_setValue: (name, value) => {
      if (options.writeFail) throw new Error('blocked');
      storage.set(name, structuredClone(value)); stored.push([name, value]);
    },
    GM_deleteValue: name => { if (options.deleteFail) throw new Error('blocked'); storage.delete(name); },
    GM_registerMenuCommand: (name, fn) => menus.push({ name, fn }),
    GM_cookie: { list: (query, cb) => {
      gmReads++; assert.equal(query.url, context.location.href);
      if (options.hang) return;
      cb(options.records || [], options.error);
      if (options.double) cb(options.records || []);
    } },
    GM_xmlhttpRequest: request => {
      if (options.requestThrow) throw new Error('synthetic private error');
      requests.push(request); return { abort() { aborts++; } };
    }
  };
  context.window = context; context.self = context; context.top = options.frame ? {} : context;
  if (options.noGM) delete context.GM_cookie;
  for (const [name, value] of Object.entries(options.globals || {})) {
    if (value === undefined) delete context[name]; else context[name] = value;
  }
  vm.runInNewContext(source, context);
  const get = id => nodes.find(node => node.id === 'ais2-' + id);
  const fire = async (node, event = 'click', args = {}) => {
    if (event === 'click' && node.disabled) return;
    for (const fn of node.listeners[event] || []) await fn({ target: node, preventDefault() {}, ...args });
  };
  return {
    nodes, context, requests, stored, storage, timers, menus, copied, get, fire,
    click: id => fire(get(id)),
    set: async (id, value) => { get(id).value = value; await fire(get(id), 'input'); await fire(get(id), 'change'); },
    tick(ms) {
      const pair = [...timers].find(([, timer]) => timer.ms === ms); assert(pair, 'expected timer ' + ms);
      const [id, timer] = pair; if (!timer.repeat) timers.delete(id);
      now += ms; timer.fn();
    },
    dispatch(event, args) { for (const fn of events[event] || []) fn({ preventDefault() {}, ...args }); },
    reads: () => ({ document: cookieReads, gm: gmReads }), aborts: () => aborts
  };
}
const flush = async () => { for (let i = 0; i < 8; i++) await Promise.resolve(); };
const records = [
  {name:'SID',value:'synthetic-secret',domain:'.google.com',path:'/',httpOnly:true,secure:true,sameSite:'lax',expirationDate:Date.now()/1000+10000},
  {name:'SID',value:'',domain:'.aistudio.google.com',path:'/u',hostOnly:true,session:true,expirationDate:Date.now()/1000+10000,sameSite:'unspecified'},
  {name:'none',value:'n',domain:'.google.com',path:'/',sameSite:'no_restriction',expiry:9999999999},
  {name:'strict',value:'s',domain:'.google.com',path:'/',sameSite:'Strict',expires:9999999998},
  {name:'unknown',value:'u',sameSite:'__proto__'},
  {name:'partition',value:'hidden',partitionKey:{topLevelSite:'https://google.com'}},
  {name:'opaque',value:'hidden',partitionKeyOpaque:true},
  {name:'old',value:'expired',expirationDate:1}
];
function success(extra = {}) {
  return {imported_count:1,accounts:[{id:'synthetic-id',name:'Synthetic Account',email:'synthetic@example.test'}],
    verification:'browser_identity_only',generation_verified:false,...extra};
}
function respond(env, body, status = 200, extra = {}) {
  env.requests.at(-1).onload({status,responseText:JSON.stringify(body),...extra});
}
async function pendingImport(env) {
  if (!env.get('key').value) env.get('key').value = 'synthetic-import-key';
  const done = env.click('import'); await flush(); return {done};
}
let scenarios = 0;
const suiteTimeout = setTimeout(() => {
  console.error('Cookie helper VM tests did not complete'); process.exitCode = 1;
}, 5000);
async function scenario(name, fn) {
  try { await fn(); scenarios++; }
  catch (error) { error.message = name + ': ' + error.message; throw error; }
}
(async () => {
  await scenario('explicit consent and initial UI', async () => {
    const env = setup({records});
    assert.deepEqual(env.reads(),{document:0,gm:0}); assert.equal(env.requests.length,0);
    assert.equal(env.get('mode').value,'current'); assert.equal(env.get('auth').value,'');
    assert.equal(env.get('remember').checked,false); assert.equal(env.get('key').value,'');
    assert.equal(env.get('config-link').href,'http://127.0.0.1:18451/config');
    await env.click('import'); assert.equal(env.reads().gm,0); assert.equal(env.requests.length,0);
    assert.equal(setup({frame:true}).nodes.length,1);
  });
  await scenario('structured metadata, identities and reentrancy', async () => {
    const env = setup({records,double:true});
    const {done} = await pendingImport(env); await env.click('import');
    assert.equal(env.requests.length,1);
    const req = env.requests[0], payload = JSON.parse(req.data);
    assert.equal(req.anonymous,true); assert.equal(req.redirect,'error'); assert.equal(req.timeout,300000);
    assert.equal(payload.auth_user,'2'); assert.equal(env.reads().document,0);
    assert.deepEqual(payload.cookies,[
      {name:'SID',value:'synthetic-secret',domain:'.google.com',path:'/',secure:true,httpOnly:true,sameSite:'Lax',expires:records[0].expirationDate},
      {name:'SID',value:'',domain:'aistudio.google.com',path:'/u'},
      {name:'none',value:'n',domain:'.google.com',path:'/',sameSite:'None',expires:9999999999},
      {name:'strict',value:'s',domain:'.google.com',path:'/',sameSite:'Strict',expires:9999999998},
      {name:'unknown',value:'u',domain:'aistudio.google.com',path:'/'}
    ]);
    assert.equal(env.get('key').value,'synthetic-import-key');
    assert(!JSON.stringify(env.stored).includes('synthetic'));
    respond(env,success()); req.onerror(); await done;
    assert.match(env.get('status').textContent,/导入 \/ 更新 1/);
    assert.match(env.get('accounts').textContent,/synthetic@example\.test/);
    assert.match(env.get('accounts').textContent,/Synthetic Account/);
    assert.match(env.get('cookie-info').textContent,/分区 2/);
    assert.equal(env.timers.size,0); assert.equal(env.get('import').disabled,false);
  });
  await scenario('current URL and explicit index', async () => {
    const env = setup({records});
    env.context.location = new URL('https://aistudio.google.com/?authuser=4');
    let {done} = await pendingImport(env);
    assert.equal(JSON.parse(env.requests[0].data).auth_user,'4'); respond(env,success()); await done;
    env.get('auth').value='7'; env.get('email').value='expected@example.test';
    ({done} = await pendingImport(env));
    assert.equal(JSON.parse(env.requests[1].data).auth_user,'7');
    assert.equal(JSON.parse(env.requests[1].data).email,'expected@example.test');
    respond(env,success()); await done;
  });
  await scenario('bulk import ignores single-account constraints and shows limit', async () => {
    const env = setup({records}); await env.set('mode','all');
    env.get('auth').value='invalid'; env.get('email').value='single@example.test';
    assert.equal(env.get('auth').disabled,true); assert.equal(env.get('email').disabled,true);
    const {done} = await pendingImport(env);
    const payload=JSON.parse(env.requests[0].data);
    assert.deepEqual(Object.keys(payload),['cookies']);
    respond(env,success({details:{truncated:true,attempted:1,verified:1,skipped_host_cookies:2}})); await done;
    assert.match(env.get('status').textContent,/扫描数量或时间上限/);
    assert.match(env.get('cookie-info').textContent,/来源未知项：2/);
    assert.equal(env.get('auth').disabled,true);
  });
  await scenario('no cookies preserves key for retry', async () => {
    const env=setup({records:[],cookie:''}); env.get('key').value='synthetic-key';
    await env.click('import');
    assert.equal(env.requests.length,0); assert.equal(env.get('key').value,'synthetic-key');
    assert.match(env.get('status').textContent,/尚未发送请求/);
    assert.equal(env.get('import').disabled,false); assert.equal(env.timers.size,0);
  });
  await scenario('URL and input validation before reading credentials', async () => {
    for (const invalid of ['http://example.com','https://user:pass@example.com','https://example.com/a/../b','https://example.com/a/%2e%2e/b','https://example.com/a\\b','https://example.com/?x=1','https://example.com/#x','file:///','example.com']) {
      const env=setup({records}); await env.set('service',invalid); env.get('key').value='synthetic-key';
      await env.click('import'); assert.equal(env.requests.length,0); assert.equal(env.reads().gm,0);
    }
    const env=setup({records}); await env.set('service','127.0.0.1:18451/');
    env.get('key').value='synthetic-key'; env.get('auth').value='12345678901';
    await env.click('import'); assert.equal(env.requests.length,0);
    env.get('auth').value=''; env.get('key').value='key\ninjected-header';
    await env.click('import'); assert.equal(env.requests.length,0);
  });
  await scenario('fallback watchdog, progress and cleanup', async () => {
    const env=setup({hang:true});
    const {done}=await pendingImport(env);
    assert.match(env.get('status').textContent,/正在读取/);
    env.tick(1000); assert.match(env.get('elapsed').textContent,/1 秒/);
    env.tick(4000); await flush();
    assert.equal(env.requests.length,1); assert.equal(JSON.parse(env.requests[0].data).cookies,'fallback=synthetic; empty=');
    assert.match(env.get('cookie-info').textContent,/不包含 HttpOnly/);
    respond(env,{error:{reason:'cookie_not_authenticated',message:'PRIVATE BODY'}},400); await done;
    assert.match(env.get('status').textContent,/过期/); assert(!env.get('status').textContent.includes('PRIVATE'));
    assert.equal(env.timers.size,0);
    const missing=setup({noGM:true,cookie:''}); missing.get('key').value='key'; await missing.click('import');
    assert.equal(missing.reads().document,1); assert.equal(missing.requests.length,0);
  });
  await scenario('health is a separate check without Cookie or bearer', async () => {
    const env=setup({records}); env.get('key').value='synthetic-key';
    const done=env.click('check'); await flush();
    assert.equal(env.requests[0].url,'http://127.0.0.1:18451/health');
    assert.equal(env.requests[0].method,'GET'); assert.deepEqual(Object.keys(env.requests[0].headers),[]);
    assert.deepEqual(env.reads(),{document:0,gm:0});
    respond(env,{status:'alive'}); await done;
    assert.match(env.get('status').textContent,/实际导入时校验/);
    assert.equal(env.get('key').value,'synthetic-key'); assert.equal(env.timers.size,0);
  });
  await scenario('malformed manager metadata cannot leave collection pending', async () => {
    const env=setup({records:[{name:'SID',value:'synthetic',domain:42,hostOnly:true}]});
    const {done}=await pendingImport(env);
    assert.equal(env.requests.length,1);
    assert.equal(env.reads().document,1);
    assert.match(env.get('cookie-info').textContent,/document.cookie/);
    respond(env,success()); await done;
    assert.equal(env.timers.size,0);
  });
  await scenario('opt-in memory, per-origin isolation, reload and forgetting', async () => {
    const storage=new Map(), env=setup({storage});
    env.get('key').value='synthetic-key-A';
    assert(!storage.has('importKey:http://127.0.0.1:18451'));
    env.get('remember').checked=true; await env.fire(env.get('remember'),'change');
    assert.equal(storage.get('importKey:http://127.0.0.1:18451'),'synthetic-key-A');
    const reload=setup({storage}); assert.equal(reload.get('key').value,'synthetic-key-A'); assert(reload.get('remember').checked);
    await env.set('service','https://another.example');
    assert.equal(env.get('key').value,''); assert.equal(env.get('remember').checked,false);
    env.get('key').value='synthetic-key-B'; env.get('remember').checked=true; await env.fire(env.get('remember'),'change');
    await env.set('service','127.0.0.1:18451');
    assert.equal(env.get('key').value,'synthetic-key-A');
    await env.click('forget');
    assert.equal(env.get('key').value,''); assert.equal(storage.has('importKey:http://127.0.0.1:18451'),false);
    assert.equal(storage.get('importKey:https://another.example'),'synthetic-key-B');
    assert.equal(setup({storage}).get('key').value,'');
  });
  await scenario('uncheck forgets persistence while preserving in-page input', async () => {
    const storage=new Map([['importKey:http://127.0.0.1:18451','synthetic-key']]), env=setup({storage});
    env.get('remember').checked=false; await env.fire(env.get('remember'),'change');
    assert.equal(env.get('key').value,'synthetic-key'); assert.equal(storage.size,0);
  });
  await scenario('storage failures are visible', async () => {
    const env=setup({readFail:true}); assert.match(env.get('storage-notice').textContent,/无法读取/);
    const blocked=setup({writeFail:true}); blocked.get('key').value='synthetic-key'; blocked.get('remember').checked=true;
    await blocked.fire(blocked.get('remember'),'change');
    assert.equal(blocked.get('remember').checked,false); assert.match(blocked.get('storage-notice').textContent,/失败/);
    const retained=new Map([['importKey:http://127.0.0.1:18451','synthetic-key']]);
    const deletion=setup({storage:retained,deleteFail:true}); await deletion.click('forget');
    assert(retained.has('importKey:http://127.0.0.1:18451'));
    assert.match(deletion.get('storage-notice').textContent,/清除失败/);
  });
  await scenario('unconfirmed outcomes do not retry or leak server details', async () => {
    for (const failure of ['network','timeout','aborted','redirect','json','shape','unknown','throw','watchdog']) {
      const env=setup({records,requestThrow:failure==='throw'}); const {done}=await pendingImport(env);
      const req=env.requests[0];
      if (failure==='network') req.onerror();
      if (failure==='timeout') req.ontimeout();
      if (failure==='aborted') req.onabort();
      if (failure==='redirect') respond(env,success(),200,{finalUrl:'https://elsewhere.example/'});
      if (failure==='json') req.onload({status:200,responseText:'PRIVATE RESPONSE'});
      if (failure==='shape') respond(env,success({accounts:[{}]}));
      if (failure==='unknown') respond(env,{error:{reason:'PRIVATE REASON',message:'PRIVATE MESSAGE'}},500);
      if (failure==='watchdog') { env.tick(300000); assert.equal(env.aborts(),1); req.onload({status:200,responseText:'PRIVATE'}); }
      await done;
      assert.match(env.get('status').textContent,/未能确认|尚未确认/);
      assert.equal(env.requests.length,failure==='throw'?0:1);
      assert.equal(env.get('key').value,'synthetic-import-key'); assert.equal(env.timers.size,0);
      await env.click('copy'); const report=env.copied[0];
      assert(report); assert(!/PRIVATE|synthetic|example|Cookie|Bearer/.test(report));
      assert.deepEqual(Object.keys(JSON.parse(report)),['script_version','action','phase','code','http_status','duration_ms']);
    }
  });
  await scenario('known rejection offers concrete action', async () => {
    const env=setup({records}); const {done}=await pendingImport(env);
    respond(env,{error:{reason:'cookie_import_authentication',message:'PRIVATE MESSAGE'}},401); await done;
    assert.match(env.get('status').textContent,/导入密钥错误/);
    assert.match(env.get('status').textContent,/已保留/); assert.equal(env.get('status').getAttribute('data-kind'),'error');
    await env.click('copy'); assert.equal(JSON.parse(env.copied[0]).code,'cookie_import_authentication');
  });
  await scenario('unlisted reason codes are rejections, not unconfirmed outcomes', async () => {
    for (const reason of ['cookie_probe_failed','constructor','__proto__']) {
      const env=setup({records}); const {done}=await pendingImport(env);
      respond(env,{error:{reason,message:'PRIVATE MESSAGE'}},502); await done;
      const text=env.get('status').textContent;
      assert.match(text,/账号未保存/); assert(text.includes(reason)); assert(!/可能已经导入|PRIVATE/.test(text));
      assert.equal(env.get('status').getAttribute('data-kind'),'error');
      await env.click('copy'); const report=JSON.parse(env.copied[0]);
      assert.equal(report.phase,'rejected'); assert.equal(report.code,reason); assert.equal(report.http_status,502);
    }
  });
  await scenario('untrusted identity text and malformed success metadata', async () => {
    const env=setup({records}); let {done}=await pendingImport(env);
    respond(env,success({accounts:[{id:'x',email:'<img src=x onerror=alert(1)>',name:'<script>bad</script>'}]})); await done;
    assert.equal(env.get('accounts').children[0].children[0].textContent,'<img src=x onerror=alert(1)>');
    ({done}=await pendingImport(env)); respond(env,success({details:{truncated:'yes'}})); await done;
    assert.match(env.get('status').textContent,/未能确认/);
  });
  await scenario('clipboard fallback offers selectable redacted text', async () => {
    const env=setup({clipboardFail:true}); env.get('key').value='synthetic-key'; await env.click('import'); await env.click('copy');
    assert.equal(env.get('copy-text').hidden,false); assert.equal(env.get('copy-text').selected,true);
    assert.equal(JSON.parse(env.get('copy-text').value).code,'no_cookies');
    assert(!env.get('copy-text').value.includes('synthetic'));
  });
  await scenario('diagnostics follow the latest action and reset on destination changes', async () => {
    const env=setup({records}); const {done}=await pendingImport(env); respond(env,success()); await done;
    env.get('key').value=''; await env.click('import'); await env.click('copy');
    assert.equal(JSON.parse(env.copied.at(-1)).code,'invalid_key');
    assert.equal(env.get('accounts').children.length,0);
    await env.set('service','https://another.example');
    assert.equal(env.get('copy').disabled,true); assert.equal(env.get('elapsed').textContent,'');
    assert.match(env.get('cookie-info').textContent,/尚未读取/);
  });
  await scenario('collapse, reopen, position persistence and narrow viewport', async () => {
    const storage=new Map(), env=setup({storage,width:300,height:450});
    await env.click('collapse'); assert.equal(env.get('panel').hidden,true); assert.equal(env.get('bubble').hidden,false);
    assert.equal(storage.get('panelOpen'),false);
    const collapsed=setup({storage,width:300,height:450}); assert.equal(collapsed.get('panel').hidden,true);
    collapsed.menus[0].fn(); assert.equal(collapsed.get('panel').hidden,false);
    await env.fire(env.get('bubble'),'pointerdown',{button:0,pointerId:1,clientX:100,clientY:100});
    env.dispatch('pointermove',{pointerId:1,clientX:-1000,clientY:-1000});
    env.dispatch('pointerup',{pointerId:1});
    assert.equal(typeof storage.get('panelPosition'),'object');
    await env.click('bubble'); assert.equal(env.get('panel').hidden,true); // drag does not open
    await env.click('bubble'); assert.equal(env.get('panel').hidden,false);
    env.context.innerWidth=240; env.context.innerHeight=320; env.dispatch('resize',{});
    const host=env.nodes.find(node=>node.tag==='div');
    const rect=host.getBoundingClientRect();
    assert(rect.left>=8 && rect.top>=8); assert(rect.right<=232 && rect.bottom<=312);
    const restored=setup({storage,width:300,height:450});
    const restoredHost=restored.nodes.find(node=>node.tag==='div');
    assert.equal(parseFloat(restoredHost.style.left),8);
  });
  await scenario('missing and non-callable storage APIs retain visible fallback', async () => {
    for (const GM_getValue of [undefined, null]) {
      const env = setup({globals:{GM_getValue}});
      assert.match(env.get('storage-notice').textContent,/无法读取/);
    }
    for (const GM_setValue of [undefined, 42]) {
      const env = setup({globals:{GM_setValue}});
      env.get('key').value = 'synthetic-key'; env.get('remember').checked = true;
      await env.fire(env.get('remember'),'change');
      assert.equal(env.get('remember').checked,false);
      assert.match(env.get('storage-notice').textContent,/保存或清除失败/);
    }
    for (const GM_deleteValue of [undefined, 42]) {
      const storage = new Map([['importKey:http://127.0.0.1:18451','synthetic-key']]);
      const env = setup({storage, globals:{GM_deleteValue}});
      await env.click('forget');
      assert(storage.has('importKey:http://127.0.0.1:18451'));
      assert.match(env.get('storage-notice').textContent,/清除失败/);
    }
  });
  await scenario('clipboard and cookie capability absence keep existing fallbacks', async () => {
    for (const navigator of [{}, {clipboard:null}, {clipboard:{writeText:42}}]) {
      const env = setup({globals:{navigator}, noGM:true, cookie:''});
      env.get('key').value = 'synthetic-key';
      await env.click('import'); await env.click('copy');
      assert.equal(env.get('copy-text').hidden,false);
      assert.equal(env.get('copy-text').selected,true);
      assert.equal(JSON.parse(env.get('copy-text').value).code,'no_cookies');
    }
    for (const GM_cookie of [undefined, null, {}, {list:42}, {list(){throw new Error('PRIVATE');}}]) {
      const env = setup({globals:{GM_cookie}});
      const {done} = await pendingImport(env);
      assert.equal(env.reads().document,1);
      assert.equal(JSON.parse(env.requests[0].data).cookies,'fallback=synthetic; empty=');
      respond(env,success()); await done;
      assert.equal(env.timers.size,0);
    }
    const env = setup({noGM:true, cookieThrow:true});
    const {done} = await pendingImport(env); await done;
    assert.equal(env.requests.length,0);
    assert.match(env.get('status').textContent,/尚未发送请求/);
    assert.equal(env.get('key').value,'synthetic-import-key');
    assert.equal(env.timers.size,0);
    await env.click('copy');
    assert.equal(JSON.parse(env.copied[0]).phase,'not_sent');
    assert(!env.copied[0].includes('PRIVATE'));
  });
  await scenario('all controls lock and restore on both operations and outcomes', async () => {
    for (const action of ['check','import']) {
      for (const all of [false,true]) {
        for (const fail of [false,true]) {
          const env = setup({records});
          if (all) await env.set('mode','all');
          env.get('key').value = 'synthetic-key';
          const done = env.click(action); await flush();
          for (const id of ['service','key','remember','forget','mode','import','check','auth','email','prefix','timeout','headers','send-cookies'])
            assert.equal(env.get(id).disabled,true,id);
          assert.equal(env.get('cancel').hidden,false); assert.equal(env.get('cancel').disabled,false);
          if (fail) env.requests[0].onerror();
          else respond(env,action === 'check' ? {status:'alive'} : success());
          await done;
          for (const id of ['service','key','remember','forget','mode','import','check','prefix','timeout','headers'])
            assert.equal(env.get(id).disabled,false,id);
          for (const id of ['auth','email']) assert.equal(env.get(id).disabled,all,id);
          assert.equal(env.get('send-cookies').disabled,true);
          assert.equal(env.get('cancel').hidden,true); assert.equal(env.get('cancel').disabled,true);
          assert.equal(env.timers.size,0);
        }
      }
    }
  });
  await scenario('subpath reverse-proxy URLs and per-baseURL credential isolation', async () => {
    const storage = new Map([['importKey:https://proxy.example', 'root-legacy-key']]);
    const env = setup({records, storage});
    await env.set('service', 'https://proxy.example/ais2api///');
    assert.equal(env.get('service').value, 'https://proxy.example/ais2api');
    assert.equal(env.get('config-link').href, 'https://proxy.example/ais2api/config');
    assert.equal(env.get('accounts-link').href, 'https://proxy.example/ais2api/accounts');
    // Root origin key must NOT leak into subpath scope.
    assert.equal(env.get('key').value, '');
    assert.equal(env.get('remember').checked, false);
    // Health and import target normalized baseURL + endpoint path.
    let done = env.click('check'); await flush();
    assert.equal(env.requests.at(-1).url, 'https://proxy.example/ais2api/health');
    respond(env, {status: 'alive'}); await done;
    env.get('key').value = 'subpath-key';
    env.get('remember').checked = true; await env.fire(env.get('remember'), 'change');
    assert.equal(storage.get('importKey:https://proxy.example/ais2api'), 'subpath-key');
    ({done} = await pendingImport(env));
    assert.equal(env.requests.at(-1).url, 'https://proxy.example/ais2api/api/accounts/probe-import');
    respond(env, success()); await done;
    // Different subpath is isolated.
    await env.set('service', 'https://proxy.example/other/');
    assert.equal(env.get('key').value, '');
    // Root origin (no subpath) retains backward read compatibility.
    await env.set('service', 'https://proxy.example/');
    assert.equal(env.get('key').value, 'root-legacy-key');
    assert.equal(env.get('remember').checked, true);
    // Path traversal segments rejected.
    for (const bad of ['https://proxy.example/a/../b', 'https://proxy.example/..', 'https://proxy.example/%2e%2e/b', 'https://proxy.example/a/%2E./b']) {
      await env.set('service', bad); env.get('key').value = 'k';
      const before = env.requests.length;
      await env.click('import');
      assert.equal(env.requests.length, before, bad);
    }
  });
  await scenario('LAN, private-network, and Tailscale HTTP allowed while public HTTP rejected', async () => {
    const allowed = [
      ['localhost:18451/sub/', 'http://localhost:18451/sub'],
      ['127.0.0.2:18451', 'http://127.0.0.2:18451'],
      ['10.0.0.5:18451', 'http://10.0.0.5:18451'],
      ['172.16.0.1:18451', 'http://172.16.0.1:18451'],
      ['172.31.255.254:18451', 'http://172.31.255.254:18451'],
      ['192.168.1.50:18451/ais2api/', 'http://192.168.1.50:18451/ais2api'],
      ['169.254.1.2:18451', 'http://169.254.1.2:18451'],
      ['100.64.0.1:18451', 'http://100.64.0.1:18451'],
      ['100.127.255.254:18451/ts', 'http://100.127.255.254:18451/ts'],
      ['[::1]:18451', 'http://[::1]:18451'],
      ['[fe80::1]:18451', 'http://[fe80::1]:18451'],
      ['[fc00::1]:18451', 'http://[fc00::1]:18451'],
      ['[fd12:3456::1]:18451', 'http://[fd12:3456::1]:18451'],
      ['http://[::ffff:192.168.1.5]:18451', 'http://[::ffff:c0a8:105]:18451']
    ];
    for (const [input, expected] of allowed) {
      const env = setup({records});
      await env.set('service', input);
      assert.equal(env.get('service').value, expected, input);
      const done = env.click('check'); await flush();
      assert.equal(env.requests.length, 1, input);
      assert.equal(env.requests[0].url, expected + '/health', input);
      respond(env, {status: 'alive'}); await done;
    }
    const rejected = [
      'http://example.com', 'example.com', 'http://8.8.8.8:18451', '8.8.8.8:18451',
      'http://172.15.255.255:18451', 'http://172.32.0.1:18451',
      'http://100.63.255.255:18451', 'http://100.128.0.1:18451',
      'http://[2001:db8::1]:18451', 'http://[fec0::1]:18451', 'http://[::ffff:8.8.8.8]:18451'
    ];
    for (const bad of rejected) {
      const env = setup({records});
      await env.set('service', bad);
      await env.click('check');
      assert.equal(env.requests.length, 0, bad);
    }
  });
  await scenario('custom reverse-proxy headers, forbidden blocking, persistence, and redaction', async () => {
    const storage = new Map();
    const env = setup({records, storage});
    await env.set('service', 'https://proxy.example/ais');
    env.get('key').value = 'synthetic-key';
    env.get('headers').value = 'CF-Access-Client-Id: id-secret-1\nCF-Access-Client-Secret: sec-secret-2';
    env.get('remember').checked = true; await env.fire(env.get('remember'), 'change');
    assert.equal(storage.get('proxyHeaders:https://proxy.example/ais'), 'CF-Access-Client-Id: id-secret-1\nCF-Access-Client-Secret: sec-secret-2');
    // Sent on /health without Authorization.
    let done = env.click('check'); await flush();
    assert.deepEqual({...env.requests.at(-1).headers}, {
      'CF-Access-Client-Id': 'id-secret-1',
      'CF-Access-Client-Secret': 'sec-secret-2'
    });
    respond(env, {status: 'alive'}); await done;
    // Sent on /api/accounts/probe-import alongside Content-Type and Authorization.
    ({done} = await pendingImport(env));
    assert.deepEqual({...env.requests.at(-1).headers}, {
      'CF-Access-Client-Id': 'id-secret-1',
      'CF-Access-Client-Secret': 'sec-secret-2',
      'Content-Type': 'application/json',
      Authorization: 'Bearer synthetic-key'
    });
    respond(env, success()); await done;
    // Diagnostic summary must never leak custom headers.
    await env.click('copy');
    assert(!/CF-Access|id-secret-1|sec-secret-2/.test(env.copied.at(-1)));
    assert.equal(JSON.parse(env.copied.at(-1)).script_version, '1.2.0');
    // Reload restores remembered headers; forget clears them.
    const reloaded = setup({records, storage});
    assert.equal(reloaded.get('headers').value, 'CF-Access-Client-Id: id-secret-1\nCF-Access-Client-Secret: sec-secret-2');
    await reloaded.click('forget');
    assert.equal(reloaded.get('headers').value, '');
    assert.equal(storage.has('proxyHeaders:https://proxy.example/ais'), false);
    // Forbidden & malformed headers rejected before reading cookies or sending.
    const badHeaders = [
      'Authorization: Bearer evil',
      'authorization: basic x',
      'Content-Type: text/plain',
      'Cookie: a=1',
      'Host: evil.example',
      'Origin: https://evil.example',
      'Referer: https://evil.example',
      'Content-Length: 10',
      'Connection: close',
      'Transfer-Encoding: chunked',
      'Sec-Fetch-Site: same-origin',
      'Proxy-Authorization: basic x',
      'X-Bad-Name With Space: val',
      'NoColonLine',
      'X-Empty:',
      'X-Test: ok\r\nX-Injected: bad'
    ];
    for (const bad of badHeaders) {
      const checkEnv = setup({records});
      checkEnv.get('key').value = 'synthetic-key';
      checkEnv.get('headers').value = bad;
      await checkEnv.click('check');
      assert.equal(checkEnv.requests.length, 0, 'check should block: ' + bad);
      await checkEnv.click('import');
      assert.equal(checkEnv.requests.length, 0, 'import should block: ' + bad);
      assert.equal(checkEnv.reads().gm, 0, 'should not read cookies: ' + bad);
    }
  });
  await scenario('optional reverse-proxy cookies only allowed on HTTPS targets', async () => {
    const env = setup({records});
    // Default HTTP loopback: checkbox disabled, anonymous forced true even if toggled in code.
    assert.equal(env.get('send-cookies').disabled, true);
    env.get('send-cookies').checked = true;
    let {done} = await pendingImport(env);
    assert.equal(env.requests.at(-1).anonymous, true);
    respond(env, success()); await done;
    // Switch to HTTPS: checkbox enabled, default anonymous true, opt-in sets anonymous false.
    await env.set('service', 'https://proxy.example/ais2api');
    assert.equal(env.get('send-cookies').disabled, false);
    assert.equal(env.get('send-cookies').checked, false);
    ({done} = await pendingImport(env));
    assert.equal(env.requests.at(-1).anonymous, true);
    respond(env, success()); await done;
    env.get('send-cookies').checked = true;
    const healthDone = env.click('check'); await flush();
    assert.equal(env.requests.at(-1).anonymous, false);
    respond(env, {status: 'alive'}); await healthDone;
    ({done} = await pendingImport(env));
    assert.equal(env.requests.at(-1).anonymous, false);
    respond(env, success()); await done;
    // Switching back to LAN HTTP resets and disables checkbox.
    await env.set('service', 'http://192.168.1.50:18451');
    assert.equal(env.get('send-cookies').disabled, true);
    assert.equal(env.get('send-cookies').checked, false);
  });
  await scenario('name_prefix payload and configurable timeout', async () => {
    const env = setup({records});
    env.get('prefix').value = 'work-';
    env.get('timeout').value = '45';
    let {done} = await pendingImport(env);
    assert.equal(JSON.parse(env.requests[0].data).name_prefix, 'work-');
    assert.equal(env.requests[0].timeout, 45000);
    env.tick(45000); assert.equal(env.aborts(), 1); await done;
    assert.match(env.get('status').textContent, /未能确认/);
    // Also included in bulk mode when non-empty.
    await env.set('mode', 'all');
    env.get('prefix').value = 'team-';
    env.get('timeout').value = '120';
    ({done} = await pendingImport(env));
    assert.deepEqual(Object.keys(JSON.parse(env.requests[1].data)).sort(), ['cookies', 'name_prefix']);
    assert.equal(JSON.parse(env.requests[1].data).name_prefix, 'team-');
    assert.equal(env.requests[1].timeout, 120000);
    respond(env, success()); await done;
    // Invalid prefix & timeout rejected before reading cookies.
    for (const badTimeout of ['29', '901', '0', '-5', 'abc', '45.5', '']) {
      const badEnv = setup({records}); badEnv.get('key').value = 'k'; badEnv.get('timeout').value = badTimeout;
      await badEnv.click('import');
      assert.equal(badEnv.requests.length, 0, badTimeout);
      assert.equal(badEnv.reads().gm, 0, badTimeout);
    }
    const longPrefixEnv = setup({records}); longPrefixEnv.get('key').value = 'k';
    longPrefixEnv.get('prefix').value = 'a'.repeat(129);
    await longPrefixEnv.click('import');
    assert.equal(longPrefixEnv.requests.length, 0);
    assert.equal(longPrefixEnv.reads().gm, 0);
  });
  await scenario('cancel button aborts active import, cookie read, and health check cleanly', async () => {
    // 1. Cancel after import request dispatched.
    const env = setup({records});
    const {done} = await pendingImport(env);
    assert.equal(env.get('cancel').hidden, false); assert.equal(env.get('cancel').disabled, false);
    await env.click('cancel');
    await done;
    assert.equal(env.aborts(), 1);
    assert.match(env.get('status').textContent, /已取消.*账号列表/);
    assert.equal(env.get('status').getAttribute('data-kind'), 'unconfirmed');
    assert.equal(env.get('cancel').hidden, true); assert.equal(env.timers.size, 0);
    await env.click('copy');
    const report = JSON.parse(env.copied[0]);
    assert.equal(report.phase, 'cancelled'); assert.equal(report.code, 'cancelled');
    // 2. Cancel during hanging GM_cookie read (before dispatch).
    const preEnv = setup({hang: true});
    const {done: preDone} = await pendingImport(preEnv);
    assert.equal(preEnv.requests.length, 0);
    await preEnv.click('cancel');
    await preDone;
    assert.equal(preEnv.requests.length, 0);
    assert.match(preEnv.get('status').textContent, /已取消.*尚未发送/);
    assert.equal(preEnv.timers.size, 0);
    // 3. Cancel during health check.
    const healthEnv = setup({records});
    const healthDone = healthEnv.click('check'); await flush();
    await healthEnv.click('cancel');
    await healthDone;
    assert.equal(healthEnv.aborts(), 1);
    assert.match(healthEnv.get('status').textContent, /已取消/);
    assert.equal(healthEnv.timers.size, 0);
  });
  await scenario('cookie_terms_required friendly rejection message in zh-CN and en', async () => {
    const zhEnv = setup({records});
    let {done} = await pendingImport(zhEnv);
    respond(zhEnv, {error: {reason: 'cookie_terms_required', message: 'PRIVATE'}}, 409); await done;
    assert.match(zhEnv.get('status').textContent, /服务条款/);
    assert(!zhEnv.get('status').textContent.includes('PRIVATE'));
    assert.equal(zhEnv.get('status').getAttribute('data-kind'), 'error');
    await zhEnv.click('copy');
    assert.equal(JSON.parse(zhEnv.copied[0]).code, 'cookie_terms_required');
    assert.equal(JSON.parse(zhEnv.copied[0]).http_status, 409);
    const enEnv = setup({records, language: 'en-US'});
    ({done} = await pendingImport(enEnv));
    respond(enEnv, {error: {reason: 'cookie_terms_required', message: 'PRIVATE'}}, 409); await done;
    assert.match(enEnv.get('status').textContent, /terms of service/i);
  });
  await scenario('bilingual UI auto-detection, header toggle, and persistence', async () => {
    // Missing or zh-* defaults to zh-CN.
    assert.equal(setup({records}).get('lang').textContent, 'EN');
    assert.equal(setup({records, language: 'zh-TW'}).get('lang').textContent, 'EN');
    // Non-zh defaults to English.
    const autoEn = setup({records, language: 'en-US'});
    assert.equal(autoEn.get('lang').textContent, '中文');
    assert.match(autoEn.get('import').textContent, /Read & Import Current Account/);
    // Clicking #ais2-lang toggles and persists.
    const storage = new Map();
    const env = setup({records, storage, language: 'zh-CN'});
    assert.equal(env.get('lang').textContent, 'EN');
    await env.click('lang');
    assert.equal(storage.get('lang'), 'en');
    assert.equal(env.get('lang').textContent, '中文');
    assert.match(env.get('import').textContent, /Read & Import Current Account/);
    assert.match(env.get('status').textContent, /Ready/);
    // Persisted language overrides navigator.language on reload.
    const reloaded = setup({records, storage, language: 'zh-CN'});
    assert.equal(reloaded.get('lang').textContent, '中文');
    assert.match(reloaded.get('import').textContent, /Read & Import Current Account/);
    await reloaded.click('lang');
    assert.equal(storage.get('lang'), 'zh-CN');
    assert.equal(reloaded.get('lang').textContent, 'EN');
    assert.match(reloaded.get('import').textContent, /读取并导入当前账号/);
  });
  assert(!source.includes('innerHTML')); assert(!source.includes('console.')); assert(!source.includes('eval('));
  console.log('Cookie helper VM tests passed (' + scenarios + ' scenarios)');
})().catch(error => { console.error(error); process.exitCode=1; }).finally(() => clearTimeout(suiteTimeout));
