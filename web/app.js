'use strict';

const $ = (selector) => document.querySelector(selector);
const nodes = {
  form: $('#compose'), input: $('#prompt'), send: $('#send'), board: $('#board'), empty: $('#empty'),
  messages: $('#messages'), status: $('#run-status'), role: $('#role'), runtime: $('#runtime'),
  local: $('#privacy'), history: $('#history'), roster: $('#roster'), notice: $('#notice'),
};
const modes = {chat: '对话', dispatch: '派单', group: '群聊', swarm: 'Swarm', machine: '本机操作'};
const phases = {task: '消息', assign: '派单', chat: '回复', group: '发言', work: '交付', finish: '汇总',
  handoff: '交接', verify: '验收', error: '失败', tool_request: '工具申请', tool_approved: '已批准',
  tool_denied: '已拒绝', tool_running: '执行工具', tool_result: '本机输出', tool_error: '工具错误', artifact_action: '交付文件',
  native_tool: '原生工具', revision_requested: '要求返工', revision: '修订', verification_pass: '验收通过',
  waiting_pc: '等待电脑上线', active: '执行中'};
const processPhases = new Set(['active', 'tool_request', 'tool_approved', 'tool_denied', 'tool_running', 'tool_result',
  'tool_error', 'native_tool', 'artifact_action', 'verification_pass']);
const states = {running: '进行中', waiting_pc: '等待电脑上线', done: '已完成', partial: '部分完成', failed: '失败'};
const providerNames = {demo: '演示', acp: 'Antigravity ACP', ollama: 'Ollama', lmstudio: 'LM Studio',
  bundled: '本机', llamacpp: 'llama.cpp', codex: 'Codex App Server', grok: 'Grok API', openai: '兼容 API', opencode: 'OpenCode Go'};
const permissionSets = {
  none: [],
  read: ['list', 'read', 'calculate', 'artifact_list', 'artifact_read'],
  edit: ['list', 'read', 'calculate', 'artifact_list', 'artifact_read', 'artifact_write', 'write', 'open', 'powershell'],
};
const imageSuffix = /\.(png|jpe?g|gif|webp)$/i;
let roles = [];
let providers = {};
let groups = [];
let voiceAvailable = false;
let recentRuns = [];
let activeRuns = [];
let conversationRuns = [];
const drafts = new Map();
let view = 'role:lead';
let directory = 'people';
let session = 'main';
let epoch = 0;
let sessionBusy = false;
const lastSession = new Map();
let sessionSignature = '';
let editingGroup = null;
let mode = 'chat';
let leadMode = 'chat';
let dispatchRecipient = '';
let machineRuntime = 'manual';
let taskReturn = null;
let drawerOrigin = null;
const compactDrawer = matchMedia('(max-width: 1000px)');
let surface = 'browser';
let workspace = '';
let desktop = false;
let canEditRoles = false;
let ready = false;
let sending = false;
let pendingSend = null;
let loading = false;
let requestVersion = 0;
let current = null;
let detailRun = null;
let activeFile = null;
let decided = '';
let historySignature = '';
let contactSignature = '';
let skillCatalog = [];
let chosenSkills = new Set();
let editingNewRole = false;
let hostState = null;
let token = new URLSearchParams(location.hash.slice(1)).get('session') || '';
try {
  if (token) {
    sessionStorage.setItem('agy-desktop-session', token);
    history.replaceState(null, '', location.pathname + location.search);
  } else if (!window.sidecar) {
    token = sessionStorage.getItem('agy-desktop-session') || '';
  }
} catch {
  // The current embedded WebView session can also keep the token in memory.
}

function element(tag, className, value) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (value !== undefined) node.textContent = value;
  return node;
}

async function api(operation, payload = {}) {
  let response;
  if (window.agyTablet) return window.agyTablet.request(operation, payload);
  if (window.sidecar) {
    response = await window.sidecar.fetch('/api/bridge', {method: 'POST',
      headers: {'Content-Type': 'application/json'}, body: JSON.stringify({operation, payload})});
  } else {
    const id = encodeURIComponent(payload.id || '');
    const endpoints = {voiceTask:'/api/voice/task',voiceOffer:'/api/voice/offer',voiceStatus:'/api/voice/status',voiceSettings:'/api/voice/settings',models:'/api/models?role=' + encodeURIComponent(payload.role || ''), tuning:'/api/tuning', settings: '/api/settings', recent: '/api/runs', start: '/api/runs', approval: '/api/approval',
      engine: '/api/engine', skills: '/api/skills', connections: '/api/connections', scope: '/api/scope',
      relay: '/api/relay', serverModel: '/api/server-model',
      groups: '/api/groups', sessions: '/api/sessions', room: '/api/runs?room=' + encodeURIComponent(payload.room || '') + '&session=' + encodeURIComponent(payload.session || 'main') + (payload.before ? '&before=' + encodeURIComponent(payload.before) : ''),
      run: '/api/run?id=' + id, artifact: '/api/artifact?id=' + id + '&name=' + encodeURIComponent(payload.name || '')};
    const post = ['start', 'approval', 'scope', 'connections', 'groups', 'sessions', 'tuning', 'voiceOffer', 'voiceSettings', 'voiceTask'].includes(operation)
      || (operation === 'relay' && Boolean(payload.action))
      || (operation === 'serverModel' && Boolean(payload.provider || payload.model || payload.key));
    const options = post ? {method: 'POST', headers: {'Content-Type': 'application/json', 'X-Workbench-Token': token},
      body: JSON.stringify(payload)} : {cache: 'no-store', headers: token ? {'X-Workbench-Token': token} : {}};
    response = await fetch(endpoints[operation], options);
  }
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || '请求失败（' + response.status + '）');
  return data;
}

function notify(message = '') {
  nodes.notice.hidden = !message;
  nodes.notice.textContent = message;
}

function roleById(id) {
  return roles.find((role) => role.id === id);
}
function activeRole() {
  return view.startsWith('role:') ? roleById(view.slice(5)) : null;
}
function activeGroup() {
  return view.startsWith('group:') ? groups.find((group) => group.id === view.slice(6)) : null;
}
function roomId() {
  return activeRole() || activeGroup() ? view : null;
}
function tone(id) {
  return String(Math.max(0, roles.findIndex((role) => role.id === id)) % 5);
}
const faces = {lead:'🦊', research:'🦉', builder:'🐻', verifier:'🐼', planner:'🐧', writer:'🐱', companion:'🐰', companion2:'🐶'};
const avatarChoices = [...Object.values(faces), '🐨','🐯','🐵','🦁','🐸','🐹','🐷','🐳','🐙','🐥','🐢','🦋'];
function faceFor(role) {
  if (!role) return '🙂';
  if (role.avatar || faces[role.id]) return role.avatar || faces[role.id];
  const hash = [...role.id].reduce((value, ch) => (value * 31 + ch.charCodeAt(0)) >>> 0, 0);
  return avatarChoices[8 + hash % (avatarChoices.length - 8)];
}
function avatar(role, group = false) {
  const mark = element('div', 'avatar', '');
  if (group) {
    mark.classList.add('group-avatar');
    const visible = role.members.length > 4 ? 3 : role.members.length;
    for (const id of role.members.slice(0, visible)) {
      const member = roleById(id);
      const cell = element('span', '');
      if (window.AgyAvatars) window.AgyAvatars.renderPortrait(cell, member, faceFor(member));
      else cell.textContent = faceFor(member);
      mark.append(cell);
    }
    if (visible < role.members.length) mark.append(element('span', 'extra-faces', '+' + (role.members.length - visible)));
    mark.classList.toggle('single-face', visible === 1);
    mark.classList.toggle('two-faces', visible === 2 && role.members.length === 2);
  } else if (window.AgyAvatars) {
    window.AgyAvatars.renderPortrait(mark, role, faceFor(role));
  } else {
    mark.textContent = faceFor(role);
  }
  mark.dataset.tone = group ? 'group' : tone(role?.id);
  mark.setAttribute('aria-hidden', 'true');
  return mark;
}
function formatRoute(role) {
  return [providerNames[role.provider] || role.provider, role.model, role.thinking].filter(Boolean).join(' · ');
}
function displayTime(date) {
  return date ? new Intl.DateTimeFormat('zh-CN', {hour: '2-digit', minute: '2-digit', hour12: false}).format(new Date(date)) : '';
}

function draftKey() {
  if (view.startsWith('run:')) return null;
  if (view !== 'machine') return view + '/' + session;
  return 'machine:' + (nodes.runtime.value === 'manual' ? $('#machine-tool').value : 'agent');
}

function rememberDraft() {
  const key = draftKey();
  if (!key) return;
  if (nodes.input.value) drafts.set(key, nodes.input.value);
  else drafts.delete(key);
  showContacts();
  updateSend();
  window.dispatchEvent(new Event('agy-activity'));
}

function restoreDraft() {
  nodes.input.value = drafts.get(draftKey()) || '';
  updateSend();
}

function setComposerMenu(menu, open) {
  menu.open = open;
  if (open) {
    for (const other of document.querySelectorAll('.composer-menu[open]')) {
      if (other !== menu) other.open = false;
    }
  }
}

function showContacts() {
  const search = $('#conversation-search').value.trim().toLowerCase();
  const signature = JSON.stringify([view, directory, search, voiceAvailable, activeRuns.map((r) => [r.room, r.awaiting_approval]),
    roles.map((r) => [r.id, r.name, r.description, r.avatar]), groups, [...drafts.keys()],
    recentRuns.map((run) => [run.room, run.prompt, run.created, run.last_sender, run.last_message])]);
  if (signature === contactSignature) return;
  contactSignature = signature;
  const latest = new Map();
  for (const run of recentRuns) if (run.room && !latest.has(run.room)) latest.set(run.room, run);
  const contact = (record, isGroup) => {
    const id = (isGroup ? 'group:' : 'role:') + record.id;
    const button = element('button', 'contact');
    button.type = 'button';
    button.dataset.room = id;
    if (record.id === 'lead' && !isGroup) button.classList.add('chief-contact');
    button.setAttribute('aria-current', String(view === id));
    const last = latest.get(id);
    const active = activeRuns.find((run) => run.room === id);
    const detail = element('span', 'contact-copy');
    const sender = last?.last_sender;
    const prefix = sender === 'user' ? '我：' : (isGroup && sender ? (roleById(sender)?.name || sender) + '：' : '');
    const note = last ? prefix + (last.last_message || last.snippet || last.prompt) : isGroup ? '你和' + record.members.length + ' 位成员' : record.description;
    const name = element('strong', 'contact-name', record.name);
    if (isGroup) name.append(element('span','group-count',record.members.length + ' 人'));
    if (active) name.append(element('span', active.awaiting_approval ? 'contact-active waiting' : 'contact-active'));
    const draftEntry = [...drafts.entries()].find(([key]) => key.startsWith(id + '/'));
    button.dataset.hasDraft = String(Boolean(draftEntry && !active));
    const subtitle = active ? (active.awaiting_approval ? '等你批准' : '正在执行')
      : draftEntry ? '草稿 · ' + draftEntry[1] : note;
    detail.append(name, element('small', 'contact-meta', subtitle));
    button.append(avatar(record, isGroup), detail);
    if (last) button.title = record.name + ' · ' + displayTime(last.created);
    button.addEventListener('click', () => openConversation(id, {focus: true}));
    return button;
  };
  const section = (title, records, isGroup = false) => {
    const found = records.filter((r) => [r.name, r.id, r.description].join(' ').toLowerCase().includes(search));
    if (!found.length) return null;
    const pane = element('section', 'contact-section');
    if (title) pane.append(element('h2', '', title));
    pane.append(...found.map((r) => contact(r, isGroup)));
    return pane;
  };
  const sections = [search || directory === 'people' ? section('', roles) : null,
    search || directory === 'groups' ? section('', groups, true) : null].filter(Boolean);
  if (voiceAvailable && (directory==='people' || search) && '小伴 我的语音伙伴 千问语音搭子 实时通话 qwen'.includes(search)) {
    const button = element('button','contact voice-contact');
    button.type='button'; button.id='voice-contact';
    const detail=element('span','contact-copy');
    const vName = element('strong','contact-name','小伴');
    vName.append(element('span', 'contact-pill', '实时语音'));
    detail.append(vName, element('small','contact-meta','语音闲聊 · 顺口派单与查进度'));
    button.append(avatar({id: 'pal', name: '小伴'}), detail);
    button.onclick=()=>{setContacts(false); openVoiceDialog(api, surface==='desktop');};
    if (sections.length && directory==='people' && !search)
      sections[0].insertBefore(button,sections[0].children[1] || null);
    else sections.unshift(button);
  }
  $('#show-people').setAttribute('aria-pressed', String(directory === 'people'));
  $('#show-groups').setAttribute('aria-pressed', String(directory === 'groups'));
  $('#show-groups').textContent = '群聊 ' + groups.length;
  $('#contacts').replaceChildren(...(sections.length ? sections : [element('p', 'muted', '没有匹配的联系人或群组。')]));
}

