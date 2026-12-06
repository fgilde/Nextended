// Runs the API key hook (Content/api-key.js) against a fake n8n database (repositories by entity name). Usage: node api-key.harness.js <api-key.js>
'use strict';
const assert = require('assert');
const fs = require('fs');
const os = require('os');
const path = require('path');

const root = fs.mkdtempSync(path.join(os.tmpdir(), 'n8n-api-key-'));
const settingsFile = path.join(root, 'api-key.json');
process.env.N8N_ASPIRE_API_KEY_SETTINGS = settingsFile;
const hook = require(path.resolve(process.argv[2]));

// user_api_keys: unique per user and label and per key, like n8n's table
function database(users, rows) {
  const matches = (row, where) => Object.entries(where).every(([key, value]) => row[key] === value);
  const repositories = {
    User: {
      async findOne({ where }) {
        return users.find((u) => u.role.slug === where.role.slug) || null;
      },
    },
    ApiKey: {
      async delete(where) {
        for (let i = rows.length - 1; i >= 0; i--) if (matches(rows[i], where)) rows.splice(i, 1);
      },
      create: (values) => ({ ...values }),
      async save(row) {
        if (rows.some((r) => r.apiKey === row.apiKey || (r.userId === row.userId && r.label === row.label))) throw new Error('unique constraint');
        rows.push({ id: `id${rows.length + 1}`, ...row });
        return row;
      },
    },
  };
  return { dbCollections: { Settings: { manager: { getRepository: (name) => repositories[name] } } } };
}

async function ready(context, settings) {
  fs.writeFileSync(settingsFile, JSON.stringify(settings));
  await hook.n8n.ready[0].call(context);
}

(async () => {
  const owner = { id: 'owner-1', role: { slug: 'global:owner' } };
  const member = { id: 'member-1', role: { slug: 'global:member' } };
  const settings = { apiKey: 'n8n_api_first', label: 'App services', scopes: ['credential:create', 'credential:delete'] };

  // a new key of the owner, with its scopes, for the public API
  const rows = [{ id: 'own', userId: owner.id, label: 'Mine', apiKey: 'n8n_api_mine', scopes: [], audience: 'public-api' }];
  const context = database([member, owner], rows);
  await ready(context, settings);
  const kept = rows.find((r) => r.label === 'App services');
  assert.deepStrictEqual({ ...kept, id: undefined }, {
    id: undefined, userId: owner.id, label: 'App services', apiKey: 'n8n_api_first', scopes: ['credential:create', 'credential:delete'], audience: 'public-api',
  });

  // the next start with another value replaces it; other keys of the owner stay
  await ready(context, { ...settings, apiKey: 'n8n_api_second', scopes: ['credential:update'] });
  assert.deepStrictEqual(rows.filter((r) => r.label === 'App services').map((r) => [r.apiKey, r.scopes]), [['n8n_api_second', ['credential:update']]]);
  assert.ok(rows.some((r) => r.apiKey === 'n8n_api_mine'));

  // the same value under another label moves (the key is unique)
  await ready(context, { ...settings, apiKey: 'n8n_api_second', label: 'Renamed' });
  assert.deepStrictEqual(rows.filter((r) => r.apiKey === 'n8n_api_second').map((r) => r.label), ['Renamed']);

  // a key n8n would check as signed token, and no owner: nothing is written, the start goes on
  const untouched = [];
  await ready(database([owner], untouched), { ...settings, apiKey: 'eyJhbGciOi' });
  await ready(database([owner], untouched), { ...settings, apiKey: 'n8n_api_' });
  await ready(database([member], untouched), settings);
  assert.deepStrictEqual(untouched, []);

  // a failing database never stops n8n's start
  const broken = { dbCollections: { Settings: { manager: { getRepository: () => { throw new Error('no database'); } } } } };
  await ready(broken, settings);

  fs.rmSync(root, { recursive: true, force: true });
  console.log('api-key: all checks passed');
})().catch((error) => {
  console.error(error);
  process.exit(1);
});
