// T172i UI tour — single origin like nginx: /api, /hubs, /health -> backend; rest -> frontend.
// Usage: node origin-proxy.mjs <listenPort> <frontendPort> <backendPort>
import http from 'node:http';
import net from 'node:net';

const [listen, fe, be] = process.argv.slice(2).map((v) => parseInt(v, 10));

function target(url) {
  if (url.startsWith('/api/v1') || url.startsWith('/hubs/')) return be;
  if (url === '/health') return be;
  return fe;
}

const server = http.createServer((req, res) => {
  const port = target(req.url);
  const path = req.url === '/health' ? '/api/health' : req.url;
  const headers = { ...req.headers, 'x-forwarded-proto': 'http', 'x-forwarded-for': '127.0.0.1' };
  const up = http.request({ host: '127.0.0.1', port, path, method: req.method, headers }, (r) => {
    res.writeHead(r.statusCode, r.headers);
    r.pipe(res);
  });
  up.on('error', () => {
    if (!res.headersSent) res.writeHead(502);
    res.end('bad gateway');
  });
  req.pipe(up);
});

server.on('upgrade', (req, socket, head) => {
  const port = target(req.url);
  const up = net.connect(port, '127.0.0.1', () => {
    let raw = `${req.method} ${req.url} HTTP/1.1\r\n`;
    for (let i = 0; i < req.rawHeaders.length; i += 2)
      raw += `${req.rawHeaders[i]}: ${req.rawHeaders[i + 1]}\r\n`;
    up.write(raw + '\r\n');
    if (head && head.length) up.write(head);
    up.pipe(socket);
    socket.pipe(up);
  });
  up.on('error', () => socket.destroy());
  socket.on('error', () => up.destroy());
});

server.listen(listen, '127.0.0.1', () =>
  console.log(`origin-proxy :${listen} -> fe:${fe} be:${be}`),
);
