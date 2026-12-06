// Prepares the n8n container before n8n starts (Nextended.Aspire.Hosting.N8n): n8n's own database role, the bcrypt hash of the owner's password, the
// auto-login hook, the hook of the owner's API key and the managed credentials. Reads N8N_ASPIRE_* variables and writes /tmp/n8n-aspire/env, which the
// start command sources: secrets go into files n8n reads through its *_FILE variables, and every secret variable and every N8N_ASPIRE_* variable is unset,
// so nothing secret reaches n8n's $env.
'use strict';
const fs = require('fs');
const path = require('path');
const { spawnSync } = require('child_process');

const env = process.env;
// the overrides serve tests; in the container the defaults apply
const dir = env.N8N_ASPIRE_DIR || '/tmp/n8n-aspire';
const n8nRoot = env.N8N_ASPIRE_N8N_ROOT || '/usr/local/lib/node_modules/n8n';
const cli = env.N8N_ASPIRE_N8N_CLI ? [process.execPath, env.N8N_ASPIRE_N8N_CLI] : ['n8n'];
const image = env.N8N_ASPIRE_IMAGE || 'the pinned n8n image';
const lines = [];
const files = {};
const quote = (value) => `'${String(value).replace(/'/g, `'\\''`)}'`;

// the variables n8n reads as <name>_FILE as well (its config decorator): their values never stay in the environment
const secretVariables = ['DB_POSTGRESDB_PASSWORD', 'N8N_ENCRYPTION_KEY', 'QUEUE_BULL_REDIS_PASSWORD', 'N8N_INSTANCE_OWNER_PASSWORD_HASH'];

function fail(what, error) {
  console.error(`[n8n-aspire] ${what}${error ? `: ${error.message}` : ''}. The setup was written for ${image} (Nextended.Aspire.Hosting.N8n); another image may have moved it.`);
  process.exit(1);
}

function n8nModule(name) {
  try {
    return require(path.join(n8nRoot, 'node_modules', name));
  } catch (error) {
    return fail(`n8n's module ${name} was not found under ${n8nRoot}/node_modules`, error);
  }
}

async function connect(Client, settings) {
  for (let attempt = 1; ; attempt++) {
    const client = new Client(settings);
    try {
      await client.connect();
      return client;
    } catch (error) {
      await client.end().catch(() => {});
      if (attempt >= 30) {
        throw error;
      }

      await new Promise((resolve) => setTimeout(resolve, 2000));
    }
  }
}

// n8n's own role: owner of its database only, not the server's admin (whose credentials are gone once n8n runs)
async function databaseRole() {
  const role = env.N8N_ASPIRE_DB_ROLE;
  if (!role) {
    return;
  }

  const { Client } = n8nModule('pg');
  const password = env.N8N_ASPIRE_DB_ROLE_PASSWORD;
  const database = env.DB_POSTGRESDB_DATABASE || 'n8n';
  const admin = { host: env.DB_POSTGRESDB_HOST, port: Number(env.DB_POSTGRESDB_PORT || 5432), user: env.DB_POSTGRESDB_USER, password: env.DB_POSTGRESDB_PASSWORD };
  const kinds = { r: 'TABLE', p: 'TABLE', v: 'VIEW', m: 'MATERIALIZED VIEW', S: 'SEQUENCE' };

  const server = await connect(Client, { ...admin, database: 'postgres' });
  const id = server.escapeIdentifier(role);
  try {
    const exists = (await server.query('SELECT 1 FROM pg_roles WHERE rolname = $1', [role])).rowCount > 0;
    await server.query(`${exists ? 'ALTER' : 'CREATE'} ROLE ${id} WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD ${server.escapeLiteral(password)}`);
    const hasDatabase = (await server.query('SELECT 1 FROM pg_database WHERE datname = $1', [database])).rowCount > 0;
    await server.query(hasDatabase
      ? `ALTER DATABASE ${server.escapeIdentifier(database)} OWNER TO ${id}`
      : `CREATE DATABASE ${server.escapeIdentifier(database)} OWNER ${id}`);
  } finally {
    await server.end();
  }

  // what an admin created in it (the workflow import, an older start) moves to the role
  const db = await connect(Client, { ...admin, database });
  try {
    await db.query(`ALTER SCHEMA public OWNER TO ${id}`);
    const relations = await db.query(
      `SELECT format('%I.%I', n.nspname, c.relname) AS name, c.relkind AS kind FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
       WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'S') AND pg_get_userbyid(c.relowner) <> $1
         AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid AND d.deptype IN ('a', 'i'))`, [role]);
    for (const relation of relations.rows) {
      await db.query(`ALTER ${kinds[relation.kind]} ${relation.name} OWNER TO ${id}`);
    }

    const types = await db.query(
      `SELECT format('%I.%I', n.nspname, t.typname) AS name FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace
       WHERE n.nspname = 'public' AND t.typtype IN ('e', 'd') AND pg_get_userbyid(t.typowner) <> $1`, [role]);
    for (const type of types.rows) {
      await db.query(`ALTER TYPE ${type.name} OWNER TO ${id}`);
    }
  } finally {
    await db.end();
  }

  env.DB_POSTGRESDB_USER = role;
  env.DB_POSTGRESDB_PASSWORD = password;
  lines.push(`export DB_POSTGRESDB_USER=${quote(role)}`);
}

