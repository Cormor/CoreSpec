// No development server or native bridge: each suite owns its browser.
const { spawnSync } = require('node:child_process');
const { readdirSync } = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..');
const suites = readdirSync(path.join(root, 'tests'))
  .filter(file => file.endsWith('.cjs') && file !== 'ui-fixture.cjs').sort();
if (!suites.length) throw new Error('No UI tests found');
const failed = [];
for (const suite of suites) {
  console.log('\n▶ ' + suite);
  const run = spawnSync(process.execPath, [path.join('tests', suite)], {
    cwd: root, stdio: 'inherit', windowsHide: true
  });
  if (run.error) throw run.error;
  if (run.status !== 0) failed.push(suite);
}
console.log('\nUI: ' + (suites.length - failed.length) + '/' + suites.length + ' passed');
if (failed.length) {
  console.error('Failed: ' + failed.join(', '));
  process.exitCode = 1;
}
