// Runs the setup script (Content/setup.js) with stub n8n modules (bcryptjs, pg) and a stub n8n CLI. Usage: node setup.harness.js <setup.js>
'use strict';
const assert = require('assert');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawnSync } = require('child_process');

const root = fs.mkdtempSync(path.join(os.tmpdir(), 'n8n-setup-'));
const dir = path.join(root, 'aspire');
const n8nRoot = path.join(root, 'n8n');
const queries = path.join(root, 'queries.json');
const stub = (name, code) => {
  fs.mkdirSync(path.join(n8nRoot, 'node_modules', name), { recursive: true });
  fs.writeFileSync(path.join(n8nRoot, 'node_modules', name, 'index.js'), code);
};
stub('bcryptjs', "module.exports = { hashSync: (password, rounds) => `$2b$${rounds}$hash-of-${password}` };");
// pg: records every statement with the database and user it ran as; the role and the database do not exist yet, one admin table is in the database
stub('pg', `
const fs = require('fs');
const file = ${JSON.stringify(queries)};
class Client {
  constructor(settings) { this.settings = settings; }
  async connect() {}
  async end() {}
  escapeIdentifier(value) { return '"' + value.replace(/"/g, '""') + '"'; }
  escapeLiteral(value) { return "'" + value.replace(/'/g, "''") + "'"; }
  async query(sql, values) {
    const log = fs.existsSync(file) ? JSON.parse(fs.readFileSync(file, 'utf8')) : [];
    log.push({ database: this.settings.database, user: this.settings.user, password: this.settings.password, sql, values });
    fs.writeFileSync(file, JSON.stringify(log));
    if (sql.includes('FROM pg_class')) return { rowCount: 1, rows: [{ name: 'public.workflow_entity', kind: 'r' }] };
    return { rowCount: 0, rows: [] };
  }
}
module.exports = { Client };`);
// the stub CLI copies what it was asked to import, before the setup removes the files, and the database user it ran as
const imported = path.join(root, 'imported');
const fakeCli = path.join(root, 'n8n-cli.js');
fs.writeFileSync(fakeCli, `
const fs = require('fs');
const input = process.argv.find((a) => a.startsWith('--input=')).slice(8);
fs.cpSync(input, ${JSON.stringify(imported)}, { recursive: true });
fs.writeFileSync(${JSON.stringify(path.join(root, 'args.json'))}, JSON.stringify({ args: process.argv.slice(2), user: process.env.DB_POSTGRESDB_USER, password: process.env.DB_POSTGRESDB_PASSWORD, rotation: process.env.N8N_ENV_FEAT_ENCRYPTION_KEY_ROTATION }));
`);