function showHistory() {
  const signature = JSON.stringify([current?.id, recentRuns, activeRuns]);
  if (signature === historySignature) return;
  historySignature = signature;
  const isTask = r => !['chat','group'].includes(r.mode) || r.awaiting_approval || r.status === 'waiting_pc' || r.status === 'failed';
  const taskRuns = activeRuns.filter(isTask);
  const waiting = taskRuns.filter((run) => run.awaiting_approval).length;
  const waitingPc = taskRuns.filter((run) => run.status === 'waiting_pc').length;
  const count = $('#inbox-count');
  count.hidden = !taskRuns.length;
  count.textContent = String(taskRuns.length);
  count.classList.toggle('waiting', Boolean(waiting || waitingPc));
  $('#inbox-summary').textContent = waiting ? waiting + ' 项等你批准'
    : waitingPc ? waitingPc + ' 项等待电脑上线'
    : taskRuns.length ? taskRuns.length + ' 项正在执行' : '当前没有正在执行的任务';
  $('#header-inbox').textContent = taskRuns.length ? '任务 ' + taskRuns.length : '任务';
  const historyButton = (run) => {
    const button = element('button', 'inbox-job');
    button.type = 'button';
    button.dataset.job = run.id;
    if (current?.id === run.id) button.setAttribute('aria-current', 'true');
    const status = element('span', 'inbox-status', run.awaiting_approval ? '等你批准' : states[run.status] || run.status);
    status.dataset.state = run.awaiting_approval ? 'waiting' : run.status;
    const execNote = run.execution_label || (run.execution_host === 'server' ? '云端服务器' : run.execution_host === 'desktop' ? '本机电脑' : '');
    const meta = [execNote, modes[run.mode], ...(run.roles || []).map((id) => roleById(id)?.name || id), displayTime(run.created)].filter(Boolean);
    const info = element('span', 'inbox-info');
    info.append(element('strong', '', run.prompt), element('small', '', meta.join(' · ')));
    button.append(info, status);
    button.addEventListener('click', () => {
      if (!view.startsWith('run:')) taskReturn = view;
      openConversation('run:' + run.id, {focus: true});
    });
    return button;
  };
  const running = taskRuns.sort((a, b) => Number(b.awaiting_approval) - Number(a.awaiting_approval));
  const finished = recentRuns.filter((run) => !['running', 'waiting_pc'].includes(run.status) && isTask(run));
  nodes.history.replaceChildren(...[
    ...(running.length ? [element('h3', '', '进行中'), ...running.map(historyButton)] : []),
    element('h3', '', '最近任务'),
    ...(finished.length ? finished.map(historyButton) : [element('p', 'muted', '暂无任务记录')]),
  ]);
}

function showProfile() {
  const role = activeRole();
  const group = activeGroup();
  const task = view.startsWith('run:');
  const taskMode = task ? current?.mode || recentRuns.find((run) => 'run:' + run.id === view)?.mode : null;
  const badge = $('#profile-avatar');
  const headerFace = role || group ? avatar(role || group, Boolean(group)) : element('div', 'avatar', view === 'machine' || taskMode === 'machine' ? '机' : '记');
  headerFace.id = 'profile-avatar';
  badge.replaceWith(headerFace);
  const welcomeFace = role || group ? avatar(role || group, Boolean(group)) : element('div', 'avatar', view === 'machine' || taskMode === 'machine' ? '机' : '记');
  $('#welcome-avatar').replaceChildren(welcomeFace);
  $('#profile-name').textContent = role?.name || group?.name
    || (view === 'machine' ? '本机操作' : modes[taskMode] || '任务记录');
  $('#profile-route').textContent = role
    ? '你和' + role.name + '的私聊' + (role.provider && role.provider !== 'demo' ? ' · ' + formatRoute(role) : '')
    : group ? group.members.length + ' 位成员 · ' + group.members.map((id) => roleById(id)?.name || id).join(' · ')
    : view === 'machine' ? workspace || '先选择工作目录' : current?.prompt || '工作动态';
  $('#session-bar').hidden = !roomId();
  $('#ask-lead-team').hidden = role?.id !== 'lead';
  $('#edit-group').hidden = !group;
  $('#return-to-conversation').hidden = !task;
  $('#open-machine').hidden = !desktop;
  $('#open-machine').setAttribute('aria-current', String(view === 'machine'));
  $('#profile-edit').hidden = !canEditRoles || !role;
  $('#mode-menu').hidden = role?.id !== 'lead';
  $('#mode-summary').textContent = {chat: '自动分工', dispatch: '指定接单人', swarm: '全队协作'}[mode] || '聊天';
  for (const button of document.querySelectorAll('[data-mode]')) {
    button.setAttribute('aria-pressed', String(button.dataset.mode === mode));
  }
  $('#machine-scope').hidden = view !== 'machine' || surface === 'tablet';
}

function showRoster() {
  const group = activeGroup();
  const role = activeRole();
  const participants = group ? group.members : current?.roles?.length ? current.roles : role ? [role.id] : [];
  const activity = new Map();
  for (const item of current?.events || []) {
    if (item.phase === 'active') activity.set(item.role, 'active');
    else if (['verification_required','verification_skipped'].includes(item.phase)) activity.set(item.role, 'blocked');
    else if (item.phase === 'error') activity.set(item.role, 'error');
    else if (!processPhases.has(item.phase)) activity.set(item.role, 'done');
  }
  nodes.roster.replaceChildren(...participants.map(roleById).filter(Boolean).map((member) => {
    const card = element('article', 'member');
    const detail = element('div');
    const title = element('div', 'member-name');
    title.append(element('strong', '', member.name), element('span', 'member-id', '@' + member.id));
    const status = activity.get(member.id);
    if (status) {
      const badge = element('span', 'member-state', {active: '执行中', done: '已回复', error: '失败', blocked:'待账号验证'}[status]);
      badge.dataset.state = status;
      title.append(badge);
    }
    detail.append(title, element('p', 'member-copy', member.description), element('small', 'member-route', formatRoute(member)));
    card.append(avatar(member), detail);
    return card;
  }));
}

function showMentions() {
  const group = activeGroup();
  $('#mention-menu').hidden = !group;
  $('#mentions').replaceChildren(...(group ? group.members.map(roleById).filter(Boolean).map((role) => {
    const button = element('button', '', '@' + role.name);
    button.type = 'button';
    button.title = '@' + role.id;
    button.addEventListener('click', () => {
      const cursor = nodes.input.selectionStart;
      const space = cursor && !/\s/.test(nodes.input.value[cursor - 1]) ? ' ' : '';
      nodes.input.setRangeText(space + '@' + role.name + ' ', cursor, nodes.input.selectionEnd, 'end');
      setComposerMenu($('#mention-menu'), false);
      nodes.input.focus();
      rememberDraft();
    });
    return button;
  }) : []));
}

function chooseMode(next, runtime) {
  mode = next;
  const role = activeRole();
  if (role?.id === 'lead') leadMode = next;
  const picked = next === 'dispatch' ? dispatchRecipient : nodes.role.value;
  const eligible = roles.filter((candidate) => next === 'dispatch' ? candidate.id !== 'lead'
    : next !== 'machine' || candidate.tools?.length);
  nodes.role.replaceChildren(...eligible.map((candidate) => new Option(candidate.name, candidate.id)));
  if (next === 'chat' && role) nodes.role.value = role.id;
  else if (eligible.some((candidate) => candidate.id === picked)) nodes.role.value = picked;
  else if (next === 'machine' && eligible.some((candidate) => candidate.id === 'builder')) nodes.role.value = 'builder';
  nodes.runtime.querySelector('[value="demo"]').hidden = desktop || mode === 'machine';
  nodes.runtime.querySelector('[value="manual"]').hidden = mode !== 'machine';
  nodes.runtime.value = runtime || (mode === 'machine' ? machineRuntime : desktop ? 'configured' : 'demo');
  showProfile();
  showMentions();
  updateScope();
}

function updateSend() {
  const manual = mode === 'machine' && nodes.runtime.value === 'manual';
  const operation = $('#machine-tool').value;
  const available = manual && operation !== 'powershell' ? $('#machine-path').value.trim() : nodes.input.value.trim();
  $('#session-new').disabled = $('#context-reset').disabled = !ready || loading || sending || sessionBusy;
  $('#session-list').disabled = !ready || loading || sending || sessionBusy;
  nodes.send.disabled = !ready || loading || sending || sessionBusy || inspector.busy() || !available || current?.status === 'running'
    || view.startsWith('run:') || (mode === 'machine' && !workspace);
  const recipient = roleById(nodes.role.value)?.name;
  nodes.send.firstChild.textContent = sending ? '提交中 ' : manual ? '执行 ' : mode === 'dispatch' ? '派给' + (recipient || '专员') + ' '
    : mode === 'swarm' ? '启动协作 ' : '发送 ';
  $('#composer-shortcut').textContent = current?.status === 'running' && !view.startsWith('run:')
    ? '可先写下一条，任务结束后发送'
    : manual ? 'Ctrl+Enter 执行' : 'Enter 发送 · Shift+Enter 换行';
}

