'use strict';
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const { readFileSync } = require('node:fs');
const app = require('../../app/js/core.js');

// Load only validation and argument parsing. Never run the TV dispatcher.
const source = readFileSync(require.resolve('../../app/client/tvctl.sh'), 'utf8');
const parser = ['validate_host', 'validate_port', 'validate_name', 'validate_dims',
  'validate_home_target', 'validate_home_delay', 'read_client_args'].map(name => {
  const match = source.match(new RegExp('^' + name + '\\(\\) \\{[^]*?^}', 'm'));
  assert.ok(match, name);
  return match[0];
}).join('\n');

const settings = { host: 'desktop.test', port: '25999', screenName: 'tv-den',
  dryRun: true, width: '2560', height: '1440', homeTarget: 'off', homeDelayMs: 375 };
const expected = ['desktop.test', '25999', 'tv-den', 'dry', '2560', '1440', 'off', '375'];
const calls = [];
global.PalmServiceBridge = class {
  call(uri, payload) {
    calls.push(JSON.parse(payload).command);
    this.onservicecallback('{"returnValue":true,"exitCode":0}');
  }
};

async function test() {
  await app.startClient(settings);
  await app.startClient(settings, { restart: true });
  await app.autostartEnable(settings);
  assert.equal(calls.length, 3);
  for (const [i, action] of ['start', 'restart', 'autostart-enable'].entries()) {
    const args = expected.map(value => "'" + value + "'").join(' ');
    assert.ok(calls[i].endsWith('exec sh "$TVCTL" ' + action + ' ' + args), calls[i]);
  }
  const output = execFileSync(process.argv[2], ['-s', '--', ...expected], {
      encoding: 'utf8',
      input: parser + '\nread_client_args "$@" || exit $?\n' +
        'printf "%s\\n" "$server" "$port" "$name" "$mode" "$width" "$height" "$home_target" "$home_delay_ms"\n'
    });
  assert.deepEqual(output.trimEnd().split(/\r?\n/), expected);
}
test().catch(error => { console.error(error); process.exitCode = 1; });
