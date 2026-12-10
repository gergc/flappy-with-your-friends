// The server stamps the entire module graph. Each tab keeps its own identity,
// even if another tab reloads into a newer release.
export const clientBuild = new URL(import.meta.url).searchParams.get('build');
export let releaseVersion;
let blocked = false;
let checking;

export function requireUpdate() {
  if (!blocked) {
    blocked = true;
    location.replace('/update-required.html');
  }
}

export function checkBuild() {
  if (blocked) return Promise.resolve(false);
  return checking ??= fetch('/api/version', { cache: 'no-store' }).then(async response => {
    if (!response.ok) return false;
    const server = await response.json();
    if (!clientBuild || server.build !== clientBuild) {
      requireUpdate();
      return false;
    }
    releaseVersion = server.version;
    return true;
  }).catch(() => false).finally(() => { checking = null; });
}

export async function apiFetch(path, options = {}) {
  if (blocked || !clientBuild) {
    requireUpdate();
    throw new Error('Client update required');
  }
  const headers = new Headers(options.headers);
  headers.set('X-Flappy-Build', clientBuild);
  const response = await fetch(path, { ...options, headers, cache: 'no-store' });
  if (response.status === 409 && response.headers.get('X-Flappy-Update') === 'required') {
    requireUpdate();
    throw new Error('Client update required');
  }
  return response;
}

function buildUrl(path) {
  if (blocked || !clientBuild) throw new Error('Client update required');
  const url = new URL(path, location.href);
  url.searchParams.set('build', clientBuild);
  return url;
}

export function openStream(path) {
  const stream = new EventSource(buildUrl(path));
  stream.addEventListener('error', checkBuild);
  return stream;
}

export function openSocket(path) {
  const socket = new WebSocket(buildUrl(path));
  socket.addEventListener('close', checkBuild);
  return socket;
}
