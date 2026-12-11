// Summarize a tour shot log: console errors, failed requests, horizontal overflow.
import fs from 'node:fs';
const d = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
for (const s of d) {
  if (s.consoleErrors.length || s.failedRequests.length || s.overflowX) {
    console.log(
      s.file,
      s.url.replace(/^https?:\/\/[^/]+/, ''),
      s.overflowX ? 'OVERFLOW-X' : '',
      JSON.stringify(s.failedRequests.slice(0, 4)),
      JSON.stringify(s.consoleErrors.slice(0, 2).map((e) => e.slice(0, 140))),
    );
  }
}
