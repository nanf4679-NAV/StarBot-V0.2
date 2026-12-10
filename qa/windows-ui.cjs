'use strict';

const assert = require('node:assert/strict');
const net = require('node:net');
const path = require('node:path');
const {spawn} = require('node:child_process');
const {setTimeout: delay} = require('node:timers/promises');
const {chromium} = require('playwright-core');

async function freePort() {
  const server = net.createServer();
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  const port = server.address().port;
  await new Promise(resolve => server.close(resolve));
  return port;
}

async function attach(port, child) {
  for (let attempt = 0; attempt < 80 && child.exitCode === null; attempt++) {
    try {
      return await chromium.connectOverCDP('http://127.0.0.1:' + port, {timeout: 750});
    } catch {
      await delay(150);
    }
  }
  throw Error('未能连接到测试窗口。请检查 Windows WebView2 和 Python 桌面依赖。');
}

async function test() {
  const port = await freePort();
  const child = spawn('python', ['-B', path.join(__dirname, 'windows_host.py'), String(port)], {
    windowsHide: true, stdio: ['pipe', 'inherit', 'inherit']
  });
  const exited = new Promise((resolve, reject) => {
    child.once('exit', resolve);
    child.once('error', reject);
  });
  let browser;
  try {
    browser = await Promise.race([attach(port, child), exited.then(() => { throw Error('测试宿主提前退出。'); })]);
    const page = browser.contexts()[0].pages()[0];
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.setDefaultTimeout(12000);
    await page.waitForFunction(() => document.body.dataset.surface === 'desktop' &&
      !document.querySelector('#summon-pal').hidden && ready && !loading);

    const click = selector => page.locator(selector).evaluate(button => button.click());
    const snapshot = () => page.evaluate(() => window.pywebview.api.window_snapshot());
    async function switchTo(button, layout) {
      await click(button);
      await page.waitForFunction(mode => document.body.dataset.layout === mode, layout);
      return snapshot();
    }
    async function type(text) {
      await page.locator('#prompt').evaluate((input, value) => {
        input.value = value;
        input.dispatchEvent(new Event('input', {bubbles: true}));
      }, text);
    }

    const original = await snapshot();
    assert.equal(original.visible, false);
    await type('继续刚才那个话题');
    await page.evaluate(() => { window.testInput = document.querySelector('#prompt'); });
    const pet = await switchTo('#summon-pal', 'pet');
    const compact = await switchTo('#pal-wake', 'compact');
    assert(pet.rounded && pet.pinned && compact.pinned && pet.width < compact.width && compact.width < original.width);
    assert.equal(await page.locator('#prompt').inputValue(), '继续刚才那个话题');
    assert.deepEqual(await switchTo('#float-bar [data-shell="main"]', 'main'), original);
    assert(await page.evaluate(() => window.testInput === document.querySelector('#prompt')));

    await click('#send');
    await page.waitForFunction(() => current?.status === 'done');
    const first = await page.evaluate(() => current.id);
    await type('请找实施员整理一份清单');
    await click('#send');
    await switchTo('#summon-pal', 'pet');
    await page.waitForFunction(() => document.querySelector('#pal-capsule').dataset.mood === 'busy');
    await switchTo('#pal-wake', 'compact');
    await page.waitForFunction(id => current?.id !== id && current?.status === 'done', first);
    assert.match(await page.locator('#messages').textContent(), /周末清单/);
    await switchTo('#float-bar [data-shell="main"]', 'main');

    const saved = await page.evaluate(() => ({room: view, session, run: current.id}));
    await click('#session-new');
    await page.waitForFunction(old => session !== old && session !== 'latest' && !loading, saved.session);
    assert.equal(await page.locator('#messages').isVisible(), false);
    await page.locator('#recent-threads button').first().evaluate(button => button.click());
    await page.waitForFunction(saved => view === saved.room && session === saved.session && current?.id === saved.run, saved);

    await click('#talk-to-pal');
    await page.waitForFunction(() => document.querySelector('#voice-dialog').open);
    await switchTo('#voice-layout-actions [data-shell="pet"]', 'pet');
    assert(await page.locator('#voice-dialog #pal-capsule').isVisible());
    await switchTo('#pal-wake', 'compact');
    await switchTo('#voice-layout-actions [data-shell="main"]', 'main');
    assert(await page.locator('#voice-dialog').isVisible());
    assert.deepEqual(errors, []);
    console.log('通过：原生置顶、窗口恢复、草稿、派单、最近会话、语音面板。模型使用测试回包，未启用麦克风。');
  } finally {
    try { if (browser) await browser.close(); }
    finally {
      child.stdin.end();
      const fallback = setTimeout(() => child.kill(), 4000);
      try { await exited; } finally { clearTimeout(fallback); }
    }
  }
}

test().catch(error => { console.error(error); process.exitCode = 1; });
