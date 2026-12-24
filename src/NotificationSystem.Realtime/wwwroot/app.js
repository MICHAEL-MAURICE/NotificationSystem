// Demonstration client. The important parts are `accept` (deduplication) and `catchUp` (recovery after being offline).

const PAGE_SIZE = 20;

// Notifications are stored in commit order, which can differ slightly from creation order. Asking for a little more
// than strictly needed closes that gap, and deduplication makes the overlap harmless.
const CATCH_UP_OVERLAP_MS = 5 * 60 * 1000;

const TYPES = [ // name and default base score, highest first
  ['SecurityAlert', 100], ['ImportantAnnouncement', 80], ['MentionCreated', 60],
  ['CommentCreated', 50], ['SystemNotification', 30], ['LikeReceived', 20],
];
const PLACEHOLDERS = {
  SenderName: 'Michael', PostTitle: 'Distributed Systems', Location: 'Cairo', DeviceName: 'a new laptop',
  Subject: 'Scheduled maintenance', Message: 'The service will be read-only tonight at 22:00 UTC.',
};

const $ = id => document.getElementById(id);
const config = await (await fetch('demo-config.json')).json();

let session = null; // { userId, token, producerToken }
let hub = null;
let lastPush = null;
let nextCursor = null;
const items = new Map(); // notification id -> item. The id is the deduplication key.
const counters = { pushes: 0, duplicates: 0, recovered: 0 };

// ---- receiving -----------------------------------------------------------------------------------------------------

/** Adds a notification unless it is already known. Returns whether it was new. */
function accept(item) {
  if (items.has(item.id)) return false;
  items.set(item.id, item);
  return true;
}

function onPush(push) {
  lastPush = push;
  $('duplicate').disabled = false;
  counters.pushes++;
  const isNew = accept({
    id: push.notificationId, type: push.type, title: push.title, body: push.body, createdAtUtc: push.createdAtUtc, isRead: false,
  });
  if (isNew) {
    log(`Push: ${push.type}`);
  } else {
    counters.duplicates++;
    log(`Duplicate ignored: ${push.type}`);
  }
  render();
}

/** SignalR does not store messages, so whatever was sent while offline is read from the inbox. */
async function catchUp() {
  const newest = Math.max(0, ...[...items.values()].map(item => Date.parse(item.createdAtUtc)));
  if (newest === 0) {
    const page = await api(`/api/notifications?pageSize=${PAGE_SIZE}`);
    page.items.forEach(accept);
    nextCursor = page.nextCursor ?? null;
  } else {
    const since = new Date(newest - CATCH_UP_OVERLAP_MS).toISOString();
    let cursor = '';
    let recovered = 0;
    do {
      const page = await api(`/api/notifications?pageSize=100&sinceUtc=${since}&cursor=${cursor}`);
      recovered += page.items.filter(accept).length;
      cursor = page.nextCursor ?? '';
    } while (cursor);
    counters.recovered += recovered;
    log(`Caught up: ${recovered} missed`);
  }
  render();
}

// ---- connection ----------------------------------------------------------------------------------------------------

async function connect() {
  hub = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/notifications', { accessTokenFactory: () => session.token })
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: attempt => Math.min(30_000, 1000 * 2 ** attempt.previousRetryCount) * (0.5 + Math.random() / 2) })
    .build();
  hub.on('ReceiveNotification', onPush);
  hub.onreconnecting(() => setStatus('connecting', 'Reconnecting'));
  hub.onreconnected(async () => { setStatus('connected'); await catchUp(); });
  hub.onclose(() => setStatus('disconnected', 'Disconnected'));
  setStatus('connecting', 'Connecting');
  try {
    await hub.start(); // subscribe first, then read the inbox: nothing can fall between the two
    setStatus('connected');
    await catchUp();
  } catch (error) {
    setStatus('disconnected', 'Connection failed');
    log(error.message);
  }
}

function setStatus(state, text) {
  $('status').dataset.state = state;
  $('status').textContent = state === 'connected' ? `Connected as ${session.userId}` : text;
  $('disconnect').disabled = state === 'disconnected';
  $('reconnect').disabled = state !== 'disconnected' || !session;
}

// ---- API -----------------------------------------------------------------------------------------------------------

async function api(path, { method = 'GET', body, token = session?.token, headers = {} } = {}) {
  const response = await fetch(config.apiBaseUrl + path, {
    method,
    headers: { ...(token && { Authorization: `Bearer ${token}` }), ...(body && { 'Content-Type': 'application/json' }), ...headers },
    body: body && JSON.stringify(body),
  });
  if (!response.ok) {
    const problem = await response.json().catch(() => null);
    throw new Error(`${response.status}: ${Object.values(problem?.errors ?? {}).flat().join(' ') || problem?.detail || 'request failed'}`);
  }
  return response.status === 204 ? null : response.json();
}