function updateScope() {
  const manual = mode === 'machine' && nodes.runtime.value === 'manual';
  const operation = $('#machine-tool').value;
  if (manual) nodes.local.checked = true;
  $('#role-label').hidden = !(mode === 'dispatch' || (mode === 'machine' && !manual));
  $('#runtime-label').hidden = desktop && mode !== 'machine';
  $('#machine-fields').hidden = !manual;
  $('#privacy-label').hidden = manual;
  const canSessionLocal = desktop && surface !== 'tablet' && !manual && Boolean(roomId());
  $('#session-local-label').hidden = !canSessionLocal;
  const sessionLocal = canSessionLocal && $('#session-local').checked;
  const wantsCloud = desktop && !manual && !nodes.local.checked && nodes.runtime.value === 'configured';
  $('#cloud-tools-label').hidden = !wantsCloud;
  $('#workspace-edits').hidden = !desktop || mode === 'machine' || nodes.runtime.value !== 'configured'
    || (!nodes.local.checked && !$('#cloud-tools').checked);
  $('#access-menu').hidden = manual;
  $('#access-summary').textContent = nodes.local.checked ? '仅本地模型'
    : sessionLocal ? '仅本地会话'
    : $('#cloud-tools').checked ? '本机已授权' : '聊天设置';
  $('#access-workspace').hidden = !desktop || mode === 'machine' || surface === 'tablet';
  $('#path-label').hidden = operation === 'powershell';
  $('#overwrite-label').hidden = operation !== 'write';
  $('#choose-workspace').title = workspace || '选择当前工作目录';
  const folder = workspace.split(/[\\/]/).filter(Boolean).at(-1);
  $('#choose-workspace').textContent = folder ? '目录 · ' + folder : surface === 'sidecar' ? '使用当前项目' : '选择工作目录';
  $('#access-workspace').title = workspace;
  nodes.input.hidden = manual && !['write', 'powershell'].includes(operation);
  nodes.input.required = !manual;
  const role = activeRole();
  const group = activeGroup();
  nodes.input.placeholder = manual ? (operation === 'powershell' ? '输入 PowerShell 命令' : '输入要写入的文本')
    : mode === 'machine' ? '说明要在本机执行的操作'
    : mode === 'dispatch' ? '给总管一项需要派给专员的任务'
    : mode === 'swarm' ? '描述目标、交付物与验收要求'
    : group ? '发消息到「' + group.name + '」，可点名群成员'
    : '给' + (role?.name || '总管') + '发消息';
  $('#empty-title').textContent = group ? group.name : role ? '和' + role.name + '聊聊' : mode === 'machine' ? '本机操作' : '任务记录';
  $('#empty-copy').textContent = group ? '直接发消息，群里 ' + group.members.length + ' 位成员都会回复；也可以 @ 点名某个人先说。' : role?.id === 'lead'
    ? '既可以随口聊件犹豫的事，也能顺嘴把具体活儿交代给小队成员。' : role ? role.description + ' · 这是你们两个人的私聊。' : '选择工作目录后开始。';
  const starterMap = {
    '随便聊聊': '我有点纠结，想先跟你聊聊利弊。',
    '请你找人帮我…': '让撰稿员把我们刚说的要点整理成一页。',
    '请总管挑人组队': '请按我的目标挑合适的成员建一个群：',
    '打个招呼': '你好！想找你聊聊。',
    '帮我润色一段话': '帮我推敲并整理下面这段文字：',
    '帮我梳理约束': '帮我梳理这件事的已知信息与待确认约束：',
    '大家都怎么想？': '大家对这件事怎么看？',
    '一起聊个话题': '我们一起头脑风暴一下：',
  };
  const phrases = group ? ['大家都怎么想？', '一起聊个话题']
    : role?.id === 'lead' ? ['随便聊聊', '请你找人帮我…', '请总管挑人组队']
    : role?.id === 'writer' ? ['打个招呼', '帮我润色一段话']
    : role?.id === 'research' ? ['打个招呼', '帮我梳理约束']
    : role ? ['打个招呼'] : [];
  $('#starters').replaceChildren(...phrases.map((label) => {
    const button = element('button', 'starter', label);
    button.type = 'button';
    button.addEventListener('click', () => {
      if (!nodes.input.value.trim()) nodes.input.value = starterMap[label] || label;
      nodes.input.focus(); rememberDraft();
    });
    return button;
  }));
  $('#try-demo').hidden = desktop || !role;
  const standbyLabel = hostState?.standby_active
    ? '云端服务器接力 · ' + (hostState.server_model?.provider_name || '国产模型') + ' · ' + (hostState.server_model?.model || '待配置')
    : '';
  $('#scope').textContent = manual ? (hostState?.standby_active ? '将在电脑上线后执行' : '直接在 Windows 上执行')
    : nodes.runtime.value === 'demo' ? '演示模式'
    : nodes.local.checked ? '仅本地模型（留在电脑）'
    : standbyLabel ? standbyLabel
    : $('#cloud-tools').checked ? '本机电脑 · 任务与本机工具结果发给所选后端'
    : '本机电脑 · 使用 ' + (activeRole()?.model || (activeRole() ? (providerNames[activeRole().provider] || activeRole().provider) : '成员各自的模型'));
  showRoster();
  updateSend();
}

function syncDrawerLayout() {
  const workspaceNode = $('.workspace');
  const overlay = compactDrawer.matches && Boolean(workspaceNode.dataset.drawer);
  $('#drawer-scrim').hidden = !overlay;
  $('.center').inert = overlay;
  $('.left').inert = overlay;
}

function setDrawer(next, restoreFocus = true) {
  const workspaceNode = $('.workspace');
  const previous = workspaceNode.dataset.drawer;
  if (next === previous) return;
  if (next && !previous) drawerOrigin = document.activeElement;
  workspaceNode.dataset.drawer = next;
  $('#details').hidden = next !== 'details';
  $('#run-inbox').hidden = next !== 'inbox';
  $('#toggle-details').setAttribute('aria-expanded', String(next === 'details'));
  $('#open-inbox').setAttribute('aria-expanded', String(next === 'inbox'));
  $('#header-inbox').setAttribute('aria-expanded', String(next === 'inbox'));
  syncDrawerLayout();
  if (next) {
    setContacts(false);
    $(next === 'inbox' ? '#close-inbox' : '#dismiss-details').focus();
  } else {
    if (restoreFocus && drawerOrigin?.isConnected) drawerOrigin.focus({preventScroll: true});
    drawerOrigin = null;
  }
}

function setDetails(open, result = false) {
  if (open) {
    selectTab(result);
    setDrawer('details');
  } else if ($('#details').hidden === false) setDrawer('');
}

function setInbox(open) {
  if (open) setDrawer('inbox');
  else if ($('#run-inbox').hidden === false) setDrawer('');
}

function selectTab(result) {
  $('#members-pane').hidden = result;
  $('#result-pane').hidden = !result;
  $('#tab-members').setAttribute('aria-pressed', String(!result));
  $('#tab-result').setAttribute('aria-pressed', String(result));
}

function showArtifactFile(file) {
  activeFile = file;
  $('#file-preview').hidden = !file;
  $('#result-text').hidden = Boolean(file);
  $('#result-tools').hidden = Boolean(file) || !deliverableText(detailRun || current);
  const preview = $('#file-image');
  preview.hidden = !file?.mime;
  if (file?.mime) {
    preview.alt = file.name;
    preview.src = 'data:' + file.mime + ';base64,' + file.base64;
  } else {
    preview.removeAttribute('src');
  }
  $('#file-text').hidden = Boolean(file?.mime);
  $('#file-text').textContent = file?.text || '';
  $('#file-name').textContent = file?.name || '';
}

async function openArtifact(run, name) {
  const version = requestVersion;
  detailRun = run;
  renderDetails();
  setDetails(true, true);
  try {
    const file = await api('artifact', {id: run.id, name});
    if (version === requestVersion && detailRun?.id === run.id) showArtifactFile(file);
  } catch (error) {
    notify(error.message);
  }
}

function inline(text, node) {
  for (const part of text.split(/(\x60[^\x60\n]+\x60|\*\*[^*\n]+\*\*|@[a-z][a-z0-9_-]*)/gi)) {
    const addressed = part.startsWith('@') && roleById(part.slice(1).toLowerCase());
    if (addressed) node.append(element('span', 'mention', '@' + addressed.name));
    else if (part.startsWith('\x60') && part.endsWith('\x60')) node.append(element('code', '', part.slice(1, -1)));
    else if (part.startsWith('**') && part.endsWith('**')) node.append(element('strong', '', part.slice(2, -2)));
    else node.append(document.createTextNode(part));
  }
  return node;
}

function markdownPreview(text, target) {
  const fragment = document.createDocumentFragment();
  for (const [index, block] of text.split(/\x60{3}[^\n]*\n|\x60{3}/).entries()) {
    if (index % 2) {
      fragment.append(element('pre', '', block.trimEnd()));
      continue;
    }
    for (const paragraph of block.split(/\n\s*\n/)) {
      if (!paragraph.trim()) continue;
      const heading = /^(#{1,6})\s+([^\n]+)(?:\n([\s\S]*))?$/.exec(paragraph.trim());
      if (heading) {
        fragment.append(element('h3', '', heading[2]));
        if (heading[3]) fragment.append(inline(heading[3], element('p')));
      } else {
        const lines = paragraph.trim().split('\n');
        const item = /^(\d+[.)]|[-*])\s+(.+)$/;
        if (lines.every((line) => item.test(line))) {
          const list = element(/^\d/.test(lines[0]) ? 'ol' : 'ul');
          list.append(...lines.map((line) => inline(line.match(item)[2], element('li'))));
          fragment.append(list);
        } else {
          fragment.append(inline(paragraph.trim(), element('p')));
        }
      }
    }
  }
  target.replaceChildren(fragment);
}

function executionBadge(run, roleId = null) {
  if (!run) return null;
  if (run.status === 'waiting_pc') {
    const pill = element('span', 'exec-badge', '⏳ 等待电脑上线');
    pill.dataset.host = 'waiting_pc';
    return pill;
  }
  const host = run.execution_host || (run.origin_host === 'server' ? 'server' : 'desktop');
  const hostPrefix = host === 'server' ? '☁ 云端服务器' : '💻 本机电脑';
  let modelName = '';
  if (roleId && Array.isArray(run.usage?.models)) {
    modelName = run.usage.models.find((m) => m.role === roleId)?.model || '';
  }
  if (!modelName && roleId && Array.isArray(run.events)) {
    const act = [...run.events].reverse().find((e) => e.phase === 'active' && e.role === roleId);
    if (act?.text) {
      const parts = act.text.split(' · ').slice(1).filter((p) => p !== '本机电脑' && p !== '云端服务器');
      modelName = parts.slice(0, 2).join(' · ');
    }
  }
  if (!modelName && run.execution_label) {
    modelName = run.execution_label.replace(/^(本机电脑|云端服务器)\s*·?\s*/, '');
  }
  const label = modelName ? `${hostPrefix} · ${modelName}` : hostPrefix;
  const pill = element('span', 'exec-badge', label);
  pill.dataset.host = host;
  return pill;
}

function messageNode(event, run = null) {
  const row = element('div', event.role === 'user' ? 'message-row is-user' : 'message-row');
  if (event.phase === 'group_created') {
    const group = JSON.parse(event.text);
    const link = element('button', 'group-link', '进入「' + group.name + '」 →');
    link.type = 'button';
    link.onclick = async () => {
      try { await refreshSidebar(); await openConversation('group:' + group.id, {focus:true}); }
      catch (error) { notify(error.message); }
    };
    row.append(link);
    return row;
  }
  const message = element('article', 'message');
  if (event.phase === 'assign') message.classList.add('is-assign');
  else if (['work', 'revision'].includes(event.phase)) message.classList.add('is-work');
  else if (['verify', 'revision_requested'].includes(event.phase)) message.classList.add('is-verify');
  const role = roleById(event.role);
  if (role) {
    const header = element('header');
    header.append(element('strong', '', role.name));
    if (!['chat', 'group'].includes(event.phase)) header.append(element('span', '', phases[event.phase] || event.phase));
    const badge = executionBadge(run, role.id);
    if (badge) header.append(badge);
    message.append(header);
    row.append(avatar(role));
  }
  const content = element('div', 'message-content');
  if (role) markdownPreview(event.text, content);
  else content.append(inline(event.text, element('p')));
  const time = element('time', '', displayTime(event.time));
  if (event.time) time.dateTime = event.time;
  message.append(content, time);
  row.append(message);
  return row;
}

function verificationCard(runId, events) {
  const box = element('aside','account-notice');
  box.append(element('strong','','Antigravity 需要验证 Google 账号'));
  const names = [...new Set(events.map(e => roleById(e.role)?.name || e.role))];
  box.append(element('p','',names.join('、') + '本轮未能回复。'));
  const hint = element('p','', surface === 'desktop' ? '请用连接 Antigravity 的 Google 账号完成验证，再给其中一位成员发消息。' : '请在电脑上的 Antigravity 完成验证，再给其中一位成员发消息。');
  box.append(hint);
  if (surface === 'desktop') {
    const button = element('button','sample','打开 Google 验证页');
    button.type = 'button';
    button.onclick = async () => {
      button.disabled = true;
      try {
        const result = await window.pywebview.api.open_google_verification(runId);
        hint.textContent = result.error || '验证页已在浏览器打开。完成后回到这里，再给一位成员发消息。';
      } catch { hint.textContent = '请在电脑上的 Antigravity 中用相同账号完成验证。'; }
      finally { button.disabled = false; }
    };
    box.append(button);
  }
  return box;
}