const secrets = {
  admin: 'admin-pw-1',
  role: "role'pw-2",
  key: 'encryption-key-3',
  owner: "Pa'ss1word",
  redis: 'redis-pw-4',
  credential: 'cwk_secret-5',
  apiKey: 'n8n_api_secret-6',
};
const env = {
  PATH: process.env.PATH,
  SystemRoot: process.env.SystemRoot,
  N8N_ASPIRE_DIR: dir,
  N8N_ASPIRE_N8N_ROOT: n8nRoot,
  N8N_ASPIRE_N8N_CLI: fakeCli,
  N8N_ASPIRE_IMAGE: 'n8nio/n8n:3.4.3',
  N8N_ASPIRE_SETUP: 'c2NyaXB0',
  DB_TYPE: 'postgresdb',
  DB_POSTGRESDB_HOST: 'postgres',
  DB_POSTGRESDB_PORT: '5432',
  DB_POSTGRESDB_DATABASE: 'n8n',
  DB_POSTGRESDB_USER: 'postgres',
  DB_POSTGRESDB_PASSWORD: secrets.admin,
  N8N_ASPIRE_DB_ROLE: 'n8n',
  N8N_ASPIRE_DB_ROLE_PASSWORD: secrets.role,
  N8N_ENCRYPTION_KEY: secrets.key,
  QUEUE_BULL_REDIS_PASSWORD: secrets.redis,
  N8N_ASPIRE_OWNER_PASSWORD: secrets.owner,
  N8N_INSTANCE_OWNER_EMAIL: 'owner@example.com',
  N8N_ASPIRE_HOOK: Buffer.from('module.exports = {};').toString('base64'),
  N8N_ASPIRE_LOGIN_VERIFY_URL: 'http://proxy:4180/oauth2/auth',
  N8N_ASPIRE_LOGIN_SIGNOUT_URL: 'https://auth/connect/endsession',
  N8N_ASPIRE_API_KEY_HOOK: Buffer.from('module.exports = { key: 1 };').toString('base64'),
  N8N_ASPIRE_API_KEY: secrets.apiKey,
  N8N_ASPIRE_API_KEY_LABEL: 'App services',
  N8N_ASPIRE_API_KEY_SCOPES: 'credential:create,credential:delete',
  EXTERNAL_HOOK_FILES: '/own/hooks.js',
  N8N_PORT: '5678',
  N8N_EDITOR_BASE_URL: 'https://n8n.example.com',
  N8N_ASPIRE_CREDENTIALS: JSON.stringify([
    { id: 'api0000000000001', name: 'App API', type: 'httpHeaderAuth', data: { name: 'X-Api-Key', value: { env: 'N8N_ASPIRE_CREDENTIALS_0_1' } } },
  ]),
  N8N_ASPIRE_CREDENTIALS_0_1: secrets.credential,
};

const result = spawnSync(process.execPath, [path.resolve(process.argv[2])], { env, encoding: 'utf8' });
assert.strictEqual(result.status, 0, result.stderr);

// n8n's own role: created with its password by the admin, owner of its database and of what an admin made in it
const log = JSON.parse(fs.readFileSync(queries, 'utf8'));
assert.ok(log.every((q) => q.user === 'postgres' && q.password === secrets.admin), 'the role is set up by the admin');
assert.ok(log.some((q) => q.database === 'postgres' && q.sql === `CREATE ROLE "n8n" WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD 'role''pw-2'`));
assert.ok(log.some((q) => q.database === 'postgres' && q.sql === 'CREATE DATABASE "n8n" OWNER "n8n"'));
assert.ok(log.some((q) => q.database === 'n8n' && q.sql === 'ALTER SCHEMA public OWNER TO "n8n"'));
assert.ok(log.some((q) => q.database === 'n8n' && q.sql === 'ALTER TABLE public.workflow_entity OWNER TO "n8n"'));
assert.ok(!log.some((q) => /REASSIGN|DROP/i.test(q.sql)), 'nothing outside its database changes');

// the credentials are imported as the role, with the values of their variables, the files removed afterwards
const run = JSON.parse(fs.readFileSync(path.join(root, 'args.json'), 'utf8'));
assert.deepStrictEqual(run.args.slice(0, 2), ['import:credentials', '--separate']);
// before n8n's first start there is no data encryption key in the database: the import takes the instance key
assert.strictEqual(run.rotation, 'false');
assert.deepStrictEqual([run.user, run.password], ['n8n', secrets.role]);
assert.deepStrictEqual(JSON.parse(fs.readFileSync(path.join(imported, '0.json'), 'utf8')).data, { name: 'X-Api-Key', value: secrets.credential });
assert.ok(!fs.existsSync(path.join(dir, 'credentials')));

// the hook and its settings
assert.strictEqual(fs.readFileSync(path.join(dir, 'auto-login.js'), 'utf8'), 'module.exports = {};');
assert.deepStrictEqual(JSON.parse(fs.readFileSync(path.join(dir, 'auto-login.json'), 'utf8')), {
  verifyUrl: 'http://proxy:4180/oauth2/auth',
  signOutUrl: 'https://auth/connect/endsession',
  email: 'owner@example.com',
  password: secrets.owner,
  port: 5678,
  publicUrl: 'https://n8n.example.com',
});

