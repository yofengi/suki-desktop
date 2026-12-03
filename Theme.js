(() => {
  if (window !== top || location.protocol !== 'https:' ||
      !__HEARTHROOM_LINES__.includes(location.hostname.replace(/^(play|www)\./, ''))) return;

  const tokens = ['--hr-page-bg', '--surface', '--text', '--text-2', '--border', '--accent', '--ambient-1', '--ambient-2', '--ambient-3'];
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = 1;
  const ctx = canvas.getContext('2d', { willReadFrequently: true });
  let last = '';
  function argb(value) {
    ctx.fillStyle = value;
    const color = ctx.fillStyle;
    if (/^#[a-f0-9]{6}$/i.test(color)) return 'ff' + color.slice(1);
    const rgba = /^rgba\((\d+),\s*(\d+),\s*(\d+),\s*([\d.]+)\)$/.exec(color);
    if (rgba) return [Math.round(255 * rgba[4]), ...rgba.slice(1, 4).map(Number)].map(hex).join('');
    ctx.clearRect(0, 0, 1, 1);
    ctx.fillRect(0, 0, 1, 1);
    const [r, g, b, a] = ctx.getImageData(0, 0, 1, 1).data;
    return [a, r, g, b].map(hex).join('');
  }
  function hex(channel) { return channel.toString(16).padStart(2, '0'); }
  function publish() {
    const html = document.documentElement;
    const mode = html.dataset.mode;
    if (mode !== 'light' && mode !== 'dark') return;
    const css = getComputedStyle(html);
    const colors = tokens.map(key => css.getPropertyValue(key).trim());
    if (colors.some(value => !CSS.supports('color', value))) return;
    const message = ['theme', mode, ...colors.map(argb)].join(':');
    if (message !== last) { last = message; window.chrome.webview.postMessage(message); }
  }
  function observe() {
    new MutationObserver(publish).observe(document.documentElement, {
      attributes: true, attributeFilter: ['data-mode', 'data-theme']
    });
    publish();
  }
  if (document.readyState === 'loading') addEventListener('DOMContentLoaded', observe, {once:true});
  else observe();
  addEventListener('load', publish, {once:true});
  addEventListener('pageshow', publish);
})();
