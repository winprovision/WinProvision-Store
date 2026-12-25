// ============================================================================
// WinProvision Store 2.0 — Orquestração Principal da Página
// ============================================================================

import { initLanguage, applyLanguage, getLang } from './i18n.js';
import { initGitHub } from './github.js';
import { initSimulator } from './simulator.js';
import { initCliPlayground } from './cli-playground.js';

// ---------- Tema Claro/Escuro ----------
function applyTheme(theme) {
  const next = theme === 'light' ? 'light' : 'dark';
  document.documentElement.dataset.theme = next;
  const meta = document.querySelector('meta[name="theme-color"]');
  if (meta) meta.setAttribute('content', next === 'dark' ? '#070B14' : '#F4F7FB');
  const btn = document.getElementById('theme-toggle');
  if (btn) {
    const en = getLang() === 'en';
    btn.setAttribute(
      'aria-label',
      next === 'dark'
        ? (en ? 'Switch to light theme' : 'Ativar tema claro')
        : (en ? 'Switch to dark theme' : 'Ativar tema escuro')
    );
  }
}

function initTheme() {
  let saved = 'dark';
  try {
    const s = localStorage.getItem('winprovision-theme');
    if (s === 'light' || s === 'dark') saved = s;
  } catch { /* noop */ }
  applyTheme(saved);

  document.getElementById('theme-toggle')?.addEventListener('click', () => {
    const next = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
    applyTheme(next);
    try { localStorage.setItem('winprovision-theme', next); } catch { /* noop */ }
  });
}

// ---------- Header sticky + menu mobile ----------
function initHeader() {
  const header = document.getElementById('site-header');
  const onScroll = () => header?.classList.toggle('scrolled', window.scrollY > 12);
  window.addEventListener('scroll', onScroll, { passive: true });
  onScroll();

  const menuBtn = document.getElementById('mobile-menu-btn');
  const drawer = document.getElementById('mobile-drawer');
  if (menuBtn && drawer) {
    const close = () => {
      drawer.classList.remove('open');
      menuBtn.setAttribute('aria-expanded', 'false');
    };
    menuBtn.addEventListener('click', () => {
      const open = drawer.classList.toggle('open');
      menuBtn.setAttribute('aria-expanded', String(open));
    });
    drawer.querySelectorAll('a').forEach((a) => a.addEventListener('click', close));
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape') close(); });
  }

  document.getElementById('lang-toggle')?.addEventListener('click', () => {
    applyLanguage(getLang() === 'pt-BR' ? 'en' : 'pt-BR');
    applyTheme(document.documentElement.dataset.theme || 'dark');
  });
}

// ---------- Comparador Claro/Escuro no Hero ----------
function initCompareSlider() {
  const viewport = document.getElementById('compare-viewport');
  const handle = document.getElementById('compare-handle');
  if (!viewport || !handle) return;

  let pos = 52;
  let dragging = false;

  const setPos = (next) => {
    pos = Math.max(4, Math.min(96, next));
    viewport.style.setProperty('--compare-pos', `${pos}%`);
    handle.setAttribute('aria-valuenow', String(Math.round(pos)));
  };

  const updateFromClientX = (clientX) => {
    const rect = viewport.getBoundingClientRect();
    if (rect.width <= 0) return;
    setPos(((clientX - rect.left) / rect.width) * 100);
  };

  viewport.addEventListener('pointerdown', (e) => {
    dragging = true;
    viewport.setPointerCapture?.(e.pointerId);
    updateFromClientX(e.clientX);
  });
  viewport.addEventListener('pointermove', (e) => {
    if (!dragging) return;
    updateFromClientX(e.clientX);
  });
  const stop = () => { dragging = false; };
  viewport.addEventListener('pointerup', stop);
  viewport.addEventListener('pointercancel', stop);

  handle.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowLeft') { e.preventDefault(); setPos(pos - 5); }
    else if (e.key === 'ArrowRight') { e.preventDefault(); setPos(pos + 5); }
    else if (e.key === 'Home') { e.preventDefault(); setPos(4); }
    else if (e.key === 'End') { e.preventDefault(); setPos(96); }
  });

  setPos(pos);
}

