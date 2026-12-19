// Measured facts for docs/design/screen-rules.md, collected inside the page. Each fact names its rule and the
// element it sits on. Serialized into the page by page.evaluate, so it must not use anything from outside itself.
export function collect({ phone }) {
  const all = s => [...document.querySelectorAll(s)];
  // checkVisibility is false inside a closed <details>: it still has a box there, but no text and no place in the image.
  const shown = e => {
    const r = e.getBoundingClientRect();
    const st = getComputedStyle(e);
    return r.width > 0 && r.height > 0 && st.visibility !== 'hidden' && st.display !== 'none' && !e.closest('[aria-hidden=true],[inert]')
      // Inside a closed <details> a box still measures, but nothing is drawn and innerText is empty.
      && (e.checkVisibility?.() ?? true);
  };
  // visually-hidden content is 1px and clipped: there, but not seen.
  const seen = e => shown(e) && e.getBoundingClientRect().width > 1 && e.getBoundingClientRect().height > 1;
  const text = e => (e.innerText ?? e.textContent ?? '').replace(/\s+/g, ' ').trim().slice(0, 60);
  const sel = e => {
    const tag = e.tagName.toLowerCase();
    if (e.id) return `${tag}#${e.id}`;
    const name = e.getAttribute('name');
    if (name) return `${tag}[name="${name}"]`;
    const cls = [...e.classList].slice(0, 3).map(c => `.${c}`).join('');
    const href = e.getAttribute('href');
    return tag + cls + (href && !cls ? `[href="${href.slice(0, 40)}"]` : '');
  };
  const facts = [];
  const add = (rule, what, e, t) => facts.push({ rule, what, el: sel(e), text: t ?? text(e), y: Math.round(e.getBoundingClientRect().top + scrollY) });
  const adminShell = document.body.classList.contains('admin-shell');
  const main = document.querySelector('main') ?? document.body;

  // R11: one h1, a title that names the page, no skipped heading levels.
  const h1 = all('h1').filter(shown);
  if (h1.length !== 1) facts.push({ rule: 'R11', what: `${h1.length} h1 on the page`, el: 'h1', text: h1.map(text).join(' | ') });
  const brand = document.title.split(' - ').at(-1);
  if (!document.title.trim() || document.title.trim() === brand || /^\s*-/.test(document.title))
    facts.push({ rule: 'R11', what: 'title does not name the page', el: 'title', text: document.title });
  const headings = all('main h1, main h2, main h3, main h4, main h5, main h6').filter(shown);
  headings.forEach((h, i) => {
    const level = Number(h.tagName[1]);
    const prev = i ? Number(headings[i - 1].tagName[1]) : 1;
    if (level > prev + 1) add('R11', `heading skips h${prev} to h${level}`, h);
  });

  // R16: on a phone nothing scrolls sideways and nothing is cut off at the right edge.
  const overflow = Math.max(0, document.documentElement.scrollWidth - document.documentElement.clientWidth);
  if (phone && !adminShell) {
    if (overflow) facts.push({ rule: 'R16', what: `page scrolls ${overflow}px sideways at 390px`, el: 'html', text: '' });
    // What shows of an element is its box cut by every clipping box around it; a wrapper that scrolls is fine.
    // body and html do not count: content they clip is exactly what is lost off the screen.
    const clip = e => {
      let { left, right } = e.getBoundingClientRect();
      for (let a = e.parentElement; a && a !== document.body; a = a.parentElement) {
        const o = getComputedStyle(a).overflowX;
        if (o === 'auto' || o === 'scroll') return null;
        if (o === 'hidden' || o === 'clip') {
          const r = a.getBoundingClientRect();
          left = Math.max(left, r.left);
          right = Math.min(right, r.right);
        }
      }
      return { left, right };
    };
    const cut = all('body *').filter(e => {
      // The Development banner's marquee is clipped on purpose and never reaches production.
      if (!seen(e) || getComputedStyle(e).position === 'fixed' || e.closest('.env-banner')) return false;
      const r = e.getBoundingClientRect();
      if (r.right <= innerWidth + 1 && r.left >= -1) return false;
      const v = clip(e);
      return v && (v.right > innerWidth + 1 || v.left < -1);
    });
    // Report the outermost element only; its children are cut with it.
    for (const e of cut.filter(e => !cut.includes(e.parentElement)).slice(0, 10))
      add('R16', `cut off at the screen edge (${Math.round(e.getBoundingClientRect().left)} to ${Math.round(e.getBoundingClientRect().right)}px)`, e);
  }

  // R33: every field has a visible label tied to it; a placeholder or aria-label alone is not one.
  const fields = all('input:not([type=hidden]):not([type=submit]):not([type=button]):not([type=reset]):not([type=image]),select,textarea').filter(shown);
  for (const f of fields) {
    const labels = [...(f.labels ?? [])].filter(l => seen(l) && text(l));
    const by = (f.getAttribute('aria-labelledby') ?? '').split(/\s+/).map(id => id && document.getElementById(id)).filter(l => l && seen(l) && text(l));
    if (labels.length || by.length) continue;
    const ph = f.getAttribute('placeholder');
    const aria = f.getAttribute('aria-label')?.trim();
    // An aria-label that repeats words on screen is a tie: a toggle named "Email — Marketing" in the Marketing row,
    // or a rich editor's own input named after the visible label of the field it replaces.
    const near = (f.closest('tr, li, .list-group-item, [role=row]')?.innerText ?? '').toLowerCase();
    const onScreen = all('label, legend').filter(seen).map(l => l.innerText.trim().toLowerCase());
    if (aria && (onScreen.includes(aria.toLowerCase()) || aria.split(/\s+[—–-]\s+/).some(p => p.length > 2 && near.includes(p.toLowerCase())))) continue;
    // A label beside the field that names no control is a different fix (add for) from no label at all.
    const loose = [f.parentElement, f.parentElement?.parentElement].flatMap(p => [...(p?.querySelectorAll('label') ?? [])]).find(l => !l.control && seen(l) && text(l));
    add('R33', loose ? `label "${text(loose)}" is on screen but not tied to it (no for)` : 'no visible label tied to it', f, ph ? `placeholder "${ph}"` : aria ? `aria-label "${aria}"` : '');
  }

  // R34: a radio or checkbox group sits in a fieldset with a legend.
  for (const type of ['radio', 'checkbox']) {
    const groups = new Map();
    for (const i of all(`input[type=${type}]`)) if (i.name && shown(i)) groups.set(i.name, [...(groups.get(i.name) ?? []), i]);
    for (const [name, inputs] of groups)
      if (inputs.length > 1 && !inputs.every(i => i.closest('fieldset')?.querySelector(':scope > legend')))
        facts.push({ rule: 'R34', what: `${inputs.length} ${type} inputs named "${name}" not in a fieldset with a legend`, el: sel(inputs[0]), text: text(inputs[0].closest('label, .form-check') ?? inputs[0]) });
  }

  // R45: an alert carries role="alert" (error) or role="status" (the rest).
  for (const a of all('.alert').filter(shown))
    if (!a.closest('[role=alert],[role=status],[role=log]')) add('R45', 'alert with no role', a);

  // R57: a table that sorts by one column only; its other order may be one nobody wants. site.js puts a button in
  // each sortable header.
  const loneSort = t => t?.querySelectorAll('.sortable-table-button').length === 1;
  for (const t of all('table').filter(t => shown(t) && loneSort(t))) add('R57', 'the table sorts by this column only', t.querySelector('.sortable-table-button'));

  // R62: a page the nav links to is marked current there. Pages outside the nav have nothing to mark.
  const here = location.pathname.replace(/\/$/, '').toLowerCase() || '/';
  // The brand logo and dropdown toggles (href="#") are not places; a parent item may carry the mark for a child page.
  const crumbs = '[aria-label*=breadcrumb i], .breadcrumb, .pagination';
  const navLinks = all('nav a[href], [role=navigation] a[href]')
    .filter(a => !a.closest(crumbs) && !a.matches('.navbar-brand') && !a.getAttribute('href').startsWith('#'));
  const toHere = navLinks.filter(a => (new URL(a.href, location.href).pathname.replace(/\/$/, '').toLowerCase() || '/') === here);
  const marked = all('nav [aria-current], [role=navigation] [aria-current]').filter(e => !e.closest(crumbs));
  const active = navLinks.find(a => a.closest('.active'));
  if (!marked.length && active) add('R62', 'current place marked by colour only (class "active", no aria-current)', active);
  else if (!marked.length && toHere.length) add('R62', 'nav links to this page but does not mark it aria-current', toHere[0]);

  // R80: on a phone, standalone controls on a member page are at least 40px tall. Links inside a sentence are exempt.
  if (phone && !adminShell) {
    const inSentence = e => {
      if (!['inline', 'inline-block'].includes(getComputedStyle(e).display) || e.matches('.btn, button, [role=button]')) return false;
      const block = e.parentElement?.closest('p, li, td, th, dd, div, span, label, small, h1, h2, h3, h4, h5, h6') ?? e.parentElement;
      return text(block).length > text(e).length + 3;
    };
    // A stretched link makes its card the target; a checkbox's target includes its label.
    const target = e => e.classList.contains('stretched-link') ? e.parentElement.closest('.card, .position-relative, li, tr') ?? e
      : e.matches('input[type=checkbox], input[type=radio]') ? e.closest('label, .form-check') ?? e : e;
    const controls = [...main.querySelectorAll('button, a[href], [role=button], input:not([type=hidden]), select, summary')]
      .filter(e => shown(e) && !inSentence(e) && !e.matches('.visually-hidden-focusable, .btn-check'))
      // R57 reports a lone sort button: the question is whether it stays, not how tall it is.
      .filter(e => !(e.matches('.sortable-table-button') && loneSort(e.closest('table'))));
    for (const e of controls) {
      const t = target(e);
      const h = t.getBoundingClientRect().height;
      if (h < 39.5) add('R80', `control ${Math.round(h)}px tall`, e, text(t) || e.getAttribute('aria-label') || '');
    }
  }

  // R82: an image has alt; a control that is only an icon has an accessible name.
  for (const img of all('img:not([alt])').filter(shown)) add('R82', 'image with no alt', img, img.getAttribute('src')?.slice(-60));
  for (const b of all('button, a[href], [role=button]').filter(shown)) {
    const named = text(b) || b.getAttribute('aria-label')?.trim() || b.getAttribute('title')?.trim()
      || (b.getAttribute('aria-labelledby') ?? '').split(/\s+/).some(id => id && document.getElementById(id)?.textContent.trim())
      || [...b.querySelectorAll('img[alt]')].some(i => i.alt.trim());
    if (!named) add('R82', 'icon-only control with no accessible name', b, b.innerHTML.replace(/\s+/g, ' ').slice(0, 80));
  }

  return { title: document.title, adminShell, overflow, facts };
}