function buildTurnTracker(run, events) {
  const stepOrder = [];
  const stepState = new Map();
  const touch = (id, label) => {
    if (!id || id === 'user') return;
    if (!stepState.has(id)) stepOrder.push(id);
    stepState.set(id, label);
  };
  for (const ev of events) {
    if (ev.phase === 'assign') {
      touch(ev.role, '已派单');
      const assignee = /^@([a-z0-9_-]+)/i.exec(ev.text)?.[1]?.toLowerCase();
      if (assignee && !stepState.has(assignee)) touch(assignee, run.status === 'running' ? '准备接手' : '已接单');
    } else if (ev.phase === 'active') {
      touch(ev.role, '处理中');
    } else if (ev.phase === 'tool_request') {
      touch(ev.role, '等待批准');
    } else if (ev.phase === 'tool_running' || ev.phase === 'native_tool') {
      touch(ev.role, '执行工具');
    } else if (ev.phase === 'work' || ev.phase === 'revision') {
      touch(ev.role, '已交付');
    } else if (ev.phase === 'handoff') {
      touch(ev.role, '已交接');
    } else if (ev.phase === 'verify' || ev.phase === 'verification_pass') {
      touch(ev.role, '已核验');
    } else if (ev.phase === 'revision_requested') {
      touch(ev.role, '要求修订');
    } else if (ev.phase === 'finish') {
      touch(ev.role, '已汇总');
    } else if (['verification_required', 'verification_skipped'].includes(ev.phase)) {
      touch(ev.role, '待验证账号');
    } else if (ev.phase === 'error') {
      touch(ev.role, '执行受阻');
    }
  }
  if (!stepOrder.length && Array.isArray(run.roles)) {
    for (const id of run.roles) touch(id, run.status === 'running' ? '处理中' : states[run.status] || '已参与');
  }
  if (!stepOrder.length) return null;
  const bar = element('div', 'turn-tracker');
  const waiting = run.approval && run.approval.id !== decided;
  const badgeText = waiting ? '等你批准'
    : run.status === 'waiting_pc' ? '等待电脑上线'
    : run.status === 'running' ? '小队协作中'
    : run.status === 'done' ? '小队已完成'
    : run.status === 'partial' ? '部分完成 · 待继续'
    : '执行受阻';
  const badge = element('span', 'tracker-badge', badgeText);
  badge.dataset.state = (waiting || run.status === 'waiting_pc') ? 'partial' : run.status;
  bar.append(badge);
  stepOrder.forEach((id, idx) => {
    if (idx > 0) bar.append(element('span', 'tracker-arrow', '→'));
    const member = roleById(id);
    const chip = element('span', 'tracker-step');
    chip.append(
      avatar(member || {id, name: id}),
      element('strong', '', member?.name || id),
      element('small', '', '· ' + stepState.get(id))
    );
    bar.append(chip);
  });
  const loc = executionBadge(run);
  if (loc) bar.append(loc);
  return bar;
}

function waitingPcCard(events) {
  const box = element('aside', 'waiting-pc-card');
  box.append(element('strong', '', '⏳ 等待电脑上线'));
  const note = [...events].reverse().find((e) => e.phase === 'waiting_pc')?.text
    || '此任务需要访问你电脑上的本地文件、软件或登录账号，已保存在接力队列中。';
  box.append(
    element('p', '', note.replace(/^等待电脑上线[：:]\s*/, '')),
    element('small', '', '电脑恢复在线后将按原角色配置自动执行一次，无需重复发送；现在仍可继续聊其他事。')
  );
  return box;
}

function renderTurn(run) {
  const turn = element('section', 'turn');
  turn.dataset.run = run.id;
  const events = run.events.some((item) => item.role === 'user') ? run.events
    : [{role: 'user', phase: 'task', text: run.prompt, time: run.created}, ...run.events];
  const processes = events.filter((item) => processPhases.has(item.phase) || (run.status !== 'waiting_pc' && item.phase === 'waiting_pc'));
  const verification = events.filter(e => ['verification_required','verification_skipped'].includes(e.phase));
  const delegated = ['dispatch', 'swarm'].includes(run.mode)
    || events.some((e) => ['assign', 'work', 'handoff', 'verify', 'revision', 'revision_requested', 'finish'].includes(e.phase));
  const tracker = delegated ? buildTurnTracker(run, events) : null;
  let trackerMounted = false;
  for (const event of events) {
    if (event === verification[0]) turn.append(verificationCard(run.id,verification));
    else if (!['verification_required','verification_skipped','waiting_pc'].includes(event.phase) && !processPhases.has(event.phase)) {
      turn.append(messageNode(event, run));
      if (!trackerMounted && tracker && event.role === 'user') {
        turn.append(tracker);
        trackerMounted = true;
      }
    }
  }
  if (tracker && !trackerMounted) turn.prepend(tracker);
  if (run.status === 'waiting_pc') turn.append(waitingPcCard(events));
  const casual = ['chat', 'group'].includes(run.mode) && !delegated;
  if ((processes.length && (!casual || processes.some(e => e.phase !== 'active'))) || (run.status === 'running' && !casual)) {
    const details = element('details', 'process');
    const status = run.status === 'running' ? '执行进度' : '执行记录';
    details.append(element('summary', '', status + (processes.length ? ' · ' + processes.length + ' 步' : '')));
    const lines = element('ul', 'process-lines');
    for (const item of processes) {
      lines.append(element('li', '', [displayTime(item.time), roleById(item.role)?.name, phases[item.phase], item.text].filter(Boolean).join(' · ')));
    }
    details.append(lines);
    turn.append(details);
  }
  if (run.error && !verification.some(e => e.text === run.error) && !(verification.length && run.error.startsWith('Antigravity 需要验证 Google 账号'))) {
    const errText = run.status === 'partial'
      ? run.error + '（已保留已完成部分，下一步可继续发消息或检查对应成员连接）'
      : run.error;
    turn.append(element('p', 'notice run-error', errText));
  }
  if (run.mode === 'machine' && run.runtime === 'manual' && run.result) {
    const result = element('div', 'machine-result');
    result.append(element('strong', '', '本机执行结果'), element('pre', '', run.result));
    turn.append(result);
  }
  const hasDeliverable = Boolean(deliverableText(run));
  if (run.artifacts?.length || hasDeliverable) {
    const delivery = element('div', 'delivery-row');
    for (const name of run.artifacts || []) {
      const file = element('button', 'sample inline-file');
      file.type = 'button';
      file.addEventListener('click', () => openArtifact(run, name));
      file.append(element('span', '', '📄 ' + name));
      if (imageSuffix.test(name) && 'IntersectionObserver' in window) {
        const observer = new IntersectionObserver((entries) => {
          if (!entries.some((item) => item.isIntersecting)) return;
          observer.disconnect();
          api('artifact', {id: run.id, name}).then((data) => {
            if (!file.isConnected || !data.mime) return;
            const image = element('img');
            image.alt = name;
            image.src = 'data:' + data.mime + ';base64,' + data.base64;
            file.prepend(image);
          }).catch(() => {});
        }, {root: nodes.board});
        observer.observe(file);
      }
      delivery.append(file);
    }
    if (hasDeliverable && !casual) {
      const result = element('button', 'sample deliverable-cta', '查看交付成稿 →');
      result.type = 'button';
      result.addEventListener('click', () => {
        detailRun = run;
        renderDetails();
        setDetails(true, true);
      });
      delivery.append(result);
    }
    turn.append(delivery);
  }
  return turn;
}

function renderTimeline() {
  const nearBottom = nodes.board.scrollHeight - nodes.board.scrollTop - nodes.board.clientHeight < 90;
  const turns = [];
  const rendered = new Map([...nodes.messages.children].map((node) => [node.dataset.run, node]));
  let previousEpoch = 0;
  const boundary = value => {
    const key = 'reset-' + value;
    const node = rendered.get(key) || element('p', 'context-boundary', '上下文已清空 · 从这里重新开始');
    node.dataset.run = key;
    turns.push(node);
  };
  for (const run of conversationRuns) {
    if (run.epoch !== previousEpoch) boundary(run.epoch);
    previousEpoch = run.epoch;
    const signature = JSON.stringify([run.status, run.events.at(-1)?.seq, run.error, run.result, run.artifacts, run.execution_host, run.execution_label]);
    let pane = rendered.get(run.id);
    if (!pane || pane.signature !== signature) {
      const open = pane?.querySelector('.process')?.open;
      pane = renderTurn(run);
      pane.signature = signature;
      if (open && pane.querySelector('.process')) pane.querySelector('.process').open = true;
    }
    turns.push(pane);
  }
  if (roomId() && epoch > previousEpoch) boundary(epoch);
  if (pendingSend?.view === view && pendingSend.session === session) {
    const pane = rendered.get('pending') || element('section', 'turn pending-turn');
    if (!pane.dataset.run) {
      pane.dataset.run = 'pending';
      pane.append(messageNode({role: 'user', text: pendingSend.text, time: pendingSend.time}));
    }
    turns.push(pane);
  }
  const oldTurns = [...nodes.messages.children];
  if (oldTurns.length !== turns.length || oldTurns.some((node, index) => node !== turns[index])) {
    nodes.messages.replaceChildren(...turns);
  }
  nodes.messages.hidden = !turns.length;
  nodes.empty.hidden = Boolean(turns.length);
  if (nearBottom) nodes.board.scrollTop = nodes.board.scrollHeight;
  showJumpLatest();
}

function showJumpLatest() {
  $('#jump-latest').hidden = nodes.board.scrollHeight - nodes.board.scrollTop - nodes.board.clientHeight < 105
    || nodes.messages.hidden;
}

function hideLiveBody(collapsed) {
  $('#live-body').hidden = collapsed;
  $('#toggle-live').textContent = collapsed ? '展开' : '收起';
  $('#toggle-live').setAttribute('aria-expanded', String(!collapsed));
}

const stages = {conversation: '正在回复', plan: '拆解并分配任务', chat: '准备回复', work: '执行分配的任务',
  group: '准备发言', verify: '检查交付结果', handoff: '处理协作交接', revision: '按反馈修订',
  finish: '汇总结果', machine: '决定所需的本机操作'};
const answers = new Set(['chat', 'work', 'group', 'finish', 'verify', 'handoff', 'revision', 'error', 'verification_required', 'verification_skipped']);

function activeSteps(run) {
  const active = new Map();
  for (const event of run.events) {
    const id = event.role;
    if (event.phase === 'active') {
      const [step, ...route] = event.text.split(' · ');
      active.set(id, {label: stages[step] || '正在处理', note: route.join(' · ')});
    } else if (event.phase === 'assign') {
      active.delete(id);
      const assignee = /^@([a-z0-9_-]+)/i.exec(event.text)?.[1];
      if (assignee && !active.has(assignee)) active.set(assignee, {label: '已派单，准备开始'});
    } else if (event.phase === 'native_tool') {
      active.set(id, {label: event.text});
    } else if (event.phase === 'tool_running') {
      active.set(id, {label: '正在执行 · ' + event.text});
    } else if (event.phase === 'tool_result') {
      active.set(id, {label: '工具已返回，整理结果'});
    } else if (answers.has(event.phase)) {
      active.delete(id);
    }
  }
  if (run.approval && run.approval.id !== decided) {
    const approval = run.approval;
    active.set(approval.role || 'user', {label: approval.label, note: approval.target, waiting: true});
  }
  return [...active].map(([role, step]) => ({role, ...step}));
}

