import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { resolve, join, sep } from 'node:path';

const [, , web, output] = process.argv;
const { packages } = JSON.parse(readFileSync(join(web, 'package-lock.json'), 'utf8'));
const includedInThirdParty = new Set(['node_modules/@microsoft/signalr', 'node_modules/node-fetch/node_modules/tr46']);
const notices = [];
for (const [name, pkg] of Object.entries(packages)) {
  if (!name || pkg.dev || includedInThirdParty.has(name)) continue;
  const dir = resolve(web, name);
  if (!dir.startsWith(resolve(web, 'node_modules') + sep)) throw new Error(`Unexpected dependency path: ${name}`);
  const license = readdirSync(dir).find(n => /^(UN)?LICENSE/i.test(n));
  if (!license) throw new Error(`Missing license: ${name}`);
  notices.push(`=== ${name} ${pkg.version} ===\n${readFileSync(join(dir, license), 'utf8')}\n`);
}
writeFileSync(output, notices.join('\n'));
