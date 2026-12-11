// T172i UI tour — TCP -> LocalDB named pipe bridge for tedious (fake sidecar + harness).
// Usage: node tds-bridge.mjs <listenPort> <pipePath>
import net from 'node:net';

const port = parseInt(process.argv[2] || '14399', 10);
const pipe = process.argv[3];
if (!pipe) {
  console.error('pipe path required, e.g. \\\\.\\pipe\\LOCALDB#XXXX\\tsql\\query');
  process.exit(1);
}

net
  .createServer((client) => {
    const upstream = net.connect(pipe);
    client.pipe(upstream);
    upstream.pipe(client);
    const close = () => {
      client.destroy();
      upstream.destroy();
    };
    client.on('error', close);
    upstream.on('error', close);
    client.on('close', close);
    upstream.on('close', close);
  })
  .listen(port, '127.0.0.1', () => console.log(`tds-bridge 127.0.0.1:${port} -> ${pipe}`));
