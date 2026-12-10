import { spawn } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';
import { Response, SidecarApp } from 'sidecar_sdk';

const root = fileURLToPath(new URL('../../', import.meta.url));
const data = process.env.ANTIGRAVITY_EXECUTABLE_DATA_DIR;
if (!data || !process.env.ANTIGRAVITY_SIDECAR_UI_TOKEN) {
  throw new Error('Agy Workbench needs the Antigravity sidecar environment.');
}

const app = new SidecarApp();
const python = process.env.AGY_WORKBENCH_PYTHON || 'python';
const backend = spawn(python, [
  '-B', join(root, 'app.py'), '--bridge', '--port', '0', '--data-dir', data,
], {cwd: root, stdio: ['pipe', 'pipe', 'inherit'], windowsHide: true});

const connection = await new Promise((resolve, reject) => {
  const output = createInterface({input: backend.stdout});
  const timeout = setTimeout(() => reject(new Error('Python service startup timed out.')), 12500);
  backend.once('error', (error) => { clearTimeout(timeout); reject(error); });
  backend.once('exit', () => { clearTimeout(timeout); reject(new Error('Python service exited.')); });
  output.once('line', (line) => {
    clearTimeout(timeout);
    try { resolve(JSON.parse(line)); }
    catch (error) { reject(error); }
  });
}).catch((error) => {
  backend.kill();
  throw error;
});
backend.once('exit', () => process.exit(1));
process.on('exit', () => backend.kill());
for (const signal of ['SIGINT', 'SIGTERM']) process.once(signal, () => process.exit(0));

function asset(path, type) {
  return new Response(readFileSync(join(root, 'web', path), 'utf-8'), {
    contentType: `${type}; charset=utf-8`,
    headers: {'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff'},
  });
}

app.page('/', () => asset('index.html', 'text/html'));
app.page('/avatars.js', () => asset('avatars.js', 'text/javascript'));
app.page('/inspector.js', () => asset('inspector.js', 'text/javascript'));
app.page('/shell.js', () => asset('shell.js', 'text/javascript'));
app.page('/voice.js', () => asset('voice.js', 'text/javascript'));
app.page('/app.js', () => asset('app.js', 'text/javascript'));
app.page('/styles.css', () => asset('styles.css', 'text/css'));

app.api('/api/bridge', async ({operation, payload}) => {
  const id = encodeURIComponent(payload?.id || '');
  const endpoints = new Map([
    ['settings', '/api/settings'], ['recent', '/api/runs'], ['groups', '/api/groups'], ['sessions', '/api/sessions'], ['start', '/api/runs'],
    ['room', '/api/runs?room=' + encodeURIComponent(payload?.room || '') + '&session=' + encodeURIComponent(payload?.session || 'main') + (payload?.before ? '&before=' + encodeURIComponent(payload.before) : '')],
    ['run', `/api/run?id=${id}`], ['engine', '/api/engine'], ['scope', '/api/scope'], ['approval', '/api/approval'],
    ['models', '/api/models?role=' + encodeURIComponent(payload?.role || '')], ['tuning', '/api/tuning'],
    ['skills', '/api/skills'], ['connections', '/api/connections'],
    ['artifact', `/api/artifact?id=${id}&name=${encodeURIComponent(payload?.name || '')}`],
  ]);
  const path = endpoints.get(operation);
  if (!path) return new Response('{"error":"接口不存在。"}', {status: 404, contentType: 'application/json'});
  const headers = {'X-Workbench-Token': connection.token, 'Content-Type': 'application/json'};
  const options = ['start', 'scope', 'approval', 'connections', 'groups', 'sessions', 'tuning'].includes(operation)
    ? {method: 'POST', headers, body: JSON.stringify(payload)} : {headers};
  const response = await fetch(`http://127.0.0.1:${connection.port}${path}`, options);
  return new Response(await response.text(), {status: response.status, contentType: 'application/json; charset=utf-8',
    headers: {'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff'}});
});

await app.run();
