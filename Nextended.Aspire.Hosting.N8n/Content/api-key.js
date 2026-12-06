// n8n external hook (Nextended.Aspire.Hosting.N8n WithOwnerApiKey): keeps an API key of the owner with a value the app host chose, so a service that gets
// the same value can call n8n's public API (/api/v1, header X-N8N-API-KEY), e.g. to write credentials at runtime. It runs once n8n is up (n8n.ready),
// when the owner of N8N_INSTANCE_OWNER_MANAGED_BY_ENV exists, and replaces the key of its label on every start, with the scopes of its settings.
// The key starts with n8n_api_: n8n checks such keys by their value instead of as a token it signed itself (n8n's legacy format, still accepted).
'use strict';
const fs = require('fs');

// the setup script writes it; the variable only serves tests (the setup unsets every N8N_ASPIRE_* variable before n8n starts)
const settingsFile = process.env.N8N_ASPIRE_API_KEY_SETTINGS || '/tmp/n8n-aspire/api-key.json';
const prefix = 'n8n_api_';

// n8n's own repositories by entity name (@n8n/db: User, ApiKey of the table user_api_keys, unique per user and label and per key)
async function keep(manager, settings) {
  const owner = await manager.getRepository('User').findOne({ where: { role: { slug: 'global:owner' } } });
  if (!owner) {
    console.warn('[api-key] off: n8n has no owner');
    return false;
  }

  const keys = manager.getRepository('ApiKey');
  await keys.delete({ userId: owner.id, label: settings.label });
  await keys.delete({ apiKey: settings.apiKey });
  await keys.save(keys.create({ userId: owner.id, label: settings.label, apiKey: settings.apiKey, scopes: settings.scopes, audience: 'public-api' }));
  return true;
}

module.exports = {
  n8n: {
    ready: [
      async function () {
        const settings = JSON.parse(fs.readFileSync(settingsFile, 'utf8'));
        if (typeof settings.apiKey !== 'string' || !settings.apiKey.startsWith(prefix) || settings.apiKey.length <= prefix.length) {
          console.error(`[api-key] off: the key must start with ${prefix}`);
          return;
        }

        // a failing hook would stop n8n's start: the key is left out instead
        try {
          if (await keep(this.dbCollections.Settings.manager, settings)) {
            console.log(`[api-key] on: ${settings.label} (${settings.scopes.join(', ')})`);
          }
        } catch (error) {
          console.error(`[api-key] the key could not be kept: ${error.message}`);
        }
      },
    ],
  },
};
