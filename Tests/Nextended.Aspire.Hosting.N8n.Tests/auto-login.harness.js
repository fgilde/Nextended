// Runs the auto-login hook (Content/auto-login.js) inside a fake n8n: an Express-like app whose handle() serves n8n's /rest/login (GET who-am-I,
// POST sign-in that binds the session to the browser-id) and /signin, plus a fake forward-auth endpoint. Usage: node auto-login.harness.js <hook.js>
'use strict';
const assert = require('assert');
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');

const listen = (handler) => new Promise((resolve) => {
  const server = http.createServer(handler);
  server.listen(0, '127.0.0.1', () => resolve(server));
});

const cookies = (req) => Object.fromEntries((req.headers.cookie || '').split(';').filter(Boolean).map((c) => c.trim().split('=')));

async function main() {
  const logins = [];
  let limited = false;
  // forward auth: a browser with the proxy's session cookie is signed in
  const proxy = await listen((req, res) => {
    res.writeHead(cookies(req)._proxy === 'ok' ? 202 : 401);
    res.end();
  });

  // n8n: sessions are "s-<browser-id>", valid only with that browser-id header
  const app = function (req, res, next) { app.handle(req, res, next); };
  app.handle = (req, res) => {
    const url = req.url.split('?')[0];
    if (req.method === 'GET' && url === '/rest/login') {
      const session = cookies(req)['n8n-auth'];
      const ok = session && session === `s-${req.headers['browser-id'] || ''}`;
      res.writeHead(ok ? 200 : 401, { 'content-type': 'application/json' });
      res.end(JSON.stringify(ok ? { data: { email: 'owner@example.com' } } : { status: 'error', message: 'Unauthorized' }));
      return;
    }

    if (req.method === 'POST' && url === '/rest/login') {
      let body = '';
      req.on('data', (chunk) => { body += chunk; });
      req.on('end', () => {
        const { emailOrLdapLoginId, password } = JSON.parse(body);
        logins.push({ emailOrLdapLoginId, browserId: req.headers['browser-id'] });
        // n8n's rate limit: the first sign-in of browser "busy" is refused once
        if (req.headers['browser-id'] === 'busy' && !limited) {
          limited = true;
          res.writeHead(429, { 'content-type': 'application/json', 'retry-after': '1' });
          res.end(JSON.stringify({ message: 'Too many requests' }));
          return;
        }

        const ok = emailOrLdapLoginId === 'owner@example.com' && password === 'Secret123';
        res.writeHead(ok ? 200 : 401, ok
          ? { 'content-type': 'application/json', 'set-cookie': `n8n-auth=s-${req.headers['browser-id'] || ''}; Path=/; HttpOnly; SameSite=Lax` }
          : { 'content-type': 'application/json' });
        res.end(JSON.stringify(ok ? { data: { email: emailOrLdapLoginId } } : { status: 'error' }));
      });
      return;
    }

    if (url === '/rest/push') {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ host: req.headers['x-forwarded-host'] || null, proto: req.headers['x-forwarded-proto'] || null }));
      return;
    }

    res.writeHead(200, { 'content-type': 'text/plain' });
    res.end(`n8n ${req.method} ${url}`);
  };
  const n8n = await listen(app);

  const settings = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'n8n-auto-login-')), 'auto-login.json');
  fs.writeFileSync(settings, JSON.stringify({
    verifyUrl: `http://127.0.0.1:${proxy.address().port}/oauth2/auth`,
    signOutUrl: 'https://auth.example.com/connect/endsession',
    email: 'owner@example.com',
    password: 'Secret123',
    port: n8n.address().port,
    publicUrl: 'https://n8n.example.com',
    retryCap: 50,
  }));
  process.env.N8N_ASPIRE_LOGIN_SETTINGS = settings;
  const hook = require(path.resolve(process.argv[2]));
  await hook.n8n.ready[0].call({}, { app });

  const base = `http://127.0.0.1:${n8n.address().port}`;
  const get = (url, headers = {}) => fetch(base + url, { headers, redirect: 'manual' });

  // a vouched browser without an n8n session is signed in with its own browser id
  let response = await get('/rest/login', { cookie: '_proxy=ok', 'browser-id': 'b1' });
  assert.strictEqual(response.status, 200);
  assert.match(response.headers.getSetCookie().join(';'), /n8n-auth=s-b1/);
  assert.strictEqual((await response.json()).data.email, 'owner@example.com');
  assert.deepStrictEqual(logins, [{ emailOrLdapLoginId: 'owner@example.com', browserId: 'b1' }]);
  assert.strictEqual(response.headers.get('cache-control'), 'no-store');

  // with that session n8n answers itself: no second sign-in
  response = await get('/rest/login', { cookie: '_proxy=ok; n8n-auth=s-b1', 'browser-id': 'b1' });
  assert.strictEqual(response.status, 200);
  assert.strictEqual(response.headers.getSetCookie().length, 0);
  assert.strictEqual(logins.length, 1);

  // a session of another browser id (or an old one) is replaced by a new sign-in
  response = await get('/rest/login', { cookie: '_proxy=ok; n8n-auth=s-b1', 'browser-id': 'b2' });
  assert.strictEqual(response.status, 200);
  assert.match(response.headers.getSetCookie().join(';'), /n8n-auth=s-b2/);
  assert.strictEqual(logins.length, 2);

  // without the proxy's session nobody is signed in: n8n's own 401
  response = await get('/rest/login', { 'browser-id': 'b3' });
  assert.strictEqual(response.status, 401);
  response = await get('/rest/login', { cookie: '_proxy=forged', 'browser-id': 'b3' });
  assert.strictEqual(response.status, 401);
  assert.strictEqual(logins.length, 2);

  // n8n's sign-out ends in a page load of /signin: a vouched browser goes to the sign-out address
  response = await get('/signin', { cookie: '_proxy=ok', accept: 'text/html' });
  assert.strictEqual(response.status, 302);
  assert.strictEqual(response.headers.get('location'), 'https://auth.example.com/connect/endsession');

  // n8n's form for everyone else, and every other request is n8n's
  response = await get('/signin', { accept: 'text/html' });
  assert.strictEqual(await response.text(), 'n8n GET /signin');
  response = await get('/webhook/abc', { cookie: '_proxy=ok' });
  assert.strictEqual(await response.text(), 'n8n GET /webhook/abc');
  response = await fetch(base + '/rest/login', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ emailOrLdapLoginId: 'x', password: 'y' }) });
  assert.strictEqual(response.status, 401);

  // n8n compares the editor's Origin with the forwarded host: without one from the proxy it is the public address, one sent along stays
  response = await get('/rest/push?pushRef=x');
  assert.deepStrictEqual(await response.json(), { host: 'n8n.example.com', proto: 'https' });
  response = await get('/rest/push?pushRef=x', { 'x-forwarded-host': 'proxy.example.com', 'x-forwarded-proto': 'http' });
  assert.deepStrictEqual(await response.json(), { host: 'proxy.example.com', proto: 'http' });

  // n8n's five sign-ins a minute per email: a refused sign-in waits and tries again
  const before = logins.length;
  response = await get('/rest/login', { cookie: '_proxy=ok', 'browser-id': 'busy' });
  assert.strictEqual(response.status, 200);
  assert.match(response.headers.getSetCookie().join(';'), /n8n-auth=s-busy/);
  assert.strictEqual(logins.length - before, 2);

  // a forward-auth endpoint that does not answer vouches for nobody
  proxy.close();
  response = await get('/rest/login', { cookie: '_proxy=ok', 'browser-id': 'b4' });
  assert.strictEqual(response.status, 401);

  n8n.close();
  console.log('auto-login: all checks passed');
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