async function main() {
  fs.mkdirSync(dir, { recursive: true, mode: 0o700 });
  await databaseRole().catch((error) => fail('n8n\'s database role could not be set up', error));

  // the owner n8n sets up from N8N_INSTANCE_OWNER_* on every start (N8N_INSTANCE_OWNER_MANAGED_BY_ENV): n8n takes the password as bcrypt hash only
  if (env.N8N_ASPIRE_OWNER_PASSWORD) {
    const bcrypt = n8nModule('bcryptjs');
    files.N8N_INSTANCE_OWNER_PASSWORD_HASH = bcrypt.hashSync(env.N8N_ASPIRE_OWNER_PASSWORD, 10);
  }

  // the auto-login hook reads its settings from a file only the n8n user can read
  const hooks = [];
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
    hooks.push(hook);
  }

  // the hook that keeps the owner's API key, its settings in a file only the n8n user can read
  if (env.N8N_ASPIRE_API_KEY_HOOK) {
    const hook = path.join(dir, 'api-key.js');
    fs.writeFileSync(hook, Buffer.from(env.N8N_ASPIRE_API_KEY_HOOK, 'base64'), { mode: 0o600 });
    fs.writeFileSync(path.join(dir, 'api-key.json'), JSON.stringify({
      apiKey: env.N8N_ASPIRE_API_KEY,
      label: env.N8N_ASPIRE_API_KEY_LABEL,
      scopes: (env.N8N_ASPIRE_API_KEY_SCOPES || '').split(',').filter(Boolean),
    }), { mode: 0o600 });
    hooks.push(hook);
  }

  if (hooks.length > 0) {
    const separator = env.EXTERNAL_HOOK_FILES_SEPARATOR || ':';
    lines.push(`export EXTERNAL_HOOK_FILES=${quote([env.EXTERNAL_HOOK_FILES, ...hooks].filter(Boolean).join(separator))}`);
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
    // n8n 3 keeps its data encryption keys in the database and seeds them when the instance starts the first time; before that a CLI import finds
    // "No active encryption key". The import encrypts with the instance key instead (the legacy format), which n8n keeps reading once it has seeded them
    const result = spawnSync(cli[0], [...cli.slice(1), 'import:credentials', '--separate', `--input=${target}`],
      { stdio: 'inherit', env: { ...env, N8N_ENV_FEAT_ENCRYPTION_KEY_ROTATION: 'false' } });
    if (result.status !== 0) {
      console.error('[n8n-aspire] the managed credentials could not be imported; n8n starts without them');
    }

    fs.rmSync(target, { recursive: true, force: true });
  }

  // secrets as files n8n reads (<name>_FILE), the variables unset
  const secrets = path.join(dir, 'secrets');
  fs.mkdirSync(secrets, { recursive: true, mode: 0o700 });
  for (const name of secretVariables) {
    const value = files[name] ?? env[name];
    if (value) {
      const file = path.join(secrets, name);
      fs.writeFileSync(file, value, { mode: 0o600 });
      lines.push(`export ${name}_FILE=${quote(file)}`);
    }
  }

  const unset = [...secretVariables.filter((name) => name in env), ...Object.keys(env).filter((name) => name.startsWith('N8N_ASPIRE_'))];
  if (unset.length > 0) {
    lines.push(`unset ${unset.join(' ')}`);
  }

  fs.writeFileSync(path.join(dir, 'env'), lines.join('\n') + '\n', { mode: 0o600 });
}

main().catch((error) => fail('the setup failed', error));
