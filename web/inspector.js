'use strict';

function setupInspector() {
  const strip = $('#meter-strip'), handle = $('#meter-handle'), panel = $('#meter-panel');
  const usageTab = $('#meter-usage-tab'), modelTab = $('#meter-model-tab');
  const stats = $('#meter-stats'), settings = $('#meter-settings'), options = $('#meter-options');
  const message = $('#meter-note'), fields = $('#meter-fields');
  const labels = {low:'低', medium:'中', high:'高', xhigh:'超高', max:'最大', ultra:'极高', minimal:'最低', none:'关闭'};
  const levelName = level => level === null || level === undefined ? '跟随模型' :
    level === false ? '关闭' : level === true ? '开启' : labels[level] || level;
  const format = new Intl.NumberFormat('zh-CN');
  let tab = 'usage', roleId = '', catalogue = null, generation = 0, closeTimer, saving = false;
  let pointer = '', keyboard = false, suppressFocus = false;
  const role = () => roleById(roleId);
  const memberIds = () => activeGroup()?.members || (mode === 'dispatch' ? ['lead',nodes.role.value] :
    mode === 'swarm' ? ['lead','planner','research','builder','verifier'].filter(roleById) :
    activeRole() ? [activeRole().id] : nodes.role.value ? [nodes.role.value] : []);
  function usage() {
    const data = current?.usage;
    const percent = data?.hit_rate;
    const hit = Number.isFinite(percent) ? new Intl.NumberFormat('zh-CN',{maximumFractionDigits:1}).format(percent) + '%' : '—';
    const items = [['缓存命中率',hit], ...Object.entries({input:'输入',output:'输出',read:'缓存读取',write:'缓存写入',cached_output:'缓存输出'}).map(([key,label]) => {
      const metric = data?.metrics?.[key];
      return [label, metric ? (metric.partial ? '≥ ' : '') + format.format(metric.value) : '—'];
    })];
    stats.replaceChildren(...items.map(([label,value]) => {
      const cell = element('div','meter-stat'); cell.append(element('dt','',label),element('dd','',value)); return cell;
    }));
    $('#meter-usage-note').textContent = !current ? '发送一条消息后，这里显示本轮用量。'
      : current.runtime === 'demo' || current.runtime === 'manual' ? '这一轮没有调用模型。'
      : !data?.calls && current.status === 'running' ? '等待模型返回用量…'
      : !Object.keys(data?.metrics || {}).length ? '本轮没有可用的用量报告。'
      : '本轮 · ' + data.calls + ' 次调用 · 单位为 Token。— 缺少数据，≥ 为已上报部分。';
  }
  function showActual() {
    const models = current?.usage?.models?.filter(m => m.role === roleId).map(m => m.model) || [];
    $('#meter-actual').textContent = models.length ? '本轮接口确认 · ' + models.join('、') : '本轮接口尚未确认型号';
  }
  function controls() {
    const r = role();
    const choice = catalogue?.choices.find(m => m.id === r?.model);
    $('#meter-role').textContent = r?.name || '成员';
    $('#meter-role').disabled = saving || memberIds().length < 2;
    $('#meter-model').textContent = r?.model || '跟随后端';
    $('#meter-model').disabled = saving || !catalogue?.choices.length;
    $('#meter-level').textContent = levelName(r?.thinking);
    $('#meter-level').disabled = saving || !choice?.levels.length;
    showActual();
  }
  function clearPicker() {
    options.hidden = true; options.replaceChildren(); fields.hidden = false;
    for (const b of fields.querySelectorAll('button')) b.setAttribute('aria-expanded','false');
  }
  async function loadModels() {
    const version = ++generation;
    catalogue = null; clearPicker(); controls();
    if (!role() || !desktop || !ready) {message.textContent = '请从桌面应用或已配对的平板选择模型。'; return;}
    message.textContent = '正在读取模型列表…';
    try {
      const data = await api('models',{role:roleId});
      if (version !== generation) return;
      catalogue = data;
      Object.assign(role(),{model:data.model,thinking:data.thinking});
      message.textContent = '';
      controls(); updateScope();
    } catch (error) {
      if (version === generation) message.textContent = error.message;
    }
  }
  function switchTab(next) {
    tab = next;
    usageTab.setAttribute('aria-pressed',String(tab === 'usage'));
    modelTab.setAttribute('aria-pressed',String(tab === 'model'));
    $('#meter-usage').hidden = tab !== 'usage'; settings.hidden = tab !== 'model';
    if (tab === 'usage') { ++generation; clearPicker(); usage(); }
    else {
      const ids = memberIds();
      if (!ids.includes(roleId)) roleId = ids[0] || '';
      loadModels();
    }
  }
  async function save(model,thinking) {
    const r = role(), version = generation;
    if (!r || !catalogue || saving) return;
    const payload = {id:r.id,provider:r.provider,model,thinking,previous_model:catalogue.model,previous_thinking:catalogue.thinking};
    saving = true; clearPicker(); controls(); updateSend(); message.textContent = '正在保存…';
    try {
      const applied = await api('tuning',payload);
      Object.assign(r,{model:applied.model,thinking:applied.thinking});
      if (generation === version) {
        Object.assign(catalogue,applied);
        message.textContent = '已保存，下次调用生效。';
      }
      showProfile(); updateScope();
    } catch (error) {
      if (generation === version) {
        await loadModels();
        if (roleId === r.id && !panel.hidden) message.textContent = error.message;
      }
    } finally { saving = false; controls(); updateSend(); }
  }
  function choose(kind) {
    const r = role(), choice = catalogue?.choices.find(m => m.id === r?.model);
    const list = kind === 'role' ? memberIds().map(id => [id,roleById(id)?.name || id])
      : kind === 'model' ? catalogue.choices.map(m => [m.id,m.label])
      : [null,...choice.levels].map(l => [l,levelName(l)]);
    const selected = kind === 'role' ? roleId : kind === 'model' ? r.model : r.thinking;
    fields.hidden = true; options.hidden = false;
    const make = (name,fn) => {
      const btn = element('button','meter-choice',name); btn.type = 'button'; btn.onclick = fn; return btn;
    };
    const back = () => {clearPicker(); if (keyboard) $('#meter-'+kind).focus();};
    options.replaceChildren(make('‹ 返回',back), ...list.map(([id,name]) => {
      const button = make(name,() => {
        if (kind === 'role') {roleId = id; loadModels();}
        else if (kind === 'level') save(r.model,id);
        else {
          const m = catalogue.choices.find(x => x.id === id);
          save(id,m.levels.includes(r.thinking) ? r.thinking : null);
        }
        if (keyboard) modelTab.focus();
        else if (pointer === 'mouse' && !nodes.input.hidden && !nodes.form.hidden) nodes.input.focus({preventScroll:true});
      });
      button.setAttribute('aria-pressed',String(id === selected)); return button;
    }));
    if (keyboard) (options.querySelector('[aria-pressed="true"]') || options.firstChild).focus();
  }
  function open() {
    clearTimeout(closeTimer);
    if (!panel.hidden) return;
    panel.hidden = false; strip.classList.add('is-open'); handle.setAttribute('aria-expanded','true'); switchTab(tab);
  }
  function close() {
    clearTimeout(closeTimer);
    if (panel.hidden) return;
    ++generation; keyboard = false; clearPicker();
    const lostFocus = panel.contains(document.activeElement);
    panel.hidden = true; strip.classList.remove('is-open'); handle.setAttribute('aria-expanded','false');
    if (lostFocus) {suppressFocus = true; handle.focus({preventScroll:true}); suppressFocus = false;}
  }
  strip.addEventListener('pointerenter',e => { if (e.pointerType !== 'touch') {pointer=e.pointerType;open();} });
  strip.addEventListener('pointerleave',e => { if (e.pointerType !== 'touch' && !keyboard) {
    clearTimeout(closeTimer);closeTimer=setTimeout(close,140);
  }});
  strip.addEventListener('pointerdown',e => {pointer=e.pointerType; keyboard=false;});
  strip.addEventListener('pointermove',e => {if (e.pointerType !== 'touch') keyboard=false;});
  handle.addEventListener('pointerdown',e => { if (e.pointerType === 'mouse') e.preventDefault(); });
  handle.addEventListener('click',e => {
    if (e.detail && pointer === 'mouse') open();
    else if (e.detail && !panel.hidden) close();
    else open();
  });
  handle.addEventListener('focus',() => { if (!suppressFocus && pointer !== 'touch' && handle.matches(':focus-visible')) {keyboard=true;open();} });
  strip.addEventListener('keydown',e => {
    keyboard=true;
    if (e.key === 'Escape') {e.preventDefault();e.stopPropagation();close();nodes.input.focus({preventScroll:true});}
  });
  document.addEventListener('keydown',e => {
    if(e.key === 'Tab') pointer = '';
    if(e.key === 'Escape' && !panel.hidden && !strip.contains(e.target)) close();
  });
  strip.addEventListener('focusout',e => {if(keyboard && e.relatedTarget && !strip.contains(e.relatedTarget)) close();});
  document.addEventListener('pointerdown',e => {if (!strip.contains(e.target)) close();});
  usageTab.onclick=()=>switchTab('usage'); modelTab.onclick=()=>switchTab('model');
  for(const kind of ['role','model','level']) $('#meter-'+kind).onclick=()=>choose(kind);
  return {close,refresh(){if (!panel.hidden) {usage();showActual();}}, busy:()=>saving};
}