const getToken = async (userId, roles) => (await api('/api/dev/token', { method: 'POST', body: { userId, roles }, token: null })).accessToken;

const send = (type, language) => api('/api/notifications', {
  method: 'POST',
  token: session.producerToken,
  headers: { 'Idempotency-Key': crypto.randomUUID?.() ?? `${Date.now()}-${Math.random()}` },
  body: { notificationType: type, recipientIds: [session.userId], channels: ['SignalR', 'FCM'], language, placeholders: PLACEHOLDERS },
});

// ---- view ----------------------------------------------------------------------------------------------------------

// A burst of pushes causes one redraw and one unread-count request, not one per push.
let renderTimer = null;
function render() {
  renderTimer ??= setTimeout(guard(async () => { renderTimer = null; await draw(); }), 100);
}

async function draw() {
  const unreadOnly = $('unread-only').checked;
  const visible = [...items.values()]
    .filter(item => !unreadOnly || !item.isRead)
    .sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc));
  $('inbox').replaceChildren(...visible.map(renderItem));
  $('empty').hidden = visible.length > 0;
  $('empty').textContent = session ? 'No notifications.' : 'Sign in to see notifications.';
  $('more').hidden = !nextCursor;
  for (const [name, value] of Object.entries(counters)) $(name).textContent = value;
  if (session) {
    const { count } = await api('/api/notifications/unread-count');
    $('unread').textContent = count;
    $('read-all').disabled = count === 0;
  }
}

// textContent, never innerHTML: the text contains values supplied by other users.
function element(tag, text, properties = {}) {
  return Object.assign(document.createElement(tag), { textContent: text, ...properties });
}

function renderItem(item) {
  const row = element('li', '', { className: item.isRead ? 'read' : 'unread' });
  row.append(
    element('strong', item.title, { dir: 'auto' }),
    element('p', item.body, { dir: 'auto' }),
    element('small', `${item.type}, ${new Date(item.createdAtUtc).toLocaleTimeString()}`));
  if (!item.isRead) {
    const button = element('button', 'Mark as read', { type: 'button' });
    button.onclick = guard(async () => {
      await api(`/api/notifications/${item.id}/read`, { method: 'PATCH' });
      item.isRead = true;
      render();
    });
    row.append(button);
  }
  return row;
}

function log(text) {
  const row = element('li', text);
  row.prepend(element('time', new Date().toLocaleTimeString()));
  $('log').prepend(row);
  while ($('log').children.length > 200) $('log').lastChild.remove();
}

const guard = action => async event => {
  event?.preventDefault();
  try {
    await action(event);
  } catch (error) {
    log(`Error: ${error.message}`);
  }
};

// ---- events --------------------------------------------------------------------------------------------------------

$('type').append(...TYPES.map(([name, score]) => element('option', `${name} (${score})`, { value: name })));

$('sign-in').onsubmit = guard(async () => {
  await hub?.stop();
  const userId = $('user').value.trim();
  setStatus('connecting', 'Signing in');
  try {
    session = {
      userId,
      token: await getToken(userId, []),
      producerToken: await getToken('demo-producer', ['producer']), // a real browser would never hold this
    };
    // Gives the FCM channel somewhere to send to. The development provider accepts any token that starts with "fake-".
    await api('/api/devices', { method: 'POST', body: { deviceToken: `fake-demo-${userId}`, platform: 'Web' } });
  } catch (error) {
    session = null;
    setStatus('disconnected', 'Sign-in failed');
    throw error;
  }
  items.clear();
  nextCursor = null;
  await connect();
});

$('disconnect').onclick = guard(() => hub.stop());
$('reconnect').onclick = guard(connect);
$('duplicate').onclick = () => onPush(lastPush);
$('unread-only').onchange = guard(render);

$('send').onsubmit = guard(async () => {
  requireSession();
  const count = Math.min(500, Math.max(1, Number($('count').value)));
  await Promise.all(Array.from({ length: count }, () => send($('type').value, $('language').value)));
  log(`Sent ${count} × ${$('type').value}`);
  render();
});

$('send-mixed').onclick = guard(async () => {
  requireSession();
  for (const [name] of [...TYPES].reverse()) await send(name, $('language').value);
  log('Sent one of each type, LikeReceived first');
});

$('read-all').onclick = guard(async () => {
  const newest = [...items.values()].map(item => item.createdAtUtc).sort().at(-1);
  await api(`/api/notifications/read-all?upToUtc=${encodeURIComponent(newest)}`, { method: 'PATCH' });
  for (const item of items.values()) item.isRead = true;
  render();
});

$('more').onclick = guard(async () => {
  const page = await api(`/api/notifications?pageSize=${PAGE_SIZE}&cursor=${nextCursor}`);
  page.items.forEach(accept);
  nextCursor = page.nextCursor ?? null;
  render();
});

function requireSession() {
  if (!session) throw new Error('Sign in first.');
}
