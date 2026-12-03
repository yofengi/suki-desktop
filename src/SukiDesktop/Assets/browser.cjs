(() => {
  function trackTurn(report) {
    let busy = false;
    let finished = false;
    let replyId = null;
    return event => {
      if (event.type === 'message.new' && !event.before && event.message?.role === 'ai') {
        replyId = event.message.id;
        finished = false;
      } else if (event.type === 'message.stream' && busy) {
        replyId = event.id;
      } else if (event.type === 'message.done' && busy && replyId != null && event.id === replyId) {
        finished = !event.reason || event.reason === 'unsupported';
      } else if (event.type === 'generation' && event.busy && !busy) {
        busy = true;
        finished = false;
        report('busy');
      } else if (busy && ((event.type === 'generation' && !event.busy) || event.type === 'conversation.switch' || event.type === 'dispose')) {
        busy = false;
        replyId = null;
        report(event.type === 'generation' && finished && !event.outcome ? 'done' : 'idle');
      }
    };
  }

  async function routeRequest(targetOrigin, returnTo, send = fetch) {
    const response = await send('/v1/auth/route-start', {
      method: 'POST', credentials: 'same-origin', cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-Hearthroom-Request': '1' },
      body: JSON.stringify({ targetOrigin, returnTo })
    });
    const body = await response.json();
    if (response.status === 401 && body.error === 'site_session_required') return targetOrigin + returnTo;
    if (!response.ok || !body.url) throw Error('handoff');
    const url = new URL(body.url);
    if (url.origin !== targetOrigin || url.pathname !== '/auth/route/prepare') throw Error('handoff');
    return url.href;
  }

  if (typeof window === 'undefined') {
    module.exports = { trackTurn, routeRequest };
    return;
  }

  const lines = __HEARTHROOM_LINES__;
  const send = message => window.chrome.webview.postMessage(message);
  if (window === window.top) {
    if (location.protocol !== 'https:' || !lines.includes(location.hostname)) return;
    window.chrome.webview.addEventListener('message', async ({ data }) => {
      if (location.pathname !== '/robots.txt' || data.type !== 'switch' || !lines.includes(data.host)) return;
      try {
        const target = 'https://' + data.host;
        const url = await routeRequest(target, data.path);
        if (new URL(url).pathname === '/auth/route/prepare') {
          localStorage.setItem('hearthroom.routes.pending', JSON.stringify({
            target: lines.indexOf(data.host) + 1, returnTo: data.path, at: Date.now()
          }));
        }
        location.replace(url);
      } catch {
        send('handoff-failed');
      }
    });
    return;
  }

  const cardHost = /^c[a-z0-9-]+\.(.+)$/.exec(location.hostname);
  if (!cardHost || !lines.includes(cardHost[1]) || location.pathname !== '/sandbox/' || parent !== top) return;
  const accept = trackTurn(send);
  addEventListener('message', event => {
    if (!event.isTrusted || event.source !== parent ||
        !['https://' + cardHost[1], 'https://play.' + cardHost[1]].includes(event.origin)) return;
    const data = event.data;
    if (!data || ![1, 2, 3].includes(data.ms)) return;
    if (data.type === 'hello') {
      const role = data.config?.role;
      if (role?.name) send('card:' + String(role.name).slice(0, 96));
    }
    if (data.type === 'input') {
      const dirty = Boolean(data.value);
      if (dirty !== lastDraft) { lastDraft = dirty; send(dirty ? 'draft' : 'clean'); }
    }
    accept(data);
  });
  let lastDraft = false;
})();