function showElapsed() {
  if ($('#live-panel').hidden) return;
  const pending = pendingSend?.view === view && pendingSend.session === session;
  const started = pending ? pendingSend.time : current?.created;
  if (!started) return;
  const elapsed = Math.max(0, Math.floor((Date.now() - Date.parse(started)) / 1000));
  const seconds = String(elapsed % 60).padStart(2, '0');
  const time = $('#live-time');
  time.dateTime = 'PT' + elapsed + 'S';
  time.textContent = elapsed >= 60 ? Math.floor(elapsed / 60) + ':' + seconds : elapsed + ' 秒';
}

function renderActivity() {
  const pending = pendingSend?.view === view && pendingSend.session === session;
  const running = current?.status === 'running';
  const approval = running && current.approval && current.approval.id !== decided;
  const panel = $('#live-panel');
  window.dispatchEvent(new Event('agy-activity'));
  panel.hidden = !(pending || running);
  if (panel.hidden) return;
  panel.dataset.state = approval ? 'waiting' : 'running';
  const title = approval ? '等你批准' : pending ? '正在发送' : ['chat','group'].includes(current?.mode) ? ((roleById(activeSteps(current).at(-1)?.role)?.name || activeRole()?.name || '群成员') + '正在回复…') : '正在执行';
  if ($('#live-title').textContent !== title) $('#live-title').textContent = title;
  const steps = running ? activeSteps(current) : [];
  if (!steps.length) {
    steps.push({role: current?.roles?.[0] || activeRole()?.id || 'user',
      label: pending ? '正在交给工作台' : '正在准备下一步'});
  }
  $('#live-roles').replaceChildren(...steps.map((step) => {
    const role = roleById(step.role);
    const line = element('article', 'live-role');
    line.dataset.waiting = String(Boolean(step.waiting));
    const content = element('div', 'live-role-copy');
    content.append(element('strong', '', role?.name || '本机工具'), element('span', 'live-step', step.label));
    if (step.note && !['chat','group'].includes(current?.mode)) content.append(element('small', '', step.note));
    line.append(avatar(role), content);
    return line;
  }));
  const output = $('#live-output');
  const previous = [...output.children].map((card) => {
    const pre = card.querySelector('pre');
    return {key: card.dataset.key, position: pre.scrollTop, atEnd: pre.scrollHeight - pre.scrollTop - pre.clientHeight < 20};
  });
  const cards = (running ? current.live || [] : []).map((item) => {
    const card = element('div', 'live-preview');
    card.dataset.key = item.role + ':' + item.kind;
    const label = item.kind === 'command' ? '命令输出' : (roleById(item.role)?.name || 'Agent') + '正在回复';
    card.append(element('strong', '', label), element('pre', '', item.text));
    return card;
  });
  output.replaceChildren(...cards);
  for (const card of cards) {
    const pre = card.querySelector('pre');
    const old = previous.find((entry) => entry.key === card.dataset.key);
    pre.scrollTop = old?.atEnd !== false ? pre.scrollHeight : old.position;
  }
  showElapsed();
}

function deliverableText(run) {
  if (!run) return '';
  if (run.mode !== 'machine' && Array.isArray(run.events)) {
    const latestByRole = new Map();
    for (const e of run.events) {
      if (['work', 'revision'].includes(e.phase) && e.text?.trim()) {
        latestByRole.set(e.role, e.text.trim());
      }
    }
    if (latestByRole.size) {
      const body = [...latestByRole.entries()].map(([roleId, content]) => latestByRole.size > 1
        ? '### ' + (roleById(roleId)?.name || roleId) + ' · 交付\n\n' + content
        : content).join('\n\n');
      return run.result && !body.includes(run.result.trim())
        ? body + '\n\n### 总管小结\n\n' + run.result.trim()
        : body;
    }
  }
  return run.result || '';
}

function renderDetails() {
  const run = detailRun || current;
  const text = deliverableText(run);
  $('#result-dot').hidden = !text && !run?.artifacts?.length;
  $('#no-result').hidden = Boolean(text || run?.artifacts?.length);
  const list = $('#artifact-files');
  list.hidden = !run?.artifacts?.length;
  list.replaceChildren(...(run?.artifacts || []).map((name) => {
    const button = element('button', 'sample', '📄 ' + name);
    button.type = 'button';
    button.addEventListener('click', () => openArtifact(run, name));
    return button;
  }));
  markdownPreview(text, $('#result-text'));
  showArtifactFile(null);
}

function updateCurrent() {
  current = conversationRuns.at(-1) || null;
  inspector.refresh();
  if (view.startsWith('run:')) nodes.form.hidden = current?.status !== 'running';
  nodes.status.hidden = !current || (['chat','group'].includes(current.mode) && current.status === 'done');
  const waiting = current?.approval && current.approval.id !== decided;
  nodes.status.dataset.state = waiting ? 'waiting' : current?.status || '';
  nodes.status.textContent = waiting ? '等你批准' : states[current?.status] || '';
  renderTimeline();
  if (!activeFile && !detailRun) renderDetails();
  showHistory();
  showRoster();
  showApproval(current?.approval);
  renderActivity();
  updateSend();
}

function showApproval(approval) {
  const pane = $('#approval');
  const active = approval && approval.id !== decided;
  pane.hidden = !active;
  if (!active) return;
  const tool = approval.tool;
  $('#approval-title').textContent = '等待批准 · ' + approval.label;
  $('#approval-target').textContent = approval.target;
  $('#approval-explain').textContent = tool.op === 'powershell'
    ? '命令以当前 Windows 用户权限运行。'
    : tool.op === 'write' ? (tool.overwrite ? '此操作会替换已有文件。' : '此操作只写新文件。')
    : '使用 Windows 关联应用打开。';
  const detail = tool.script ?? tool.text ?? '';
  $('#approval-details').hidden = !detail;
  $('#approval-details').textContent = detail;
}

async function decide(allow) {
  const approval = current?.approval;
  if (!approval || decided === approval.id) return;
  const runId = current.id;
  decided = approval.id;
  showApproval(approval);
  renderActivity();
  try {
    await api('approval', {run: runId, id: approval.id, allow});
  } catch (error) {
    decided = '';
    if (current?.id === runId) {
      showApproval(approval);
      renderActivity();
      notify(error.message);
    }
  }
}

function setContacts(open) {
  $('.workspace').dataset.contacts = open ? 'open' : '';
  $('#open-contacts').setAttribute('aria-expanded', String(open));
}

function updateConnectionBar() {
  const dot = $('#live-dot');
  if (hostState?.standby_active) {
    if (dot) dot.dataset.mode = 'standby';
    const srvName = hostState.server_model?.provider_name || '服务器';
    $('#connection').textContent = '电脑离线 · ' + srvName + ' 接力中';
  } else if (hostState?.connected_via === 'server' && hostState?.pc_online) {
    if (dot) dot.dataset.mode = '';
    $('#connection').textContent = '电脑在线 · 已恢复本机配置';
  } else if (surface === 'sidecar') {
    if (dot) dot.dataset.mode = '';
    $('#connection').textContent = 'Antigravity 侧栏已连接';
  } else if (surface === 'tablet') {
    if (dot) dot.dataset.mode = '';
    $('#connection').textContent = '已连电脑 · 本机模型在线';
  } else if (hostState?.relay_connected) {
    if (dot) dot.dataset.mode = '';
    $('#connection').textContent = '工作台在线 · 离线接力已同步';
  } else {
    if (dot) dot.dataset.mode = '';
    $('#connection').textContent = '工作台在线';
  }
  const srvBtn = $('#open-server-model');
  if (srvBtn) srvBtn.hidden = hostState?.connected_via !== 'server';
}

async function applyHostState(nextState) {
  if (!nextState) return;
  const prevOnline = hostState?.pc_online;
  const prevStandby = hostState?.standby_active;
  const prevModel = hostState?.server_model?.model;
  hostState = nextState;
  updateConnectionBar();
  if ((prevOnline !== undefined && prevOnline !== nextState.pc_online)
      || (prevStandby !== undefined && prevStandby !== nextState.standby_active)
      || (prevModel && prevModel !== nextState.server_model?.model)) {
    try {
      const fresh = await api('settings');
      roles = fresh.roles;
      if (fresh.host_state) hostState = fresh.host_state;
    } catch {}
    showProfile();
    updateScope();
  }
}

async function refreshSidebar() {
  const data = await api('recent');
  if (data.host_state) await applyHostState(data.host_state);
  if (data.directory && JSON.stringify(data.directory) !== JSON.stringify(roles.map(r => [r.id,r.name,r.description,r.avatar || null]))) {
    roles = (await api('settings')).roles;
    showProfile(); showMentions(); showRoster();
  }
  recentRuns = data.runs;
  activeRuns = data.active || [];
  const oldGroup = activeGroup();
  groups = data.groups || [];
  if (oldGroup && JSON.stringify(oldGroup) !== JSON.stringify(activeGroup())) {
    showProfile(); showMentions(); showRoster(); updateScope();
  }
  showContacts();
  showHistory();
  window.dispatchEvent(new Event('agy-activity'));
}

function applySession(snapshot) {
  session = snapshot.session;
  epoch = snapshot.epoch;
  lastSession.set(view, session);
  const currentEntry = (snapshot.sessions || []).find((item) => item.id === session);
  if ($('#session-local')) $('#session-local').checked = Boolean(currentEntry?.local_only);
  if (ready) updateScope();
  const signature = JSON.stringify([session, snapshot.sessions]);
  if (signature !== sessionSignature) {
    const list = snapshot.sessions;
    $('#session-list').replaceChildren(...list.map((item,index) =>
      new Option((list.length - index) + ' · ' + (item.local_only ? '🔒 仅本地 · ' : '') + item.title, item.id)));
    $('#session-list').value = session;
    sessionSignature = signature;
  }
}
async function changeSession(action) {
  if (loading || sending || !roomId() || sessionBusy) return;
  const origin = view, version = requestVersion;
  sessionBusy = true;
  updateSend();
  try {
    const result = await api('sessions', {action, room:origin, session, epoch});
    if (version === requestVersion) await openConversation(origin, {focus:true, selected:result.session});
  } catch (error) { if (version === requestVersion) notify(error.message); }
  finally { sessionBusy = false; updateSend(); }
}
async function openConversation(next, {focus = false, selected = null} = {}) {
  if (!selected && next === view && !loading && current && !next.startsWith('run:')) {
    setContacts(false);
    setDrawer('');
    if (focus && !nodes.input.hidden && !matchMedia('(max-width: 640px)').matches) nodes.input.focus();
    return;
  }
  $('#older-turns').hidden = true;
  const sameRoom = ready && session !== 'latest' && $('#session-list').options.length && next === view && Boolean(roomId());
  const routing = sameRoom ? {runtime:nodes.runtime.value, local:nodes.local.checked,
    cloud:$('#cloud-tools').checked, edits:$('#allow-edits').checked} : null;
  inspector.close();
  const version = ++requestVersion;
  view = next;
  session = selected || lastSession.get(view) || 'latest';
  epoch = 0;
  if (next.startsWith('group:')) directory = 'groups';
  if (next.startsWith('role:')) directory = 'people';
  $('.workspace').dataset.taskView = String(next.startsWith('run:'));
  conversationRuns = [];
  current = null;
  detailRun = null;
  loading = true;
  nodes.form.hidden = next.startsWith('run:');
  nodes.local.checked = routing ? routing.local : !desktop;
  $('#cloud-tools').checked = routing?.cloud || false;
  $('#allow-edits').checked = routing?.edits || false;
  for (const menu of document.querySelectorAll('.composer-menu[open]')) menu.open = false;
  hideLiveBody(false);
  notify();
  setContacts(false);
  setDrawer('', false);
  showContacts();
  chooseMode(next === 'machine' ? 'machine' : next.startsWith('group:') ? 'group' : next === 'role:lead' ? leadMode : 'chat', routing?.runtime || undefined);
  restoreDraft();
  updateCurrent();
  if (focus) {
    if (next.startsWith('run:')) $('#return-to-conversation').focus();
    else if (!nodes.input.hidden && !matchMedia('(max-width: 640px)').matches) nodes.input.focus();
    else if (next === 'machine') $('#machine-tool').focus();
  }
  try {
    if (next.startsWith('run:')) {
      const run = await api('run', {id: next.slice(4)});
      if (version !== requestVersion) return;
      conversationRuns = [run];
    } else if (roomId() || next === 'machine') {
      const response = next === 'machine' ? await api('recent') : await api('room', {room: next, session});
      const runs = next === 'machine' ? response.runs.filter((run) => run.mode === 'machine') : response.runs;
      const details = await Promise.all(runs.slice(0, 15).reverse().map((run) => api('run', {id: run.id})));
      if (version !== requestVersion) return;
      if (next !== 'machine') {
        const typed = session === 'latest' ? drafts.get(draftKey()) : '';
        if (typed) drafts.delete(draftKey());
        $('#older-turns').hidden = runs.length <= details.length;
        applySession(response);
        if (typed) drafts.set(draftKey(), typed);
        restoreDraft();
      }
      conversationRuns = details;
    }
    showProfile();
    updateCurrent();
    nodes.board.scrollTop = nodes.board.scrollHeight;
  } catch (error) {
    if (version === requestVersion) notify(error.message);
  } finally {
    if (version === requestVersion) {
      loading = false;
      updateSend();
    }
  }
}

