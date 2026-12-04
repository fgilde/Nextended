// n8n external hook (Nextended.Aspire.Hosting.N8n WithAutoLogin): signs a browser in as the owner when a forward-auth endpoint (oauth2-proxy's
// /oauth2/auth, Authelia, ...) vouches for its cookies, and sends n8n's "Sign out" there. n8n's community edition has no single sign-on of its own.
//
// - GET /rest/login is the editor's "who am I". Without a valid n8n session the hook asks the verify URL with the browser's cookies; on 2xx it signs in
//   through n8n's own POST /rest/login with the browser's browser-id header (n8n binds its session token to it) and answers with that response, so the
//   browser gets n8n's session cookie and the editor its user.
// - GET /signin as a page load is where n8n's sign-out ends (window.location); a vouched browser goes to the sign-out URL instead of an instant new sign-in.
// - A proxy that sends n8n its own host name (oauth2-proxy without pass-host-header) leaves n8n comparing the browser's Origin with that name: the
//   websocket of the editor would be refused ("Invalid origin"). Without forwarded headers the hook names the public address (N8N_EDITOR_BASE_URL).
'use strict';
const crypto = require('crypto');
const fs = require('fs');

// the setup script writes it; the variable only serves tests (the setup unsets every N8N_ASPIRE_* variable before n8n starts)
const settingsFile = process.env.N8N_ASPIRE_LOGIN_SETTINGS || '/tmp/n8n-aspire/auto-login.json';
const sessionCookie = 'n8n-auth';
// the hook's own requests to n8n pass through the same handler: they carry a mark nobody outside this process knows
const internalHeader = 'x-n8n-auto-login';
const internalMark = crypto.randomUUID();

function pathOf(req) {
  const url = req.url || '/';
  const query = url.indexOf('?');
  return query < 0 ? url : url.slice(0, query);
}

function hasCookie(req, name) {
  return (req.headers.cookie || '').split(';').some((part) => part.trim().startsWith(`${name}=`));
}

async function vouched(settings, req) {
  if (!req.headers.cookie) {
    return false;
  }

  try {
    const response = await fetch(settings.verifyUrl, { headers: { cookie: req.headers.cookie }, redirect: 'manual', signal: AbortSignal.timeout(5000) });
    return response.status >= 200 && response.status < 300;
  } catch (error) {
    console.warn(`[auto-login] the verify URL did not answer: ${error.message}`);
    return false;
  }
}

function local(settings, path) {
  return `http://127.0.0.1:${settings.port}${path}`;
}

function browserHeaders(req) {
  const headers = { [internalHeader]: internalMark };
  if (req.headers['browser-id']) {
    headers['browser-id'] = String(req.headers['browser-id']);
  }

  return headers;
}

// a session cookie n8n still takes: an old one (another database, an expired token) must not end in n8n's sign-in form
async function validSession(settings, req) {
  if (!hasCookie(req, sessionCookie)) {
    return false;
  }

  const response = await fetch(local(settings, '/rest/login'), { headers: { cookie: req.headers.cookie, ...browserHeaders(req) } });
  return response.ok;
}

// n8n allows five sign-ins a minute per email (POST /rest/login, not configurable); every new browser session of every administrator is one, all as the
// owner: a refused one waits for n8n's Retry-After and tries again instead of ending in n8n's sign-in form
const loginAttempts = 4;
const longestWait = 20000;

async function signIn(settings, req, res) {
  let response;
  for (let attempt = 1; ; attempt++) {
    response = await fetch(local(settings, '/rest/login'), {
      method: 'POST',
      headers: { 'content-type': 'application/json', ...browserHeaders(req) },
      body: JSON.stringify({ emailOrLdapLoginId: settings.email, password: settings.password }),
    });
    if (response.status !== 429 || attempt >= loginAttempts) {
      break;
    }

    const seconds = Number(response.headers.get('retry-after') || response.headers.get('ratelimit-reset') || 15);
    await new Promise((resolve) => setTimeout(resolve, Math.min(Math.max(seconds, 1) * 1000, settings.retryCap ?? longestWait)));
  }

  if (!response.ok) {
    console.warn(`[auto-login] signing in as the owner failed with ${response.status}`);
  }

  const headers = { 'content-type': response.headers.get('content-type') || 'application/json', 'cache-control': 'no-store' };
  const cookies = response.headers.getSetCookie();
  if (cookies.length > 0) {
    headers['set-cookie'] = cookies;
  }

  res.writeHead(response.status, headers);
  res.end(Buffer.from(await response.arrayBuffer()));
}

function forwardPublicHost(settings, req) {
  if (!settings.publicUrl || req.headers['x-forwarded-host'] || req.headers.forwarded) {
    return;
  }

  const url = new URL(settings.publicUrl);
  req.headers['x-forwarded-host'] = url.host;
  req.headers['x-forwarded-proto'] = url.protocol.replace(':', '');
}

async function route(settings, req, res) {
  if (req.method !== 'GET' || req.headers[internalHeader] === internalMark) {
    return false;
  }

  const path = pathOf(req);
  if (path === '/rest/login') {
    if ((await validSession(settings, req)) || !(await vouched(settings, req))) {
      return false;
    }

    await signIn(settings, req, res);
    return true;
  }

  if (path === '/signin' && settings.signOutUrl && (req.headers.accept || '').includes('text/html') && (await vouched(settings, req))) {
    res.writeHead(302, { location: settings.signOutUrl, 'cache-control': 'no-store' });
    res.end();
    return true;
  }

  return false;
}

module.exports = {
  n8n: {
    ready: [
      async function (server) {
        const settings = JSON.parse(fs.readFileSync(settingsFile, 'utf8'));
        if (!settings.verifyUrl || !settings.email || !settings.password) {
          console.warn('[auto-login] off: verify URL or owner missing');
          return;
        }

        // Express looks app.handle up on every request (app = (req, res, next) => app.handle(req, res, next)): wrapping it runs before n8n's routes
        const app = server.app;
        const handle = app.handle;
        app.handle = function (req, res, next) {
          if (req.headers[internalHeader] !== internalMark) {
            forwardPublicHost(settings, req);
          }

          route(settings, req, res).then(
            (done) => done || handle.call(app, req, res, next),
            (error) => {
              console.error(`[auto-login] ${error.message}`);
              if (!res.headersSent) {
                handle.call(app, req, res, next);
              }
            });
        };
        console.log('[auto-login] on');
      },
    ],
  },
};
