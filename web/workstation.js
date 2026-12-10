'use strict';

(() => {
  const TOKEN_KEY = 'starbot_cloud_token_v1';
  const $ = (s) => document.querySelector(s);
  const $$ = (s) => Array.from(document.querySelectorAll(s));
  const BASE = (window.__STARBOT_BASE__ || '').replace(/\/$/, '');

  const state = {
    token: localStorage.getItem(TOKEN_KEY) || '',
    roles: [],
    room: 'role:lead',
    session: 'main',
    sessions: [],
    epoch: 0,
    runs: [],
    activeRunId: '',
    pcOnline: false,
    takeover: { active: false, requested_by_bot: false, reason: '', run_id: '' },
    routines: [],
    screenVisible: window.innerWidth >= 1080,
    clickMode: 'left',
    lastFrameSeq: 0,
    lastFrameUrl: '',
    artifactCache: new Map(),
    renderedSig: '',
    polling: false,
    screenInFlight: false,
    sending: false,
  };

  function apiUrl(path) {
    if (path.startsWith('http://') || path.startsWith('https://')) return path;
    return BASE + path;
  }

  async function api(method, path, body) {
    const headers = { Accept: 'application/json' };
    if (state.token) headers['X-Device-Token'] = state.token;
    let payload;
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      payload = JSON.stringify(body);
    }
    const resp = await fetch(apiUrl(path), { method, headers, body: payload, cache: 'no-store' });
    if (resp.status === 403) {
      showAuthGate('访问令牌无效或已更新，请重新粘贴最新令牌。');
      throw new Error('需要重新验证访问令牌');
    }
    const data = await resp.json().catch(() => ({}));
    if (!resp.ok) throw new Error(data.error || `请求失败 (HTTP ${resp.status})`);
    return data;
  }

  function showToast(msg, ms = 3600) {
    const bar = $('#toast-bar');
    if (!msg) { bar.hidden = true; return; }
    bar.textContent = msg;
    bar.hidden = false;
    clearTimeout(showToast._t);
    showToast._t = setTimeout(() => { bar.hidden = true; }, ms);
  }

  function showAuthGate(errMsg) {
    $('#auth-gate').hidden = false;
    const err = $('#auth-error');
    if (errMsg) { err.textContent = errMsg; err.hidden = false; }
    else { err.hidden = true; }
    $('#auth-token-input').focus();
  }

  function hideAuthGate() {
    $('#auth-gate').hidden = true;
  }

  function esc(str) {
    return String(str || '')
      .replace(/&/g, '&amp;').replace(/</g, '&lt;')
      .replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  }

  function renderMarkdown(raw) {
    const text = String(raw || '').replace(/\r\n/g, '\n');
    const blocks = [];
    const codeTokens = [];
    const stripped = text.replace(/```([a-zA-Z0-9_-]*)\n([\s\S]*?)```/g, (_, lang, code) => {
      const idx = codeTokens.length;
      codeTokens.push(`<pre><code class="lang-${esc(lang)}">${esc(code.replace(/\n$/, ''))}</code></pre>`);
      return `\u0000CODE${idx}\u0000`;
    });

    const formatInline = (s) => {
      let h = esc(s);
      h = h.replace(/`([^`\n]+)`/g, '<code>$1</code>');
      h = h.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
      h = h.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>');
      return h;
    };

    const lines = stripped.split('\n');
    let i = 0;
    while (i < lines.length) {
      const line = lines[i];
      const cm = line.match(/^\u0000CODE(\d+)\u0000$/);
      if (cm) { blocks.push(codeTokens[Number(cm[1])]); i++; continue; }
      if (!line.trim()) { i++; continue; }
      if (/^#{1,3}\s+/.test(line)) {
        const lvl = line.match(/^(#+)/)[1].length;
        blocks.push(`<h${lvl}>${formatInline(line.replace(/^#{1,3}\s+/, ''))}</h${lvl}>`);
        i++; continue;
      }
      if (/^>\s?/.test(line)) {
        const qs = [];
        while (i < lines.length && /^>\s?/.test(lines[i])) { qs.push(formatInline(lines[i].replace(/^>\s?/, ''))); i++; }
        blocks.push(`<blockquote>${qs.join('<br>')}</blockquote>`);
        continue;
      }
      if (/^[-*]\s+/.test(line)) {
        const items = [];
        while (i < lines.length && /^[-*]\s+/.test(lines[i])) { items.push(`<li>${formatInline(lines[i].replace(/^[-*]\s+/, ''))}</li>`); i++; }
        blocks.push(`<ul>${items.join('')}</ul>`);
        continue;
      }
      if (/^\d+\.\s+/.test(line)) {
        const items = [];
        while (i < lines.length && /^\d+\.\s+/.test(lines[i])) { items.push(`<li>${formatInline(lines[i].replace(/^\d+\.\s+/, ''))}</li>`); i++; }
        blocks.push(`<ol>${items.join('')}</ol>`);
        continue;
      }
      const para = [];
      while (i < lines.length && lines[i].trim() && !/^(#{1,3}\s+|>\s?|[-*]\s+|\d+\.\s+|\u0000CODE\d+\u0000$)/.test(lines[i])) {
        para.push(formatInline(lines[i]));
        i++;
      }
      blocks.push(`<p>${para.join('<br>')}</p>`);
    }
    return blocks.join('').replace(/\u0000CODE(\d+)\u0000/g, (_, idx) => codeTokens[Number(idx)] || '');
  }

  function updateHostUi(hostState) {
    if (!hostState) return;
    state.pcOnline = Boolean(hostState.pc_online);
    const pill = $('#host-pill');
    pill.classList.toggle('online', state.pcOnline);
    $('#host-text').textContent = state.pcOnline ? '云电脑 7×24 在线' : '中转待命中';
    const badge = $('#stream-badge');
    badge.classList.toggle('offline', !state.pcOnline);
    badge.querySelector('span').textContent = state.pcOnline ? 'LIVE' : '离线';
    if (hostState.takeover) applyTakeoverUi(hostState.takeover);
  }

  function applyTakeoverUi(tk) {
    if (!tk) return;
    state.takeover = {
      active: Boolean(tk.active),
      requested_by_bot: Boolean(tk.requested_by_bot),
      reason: tk.reason || '',
      run_id: tk.run_id || '',
    };
    const active = state.takeover.active;
    const reqByBot = state.takeover.requested_by_bot;

    const banner = $('#takeover-banner');
    banner.hidden = !reqByBot;
    if (reqByBot) {
      $('#takeover-banner-reason').textContent = state.takeover.reason || '请在云电脑画面中完成登录/验证后点击交还给 Bot。';
    }

    const vp = $('#viewport-wrap');
    vp.classList.toggle('takeover-active', active);
    $('#takeover-overlay-bar').hidden = !active;
    $('#watch-overlay-hint').hidden = active || $('#live-screen-img').hidden;

    const btn = $('#btn-takeover-toggle');
    btn.classList.toggle('active', active);
    btn.textContent = active ? '🤖 交还给 Bot' : '✋ 接管控制';
  }

  // Grok Bot 风格 3D 圆润卡通形象 + 全局指针视线追踪引擎
  const GB_SHAPES = {
    squircle: 'M50,11 C76,11 89,24 89,50 C89,76 76,89 50,89 C24,89 11,76 11,50 C11,24 24,11 50,11 Z',
    capsule: 'M50,10 C71,10 83,22 83,44 L83,56 C83,78 71,90 50,90 C29,90 17,78 17,56 L17,44 C17,22 29,10 50,10 Z',
    ears_round: 'M12,41 C7,41 5,45 5,51 C5,57 7,61 12,61 L15,61 C18,78 31,88 50,88 C69,88 82,78 85,61 L88,61 C93,61 95,57 95,51 C95,45 93,41 88,41 L85,41 C82,23 69,13 50,13 C31,13 18,23 15,41 Z',
    shield: 'M50,11 C68,11 84,18 86,28 C88,48 84,70 67,83 C58,89 42,89 33,83 C16,70 12,48 14,28 C16,18 32,11 50,11 Z',
    hex: 'M50,10 C57,10 81,22 85,30 C89,38 89,62 85,70 C81,78 57,90 50,90 C43,90 19,78 15,70 C11,62 11,38 15,30 C19,22 43,10 50,10 Z',
    droplet: 'M50,10 C64,18 87,37 87,59 C87,79 71,90 50,90 C29,90 13,79 13,59 C13,37 36,18 50,10 Z',
    pebble: 'M50,13 C74,13 89,29 89,52 C89,75 73,89 50,89 C27,89 11,75 11,52 C11,29 26,13 50,13 Z',
    cloud: 'M33,20 C42,11 58,11 67,20 C81,20 90,32 88,47 C92,62 84,78 69,84 C58,90 42,90 31,84 C16,78 8,62 12,47 C10,32 19,20 33,20 Z',
    antenna: 'M50,6 A5.5,5.5 0 1 1 49.9,6 M47.5,14 L52.5,14 L52.5,20 C73,21 86,33 86,54 C86,76 72,89 50,89 C28,89 14,76 14,54 C14,33 27,21 47.5,20 Z',
    tv_bot: 'M24,18 L76,18 C85,18 90,25 90,36 L90,66 C90,78 83,86 71,86 L29,86 C17,86 10,78 10,66 L10,36 C10,25 15,18 24,18 Z',
    diamond_soft: 'M50,9 C60,9 91,38 91,50 C91,62 60,91 50,91 C40,91 9,62 9,50 C9,38 40,9 50,9 Z',
    bear_ears: 'M24,12 C32,12 37,17 38,22 C42,20 58,20 62,22 C63,17 68,12 76,12 C84,12 89,19 88,27 C87,32 84,35 82,37 C86,44 88,52 87,61 C85,78 71,89 50,89 C29,89 15,78 13,61 C12,52 14,44 18,37 C16,35 13,32 12,27 C11,19 16,12 24,12 Z',
    clover: 'M50,12 C62,12 71,16 76,24 C84,29 88,38 88,50 C88,62 84,71 76,76 C71,84 62,88 50,88 C38,88 29,84 24,76 C16,71 12,62 12,50 C12,38 16,29 24,24 C29,16 38,12 50,12 Z',
    bun_ears: 'M33,8 C39,8 43,14 44,24 C46,23.5 54,23.5 56,24 C57,14 61,8 67,8 C73,8 76,16 74,28 C82,35 87,45 87,57 C87,77 72,89 50,89 C28,89 13,77 13,57 C13,45 18,35 26,28 C24,16 27,8 33,8 Z',
    cat_ears: 'M22,13 C27,10 35,17 40,22 C46,20 54,20 60,22 C65,17 73,10 78,13 C83,16 85,29 84,37 C88,45 89,55 86,66 C82,81 69,89 50,89 C31,89 18,81 14,66 C11,55 12,45 16,37 C15,29 17,16 22,13 Z',
  };
  const GB_PALETTE = [
    { shape: 'squircle', hi: '#FFFFFF', mid: '#EAEFF8', sh: '#BAC6DB', out: '#9BA9C2', ey: 50 },
    { shape: 'capsule', hi: '#E6F7FF', mid: '#7DD3FC', sh: '#0284C7', out: '#0369A1', ey: 50 },
    { shape: 'ears_round', hi: '#D7FDE9', mid: '#6EE7B7', sh: '#059669', out: '#047857', ey: 50 },
    { shape: 'shield', hi: '#E6EBFF', mid: '#A5B4FC', sh: '#4F46E5', out: '#4338CA', ey: 50 },
    { shape: 'hex', hi: '#FFF0DB', mid: '#FDBA74', sh: '#EA580C', out: '#C2410C', ey: 50 },
    { shape: 'droplet', hi: '#FFE8EC', mid: '#FDA4AF', sh: '#E11D48', out: '#BE123C', ey: 56 },
    { shape: 'pebble', hi: '#FFF9C8', mid: '#FDE047', sh: '#D97706', out: '#B45309', ey: 50 },
    { shape: 'cloud', hi: '#F4EBFF', mid: '#D8B4FE', sh: '#7C3AED', out: '#6D28D9', ey: 50 },
    { shape: 'antenna', hi: '#D5FCF5', mid: '#5EEAD4', sh: '#0D9488', out: '#0F766E', ey: 56 },
    { shape: 'tv_bot', hi: '#D9FAFF', mid: '#67E8F9', sh: '#0891B2', out: '#0E7490', ey: 52 },
    { shape: 'diamond_soft', hi: '#FEF6CC', mid: '#FCD34D', sh: '#D97706', out: '#B45309', ey: 50 },
    { shape: 'bear_ears', hi: '#FFF0DF', mid: '#FDBA74', sh: '#DC6803', out: '#B54708', ey: 55 },
    { shape: 'clover', hi: '#FFE8F5', mid: '#F9A8D4', sh: '#DB2777', out: '#BE185D', ey: 50 },
    { shape: 'bun_ears', hi: '#F2FDCB', mid: '#BEF264', sh: '#65A30D', out: '#4D7C0F', ey: 58 },
    { shape: 'cat_ears', hi: '#FFE6E6', mid: '#FCA5A5', sh: '#DC2626', out: '#B91C1C', ey: 55 },
  ];
  const GB_MAP = {
    lead: 0, '🦊': 0, research: 1, '🦉': 1, builder: 2, '🐻': 2, verifier: 3, '🐼': 3,
    planner: 4, '🐧': 4, writer: 5, '🐱': 5, companion: 6, '🐰': 6, companion2: 7, spark: 7, '🐶': 7,
    pal: 8, '🐳': 8, code_forge: 9, '🦁': 9, data_hawk: 10, '🐯': 10, ops_butler: 11, '🐨': 11,
    story_weaver: 12, '🦋': 12, soul_harbor: 13, '🐹': 13, chaos_spark: 14, '🐙': 14,
  };
  let gbUid = 0;

  function resolveGrokBotStyle(role) {
    const key = String((role && (role.avatar || role.id)) || role || 'lead').trim().toLowerCase();
    if (key in GB_MAP) return GB_PALETTE[GB_MAP[key]];
    let h = 0;
    for (let i = 0; i < key.length; i++) h = ((h * 31) + key.charCodeAt(i)) | 0;
    return GB_PALETTE[Math.abs(h) % GB_PALETTE.length];
  }

  function renderGrokBotSvg(role) {
    const st = resolveGrokBotStyle(role);
    const gid = `gbg_${++gbUid}`;
    const delay = ((gbUid * 0.73) % 4.5).toFixed(2);
    const ey = st.ey || 50;
    const eyeTop = (ey - 12.2).toFixed(1);
    const glintTop = (ey - 8.2).toFixed(1);
    return `<svg class="gb-avatar" viewBox="0 0 100 100" aria-hidden="true">
      <defs>
        <radialGradient id="${gid}" cx="36%" cy="28%" fx="32%" fy="22%" r="76%">
          <stop offset="0%" stop-color="${st.hi}"/>
          <stop offset="54%" stop-color="${st.mid}"/>
          <stop offset="100%" stop-color="${st.sh}"/>
        </radialGradient>
      </defs>
      <g class="gb-body">
        <ellipse cx="50" cy="90" rx="26" ry="5" fill="rgba(0,0,0,0.38)"/>
        <path d="${GB_SHAPES[st.shape] || GB_SHAPES.squircle}" fill="url(#${gid})" stroke="${st.out}" stroke-width="1.5" stroke-linejoin="round"/>
        <ellipse cx="38" cy="26" rx="13" ry="5.5" transform="rotate(-22 38 26)" fill="rgba(255,255,255,0.28)"/>
        <g class="gb-eyes">
          <g class="gb-blink" style="--blink-delay:-${delay}s">
            <rect x="30.9" y="${eyeTop}" width="11.2" height="24.4" rx="5.6" fill="#0C0E15"/>
            <rect x="57.9" y="${eyeTop}" width="11.2" height="24.4" rx="5.6" fill="#0C0E15"/>
            <circle cx="34.9" cy="${glintTop}" r="1.8" fill="rgba(255,255,255,0.88)"/>
            <circle cx="61.9" cy="${glintTop}" r="1.8" fill="rgba(255,255,255,0.88)"/>
          </g>
        </g>
      </g>
    </svg>`;
  }

  let gazeRaf = 0;
  let gazeClientX = null;
  let gazeClientY = null;
  function updateAllGaze() {
    gazeRaf = 0;
    const svgs = document.querySelectorAll('.gb-avatar');
    for (const svg of svgs) {
      const eyes = svg.querySelector('.gb-eyes');
      const body = svg.querySelector('.gb-body');
      if (!eyes || !body) continue;
      if (gazeClientX === null || gazeClientY === null) {
        eyes.style.transform = 'translate(0px, 0px)';
        body.style.transform = 'translate(0px, 0px)';
        continue;
      }
      const rect = svg.getBoundingClientRect();
      if (rect.width < 2 || rect.height < 2) continue;
      const cx = rect.left + rect.width * 0.5;
      const cy = rect.top + rect.height * 0.5;
      const dx = gazeClientX - cx;
      const dy = gazeClientY - cy;
      const dist = Math.hypot(dx, dy);
      if (dist < 1) {
        eyes.style.transform = 'translate(0px, 0px)';
        body.style.transform = 'translate(0px, 0px)';
      } else {
        const s = Math.tanh(dist / 170);
        const nx = (dx / dist) * s;
        const ny = (dy / dist) * s;
        eyes.style.transform = `translate(${(nx * 10).toFixed(2)}px, ${(ny * 7.2).toFixed(2)}px)`;
        body.style.transform = `translate(${(nx * 1.9).toFixed(2)}px, ${(ny * 1.4).toFixed(2)}px)`;
      }
    }
  }
  function scheduleGaze(x, y) {
    gazeClientX = x;
    gazeClientY = y;
    if (!gazeRaf) gazeRaf = requestAnimationFrame(updateAllGaze);
  }
  window.addEventListener('pointermove', (ev) => scheduleGaze(ev.clientX, ev.clientY), { passive: true });
  window.addEventListener('pointerleave', () => scheduleGaze(null, null), { passive: true });

  function renderBots() {
    const list = $('#bot-list');
    list.replaceChildren();
    for (const r of state.roles) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'bot-item' + (state.room === `role:${r.id}` ? ' active' : '');
      btn.innerHTML = `<span class="bot-badge">${renderGrokBotSvg(r)}</span>
        <span class="bot-text"><strong>${esc(r.name)}</strong><small>${esc(r.description || r.model || '')}</small></span>`;
      btn.onclick = () => switchRoom(`role:${r.id}`);
      list.appendChild(btn);
    }
    const cur = state.roles.find((x) => `role:${x.id}` === state.room) || state.roles[0];
    if (cur) {
      $('#active-bot-avatar').innerHTML = renderGrokBotSvg(cur);
      $('#active-bot-name').textContent = cur.name || '总管';
      $('#active-bot-desc').textContent = `${state.pcOnline ? '7×24 云电脑在线' : '中转待命'} · ${cur.model || 'OpenCode'}`;
    }
    if (gazeClientX !== null) scheduleGaze(gazeClientX, gazeClientY);
  }

  function renderSessions() {
    const list = $('#session-list');
    list.replaceChildren();
    const items = state.sessions.length ? state.sessions : [{ id: 'main', title: '默认会话' }];
    for (const s of items) {
      const row = document.createElement('div');
      row.className = 'session-item' + (s.id === state.session ? ' active' : '');
      row.onclick = () => {
        state.session = s.id;
        closeMobileSidebar();
        loadConversation(true);
      };
      const title = document.createElement('span');
      title.className = 'session-title';
      title.textContent = s.title || (s.id === 'main' ? '主会话' : s.id.startsWith('auto_') ? '⏰ 定时巡检记录' : `会话 ${s.id.slice(0, 6)}`);
      row.appendChild(title);
      if (s.id !== 'main') {
        const del = document.createElement('button');
        del.type = 'button';
        del.className = 'session-del';
        del.title = '删除会话';
        del.textContent = '✕';
        del.onclick = async (ev) => {
          ev.stopPropagation();
          try {
            await api('POST', '/api/sessions', { action: 'delete', room: state.room, session: s.id });
            if (state.session === s.id) state.session = 'main';
            await loadConversation(true);
          } catch (e) { showToast(e.message); }
        };
        row.appendChild(del);
      }
      list.appendChild(row);
    }
  }

  async function fetchArtifactDataUrl(runId, name) {
    const key = `${runId}/${name}`;
    if (state.artifactCache.has(key)) return state.artifactCache.get(key);
    const data = await api('GET', `/api/artifact?id=${encodeURIComponent(runId)}&name=${encodeURIComponent(name)}`);
    if (!data.base64) return '';
    const mime = data.mime || (name.endsWith('.jpg') || name.endsWith('.jpeg') ? 'image/jpeg' : 'image/png');
    const url = `data:${mime};base64,${data.base64}`;
    state.artifactCache.set(key, url);
    return url;
  }

  function renderMessages(forceScroll = false) {
    const sig = JSON.stringify(state.runs.map((r) => [
      r.id, r.status, (r.result || '').length, (r.error || '').length,
      (r.artifacts || []).length, (r.live || []).map((x) => (x.text || '').length).join(','),
      (r.events || []).length,
    ]));
    if (sig === state.renderedSig && !forceScroll) return;
    state.renderedSig = sig;

    const list = $('#message-list');
    const scroller = $('#chat-scroll');
    const nearBottom = scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 120;
    $('#empty-state').hidden = state.runs.length > 0;

    list.replaceChildren();
    const curRole = state.roles.find((x) => `role:${x.id}` === state.room);
    const botName = curRole ? curRole.name : '总管';

    for (const run of state.runs) {
      // User bubble
      const uWrap = document.createElement('div');
      uWrap.className = 'turn-user';
      const pill = document.createElement('div');
      pill.className = 'user-pill';
      pill.textContent = run.prompt || '';
      uWrap.appendChild(pill);
      list.appendChild(uWrap);

      // Bot turn
      const bWrap = document.createElement('div');
      bWrap.className = 'turn-bot';

      const st = run.status || 'done';
      const stLabel = st === 'running' ? '正在云电脑执行…' : st === 'waiting_pc' ? '等待云电脑接手' : st === 'failed' ? '执行中断' : '已完成';
      const head = document.createElement('div');
      head.className = 'bot-head';
      head.innerHTML = `<span class="bot-head-avatar">${renderGrokBotSvg(curRole || 'lead')}</span>
        <strong>${esc(botName)}</strong>
        <span class="status-tag ${esc(st)}">${esc(stLabel)}</span>
        <span>${esc(run.execution_label || '')}</span>`;
      bWrap.appendChild(head);

      // Extract thoughts & live reply
      const liveArr = Array.isArray(run.live) ? run.live : [];
      const liveThought = liveArr.filter((x) => x.kind === 'thought').map((x) => x.text).join('');
      const liveReply = liveArr.filter((x) => x.kind !== 'thought').map((x) => x.text).join('');
      const evs = Array.isArray(run.events) ? run.events : [];
      const evThought = evs.filter((e) => e.phase === 'thought').map((e) => e.text).join('\n');
      const fullThought = (liveThought || evThought || '').trim();
      if (fullThought) {
        const det = document.createElement('details');
        det.className = 'thought-box';
        if (st === 'running' && !liveReply) det.open = true;
        det.innerHTML = `<summary>💭 思考过程 · ${fullThought.length} 字</summary><div class="thought-body">${esc(fullThought)}</div>`;
        bWrap.appendChild(det);
      }

      const stepEvs = evs.filter((e) => !['task', 'thought', 'chat', 'final', 'reply'].includes(e.phase));
      if (stepEvs.length > 0) {
        const sdet = document.createElement('details');
        sdet.className = 'steps-box';
        if (st === 'running') sdet.open = true;
        const rowsHtml = stepEvs.map((e) => {
          const cls = e.phase === 'takeover' ? 'takeover' : (e.phase === 'error' || e.phase === 'tool_error') ? 'error' : '';
          return `<div class="step-row"><span class="step-phase ${cls}">${esc(e.phase)}</span><span>${esc((e.text || '').slice(0, 180))}</span></div>`;
        }).join('');
        sdet.innerHTML = `<summary>⚡ 执行步骤 · ${stepEvs.length} 步</summary><div class="steps-list">${rowsHtml}</div>`;
        bWrap.appendChild(sdet);
      }

      const bodyText = st === 'running' ? (liveReply || run.result || '') : (run.result || '');
      if (bodyText) {
        const prose = document.createElement('div');
        prose.className = 'bot-prose';
        prose.innerHTML = renderMarkdown(bodyText);
        bWrap.appendChild(prose);
      } else if (st === 'running') {
        const prose = document.createElement('div');
        prose.className = 'bot-prose';
        prose.style.color = 'var(--text-muted)';
        prose.textContent = 'Bot 正在思考并操作云电脑，你可以在右侧实时观看画面…';
        bWrap.appendChild(prose);
      }

      if (run.error) {
        const errEl = document.createElement('div');
        errEl.className = 'bot-error';
        errEl.textContent = run.error;
        bWrap.appendChild(errEl);
      }

      const imgs = (run.artifacts || []).map((n) => (typeof n === 'string' ? n : (n && n.name) || '')).filter((n) => /\.(png|jpe?g|webp|gif)$/i.test(n));
      if (imgs.length) {
        const grid = document.createElement('div');
        grid.className = 'artifact-grid';
        for (const fname of imgs) {
          const card = document.createElement('div');
          card.className = 'artifact-card';
          const img = document.createElement('img');
          img.alt = fname;
          const cap = document.createElement('div');
          cap.className = 'artifact-cap';
          cap.innerHTML = `<span>📸 ${esc(fname)}</span><span>点击放大</span>`;
          card.append(img, cap);
          card.onclick = () => {
            if (img.src) openLightbox(img.src);
          };
          grid.appendChild(card);
          fetchArtifactDataUrl(run.id, fname).then((url) => { if (url) img.src = url; }).catch(() => {});
        }
        bWrap.appendChild(grid);
      }

      list.appendChild(bWrap);
    }

    if (forceScroll || nearBottom) {
      requestAnimationFrame(() => { scroller.scrollTop = scroller.scrollHeight; });
    }
  }

  async function loadSettings() {
    const data = await api('GET', '/api/settings');
    state.roles = data.roles || [];
    updateHostUi(data.host_state);
    renderBots();
  }

  async function loadConversation(forceScroll = false) {
    const data = await api('GET', `/api/runs?room=${encodeURIComponent(state.room)}&session=${encodeURIComponent(state.session)}`);
    updateHostUi(data.host_state);
    state.sessions = data.sessions || [];
    state.session = data.session || state.session;
    state.epoch = data.epoch || 0;
    const rawRuns = (data.runs || []).slice().reverse();
    // 拉取正在运行的或最近一条的详情（包含 live 输出与步骤事件）
    const active = rawRuns.find((r) => r.status === 'running' || r.status === 'waiting_pc');
    state.activeRunId = active ? active.id : '';
    if (active) {
      try {
        const detail = await api('GET', `/api/run?id=${encodeURIComponent(active.id)}`);
        const idx = rawRuns.findIndex((r) => r.id === active.id);
        if (idx >= 0) rawRuns[idx] = detail;
      } catch {}
    } else if (rawRuns.length) {
      const last = rawRuns[rawRuns.length - 1];
      if (!last.events) {
        try {
          const detail = await api('GET', `/api/run?id=${encodeURIComponent(last.id)}`);
          rawRuns[rawRuns.length - 1] = detail;
        } catch {}
      }
    }
    state.runs = rawRuns;
    renderBots();
    renderSessions();
    renderMessages(forceScroll);
  }

  async function switchRoom(room) {
    state.room = room;
    state.session = 'latest';
    state.renderedSig = '';
    closeMobileSidebar();
    await loadConversation(true);
  }

  async function sendPrompt(text) {
    const prompt = String(text || '').trim();
    if (!prompt || state.sending) return;
    state.sending = true;
    $('#btn-send').disabled = true;
    try {
      const roleId = state.room.startsWith('role:') ? state.room.slice(5) : 'lead';
      const lastDone = [...state.runs].reverse().find((r) => r.status === 'done');
      const payload = {
        mode: 'chat',
        room: state.room,
        role: roleId,
        session: state.session,
        epoch: state.epoch,
        runtime: 'configured',
        local: false,
        allow_cloud_tools: true,
        allow_workspace_edits: false,
        computer_use: false,
        lead_routing: false,
        prompt,
      };
      if (lastDone && lastDone.id) payload.previous = lastDone.id;
      await api('POST', '/api/runs', payload);
      $('#prompt-input').value = '';
      autoResizeInput();
      await loadConversation(true);
    } catch (e) {
      showToast(e.message);
    } finally {
      state.sending = false;
      updateSendBtn();
    }
  }

  // ===== Live Cloud Computer Stream & Take Over =====
  function isScreenActive() {
    if (document.hidden || !$('#auth-gate').hidden) return false;
    if (window.innerWidth < 1080) return $('#screen-pane').classList.contains('mobile-open');
    return !$('#app').classList.contains('screen-collapsed');
  }

  async function pollCloudScreenFrame() {
    if (!state.token || !isScreenActive() || state.screenInFlight) return;
    state.screenInFlight = true;
    try {
      const st = await api('GET', '/api/cloud-screen/state');
      state.pcOnline = Boolean(st.pc_online);
      $('#active-window-label').textContent = st.active_window || (st.pc_online ? '云电脑 Windows 桌面' : '等待云电脑上线…');
      if (st.takeover) applyTakeoverUi(st.takeover);
      renderWindowStrip(st.windows || []);

      if (st.seq > 0 && st.seq !== state.lastFrameSeq) {
        const resp = await fetch(apiUrl(`/api/cloud-screen/frame?t=${Date.now()}`), {
          headers: { 'X-Device-Token': state.token },
          cache: 'no-store',
        });
        if (resp.status === 200) {
          const blob = await resp.blob();
          const url = URL.createObjectURL(blob);
          const img = $('#live-screen-img');
          img.onload = () => {
            if (state.lastFrameUrl) URL.revokeObjectURL(state.lastFrameUrl);
            state.lastFrameUrl = url;
          };
          img.src = url;
          img.hidden = false;
          $('#viewport-placeholder').hidden = true;
          $('#watch-overlay-hint').hidden = state.takeover.active;
          state.lastFrameSeq = st.seq;
        }
      } else if (!st.pc_online) {
        $('#viewport-status-text').textContent = '云电脑暂时离线，上线后画面将自动恢复…';
      }
    } catch {
      // 忽略单帧网络抖动
    } finally {
      state.screenInFlight = false;
    }
  }

  function renderWindowStrip(wins) {
    const strip = $('#window-strip');
    const clean = (wins || []).filter(Boolean).slice(0, 8);
    if (!clean.length) { strip.hidden = true; return; }
    const sig = clean.join('|');
    if (strip.dataset.sig === sig) return;
    strip.dataset.sig = sig;
    strip.hidden = false;
    strip.replaceChildren();
    for (const title of clean) {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'win-pill';
      b.title = `切换到窗口：${title}`;
      b.textContent = title;
      b.onclick = () => sendRemoteInput({ action: 'focus_window', title });
      strip.appendChild(b);
    }
  }

  function computeNormalizedCoords(imgEl, clientX, clientY) {
    const rect = imgEl.getBoundingClientRect();
    const nw = imgEl.naturalWidth || rect.width;
    const nh = imgEl.naturalHeight || rect.height;
    const scale = Math.min(rect.width / nw, rect.height / nh);
    const drawnW = nw * scale;
    const drawnH = nh * scale;
    const offX = (rect.width - drawnW) / 2;
    const offY = (rect.height - drawnH) / 2;
    const relX = (clientX - rect.left - offX) / drawnW;
    const relY = (clientY - rect.top - offY) / drawnH;
    if (relX < 0 || relX > 1 || relY < 0 || relY > 1) return null;
    return {
      x: Math.max(0, Math.min(1000, Math.round(relX * 1000))),
      y: Math.max(0, Math.min(1000, Math.round(relY * 1000))),
    };
  }

  function flashRipple(clientX, clientY) {
    const vp = $('#viewport-wrap');
    const r = vp.getBoundingClientRect();
    const dot = $('#click-ripple');
    dot.hidden = true;
    dot.style.left = `${clientX - r.left}px`;
    dot.style.top = `${clientY - r.top}px`;
    void dot.offsetWidth;
    dot.hidden = false;
  }

  async function sendRemoteInput(cmd) {
    try {
      await api('POST', '/api/cloud-screen/input', cmd);
      setTimeout(pollCloudScreenFrame, 280);
    } catch (e) {
      showToast(e.message);
    }
  }

  async function setTakeover(action, note = '') {
    try {
      const res = await api('POST', '/api/cloud-screen/takeover', { action, note });
      if (res.takeover) applyTakeoverUi(res.takeover);
      if (action === 'take') {
        openScreenPane();
        showToast('✋ 已进入接管模式：直接点击云电脑画面或使用下方键盘输入。');
      } else {
        showToast('✅ 已交还控制权给 Bot，若任务正在等待接管将自动继续。');
      }
      setTimeout(pollCloudScreenFrame, 260);
    } catch (e) {
      showToast(e.message);
    }
  }

  // ===== Routines 7x24 定时任务 =====
  async function loadRoutines() {
    try {
      const data = await api('GET', '/api/automations');
      state.routines = data.jobs || [];
      const activeCnt = state.routines.filter((j) => j.enabled).length;
      $('#routines-badge').textContent = String(activeCnt);
      if (!$('#routines-modal').hidden) renderRoutinesModal();
    } catch {}
  }

  function renderRoutinesModal() {
    const list = $('#routines-list');
    list.replaceChildren();
    if (!state.routines.length) {
      list.innerHTML = '<p style="color:var(--text-muted);font-size:13px;margin:4px 0;">还没有定时巡检任务。你可以在下方新建，或者直接在聊天里说「每天早上 8:30 帮我…」。</p>';
      return;
    }
    for (const j of state.routines) {
      const sched = j.trigger_type === 'daily'
        ? `每天 ${j.time_hhmm}`
        : j.trigger_type === 'interval'
          ? `每 ${j.interval_minutes} 分钟`
          : j.trigger_type === 'cron'
            ? `Cron: ${j.cron_expr}`
            : j.trigger_type;
      const card = document.createElement('div');
      card.className = 'routine-card';
      card.innerHTML = `
        <div class="routine-top">
          <strong>${j.enabled ? '🟢' : '⏸'} ${esc(j.name)}</strong>
          <div class="routine-actions">
            <button class="btn-subtle sm" data-act="run">▶ 立即运行</button>
            <button class="btn-subtle sm" data-act="toggle">${j.enabled ? '暂停' : '启用'}</button>
            <button class="btn-subtle sm" data-act="delete" style="color:#fda4af">删除</button>
          </div>
        </div>
        <div class="routine-meta">${esc(sched)} · 上次状态：${esc(j.last_status || 'idle')}${j.last_run_at ? ' · ' + esc(j.last_run_at.slice(0, 16).replace('T', ' ')) : ''}</div>
        <div class="routine-prompt">${esc(j.prompt || '')}</div>
        ${j.last_summary ? `<div class="routine-meta">上次摘要：${esc(j.last_summary)}</div>` : ''}
      `;
      card.querySelector('[data-act="run"]').onclick = async () => {
        showToast(`▶ 已触发「${j.name}」在云电脑后台运行…`);
        await api('POST', '/api/automations', { action: 'run_now', id: j.id });
        await loadRoutines();
      };
      card.querySelector('[data-act="toggle"]').onclick = async () => {
        const res = await api('POST', '/api/automations', { action: 'toggle', id: j.id, enabled: !j.enabled });
        state.routines = res.jobs || state.routines;
        renderRoutinesModal();
        loadRoutines();
      };
      card.querySelector('[data-act="delete"]').onclick = async () => {
        const res = await api('POST', '/api/automations', { action: 'delete', id: j.id });
        state.routines = res.jobs || [];
        renderRoutinesModal();
        loadRoutines();
      };
      list.appendChild(card);
    }
  }

  // ===== Layout & Event Wiring =====
  function openScreenPane() {
    if (window.innerWidth < 1080) {
      $('#screen-pane').classList.add('mobile-open');
    } else {
      $('#app').classList.remove('screen-collapsed');
    }
    $('#btn-toggle-screen').setAttribute('aria-pressed', 'true');
    pollCloudScreenFrame();
  }

  function closeScreenPane() {
    $('#screen-pane').classList.remove('fullscreen');
    if (window.innerWidth < 1080) {
      $('#screen-pane').classList.remove('mobile-open');
    } else {
      $('#app').classList.add('screen-collapsed');
    }
    $('#btn-toggle-screen').setAttribute('aria-pressed', 'false');
  }

  function closeMobileSidebar() {
    $('#sidebar').classList.remove('open');
    $('#mobile-backdrop').hidden = true;
  }

  function openLightbox(src) {
    $('#lightbox-img').src = src;
    $('#lightbox').hidden = false;
  }

  function autoResizeInput() {
    const ta = $('#prompt-input');
    ta.style.height = 'auto';
    ta.style.height = Math.min(150, Math.max(24, ta.scrollHeight)) + 'px';
  }

  function updateSendBtn() {
    $('#btn-send').disabled = state.sending || !$('#prompt-input').value.trim();
  }

  function bindEvents() {
    // Auth submit
    $('#auth-submit').onclick = async () => {
      const tok = $('#auth-token-input').value.trim();
      if (!tok) { showAuthGate('请输入访问令牌'); return; }
      state.token = tok;
      try {
        await api('GET', '/paired');
        localStorage.setItem(TOKEN_KEY, tok);
        hideAuthGate();
        await bootstrap();
      } catch (e) {
        state.token = '';
        showAuthGate(e.message || '验证失败');
      }
    };
    $('#auth-token-input').addEventListener('keydown', (e) => {
      if (e.key === 'Enter') $('#auth-submit').click();
    });

    $('#btn-logout').onclick = () => {
      localStorage.removeItem(TOKEN_KEY);
      state.token = '';
      showAuthGate('');
    };

    // Sidebar / Mobile nav
    $('#btn-open-sidebar').onclick = () => {
      $('#sidebar').classList.add('open');
      $('#mobile-backdrop').hidden = false;
    };
    $('#btn-close-sidebar').onclick = closeMobileSidebar;
    $('#mobile-backdrop').onclick = closeMobileSidebar;

    $('#btn-new-session').onclick = async () => {
      try {
        const res = await api('POST', '/api/sessions', { action: 'new', room: state.room });
        state.session = res.session || res.id || 'main';
        state.renderedSig = '';
        closeMobileSidebar();
        await loadConversation(true);
      } catch (e) { showToast(e.message); }
    };

    // Chat composer
    const ta = $('#prompt-input');
    ta.addEventListener('input', () => { autoResizeInput(); updateSendBtn(); });
    ta.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
        e.preventDefault();
        sendPrompt(ta.value);
      }
    });
    $('#composer-form').onsubmit = (e) => { e.preventDefault(); sendPrompt(ta.value); };
    $$('.prompt-card').forEach((btn) => {
      btn.onclick = () => sendPrompt(btn.dataset.prompt);
    });
    $$('.mini-chip').forEach((btn) => {
      btn.onclick = () => {
        if (btn.dataset.quick === 'open-screen') openScreenPane();
        if (btn.dataset.quick === 'open-routines') { $('#routines-modal').hidden = false; renderRoutinesModal(); loadRoutines(); }
      };
    });

    // Screen pane controls
    $('#btn-toggle-screen').onclick = () => {
      if (isScreenActive()) closeScreenPane();
      else openScreenPane();
    };
    $('#btn-screen-close').onclick = closeScreenPane;
    $('#btn-screen-refresh').onclick = () => sendRemoteInput({ action: 'capture' });
    $('#btn-screen-fullscreen').onclick = () => $('#screen-pane').classList.toggle('fullscreen');

    // Take Over buttons
    $('#btn-takeover-toggle').onclick = () => setTakeover(state.takeover.active ? 'release' : 'take');
    $('#btn-banner-take').onclick = () => setTakeover('take');
    $('#btn-banner-release').onclick = () => setTakeover('release');
    $('#btn-overlay-release').onclick = () => setTakeover('release');

    // Quick Chrome URL bar
    $('#url-bar-form').onsubmit = (e) => {
      e.preventDefault();
      const url = $('#cloud-url-input').value.trim();
      if (!url) return;
      showToast(`🌐 正在云电脑 Chrome 中打开 ${url}…`);
      sendRemoteInput({ action: 'open_url', url });
    };

    // Live Screen Canvas interaction
    const img = $('#live-screen-img');
    img.addEventListener('click', (e) => {
      const coords = computeNormalizedCoords(img, e.clientX, e.clientY);
      if (!coords) return;
      if (!state.takeover.active) setTakeover('take');
      flashRipple(e.clientX, e.clientY);
      const act = state.clickMode === 'double' ? 'double_click' : state.clickMode === 'right' ? 'right_click' : 'click';
      sendRemoteInput({ action: act, x: coords.x, y: coords.y });
    });
    img.addEventListener('dblclick', (e) => {
      e.preventDefault();
      const coords = computeNormalizedCoords(img, e.clientX, e.clientY);
      if (!coords) return;
      flashRipple(e.clientX, e.clientY);
      sendRemoteInput({ action: 'double_click', x: coords.x, y: coords.y });
    });
    img.addEventListener('contextmenu', (e) => {
      e.preventDefault();
      const coords = computeNormalizedCoords(img, e.clientX, e.clientY);
      if (!coords) return;
      if (!state.takeover.active) setTakeover('take');
      flashRipple(e.clientX, e.clientY);
      sendRemoteInput({ action: 'right_click', x: coords.x, y: coords.y });
    });
    img.addEventListener('wheel', (e) => {
      if (!state.takeover.active) return;
      e.preventDefault();
      const coords = computeNormalizedCoords(img, e.clientX, e.clientY);
      sendRemoteInput({ action: 'scroll', x: coords ? coords.x : 500, y: coords ? coords.y : 500, delta: e.deltaY > 0 ? -360 : 360 });
    }, { passive: false });

    // Remote keyboard & quick keys
    const rInput = $('#remote-type-input');
    const doType = (enter) => {
      const txt = rInput.value;
      if (!txt) return;
      if (!state.takeover.active) setTakeover('take');
      sendRemoteInput({ action: 'type', text: txt, press_enter: enter });
      rInput.value = '';
    };
    $('#btn-type-send').onclick = () => doType(false);
    $('#btn-type-enter').onclick = () => doType(true);
    rInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); doType(true); }
    });
    $$('[data-click-mode]').forEach((b) => {
      b.onclick = () => {
        state.clickMode = b.dataset.clickMode;
        $$('[data-click-mode]').forEach((x) => x.setAttribute('aria-pressed', String(x === b)));
      };
    });
    $$('[data-scroll]').forEach((b) => {
      b.onclick = () => sendRemoteInput({ action: 'scroll', x: 500, y: 500, delta: Number(b.dataset.scroll) });
    });
    $$('[data-hotkey]').forEach((b) => {
      b.onclick = () => sendRemoteInput({ action: 'hotkey', keys: b.dataset.hotkey });
    });

    // Routines modal
    const openRoutines = () => {
      closeMobileSidebar();
      $('#routines-modal').hidden = false;
      renderRoutinesModal();
      loadRoutines();
    };
    $('#btn-open-routines').onclick = openRoutines;
    $('#btn-toggle-routines-top').onclick = openRoutines;
    $('#btn-close-routines').onclick = () => { $('#routines-modal').hidden = true; };
    $('#routines-modal').onclick = (e) => { if (e.target.id === 'routines-modal') $('#routines-modal').hidden = true; };

    $('#rt-trigger').onchange = () => {
      const v = $('#rt-trigger').value;
      $('#rt-time-wrap').hidden = v !== 'daily';
      $('#rt-interval-wrap').hidden = v !== 'interval';
      $('#rt-cron-wrap').hidden = v !== 'cron';
    };
    $('#routine-form').onsubmit = async (e) => {
      e.preventDefault();
      const job = {
        name: $('#rt-name').value.trim(),
        trigger_type: $('#rt-trigger').value,
        time_hhmm: $('#rt-time').value.trim() || '08:30',
        interval_minutes: Number($('#rt-interval').value || 60),
        cron_expr: $('#rt-cron').value.trim() || '30 8 * * *',
        prompt: $('#rt-prompt').value.trim(),
        enabled: true,
      };
      try {
        const res = await api('POST', '/api/automations', { action: 'upsert', job });
        state.routines = res.jobs || state.routines;
        $('#rt-name').value = '';
        $('#rt-prompt').value = '';
        renderRoutinesModal();
        loadRoutines();
        showToast(`✅ 定时巡检「${job.name}」已创建并在云电脑生效！`);
      } catch (err) {
        showToast(err.message);
      }
    };

    // Lightbox
    $('#lightbox-close').onclick = () => { $('#lightbox').hidden = true; };
    $('#lightbox').onclick = (e) => { if (e.target.id === 'lightbox') $('#lightbox').hidden = true; };
  }

  async function bootstrap() {
    await loadSettings();
    await loadConversation(true);
    await loadRoutines();
    if (isScreenActive()) pollCloudScreenFrame();
  }

  function startLoops() {
    setInterval(async () => {
      if (!state.token || document.hidden || !$('#auth-gate').hidden || state.polling) return;
      state.polling = true;
      try {
        await loadConversation(false);
      } catch {}
      finally { state.polling = false; }
    }, 1400);

    setInterval(() => {
      if (state.token && isScreenActive()) pollCloudScreenFrame();
    }, 480);

    setInterval(() => {
      if (state.token && !document.hidden) loadRoutines();
    }, 9000);
  }

  bindEvents();
  startLoops();
  if (!state.token) {
    showAuthGate('');
  } else {
    bootstrap().catch(() => {});
  }
})();