// ---------- Galeria de Capturas Reais + Lightbox ----------
const SCREENS = [
  {
    id: 'discover',
    src: '/assets/screenshots/discover-dark.png',
    label: { 'pt-BR': 'Descobrir', 'en': 'Discover' },
    title: { 'pt-BR': 'Descubra aplicativos em 7 provedores', 'en': 'Discover apps across 7 providers' },
    desc: { 'pt-BR': 'Busca paralela com árvore de fontes, ícones sob demanda e detalhes completos do pacote.', 'en': 'Parallel search with source tree, on-demand icons, and full package details.' }
  },
  {
    id: 'updates',
    src: '/assets/screenshots/updates-dark.png',
    label: { 'pt-BR': 'Atualizações', 'en': 'Updates' },
    title: { 'pt-BR': 'Atualizações com política de segurança', 'en': 'Updates with safety policies' },
    desc: { 'pt-BR': 'Datas de lançamento, idade mínima configurável e alerta de mudança de host do instalador.', 'en': 'Release dates, minimum age filter, and installer host-change warnings.' }
  },
  {
    id: 'installed',
    src: '/assets/screenshots/installed-dark.png',
    label: { 'pt-BR': 'Instalados', 'en': 'Installed' },
    title: { 'pt-BR': 'Inventário unificado e limpeza de sobras', 'en': 'Unified inventory & leftover cleanup' },
    desc: { 'pt-BR': 'Reinstale, desinstale, remova resíduos seletivamente e exporte sua lista em CSV.', 'en': 'Reinstall, uninstall, selectively remove leftovers, and export to CSV.' }
  },
  {
    id: 'bundles',
    src: '/assets/screenshots/bundles-dark.png',
    label: { 'pt-BR': 'Coleções', 'en': 'Collections' },
    title: { 'pt-BR': 'Coleções .ubundle e pacotes offline ZIP', 'en': '.ubundle collections & offline ZIP bundles' },
    desc: { 'pt-BR': 'Reutilize sua seleção de apps, revise segurança antes de executar e exporte para uso offline.', 'en': 'Reuse your app stacks, review safety reports, and export for offline installs.' }
  },
  {
    id: 'managers',
    src: '/assets/screenshots/managers-dark.png',
    label: { 'pt-BR': 'Gerenciadores', 'en': 'Managers' },
    title: { 'pt-BR': 'Saúde, diagnóstico e reparo dos motores', 'en': 'Provider health, diagnostics & repair' },
    desc: { 'pt-BR': 'Acompanhe WinGet, MS Store, Chocolatey, PowerShell e fontes próprias em um só lugar.', 'en': 'Monitor WinGet, MS Store, Chocolatey, PowerShell, and custom feeds in one view.' }
  },
  {
    id: 'provisioning',
    src: '/assets/screenshots/provisioning-dark.png',
    label: { 'pt-BR': 'Provisionamento', 'en': 'Provisioning' },
    title: { 'pt-BR': 'Jornada unificada em 7 etapas', 'en': 'Unified 7-step provisioning' },
    desc: { 'pt-BR': 'Configure Windows, WinPE, tweaks, barra de tarefas, apps e gere autounattend.xml ou ISO leve.', 'en': 'Configure Windows, WinPE, tweaks, taskbar, apps, and generate autounattend.xml or ISO.' }
  },
  {
    id: 'office',
    src: '/assets/screenshots/office-dark.png',
    label: { 'pt-BR': 'Office (ODT)', 'en': 'Office (ODT)' },
    title: { 'pt-BR': 'Microsoft Office via ODT oficial', 'en': 'Microsoft Office via official ODT' },
    desc: { 'pt-BR': 'Escolha produto, arquitetura, idioma, exclusões, download offline e exportação de XML.', 'en': 'Pick product, architecture, language, exclusions, offline download, and XML export.' }
  }
];

