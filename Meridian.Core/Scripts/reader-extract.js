(() => {
  const SKIP = new Set(['SCRIPT','STYLE','NOSCRIPT','NAV','HEADER','FOOTER','ASIDE','FORM','IFRAME','SVG','BUTTON','TEMPLATE']);
  const MAX_CHARS = 60000;
  const doc = document;
  const meta = (sel) => { const m = doc.querySelector(sel); return m ? (m.getAttribute('content') || '').trim() : ''; };
  const skipped = (el) => { for (let n = el; n && n !== doc.body; n = n.parentElement) { if (SKIP.has(n.tagName)) return true; } return false; };
  const txt = (el) => (el.textContent || '').replace(/\s+/g, ' ').trim();

  const scores = new Map();
  for (const p of doc.querySelectorAll('p, pre, blockquote')) {
    if (skipped(p)) continue;
    const t = txt(p);
    if (t.length < 60) continue;
    const bonus = 1 + Math.min(3, Math.floor(t.length / 200)) + (t.split(',').length > 3 ? 1 : 0);
    const parent = p.parentElement, grand = parent && parent.parentElement;
    if (parent) scores.set(parent, (scores.get(parent) || 0) + bonus);
    if (grand) scores.set(grand, (scores.get(grand) || 0) + bonus / 2);
  }
  let best = null, bestScore = 0;
  for (const [el, s] of scores) {
    const total = txt(el).length || 1;
    let linkLen = 0; for (const a of el.querySelectorAll('a')) linkLen += txt(a).length;
    const adj = s * (1 - Math.min(0.9, linkLen / total));
    if (adj > bestScore) { bestScore = adj; best = el; }
  }
  const root = best || doc.querySelector('article, main, [role=main]') || doc.body;
  const parts = [];
  for (const el of root.querySelectorAll('h1, h2, h3, h4, p, li, pre, blockquote')) {
    if (skipped(el)) continue;
    const t = txt(el);
    if (t.length > 1) parts.push(t);
  }
  let text = parts.join('\n\n');
  if (text.length > MAX_CHARS) text = text.slice(0, MAX_CHARS);
  const title = meta('meta[property="og:title"]') || (doc.title || '').trim() || (doc.querySelector('h1') ? txt(doc.querySelector('h1')) : '');
  const words = text ? text.split(/\s+/).length : 0;
  return JSON.stringify({
    title, byline: meta('meta[name="author"]') || meta('meta[property="article:author"]'),
    siteName: meta('meta[property="og:site_name"]'), lang: doc.documentElement.lang || '',
    url: location.href, text, wordCount: words, excerpt: text.slice(0, 240)
  });
})()
