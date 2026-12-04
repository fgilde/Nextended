// Runs the setup script (Content/setup.js) with a stub bcryptjs and a stub n8n CLI. Usage: node setup.harness.js <setup.js>
'use strict';
const assert = require('assert');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawnSync } = require('child_process');

const root = fs.mkdtempSync(path.join(os.tmpdir(), 'n8n-setup-'));
const dir = path.join(root, 'aspire');
const n8nRoot = path.join(root, 'n8n');
fs.mkdirSync(path.join(n8nRoot, 'node_modules', 'bcryptjs'), { recursive: true });
fs.writeFileSync(path.join(n8nRoot, 'node_modules', 'bcryptjs', 'index.js'),
  "module.exports = { hashSync: (password, rounds) => `$2b$${rounds}$hash-of-${password}` };");
// the stub CLI copies what it was asked to import, before the setup removes the files
const imported = path.join(root, 'imported');
const fakeCli = path.join(root, 'n8n-cli.js');
fs.writeFileSync(fakeCli, `
const fs = require('fs');
const input = process.argv.find((a) => a.startsWith('--input=')).slice(8);
fs.cpSync(input, ${JSON.stringify(imported)}, { recursive: true });
fs.writeFileSync(${JSON.stringify(path.join(root, 'args.json'))}, JSON.stringify(process.argv.slice(2)));
`);

const env = {
  PATH: process.env.PATH,
  SystemRoot: process.env.SystemRoot,
  N8N_ASPIRE_DIR: dir,
  N8N_ASPIRE_N8N_ROOT: n8nRoot,
  N8N_ASPIRE_N8N_CLI: fakeCli,
  N8N_ASPIRE_SETUP: 'c2NyaXB0',
  N8N_ASPIRE_OWNER_PASSWORD: "Pa'ss1word",
  N8N_INSTANCE_OWNER_EMAIL: 'owner@example.com',
  N8N_ASPIRE_HOOK: Buffer.from('module.exports = {};').toString('base64'),
  N8N_ASPIRE_LOGIN_VERIFY_URL: 'http://proxy:4180/oauth2/auth',
  N8N_ASPIRE_LOGIN_SIGNOUT_URL: 'https://auth/connect/endsession',
  EXTERNAL_HOOK_FILES: '/own/hooks.js',
  N8N_PORT: '5678',
  N8N_EDITOR_BASE_URL: 'https://n8n.example.com',
  N8N_ASPIRE_CREDENTIALS: JSON.stringify([
    { id: 'api0000000000001', name: 'App API', type: 'httpHeaderAuth', data: { name: 'X-Api-Key', value: { env: 'N8N_ASPIRE_CREDENTIALS_0_1' } } },
  ]),
  N8N_ASPIRE_CREDENTIALS_0_1: 'cwk_secret',
};

const result = spawnSync(process.execPath, [path.resolve(process.argv[2])], { env, encoding: 'utf8' });
assert.strictEqual(result.status, 0, result.stderr);

const lines = fs.readFileSync(path.join(dir, 'env'), 'utf8').trim().split('\n');
// the hash for n8n, quoted for the shell (a ' in the password stays inside the quotes)
assert.strictEqual(lines[0], "export N8N_INSTANCE_OWNER_PASSWORD_HASH='$2b$10$hash-of-Pa'\\''ss1word'");
// the hook next to the hooks the app had
assert.strictEqual(lines[1], `export EXTERNAL_HOOK_FILES='/own/hooks.js:${path.join(dir, 'auto-login.js')}'`);
// every N8N_ASPIRE_* variable is gone before n8n starts
const unset = lines[2].split(' ');
assert.strictEqual(unset[0], 'unset');
for (const name of Object.keys(env).filter((n) => n.startsWith('N8N_ASPIRE_'))) {
  assert.ok(unset.includes(name), `${name} is unset`);
}

assert.strictEqual(fs.readFileSync(path.join(dir, 'auto-login.js'), 'utf8'), 'module.exports = {};');
assert.deepStrictEqual(JSON.parse(fs.readFileSync(path.join(dir, 'auto-login.json'), 'utf8')), {
  verifyUrl: 'http://proxy:4180/oauth2/auth',
  signOutUrl: 'https://auth/connect/endsession',
  email: 'owner@example.com',
  password: "Pa'ss1word",
  port: 5678,
  publicUrl: 'https://n8n.example.com',
});

// credentials imported with the values of their variables, the files removed afterwards
assert.deepStrictEqual(JSON.parse(fs.readFileSync(path.join(root, 'args.json'), 'utf8')).slice(0, 2), ['import:credentials', '--separate']);
assert.deepStrictEqual(JSON.parse(fs.readFileSync(path.join(imported, '0.json'), 'utf8')), {
  id: 'api0000000000001', name: 'App API', type: 'httpHeaderAuth', data: { name: 'X-Api-Key', value: 'cwk_secret' },
});
assert.ok(!fs.existsSync(path.join(dir, 'credentials')));

// nothing configured: an empty env file, the start goes on
const empty = path.join(root, 'empty');
const bare = spawnSync(process.execPath, [path.resolve(process.argv[2])], { env: { PATH: process.env.PATH, N8N_ASPIRE_DIR: empty }, encoding: 'utf8' });
assert.strictEqual(bare.status, 0, bare.stderr);
assert.ok(fs.readFileSync(path.join(empty, 'env'), 'utf8').includes('unset N8N_ASPIRE_DIR'));

fs.rmSync(root, { recursive: true, force: true });
console.log('setup: all checks passed');
