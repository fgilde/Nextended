// Prepares the n8n container before n8n starts (Nextended.Aspire.Hosting.N8n): the bcrypt hash of the owner's password, the auto-login hook and the
// managed credentials. Reads N8N_ASPIRE_* variables and writes /tmp/n8n-aspire/env, which the start command sources: the hash for n8n, the hook file and an
// unset of every N8N_ASPIRE_* variable, so the secrets they carry never reach n8n's $env.
'use strict';
const fs = require('fs');
const path = require('path');
const { spawnSync } = require('child_process');

const env = process.env;
// the overrides serve tests; in the container the defaults apply
const dir = env.N8N_ASPIRE_DIR || '/tmp/n8n-aspire';
const n8nRoot = env.N8N_ASPIRE_N8N_ROOT || '/usr/local/lib/node_modules/n8n';
const cli = env.N8N_ASPIRE_N8N_CLI ? [process.execPath, env.N8N_ASPIRE_N8N_CLI] : ['n8n'];
const lines = [];
const quote = (value) => `'${String(value).replace(/'/g, `'\\''`)}'`;

fs.mkdirSync(dir, { recursive: true, mode: 0o700 });

// the owner n8n sets up from N8N_INSTANCE_OWNER_* on every start (N8N_INSTANCE_OWNER_MANAGED_BY_ENV): n8n takes the password as bcrypt hash only
if (env.N8N_ASPIRE_OWNER_PASSWORD) {
  const bcrypt = require(path.join(n8nRoot, 'node_modules', 'bcryptjs'));
  lines.push(`export N8N_INSTANCE_OWNER_PASSWORD_HASH=${quote(bcrypt.hashSync(env.N8N_ASPIRE_OWNER_PASSWORD, 10))}`);
}

// the auto-login hook reads its settings from a file only the n8n user can read; the variables are gone once n8n runs
if (env.N8N_ASPIRE_HOOK) {
  const hook = path.join(dir, 'auto-login.js');
  fs.writeFileSync(hook, Buffer.from(env.N8N_ASPIRE_HOOK, 'base64'), { mode: 0o600 });
  fs.writeFileSync(path.join(dir, 'auto-login.json'), JSON.stringify({
    verifyUrl: env.N8N_ASPIRE_LOGIN_VERIFY_URL,
    signOutUrl: env.N8N_ASPIRE_LOGIN_SIGNOUT_URL || null,
    email: env.N8N_INSTANCE_OWNER_EMAIL,
    password: env.N8N_ASPIRE_OWNER_PASSWORD,
    port: Number(env.N8N_PORT || 5678),
    publicUrl: env.N8N_EDITOR_BASE_URL || null,
  }), { mode: 0o600 });
  const separator = env.EXTERNAL_HOOK_FILES_SEPARATOR || ':';
  lines.push(`export EXTERNAL_HOOK_FILES=${quote([env.EXTERNAL_HOOK_FILES, hook].filter(Boolean).join(separator))}`);
}

// managed credentials: values of {"env": "NAME"} come from the variable NAME; imported (by id, so updated in place) before n8n starts, the files removed again
if (env.N8N_ASPIRE_CREDENTIALS) {
  const target = path.join(dir, 'credentials');
  fs.mkdirSync(target, { recursive: true, mode: 0o700 });
  const resolve = (value) => (value && typeof value === 'object' && typeof value.env === 'string' ? env[value.env] ?? '' : value);
  JSON.parse(env.N8N_ASPIRE_CREDENTIALS).forEach((credential, index) => {
    const data = Object.fromEntries(Object.entries(credential.data || {}).map(([key, value]) => [key, resolve(value)]));
    fs.writeFileSync(path.join(target, `${index}.json`), JSON.stringify({ ...credential, data }), { mode: 0o600 });
  });
  const result = spawnSync(cli[0], [...cli.slice(1), 'import:credentials', '--separate', `--input=${target}`], { stdio: 'inherit' });
  if (result.status !== 0) {
    console.error('[n8n-aspire] the managed credentials could not be imported; n8n starts without them');
  }

  fs.rmSync(target, { recursive: true, force: true });
}

const own = Object.keys(env).filter((name) => name.startsWith('N8N_ASPIRE_'));
if (own.length > 0) {
  lines.push(`unset ${own.join(' ')}`);
}

fs.writeFileSync(path.join(dir, 'env'), lines.join('\n') + '\n', { mode: 0o600 });