// the hook of the owner's API key and its settings
assert.strictEqual(fs.readFileSync(path.join(dir, 'api-key.js'), 'utf8'), 'module.exports = { key: 1 };');
assert.deepStrictEqual(JSON.parse(fs.readFileSync(path.join(dir, 'api-key.json'), 'utf8')), {
  apiKey: secrets.apiKey,
  label: 'App services',
  scopes: ['credential:create', 'credential:delete'],
});

// the environment n8n starts with: the start command sources the file (export and unset lines)
const lines = fs.readFileSync(path.join(dir, 'env'), 'utf8').trim().split('\n');
const final = { ...env };
const unquote = (value) => value.replace(/^'|'$/g, '').replace(/'\\''/g, "'");
for (const line of lines) {
  if (line.startsWith('export ')) {
    const [name, ...rest] = line.slice(7).split('=');
    final[name] = unquote(rest.join('='));
  } else if (line.startsWith('unset ')) {
    line.slice(6).split(' ').forEach((name) => delete final[name]);
  } else {
    assert.fail(`unexpected line ${line}`);
  }
}

// nothing secret is left for $env: no admin or role password, no key, no owner password or hash, no credential value
const values = Object.values(final).join('\n');
for (const [name, secret] of Object.entries(secrets)) {
  assert.ok(!values.includes(secret), `${name} is not in the environment`);
}

assert.ok(!values.includes('hash-of-'), 'the owner hash is not in the environment');
assert.ok(!Object.keys(final).some((name) => name.startsWith('N8N_ASPIRE_')));
assert.strictEqual(final.DB_POSTGRESDB_USER, 'n8n');
assert.strictEqual(final.EXTERNAL_HOOK_FILES, `/own/hooks.js:${path.join(dir, 'auto-login.js')}:${path.join(dir, 'api-key.js')}`);

// n8n reads them from files only the n8n user can read
const read = (name) => fs.readFileSync(final[`${name}_FILE`], 'utf8');
assert.strictEqual(read('DB_POSTGRESDB_PASSWORD'), secrets.role);
assert.strictEqual(read('N8N_ENCRYPTION_KEY'), secrets.key);
assert.strictEqual(read('QUEUE_BULL_REDIS_PASSWORD'), secrets.redis);
assert.strictEqual(read('N8N_INSTANCE_OWNER_PASSWORD_HASH'), `$2b$10$hash-of-${secrets.owner}`);

// nothing configured: the key still goes to a file, the start goes on
const empty = path.join(root, 'empty');
const bare = spawnSync(process.execPath, [path.resolve(process.argv[2])],
  { env: { PATH: process.env.PATH, N8N_ASPIRE_DIR: empty, N8N_ENCRYPTION_KEY: 'k' }, encoding: 'utf8' });
assert.strictEqual(bare.status, 0, bare.stderr);
const bareEnv = fs.readFileSync(path.join(empty, 'env'), 'utf8');
assert.ok(bareEnv.includes('export N8N_ENCRYPTION_KEY_FILE='));
assert.ok(/unset .*N8N_ENCRYPTION_KEY/.test(bareEnv));
assert.ok(!bareEnv.includes('EXTERNAL_HOOK_FILES'), 'no hook without one configured');

// a moved n8n module: a clear message naming the image the setup was written for
const moved = spawnSync(process.execPath, [path.resolve(process.argv[2])], {
  env: { PATH: process.env.PATH, N8N_ASPIRE_DIR: path.join(root, 'moved'), N8N_ASPIRE_N8N_ROOT: path.join(root, 'nowhere'), N8N_ASPIRE_IMAGE: 'n8nio/n8n:3.4.3', N8N_ASPIRE_OWNER_PASSWORD: 'x' },
  encoding: 'utf8',
});
assert.notStrictEqual(moved.status, 0);
assert.match(moved.stderr, /module bcryptjs was not found[\s\S]*n8nio\/n8n:3\.4\.3/);

fs.rmSync(root, { recursive: true, force: true });
console.log('setup: all checks passed');