function previousTurn(payload) {
  if (!['chat', 'group'].includes(payload.mode)) return null;
  const group = activeGroup();
  const mentioned = [...new Set([...payload.prompt.matchAll(/(?<![\w@])@([a-z][a-z0-9_-]{0,23})\b/gi)]
    .map((match) => match[1].toLowerCase()).filter((id) => roleById(id)))];
  const participants = group ? mentioned.length ? mentioned : group.members : [payload.role];
  const previous = [...conversationRuns].reverse().find((run) => (run.status === 'done' || run.mode === 'group' && run.status === 'partial' && run.result) && (run.mode === payload.mode || payload.room === 'role:lead' && ['dispatch','swarm'].includes(run.mode))
    && run.session === session && run.epoch === epoch && run.runtime === payload.runtime && run.local === payload.local
    && (!run.cloud_tools || payload.allow_cloud_tools)
    && (group || payload.room === 'role:lead' || run.roles.join(':') === participants.join(':')));
  return previous?.id || null;
}

async function submit(event) {
  event?.preventDefault();
  if (nodes.send.disabled) return;
  const version = requestVersion;
  const key = draftKey();
  const original = nodes.input.value;
  const payload = {request_id: 'req_' + crypto.randomUUID(), mode, role: nodes.role.value, runtime: nodes.runtime.value, local: nodes.local.checked,
    prompt: nodes.input.value.trim(), allow_workspace_edits: !$('#workspace-edits').hidden && $('#allow-edits').checked,
    allow_cloud_tools: !$('#cloud-tools-label').hidden && $('#cloud-tools').checked};
  if (roomId()) Object.assign(payload, {room:view, session, epoch});
  if (mode === 'chat' && payload.room === 'role:lead') payload.lead_routing = true;
  if (mode === 'machine' && payload.runtime === 'manual') {
    const op = $('#machine-tool').value;
    payload.tool = op === 'powershell' ? {op, script: nodes.input.value} : {op, path: $('#machine-path').value.trim()};
    if (op === 'write') Object.assign(payload.tool, {text: nodes.input.value, overwrite: $('#overwrite').checked});
    delete payload.prompt;
  }
  const previous = previousTurn(payload);
  if (previous) payload.previous = previous;
  sending = true;
  pendingSend = {view, session, time: new Date().toISOString(),
    text: payload.prompt || $('#machine-tool').selectedOptions[0].textContent};
  notify();
  hideLiveBody(false);
  renderTimeline();
  renderActivity();
  nodes.board.scrollTop = nodes.board.scrollHeight;
  updateSend();
  try {
    const started = await api('start', payload);
    if (payload.room === 'role:lead' && ['dispatch','swarm'].includes(payload.mode)) {
      leadMode = 'chat';
      if (version === requestVersion) chooseMode('chat', payload.runtime);
    }
    if (key && drafts.get(key) === original) drafts.delete(key);
    if (key && draftKey() === key && nodes.input.value === original) nodes.input.value = '';
    showContacts();
    if (version === requestVersion) {
      const run = await api('run', {id: started.id});
      if (version === requestVersion) {
        pendingSend = null;
        conversationRuns = [...conversationRuns, run];
        detailRun = null;
        activeFile = null;
        updateCurrent();
        nodes.board.scrollTop = nodes.board.scrollHeight;
      }
    }
    await refreshSidebar();
  } catch (error) {
    if (version === requestVersion) notify(error.message);
  } finally {
    sending = false;
    pendingSend = null;
    renderTimeline();
    renderActivity();
    updateSend();
  }
}

async function poll() {
  try {
    const version = requestVersion;
    if (['running', 'waiting_pc'].includes(current?.status) && !loading) {
      const previous = current;
      const run = await api('run', {id: previous.id});
      if (version === requestVersion && current?.id === run.id
          && (previous.events.at(-1)?.seq !== run.events.at(-1)?.seq || previous.status !== run.status
            || previous.execution_host !== run.execution_host || previous.execution_label !== run.execution_label
            || previous.approval?.id !== run.approval?.id
            || previous.artifacts?.join('\n') !== run.artifacts?.join('\n')
            || JSON.stringify(previous.usage) !== JSON.stringify(run.usage)
            || JSON.stringify(previous.live) !== JSON.stringify(run.live))) {
        conversationRuns[conversationRuns.length - 1] = run;
        updateCurrent();
      }
    }
    await refreshSidebar();
    if (roomId() && version === requestVersion && !loading && !sending) {
      const snapshot = await api('room', {room:view, session});
      if (snapshot.host_state) await applyHostState(snapshot.host_state);
      if (version === requestVersion && !sending && !loading) {
        const changed = epoch !== snapshot.epoch;
        applySession(snapshot);
        if (changed || snapshot.runs[0]?.id !== current?.id) {
          const known = new Map(conversationRuns.filter(r => !['running', 'waiting_pc'].includes(r.status)).map(r => [r.id,r]));
          const turns = await Promise.all(snapshot.runs.slice(0,15).reverse().map(r => known.get(r.id) || api('run',{id:r.id})));
          if (version === requestVersion && !sending) {
            const firstKnown = conversationRuns.findIndex(r => r.id === turns[0]?.id);
            if (firstKnown >= 0) conversationRuns = [...conversationRuns.slice(0,firstKnown), ...turns];
            else {
              conversationRuns = turns;
              $('#older-turns').hidden = snapshot.runs.length <= turns.length;
            }
            updateCurrent();
          }
        }
      }
    }
    updateConnectionBar();
  } catch {
    if ($('#live-dot')) $('#live-dot').dataset.mode = 'offline';
    $('#connection').textContent = surface === 'tablet' ? '正在切换至备用服务或重连…' : '本机服务暂未连接';
  } finally {
    setTimeout(poll, (current?.status === 'running' || activeRuns.length || sending) ? 600 : 1300);
  }
}

async function init() {
  try {
    const settings = await api('settings');
    ({roles, surface} = settings);
    hostState = settings.host_state || null;
    if (settings.relay_fallback && window.agyTablet?.saveRelay) {
      window.agyTablet.saveRelay(settings.relay_fallback);
    }
    voiceAvailable = Boolean(settings.voice_available);
    document.body.dataset.surface = surface;
    $('#talk-to-pal').hidden = !voiceAvailable;
    window.dispatchEvent(new Event('agy-surface'));
    providers = settings.providers || {};
    token = settings.token;
    desktop = settings.desktop;
    canEditRoles = settings.connections;
    workspace = settings.workspace || '';
    $('#tablet-pair').hidden = surface !== 'desktop';
    $('#edit-roles').hidden = !canEditRoles;
    $('#create-role').hidden = !canEditRoles;
    updateConnectionBar();
    await refreshSidebar();
    ready = true;
    await openConversation('role:lead');
    poll();
  } catch (error) {
    $('#connection').textContent = surface === 'tablet' ? '与电脑断开，正在重连' : '本机服务暂未连接';
    notify(error.message);
    setTimeout(init, 1800);
  }
}

function configNotice(message = '') {
  $('#config-notice').hidden = !message;
  $('#config-notice').textContent = message;
}

function showSkills() {
  const skills = new Map(skillCatalog.map((item) => [item.path, item]));
  for (const path of chosenSkills) {
    if (!skills.has(path)) skills.set(path, {path, name: path.split(/[\\/]/).at(-2) || path});
  }
  const checkboxes = [...skills.values()].map((item) => {
    const label = element('label', 'skill-option');
    const input = element('input');
    input.type = 'checkbox';
    input.checked = chosenSkills.has(item.path);
    input.addEventListener('change', () => {
      if (input.checked && chosenSkills.size >= 4) {
        input.checked = false;
        configNotice('每个角色最多选 4 项 Skills。');
      } else {
        if (input.checked) chosenSkills.add(item.path);
        else chosenSkills.delete(item.path);
        configNotice();
      }
    });
    const name = element('span', '', item.name);
    name.title = item.description || '';
    label.append(input, name);
    return label;
  });
  $('#skill-list').replaceChildren(...checkboxes);
}

function setProviderFields() {
  const kind = $('#connection-provider').value;
  const original = editingNewRole ? null : roleById($('#connection-role').value);
  $('#key-entry').hidden = !['grok', 'openai', 'opencode'].includes(kind);
  $('#key-state').textContent = original?.provider === kind && original.key_configured
    ? '已配置密钥，留空则保留。' : '密钥由 Windows 为当前用户加密保存。';
  $('#endpoint-entry').hidden = !['openai', 'ollama', 'lmstudio', 'llamacpp'].includes(kind);
  $('#native-skills').hidden = kind !== 'codex';
  $('#connection-permissions').parentElement.hidden = kind === 'acp';
  showSkills();
}

let editorChoices = [], editorVersion = 0;
function editorLevels(current) {
  const choice = editorChoices.find(m => m.id === $('#connection-model').value);
  const kind = $('#connection-provider').value;
  const fallback = kind === 'ollama' ? [false,true] : ['lmstudio','llamacpp','bundled'].includes(kind) ? [] : ['low','medium','high','xhigh','max','ultra'];
  const levels = [...new Set([...(choice?.levels || fallback), ...(current == null || current === '' ? [] : [current])])];
  const names = {false:'关闭',true:'开启',low:'低',medium:'中',high:'高',xhigh:'超高',max:'最大',ultra:'极高',none:'关闭'};
  $('#connection-thinking').replaceChildren(new Option('跟随模型',''),...levels.map(v=>new Option(names[v] || v,String(v))));
  $('#connection-thinking').value = current == null ? '' : String(current);
}
function fillProvider(values) {
  $('#connection-model').value = values.model || '';
  editorChoices = [];
  const rev = ++editorVersion;
  const type = $('#connection-provider').value;
  const source = roles.find(r => r.id === $('#connection-role').value && r.provider === type) || roles.find(r => r.provider === type);
  $('#connection-models').replaceChildren();
  editorLevels(values.thinking);
  if (source) api('models',{role:source.id}).then(data=>{
    if (rev !== editorVersion) return;
    editorChoices = data.choices;
    $('#connection-models').replaceChildren(...editorChoices.map(m=>new Option(m.label,m.id || '')));
    const selected = $('#connection-thinking').value;
    editorLevels(selected || null);
  }).catch(()=>{});

  $('#connection-endpoint').value = values.endpoint || '';
  $('#connection-key').value = '';
  setProviderFields();
}