function initGallery() {
  const tabsHost = document.getElementById('gallery-tabs');
  const titleEl = document.getElementById('gallery-title');
  const descEl = document.getElementById('gallery-desc');
  const imgEl = document.getElementById('gallery-img');
  const lightbox = document.getElementById('lightbox');
  const lbImg = document.getElementById('lightbox-img');
  const lbTitle = document.getElementById('lightbox-title');
  if (!tabsHost || !imgEl) return;

  let currentIdx = 0;

  const showScreen = (idx, withFade = true) => {
    currentIdx = (idx + SCREENS.length) % SCREENS.length;
    const s = SCREENS[currentIdx];
    const en = getLang() === 'en';
    const lang = en ? 'en' : 'pt-BR';

    tabsHost.querySelectorAll('.gallery-tab').forEach((btn, i) => {
      const sel = i === currentIdx;
      btn.setAttribute('aria-selected', String(sel));
      btn.tabIndex = sel ? 0 : -1;
    });

    if (titleEl) titleEl.textContent = s.title[lang];
    if (descEl) descEl.textContent = s.desc[lang];

    if (withFade) {
      imgEl.classList.add('fading');
      setTimeout(() => {
        imgEl.src = s.src;
        imgEl.alt = s.title[lang];
        imgEl.onload = () => imgEl.classList.remove('fading');
        if (imgEl.complete) imgEl.classList.remove('fading');
      }, 110);
    } else {
      imgEl.src = s.src;
      imgEl.alt = s.title[lang];
    }

    if (lightbox?.open && lbImg && lbTitle) {
      lbImg.src = s.src;
      lbImg.alt = s.title[lang];
      lbTitle.textContent = `${s.label[lang]} — ${s.title[lang]}`;
    }
  };

  const buildTabs = () => {
    const lang = getLang() === 'en' ? 'en' : 'pt-BR';
    tabsHost.innerHTML = '';
    SCREENS.forEach((s, i) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'gallery-tab';
      btn.setAttribute('role', 'tab');
      btn.textContent = s.label[lang];
      btn.addEventListener('click', () => showScreen(i, true));
      btn.addEventListener('keydown', (e) => {
        if (e.key === 'ArrowRight') { e.preventDefault(); showScreen(i + 1); tabsHost.children[currentIdx]?.focus(); }
        if (e.key === 'ArrowLeft') { e.preventDefault(); showScreen(i - 1); tabsHost.children[currentIdx]?.focus(); }
      });
      tabsHost.appendChild(btn);
    });
    showScreen(currentIdx, false);
  };

  const openLightbox = () => {
    if (!lightbox || !lbImg || !lbTitle) return;
    const s = SCREENS[currentIdx];
    const lang = getLang() === 'en' ? 'en' : 'pt-BR';
    lbImg.src = s.src;
    lbImg.alt = s.title[lang];
    lbTitle.textContent = `${s.label[lang]} — ${s.title[lang]}`;
    lightbox.showModal();
    document.body.classList.add('modal-open');
  };

  document.getElementById('gallery-media')?.addEventListener('click', openLightbox);
  document.getElementById('gallery-expand-btn')?.addEventListener('click', openLightbox);
  document.getElementById('lb-prev')?.addEventListener('click', () => showScreen(currentIdx - 1, false));
  document.getElementById('lb-next')?.addEventListener('click', () => showScreen(currentIdx + 1, false));
  document.getElementById('lb-close')?.addEventListener('click', () => lightbox?.close());
  lightbox?.addEventListener('click', (e) => { if (e.target === lightbox) lightbox.close(); });
  lightbox?.addEventListener('close', () => document.body.classList.remove('modal-open'));
  document.addEventListener('keydown', (e) => {
    if (!lightbox?.open) return;
    if (e.key === 'ArrowLeft') showScreen(currentIdx - 1, false);
    if (e.key === 'ArrowRight') showScreen(currentIdx + 1, false);
  });

  document.addEventListener('winprovision:langchange', buildTabs);
  buildTabs();
}

// ---------- Botões de cópia globais ----------
function initCopyButtons() {
  document.querySelectorAll('[data-copy-target], [data-copy-value]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const targetSel = btn.getAttribute('data-copy-target');
      const val = targetSel
        ? document.querySelector(targetSel)?.textContent?.trim()
        : btn.dataset.copyValue;
      if (!val) return;
      try {
        await navigator.clipboard.writeText(val);
        const prev = btn.textContent;
        btn.textContent = getLang() === 'en' ? 'Copied!' : 'Copiado!';
        btn.classList.add('copied');
        setTimeout(() => {
          btn.textContent = prev;
          btn.classList.remove('copied');
        }, 1800);
      } catch { /* noop */ }
    });
  });
}

// ---------- Efeito Spotlight nos cards Bento ----------
function initSpotlight() {
  if (window.matchMedia?.('(pointer: coarse)').matches) return;
  document.querySelectorAll('.bento-card').forEach((card) => {
    card.addEventListener('pointermove', (e) => {
      const rect = card.getBoundingClientRect();
      card.style.setProperty('--mx', `${e.clientX - rect.left}px`);
      card.style.setProperty('--my', `${e.clientY - rect.top}px`);
    });
  });
}

// ---------- Reveal por IntersectionObserver + Scrollspy ----------
function initObservers() {
  const reveals = document.querySelectorAll('.reveal');
  if ('IntersectionObserver' in window) {
    const revObs = new IntersectionObserver((entries, obs) => {
      entries.forEach((entry) => {
        if (entry.isIntersecting) {
          entry.target.classList.add('in-view');
          obs.unobserve(entry.target);
        }
      });
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
    reveals.forEach((el) => revObs.observe(el));

    const navLinks = [...document.querySelectorAll('.header-nav a[href^="#"]')];
    const sections = navLinks
      .map((a) => document.querySelector(a.getAttribute('href')))
      .filter(Boolean);

    const spyObs = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (!entry.isIntersecting) return;
        navLinks.forEach((a) => {
          const active = a.getAttribute('href') === `#${entry.target.id}`;
          a.classList.toggle('active', active);
          if (active) a.setAttribute('aria-current', 'location');
          else a.removeAttribute('aria-current');
        });
      });
    }, { rootMargin: '-25% 0px -55% 0px' });
    sections.forEach((s) => spyObs.observe(s));
  } else {
    reveals.forEach((el) => el.classList.add('in-view'));
  }
}

// ---------- Inicialização ----------
initLanguage();
initTheme();
initHeader();
initCompareSlider();
initGallery();
initSimulator();
initCliPlayground();
initCopyButtons();
initSpotlight();
initObservers();
initGitHub();
