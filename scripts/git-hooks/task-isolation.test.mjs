// Görev dalı denetimi (commit-msg + pre-push 3. katman), gerçek git deposunda:
// ortak kollarda (pazar yeri, P2P canlı) birleşmiş görevler yabancı sayılmaz, birleşmemişler sayılır.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { chmodSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const hooks = dirname(fileURLToPath(import.meta.url));
const INTEGRATION_REF = 'refs/remotes/origin/feature/pazar-yeri';
const P2P_REF = 'refs/remotes/origin/feature/p2p-canli';

function repo(t) {
  const dir = mkdtempSync(join(tmpdir(), 'task-isolation-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  // Layer 2 gh'ye sorar; burada yoktur ve o katman atlanır.
  const gh = join(dir, 'gh');
  writeFileSync(gh, '#!/bin/sh\nexit 1\n');
  chmodSync(gh, 0o755);
  const env = { ...process.env, PATH: `${dir}:${process.env.PATH}`, GIT_CONFIG_GLOBAL: '/dev/null', GIT_CONFIG_SYSTEM: '/dev/null' };
  for (const name of ['SKINORA_ALLOW_BUNDLED', 'SKINORA_ALLOW_DIRECT_PUSH', 'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE']) delete env[name];
  const run = (cmd, args, input) => spawnSync(cmd, args, { cwd: dir, env, input, encoding: 'utf8' });
  const git = (...args) => {
    const r = run('git', args);
    assert.equal(r.status, 0, `git ${args.join(' ')}: ${r.stderr}`);
    return r.stdout.trim();
  };
  const commit = (subject) => git('commit', '-q', '--allow-empty', '--no-verify', '-m', subject);
  git('init', '-q', '-b', 'main');
  git('config', 'user.name', 'test');
  git('config', 'user.email', 'test@example.invalid');
  commit('chore: start');

  return {
    git,
    commit,
    /** Exit status of commit-msg for a new commit with this subject on the current branch. */
    commitMsg(subject) {
      const file = join(dir, 'message');
      writeFileSync(file, `${subject}\n`);
      return run('bash', [join(hooks, 'commit-msg'), file]).status;
    },
    /** Exit status of pre-push for the current branch. */
    prePush() {
      const branch = git('symbolic-ref', '--short', 'HEAD');
      const sha = git('rev-parse', 'HEAD');
      const line = `refs/heads/${branch} ${sha} refs/heads/${branch} ${'0'.repeat(40)}\n`;
      return run('bash', [join(hooks, 'pre-push'), 'origin', 'https://example.invalid/x.git'], line).status;
    },
  };
}

test('pazar yeri kolunda birleşmiş görev yabancı sayılmaz', (t) => {
  const r = repo(t);
  r.git('checkout', '-q', '-b', 'integration');
  r.commit('T183: merged into the marketplace branch (#454)');
  r.git('update-ref', INTEGRATION_REF, 'HEAD');
  r.git('checkout', '-q', '-b', 'task/T198-x');

  assert.equal(r.commitMsg('T198: work'), 0);
  r.commit('T198: work');
  assert.equal(r.prePush(), 0);
});

test('P2P canlı kolunda birleşmiş görev yabancı sayılmaz', (t) => {
  const r = repo(t);
  r.git('update-ref', INTEGRATION_REF, 'HEAD');
  r.git('checkout', '-q', '-b', 'integration');
  r.commit('T176: merged into the P2P branch');
  r.git('update-ref', P2P_REF, 'HEAD');
  r.git('checkout', '-q', '-b', 'task/T224-x');

  assert.equal(r.commitMsg('T224: work'), 0);
  r.commit('T224: work');
  assert.equal(r.prePush(), 0);
});

test('birleşmemiş görev, kol varken de yabancıdır', (t) => {
  const r = repo(t);
  r.git('update-ref', INTEGRATION_REF, 'HEAD');
  r.git('checkout', '-q', '-b', 'task/T198-x');
  assert.equal(r.commitMsg('T186: someone else'), 1);

  r.commit('T186: someone else');
  assert.equal(r.commitMsg('T198: work'), 1);
  assert.equal(r.prePush(), 1);
});

test('kolun yalnız yereldeki, gönderilmemiş hâli sayılmaz', (t) => {
  const r = repo(t);
  r.git('update-ref', INTEGRATION_REF, 'HEAD');
  r.git('checkout', '-q', '-b', 'feature/pazar-yeri');
  r.commit('T186: not merged yet');
  r.git('checkout', '-q', '-b', 'task/T198-x');

  assert.equal(r.commitMsg('T198: work'), 1);
  assert.equal(r.prePush(), 1);
});

test('kol yokken ölçü yalnız main’dir', (t) => {
  const r = repo(t);
  r.commit('T100: merged into main');
  r.git('checkout', '-q', '-b', 'task/T198-x');
  assert.equal(r.commitMsg('T198: work'), 0);

  r.commit('T186: someone else');
  assert.equal(r.commitMsg('T198: work'), 1);
  assert.equal(r.prePush(), 1);
});
