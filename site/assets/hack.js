// Shared behaviour for the hackathon pages: step-through diagrams, before/after toggles and the verdict banner.
document.documentElement.classList.add('js');
document.addEventListener('DOMContentLoaded', () => {
  const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const button = (label, onClick) => { const b = document.createElement('button'); b.type = 'button'; b.textContent = label; b.addEventListener('click', onClick); return b; };

  document.querySelectorAll('[data-stepper]').forEach(fig => {
    const notes = [...fig.querySelectorAll('.steps > li')];
    const parts = [...fig.querySelectorAll('[data-step]')];
    const total = notes.length;
    if (!total) return;
    let now = 1, timer = null;
    const count = document.createElement('span');
    const show = n => {
      now = (n - 1 + total) % total + 1;
      notes.forEach((li, i) => li.classList.toggle('lit', i + 1 === now));
      parts.forEach(p => p.classList.toggle('lit', p.dataset.step.split(/\s+/).includes(String(now))));
      count.textContent = `Step ${now} of ${total}`;
    };
    const stop = () => { clearInterval(timer); timer = null; play.textContent = 'Play'; };
    const start = () => { timer = setInterval(() => show(now + 1), Number(fig.dataset.interval) || 3500); play.textContent = 'Pause'; };
    const play = button('Play', () => timer ? stop() : start());
    const bar = document.createElement('div');
    bar.className = 'controls';
    bar.append(button('Back', () => { stop(); show(now - 1); }), play, button('Next', () => { stop(); show(now + 1); }), count);
    fig.append(bar);
    show(1);
    if (!calm) new IntersectionObserver((seen, io) => { if (seen.some(s => s.isIntersecting)) { io.disconnect(); if (!timer) start(); } }, { threshold: 0.4 }).observe(fig);
  });

  document.querySelectorAll('[data-toggle]').forEach(fig => {
    const buttons = [...fig.querySelectorAll('[data-show]')];
    const pick = name => {
      buttons.forEach(b => b.setAttribute('aria-pressed', String(b.dataset.show === name)));
      fig.querySelectorAll('[data-panel]').forEach(p => { p.hidden = p.dataset.panel !== name; });
    };
    buttons.forEach(b => b.addEventListener('click', () => pick(b.dataset.show)));
    if (buttons.length) pick(buttons[0].dataset.show);
  });

  const v = (window.VERDICTS || {})[document.body.dataset.entry];
  const slot = document.querySelector('.verdict');
  if (slot && v) {
    const wrap = document.createElement('div'); wrap.className = 'wrap';
    const strong = document.createElement('strong'); strong.textContent = v.headline;
    const text = document.createElement('span'); text.textContent = v.detail;
    wrap.append(strong, text); slot.replaceChildren(wrap);
  } else if (slot) { slot.remove(); }
});
