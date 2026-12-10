'use strict';

(() => {
  const body = document.body;
  const wide = matchMedia('(min-width: 850px)');
  const capsule = $('#pal-capsule');
  const voice = $('#voice-dialog');
  const dock = $('#app-dock');
  const tools = ['open-inbox', 'open-machine', 'tablet-pair', 'edit-roles'].map(id => {
    const button = document.getElementById(id);
    const marker = document.createComment(id);
    button.before(marker);
    return {button, marker};
  });
  let layout = 'main';
  let switching = false;
  let docked;
  let threadSignature = '';

  function nativeAvailable() {
    return body.dataset.surface === 'desktop' && typeof window.pywebview?.api?.assistant_layout === 'function';
  }

  function syncNavigation() {
    const host = nativeAvailable();
    const desktopNavigation = wide.matches && layout === 'main';
    body.classList.toggle('has-dock', desktopNavigation);
    dock.hidden = !desktopNavigation;
    if (docked !== desktopNavigation) {
      docked = desktopNavigation;
      for (const {button, marker} of tools) {
        if (docked) (button.id === 'edit-roles' ? $('#dock-settings') : $('#dock-work')).append(button);
        else marker.after(button);
      }
    }
    body.dataset.layout = layout;
    showRecentThreads();
    $('#summon-pal').hidden = !host || layout !== 'main';
    $('#float-bar').hidden = layout !== 'compact';
    $('#voice-layout-actions').hidden = !host;
    capsule.hidden = layout !== 'pet';
  }

  function showRecentThreads() {
    const pane = $('#recent-threads');
    const seen = new Set();
    const entries = [];
    for (const run of recentRuns) {
      if (!run.room || !/^(role|group):/.test(run.room)) continue;
      const key = run.room + '/' + run.session;
      if (seen.has(key)) continue;
      const owner = run.room.startsWith('role:') ? roleById(run.room.slice(5)) : groups.find(g => g.id === run.room.slice(6));
      if (!owner) continue;
      seen.add(key);
      entries.push({room:run.room, session:run.session, prompt:run.prompt, name:owner.name});
      if (entries.length === 4) break;
    }
    pane.hidden = !docked || !entries.length || Boolean($('#conversation-search').value);
    const signature = JSON.stringify([entries, view, session]);
    if (signature === threadSignature) return;
    threadSignature = signature;
    pane.lastElementChild.replaceChildren(...entries.map(entry => {
      const button = element('button','thread-link');
      button.type = 'button';
      button.title = entry.name + ' · ' + entry.prompt;
      button.setAttribute('aria-current', String(view === entry.room && session === entry.session));
      button.append(element('span','',entry.prompt), element('small','',entry.name));
      button.onclick = () => openConversation(entry.room,{selected:entry.session,focus:true});
      return button;
    }));
  }

  function updatePet() {
    showRecentThreads();
    const text = $('#pal-status');
    const activeCall = voice.dataset.call === 'active';
    const waiting = activeRuns.find(r => r.awaiting_approval);
    const waitingPc = activeRuns.find(r => r.status === 'waiting_pc');
    const running = current?.status === 'running';
    const step = running ? activeSteps(current).at(-1) : null;
    const pending = pendingSend?.view === view && pendingSend.session === session;
    const hasDraft = Boolean(nodes.input && !nodes.input.hidden && nodes.input.value.trim());
    let label = hasDraft ? '草稿已留存 · 接着写' : '点开接着聊', mood = 'idle';
    if (activeCall) { label = voice.dataset.connected === 'yes' ? '语音通话中' : '语音连线中'; mood = 'voice'; }
    else if (waiting) { label = '有任务待批准'; mood = 'waiting'; }
    else if (waitingPc) { label = '等待电脑上线'; mood = 'waiting'; }
    else if (running || pending || activeRuns.length) {
      label = step ? (roleById(step.role)?.name || '小队') + '处理中' : (activeRuns.length || 1) + ' 项进行中';
      mood = 'busy';
    } else if (current?.status === 'failed') { label = '查看失败原因'; mood = 'waiting'; }
    else if (current?.status === 'partial') { label = '查看部分结果'; mood = 'waiting'; }
    else if (hasDraft) { label = '草稿已留存 · 接着写'; }
    else if (current?.status === 'done') { label = ['chat','group'].includes(current.mode) ? '查看回复' : '查看任务结果'; }
    if (text.textContent !== label) text.textContent = label;
    capsule.dataset.mood = mood;
    capsule.dataset.draft = hasDraft && mood === 'idle' ? 'yes' : '';
    $('#pal-wake').title = label + ' · 展开小窗';
    $('#dock-chat').setAttribute('aria-current', String(!$('.workspace').dataset.drawer && view !== 'machine'));
  }

  async function switchLayout(next) {
    if (switching || next === layout || !nativeAvailable()) return;
    switching = true;
    try {
      const response = await window.pywebview.api.assistant_layout(next);
      if (response?.layout !== next) throw Error(response?.error || '窗口暂时无法切换。');
      layout = next;
      if (next === 'pet') {
        setContacts(false);
        if (voice.open) voice.append(capsule);
      } else if (capsule.parentElement !== body) body.append(capsule);
      syncNavigation();
      updatePet();
      if (next === 'pet') $('#pal-wake').focus({preventScroll:true});
      else if (voice.open) (voice.dataset.call === 'active' ? $('#voice-end') : $('#voice-start')).focus({preventScroll:true});
      else if (!nodes.input.hidden && !nodes.form.hidden && !$('.workspace').dataset.drawer) nodes.input.focus({preventScroll:true});
    } catch (error) {
      if (layout === 'pet') $('#pal-status').textContent = '点此重试';
      else if (voice.open) $('#voice-state').textContent = error.message;
      else notify(error.message);
    } finally { switching = false; }
  }

  document.addEventListener('click', event => {
    const button = event.target.closest('button[data-shell]');
    if (button) switchLayout(button.dataset.shell);
  });
  voice.addEventListener('cancel', event => {
    if (layout === 'pet') { event.preventDefault(); switchLayout('compact'); }
  });
  $('#talk-to-pal').onclick = () => { if (voiceAvailable && !voice.open) openVoiceDialog(api, surface === 'desktop'); };
  $('#dock-chat').onclick = () => {
    setDrawer(''); setContacts(false);
    if (!roomId()) openConversation('role:lead', {focus:true});
    else nodes.input.focus();
  };
  const observeDrawer = new MutationObserver(updatePet);
  observeDrawer.observe($('.workspace'), {attributes:true, attributeFilter:['data-drawer']});
  window.addEventListener('agy-activity', updatePet);
  window.addEventListener('agy-surface', syncNavigation);
  window.addEventListener('pywebviewready', syncNavigation);
  $('#conversation-search').addEventListener('input', showRecentThreads);
  wide.addEventListener('change', syncNavigation);
  syncNavigation();
  updatePet();
})();