function editRole() {
  const role = roleById($('#connection-role').value);
  if (!role) return;
  $('#connection-avatar').value = role.avatar || '';
  $('#connection-name').value = role.name;
  $('#connection-description').value = role.description;
  $('#connection-system').value = role.system || '';
  $('#connection-provider').value = role.provider;
  $('#connection-permissions').value = 'custom';
  chosenSkills = new Set(role.skills || []);
  fillProvider(role);
  configNotice();
}

function openRoleEditor(create = false) {
  editingNewRole = create;
  $('#connection-avatar').replaceChildren(new Option('自动分配',''), ...avatarChoices.map(face => new Option(face,face)));
  $('#connection-title').textContent = create ? '新建专员' : '角色与连接';
  $('#connection-select').hidden = create;
  $('#connection-id-field').hidden = !create;
  $('#connection-id').required = create;
  $('#connection-id').value = '';
  $('#connection-role').replaceChildren(...roles.map((role) => new Option(role.name, role.id)));
  $('#connection-provider').replaceChildren(...Object.entries(providers).filter(([id]) => id !== 'demo')
    .map(([id, provider]) => new Option(provider.name, id)));
  if (create) {
    $('#connection-name').value = '';
    $('#connection-description').value = '';
    $('#connection-system').value = '';
    $('#connection-provider').value = 'acp';
    $('#connection-permissions').value = 'read';
    chosenSkills = new Set();
    fillProvider(providers.acp || {});
    configNotice();
  } else {
    $('#connection-role').value = activeRole()?.id || 'lead';
    editRole();
  }
  $('#connection-dialog').showModal();
}

function toggleCreate(open) {
  $('#create-menu').hidden = !open;
  $('#create-toggle').setAttribute('aria-expanded', String(open));
}

function openGroupEditor(group = null) {
  editingGroup = group;
  $('#group-form').reset();
  $('#group-title').textContent = group ? '管理群聊' : '新建群聊';
  $('#save-group').textContent = group ? '保存群聊' : '创建群聊';
  $('#group-name').value = group?.name || '';
  $('#group-ask-lead').hidden = Boolean(group);
  $('#group-notice').hidden = true;
  $('#group-members').replaceChildren(...roles.map((role) => {
    const label = element('label');
    const input = element('input');
    input.type = 'checkbox';
    input.name = 'member';
    input.value = role.id;
    input.checked = group?.members.includes(role.id) || false;
    label.append(input, avatar(role), element('span', '', role.name));
    return label;
  }));
  $('#group-dialog').showModal();
}

function downloadFile(name, file) {
  if (window.agyTablet) return window.agyTablet.save(name, file);
  const link = element('a');
  link.download = name;
  if (file.mime) {
    link.href = 'data:' + file.mime + ';base64,' + file.base64;
    link.click();
  } else {
    link.href = URL.createObjectURL(new Blob([file.text], {type: 'text/plain;charset=utf-8'}));
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
  }
}

for (const button of document.querySelectorAll('[data-mode]')) {
  button.addEventListener('click', () => {
    const next = button.dataset.mode;
    setComposerMenu($('#mode-menu'), false);
    if (next !== mode) chooseMode(next);
    nodes.input.focus();
  });
}
async function chooseWorkspace() {
  try {
    let result;
    if (surface === 'sidecar') {
      const locations = await window.sidecar.getWorkspaceUris();
      if (!locations?.length) return notify('请先在 Antigravity 中打开本机项目。');
      result = await api('scope', {uri: locations[0]});
    } else {
      const bridge = window.pywebview?.api;
      if (!bridge) return notify('请在桌面窗口中选择工作目录。');
      result = await bridge.choose_workspace();
    }
    if (result.error) return notify(result.error);
    workspace = result.workspace;
    skillCatalog = [];
    showProfile();
    updateScope();
    notify();
  } catch (error) {
    notify(error.message);
  }
}
$('#choose-workspace').addEventListener('click', chooseWorkspace);
$('#access-workspace').addEventListener('click', () => {
  setComposerMenu($('#access-menu'), false);
  chooseWorkspace();
});
$('#connection-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const id = editingNewRole ? $('#connection-id').value.trim() : $('#connection-role').value;
  const provider = $('#connection-provider').value;
  $('#save-connection').disabled = true;
  configNotice();
  try {
    const settings = {id, create: editingNewRole, provider, avatar: $('#connection-avatar').value || null, name: $('#connection-name').value.trim(),
      description: $('#connection-description').value.trim(), system: $('#connection-system').value.trim(),
      model: $('#connection-model').value.trim() || null, thinking: ({true:true,false:false})[$('#connection-thinking').value] ?? ($('#connection-thinking').value || null),
      endpoint: $('#connection-endpoint').value.trim() || null,
      skills: provider === 'codex' ? [...chosenSkills] : [], key: $('#connection-key').value.trim()};
    const permissions = $('#connection-permissions').value;
    if (permissions in permissionSets && provider !== 'acp') settings.tools = permissionSets[permissions];
    roles = (await api('connections', settings)).roles;
    $('#connection-dialog').close();
    await refreshSidebar();
    if (editingNewRole) await openConversation('role:' + id);
    else {
      chooseMode(mode, nodes.runtime.value);
      showContacts();
    }
  } catch (error) {
    configNotice(error.message);
  } finally {
    $('#save-connection').disabled = false;
  }
});
$('#group-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const button = event.submitter;
  button.disabled = true;
  try {
    const data = new FormData(event.currentTarget);
    const group = await api('groups', {id:editingGroup?.id, name: $('#group-name').value.trim(), members: data.getAll('member')});
    groups = groups.some(g => g.id===group.id) ? groups.map(g=>g.id===group.id ? group : g) : [...groups, group];
    $('#conversation-search').value = '';
    directory = 'groups';
    $('#group-dialog').close();
    await openConversation('group:' + group.id, {selected:editingGroup ? session : 'main'});
  } catch (error) {
    $('#group-notice').hidden = false;
    $('#group-notice').textContent = error.message;
  } finally {
    button.disabled = false;
  }
});
$('#load-skills').addEventListener('click', async () => {
  $('#load-skills').disabled = true;
  try {
    skillCatalog = (await api('skills')).skills;
    showSkills();
    configNotice(skillCatalog.length ? '' : '当前项目没有可用的 Codex Skills。');
  } catch (error) {
    configNotice(error.message);
  } finally {
    $('#load-skills').disabled = false;
  }
});
$('#create-toggle').addEventListener('click', () => toggleCreate($('#create-menu').hidden));
$('#create-role').addEventListener('click', () => { toggleCreate(false); openRoleEditor(true); });
$('#create-group').addEventListener('click', () => { toggleCreate(false); openGroupEditor(); });
$('#new-run').addEventListener('click', async () => {
  toggleCreate(false);
  if (!roomId()) await openConversation('role:lead');
  await changeSession('new');
});
$('#older-turns').onclick = async event => {
  const button = event.currentTarget;
  const first = conversationRuns[0]?.id, version = requestVersion;
  if (!first || !roomId()) return;
  button.disabled = true;
  try {
    const data = await api('room', {room:view, session, before:first});
    const rows = data.runs.slice(0,15).reverse();
    const turns = await Promise.all(rows.map(row => api('run',{id:row.id})));
    if (version !== requestVersion || first !== conversationRuns[0]?.id) return;
    const height = nodes.board.scrollHeight;
    conversationRuns.unshift(...turns);
    button.hidden = data.runs.length <= rows.length;
    renderTimeline();
    nodes.board.scrollTop += nodes.board.scrollHeight - height;
  } catch (error) { if (version === requestVersion) notify(error.message); }
  finally { button.disabled = false; }
};
$('#session-new').onclick = () => changeSession('new');
$('#context-reset').onclick = () => changeSession('reset');
$('#session-list').onchange = event => openConversation(view, {selected:event.target.value});
$('#ask-lead-team').onclick = () => {
  leadMode = 'chat';
  chooseMode('chat', nodes.runtime.value);
  const prefix = nodes.input.value.trim();
  nodes.input.value = (prefix ? prefix + '\n' : '') + '请按任务需要挑合适的成员建一个群。我的任务是：';
  rememberDraft();
  nodes.input.focus();
};
$('#edit-group').onclick = () => openGroupEditor(activeGroup());
$('#quick-group').onclick = () => openGroupEditor();
for (const [id,tab] of [['show-people','people'], ['show-groups','groups']]) {
  $('#' + id).onclick = () => { directory = tab; $('#conversation-search').value=''; showContacts(); };
}
$('#group-ask-lead').onclick = async () => {
  const name = $('#group-name').value.trim();
  $('#group-dialog').close();
  await openConversation('role:lead', {focus:true});
  leadMode = 'chat';
  chooseMode('chat', nodes.runtime.value);
  const prefix = nodes.input.value.trim();
  nodes.input.value = (prefix ? prefix + '\n' : '') + '请按任务需要选人' + (name ? '建一个叫「' + name + '」的群' : '建一个群') + '。我的任务是：';
  rememberDraft();
  nodes.input.focus();
};
$('#edit-roles').addEventListener('click', () => openRoleEditor());
$('#profile-edit').addEventListener('click', () => openRoleEditor());
$('#close-connections').addEventListener('click', () => $('#connection-dialog').close());
$('#connection-dialog').addEventListener('close', () => { $('#connection-key').value = ''; });
$('#connection-role').addEventListener('change', editRole);
$('#connection-model').addEventListener('change', () => { const choice=editorChoices.find(m=>m.id===$('#connection-model').value); const v=$('#connection-thinking').value; editorLevels(choice?.levels.map(String).includes(v) ? v : null); });
$('#connection-provider').addEventListener('change', () => fillProvider(providers[$('#connection-provider').value] || {}));
$('#close-group').addEventListener('click', () => $('#group-dialog').close());
$('#toggle-details').addEventListener('click', () => {
  detailRun = null;
  renderDetails();
  setDetails($('#details').hidden);
});
$('#dismiss-details').addEventListener('click', () => setDetails(false));
$('#tab-members').addEventListener('click', () => selectTab(false));
$('#tab-result').addEventListener('click', () => selectTab(true));
$('#close-file').addEventListener('click', () => showArtifactFile(null));
$('#open-inbox').addEventListener('click', () => setInbox($('#run-inbox').hidden));
$('#header-inbox').addEventListener('click', () => setInbox($('#run-inbox').hidden));
$('#close-inbox').addEventListener('click', () => setInbox(false));
$('#open-machine').addEventListener('click', () => openConversation('machine', {focus: true}));
$('#return-to-conversation').addEventListener('click', () => {
  const previous = taskReturn || current?.room || (current?.mode === 'machine' ? 'machine' : 'role:lead');
  taskReturn = null;
  openConversation(previous, {focus: true});
});
$('#drawer-scrim').addEventListener('click', () => setDrawer(''));
compactDrawer.addEventListener('change', syncDrawerLayout);
$('#open-contacts').addEventListener('click', () => {
  setDrawer('');
  setContacts($('.workspace').dataset.contacts !== 'open');
});
$('#toggle-live').addEventListener('click', () => hideLiveBody(!$('#live-body').hidden));
nodes.board.addEventListener('scroll', showJumpLatest, {passive: true});
$('#jump-latest').addEventListener('click', () => {
  nodes.board.scrollTop = nodes.board.scrollHeight;
  if (!nodes.form.hidden && !nodes.input.hidden) nodes.input.focus({preventScroll: true});
  else nodes.board.focus({preventScroll: true});
});
$('.center').addEventListener('click', (event) => {
  if (event.target.closest('#open-contacts')) return;
  if ($('.workspace').dataset.contacts === 'open') setContacts(false);
});
document.addEventListener('keydown', (event) => {
  if (event.key !== 'Escape' || document.querySelector('dialog[open]')) return;
  const menu = document.querySelector('.composer-menu[open]');
  if (menu) {
    setComposerMenu(menu, false);
    menu.querySelector('summary').focus();
  } else if (!$('#create-menu').hidden) {
    toggleCreate(false);
    $('#create-toggle').focus();
  } else if ($('.workspace').dataset.drawer) {
    setDrawer('');
  } else if ($('.workspace').dataset.contacts === 'open') {
    setContacts(false);
    $('#open-contacts').focus();
  }
});
document.addEventListener('click', (event) => {
  for (const menu of document.querySelectorAll('.composer-menu[open]')) {
    if (!menu.contains(event.target)) menu.open = false;
  }
  if (!event.target.closest('.rail-brand')) toggleCreate(false);
});
for (const menu of document.querySelectorAll('.composer-menu')) {
  menu.addEventListener('toggle', () => { if (menu.open) setComposerMenu(menu, true); });
}
$('#conversation-search').addEventListener('input', showContacts);
$('#approve').addEventListener('click', () => decide(true));
$('#deny').addEventListener('click', () => decide(false));
$('#machine-tool').addEventListener('change', () => {
  restoreDraft();
  updateScope();
});
$('#machine-path').addEventListener('input', updateSend);
$('#try-demo').addEventListener('click', () => {
  nodes.input.value = '用三句话介绍你能协助的任务。';
  rememberDraft();
  submit();
});
$('#copy').addEventListener('click', async () => {
  try {
    await navigator.clipboard.writeText(deliverableText(detailRun || current));
    $('#copy').textContent = '已复制';
    setTimeout(() => { $('#copy').textContent = '复制'; }, 1200);
  } catch {
    notify('剪贴板不可用，可以下载 .md 文件。');
  }
});
$('#download').addEventListener('click', () => {
  const run = detailRun || current;
  downloadFile('agy-' + run.id.slice(0, 8) + '.md', {text: deliverableText(run)});
});
$('#download-file').addEventListener('click', () => { if (activeFile) downloadFile(activeFile.name, activeFile); });
nodes.form.addEventListener('submit', submit);
nodes.input.addEventListener('input', rememberDraft);
nodes.input.addEventListener('keydown', (event) => {
  if (event.key !== 'Enter' || event.isComposing || event.keyCode === 229 || event.shiftKey || event.altKey) return;
  if (mode === 'machine' && nodes.runtime.value === 'manual' && !(event.ctrlKey || event.metaKey)) return;
  submit(event);
});
nodes.runtime.addEventListener('change', () => {
  if (mode === 'machine') {
    machineRuntime = nodes.runtime.value;
    nodes.local.checked = machineRuntime === 'manual' || !desktop;
    restoreDraft();
  }
  updateScope();
});
nodes.role.addEventListener('change', () => {
  if (mode === 'dispatch') dispatchRecipient = nodes.role.value;
  updateScope();
});
for (const control of [nodes.local, $('#cloud-tools')]) control.addEventListener('change', updateScope);
$('#session-local')?.addEventListener('change', async () => {
  const room = roomId();
  if (!room) return;
  const flag = $('#session-local').checked;
  updateScope();
  try {
    await api('sessions', {action: 'local_only', room, session, local_only: flag});
    sessionSignature = '';
    const response = await api('room', {room, session});
    applySession(response);
  } catch (error) {
    $('#session-local').checked = !flag;
    notify(error.message);
  } finally {
    updateScope();
  }
});
const inspector = setupInspector();
setInterval(showElapsed, 1000);
init();

