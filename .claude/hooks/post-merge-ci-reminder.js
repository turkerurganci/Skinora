// PostToolUse hook: after `gh pr merge`, lists the main-branch runs that are still going so that
// Claude follows them to the end (validate.md Adım 18, INSTRUCTIONS.md §3.2).
// Node instead of PowerShell so that it works on Windows and Linux alike.
// Any error ends silently with exit 0: a reminder must never block a tool call.
const { execFileSync } = require('child_process');

const REGISTER_DELAY_MS = 6000; // GitHub needs a moment to create the runs of the merge commit

let raw = '';
process.stdin.setEncoding('utf8');
process.stdin.on('data', chunk => { raw += chunk; });
process.stdin.on('end', () => {
  let command;
  try { command = JSON.parse(raw.replace(/^\uFEFF/, '')).tool_input.command; } catch { return; }
  if (typeof command !== 'string' || !/(^|[\s&;|])gh\s+pr\s+merge\b/.test(command)) return;
  setTimeout(report, REGISTER_DELAY_MS);
});

function report() {
  let runs;
  try {
    const output = execFileSync('gh', ['run', 'list', '--branch', 'main', '--limit', '6',
      '--json', 'databaseId,status,workflowName'], { encoding: 'utf8', timeout: 15000, stdio: ['ignore', 'pipe', 'ignore'] });
    runs = JSON.parse(output).filter(run => run.status !== 'completed');
  } catch { return; }
  if (!runs.length) return;
  const list = runs.map(run => `${run.workflowName} (id=${run.databaseId})`).join(', ');
  process.stdout.write(JSON.stringify({
    hookSpecificOutput: {
      hookEventName: 'PostToolUse',
      additionalContext: `POST-MERGE CI WATCH ZORUNLU (validate.md Adım 18 / INSTRUCTIONS.md §3.2). main'de süren run(lar): ${list}. `
        + 'Her birini concluded olana kadar izle, sonucu raporla. Atlanması yasak — task PR / chore PR / docs PR ayrımı yok.',
    },
  }));
}