let tabletTimer;
let tabletState;
let tabletSignature = '';
async function tabletControl(action = 'status', value = '') {
  const dialog = $('#tablet-dialog');
  clearTimeout(tabletTimer);
  try {
    const bridge = window.pywebview?.api;
    if (!bridge) throw new Error('请从 Windows 应用打开「连接平板」。');
    const data = await bridge.tablet_control(action, value);
    if (data.error) throw new Error(data.error);
    tabletState = data;
    const sig = JSON.stringify(data);
    if (sig !== tabletSignature) {
      tabletSignature = sig;
      const status = $('#tablet-status');
      status.textContent = data.address ? '在平板上输入电脑地址 ' + data.address : '选择电脑连接 Wi-Fi 的地址 ';
      if (!data.address) {
        const select = element('select');
        select.id = 'tablet-network';
        select.setAttribute('aria-label','电脑的网络地址');
        select.replaceChildren(...data.hosts.map(host => new Option(host, host)));
        status.append(select);
        if (!data.hosts.length) status.textContent = '电脑还没有可用的局域网地址，请先连上同一个 Wi-Fi。';
      }
      const buttons = (title, label, action, id) => {
        const row = element('div','device-row');
        const btn = element('button','sample',label); btn.type = 'button';
        btn.onclick = () => tabletControl(action, id);
        row.append(element('span','',title),btn);
        return row;
      };
      $('#tablet-requests').replaceChildren(...data.pending.map(p => {
        const row = buttons(p.name + ' · 核对 ' + p.code.slice(0,4) + ' ' + p.code.slice(4), '两边一致，连接','approve',p.id);
        const deny = element('button','sample','拒绝'); deny.onclick = () => tabletControl('deny',p.id);
        row.append(deny); return row;
      }));
      $('#tablet-devices').replaceChildren(...data.devices.map(d => buttons('已配对 · ' + d.name,'移除','revoke',d.id)));
      $('#tablet-switch').textContent = data.address ? '关闭平板连接' : '开启平板连接';
      $('#tablet-switch').disabled = !data.address && !data.hosts.length;
    }
  } catch (error) { $('#tablet-status').textContent = error.message; tabletSignature = ''; }
  if (dialog.open) tabletTimer = setTimeout(() => tabletControl(), 1600);
}
$('#tablet-pair').onclick = () => { $('#tablet-dialog').showModal(); tabletSignature=''; tabletControl(); loadRelayPanel(); };
$('#tablet-close').onclick = () => $('#tablet-dialog').close();
$('#tablet-dialog').addEventListener('close', () => { clearTimeout(tabletTimer); window.pywebview?.api?.tablet_control('dismiss', ''); });
$('#tablet-switch').onclick = () => tabletControl(tabletState?.address ? 'disable' : 'enable', $('#tablet-network')?.value || '');

let relayCatalog = {};
function bindDomesticSelect(selectEl, endpointEl, modelEl, catalog, current) {
  relayCatalog = catalog || relayCatalog;
  selectEl.replaceChildren(...Object.entries(relayCatalog).map(([id, p]) => new Option(p.name, id)));
  if (current?.provider && relayCatalog[current.provider]) selectEl.value = current.provider;
  endpointEl.value = current?.endpoint || relayCatalog[selectEl.value]?.endpoint || '';
  modelEl.value = current?.model || relayCatalog[selectEl.value]?.model || '';
  selectEl.onchange = () => {
    const preset = relayCatalog[selectEl.value];
    if (preset) {
      if (preset.endpoint) endpointEl.value = preset.endpoint;
      if (preset.model) modelEl.value = preset.model;
    }
  };
}

function renderRelayState(data) {
  $('#relay-url').value = data.server_url || '';
  $('#relay-pin').value = data.server_pin || '';
  $('#relay-token').value = '';
  $('#relay-token').placeholder = data.has_token ? '已加密保存同步密钥，留空沿用' : '粘贴 relay_server.py 启动输出的 Sync Token';
  $('#relay-disable').hidden = !data.enabled;
  const st = $('#relay-state');
  st.hidden = !data.enabled && !data.error;
  st.dataset.error = String(Boolean(data.error));
  st.textContent = data.error ? data.error
    : data.connected ? '已连接接力服务器 · 非「仅本地」对话实时同步中'
    : '已保存服务器地址，正在等待服务器响应…';
  $('#relay-tablet-hint').hidden = !data.tablet_token;
  $('#relay-tablet-code').textContent = data.tablet_token || '';
  $('#relay-model-form').hidden = !data.enabled;
  if (data.domestic_providers) {
    bindDomesticSelect($('#relay-provider'), $('#relay-endpoint'), $('#relay-model'), data.domestic_providers, data.server_model);
  }
  $('#relay-key').value = '';
  $('#relay-key-state').textContent = data.server_model?.key_configured
    ? '服务器端已保存 API Key（留空沿用）。'
    : '首次使用请填入国产模型 API Key，密钥只保存在你的服务器上。';
}

async function loadRelayPanel() {
  try {
    const data = await api('relay');
    renderRelayState(data);
  } catch (err) {
    const st = $('#relay-state');
    st.hidden = false;
    st.dataset.error = 'true';
    st.textContent = err.message;
  }
}

$('#relay-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  $('#relay-connect').disabled = true;
  try {
    const data = await api('relay', {
      action: 'connect',
      server_url: $('#relay-url').value.trim(),
      sync_token: $('#relay-token').value.trim(),
      server_pin: $('#relay-pin').value.trim(),
    });
    renderRelayState(data);
    await refreshSidebar();
  } catch (err) {
    const st = $('#relay-state');
    st.hidden = false;
    st.dataset.error = 'true';
    st.textContent = err.message;
  } finally {
    $('#relay-connect').disabled = false;
  }
});

$('#relay-disable').onclick = async () => {
  try {
    renderRelayState(await api('relay', {action: 'disable'}));
    await refreshSidebar();
  } catch (err) { notify(err.message); }
};

$('#copy-tablet-token').onclick = async () => {
  try {
    await navigator.clipboard.writeText($('#relay-tablet-code').textContent);
    $('#copy-tablet-token').textContent = '已复制';
    setTimeout(() => { $('#copy-tablet-token').textContent = '复制令牌'; }, 1200);
  } catch {}
};

$('#relay-model-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  $('#relay-save-model').disabled = true;
  try {
    const data = await api('relay', {
      action: 'server_model',
      provider: $('#relay-provider').value,
      endpoint: $('#relay-endpoint').value.trim(),
      model: $('#relay-model').value.trim(),
      key: $('#relay-key').value.trim(),
    });
    renderRelayState(data);
    $('#relay-state').hidden = false;
    $('#relay-state').dataset.error = 'false';
    $('#relay-state').textContent = '服务器端国产模型配置已保存（' + (data.server_model?.provider_name || '') + ' · ' + (data.server_model?.model || '') + '）。';
  } catch (err) {
    $('#relay-state').hidden = false;
    $('#relay-state').dataset.error = 'true';
    $('#relay-state').textContent = err.message;
  } finally {
    $('#relay-key').value = '';
    $('#relay-save-model').disabled = false;
  }
});

$('#open-server-model').onclick = async () => {
  $('#srv-notice').hidden = true;
  $('#server-model-dialog').showModal();
  try {
    const cfg = await api('serverModel');
    bindDomesticSelect($('#srv-provider'), $('#srv-endpoint'), $('#srv-model'), cfg.providers, cfg);
    $('#srv-key').value = '';
    $('#srv-key-state').textContent = cfg.key_configured ? '服务器已保存密钥，留空沿用。' : '请输入国产模型 API Key（保存在服务器端）。';
  } catch (err) {
    $('#srv-notice').hidden = false;
    $('#srv-notice').textContent = err.message;
  }
};
$('#close-server-model').onclick = () => $('#server-model-dialog').close();
$('#server-direct-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  $('#srv-save').disabled = true;
  $('#srv-notice').hidden = true;
  try {
    await api('serverModel', {
      provider: $('#srv-provider').value,
      endpoint: $('#srv-endpoint').value.trim(),
      model: $('#srv-model').value.trim(),
      key: $('#srv-key').value.trim(),
    });
    $('#server-model-dialog').close();
    const fresh = await api('settings');
    roles = fresh.roles;
    if (fresh.host_state) hostState = fresh.host_state;
    updateConnectionBar();
    showProfile();
    updateScope();
  } catch (err) {
    $('#srv-notice').hidden = false;
    $('#srv-notice').textContent = err.message;
  } finally {
    $('#srv-key').value = '';
    $('#srv-save').disabled = false;
  }
});
