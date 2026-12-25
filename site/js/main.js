// ============================================================================
// WinProvision Store — Orquestração Principal da Página
// ============================================================================

import { initLanguage, applyLanguage, getLang } from './i18n.js';
import { initGitHub } from './github.js';
import { initCliPlayground } from './cli-playground.js';
import { initShowcase } from './showcase.js';

const CHECK_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>';

// ---------- Tema Claro/Escuro ----------
function applyTheme(theme) {
  const next = theme === 'light' ? 'light' : 'dark';
  document.documentElement.dataset.theme = next;
  const meta = document.querySelector('meta[name="theme-color"]');
  if (meta) meta.setAttribute('content', next === 'dark' ? '#070B14' : '#F6F8FC');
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

// ---------- Header fixo + menu mobile ----------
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

// ---------- Comparador Claro/Escuro no Hero (arraste + teclado + botões) ----------
function initCompareSlider() {
  const viewport = document.getElementById('compare-viewport');
  const handle = document.getElementById('compare-handle');
  const presets = [...document.querySelectorAll('[data-compare-preset]')];
  if (!viewport || !handle) return;

  let pos = 50;
  let dragging = false;

  const syncPresets = () => {
    presets.forEach((btn) => {
      const target = Number(btn.dataset.comparePreset);
      const match =
        (target >= 90 && pos >= 82) ||
        (target <= 10 && pos <= 18) ||
        (target > 10 && target < 90 && pos > 18 && pos < 82);
      btn.setAttribute('aria-pressed', String(match));
    });
  };

  const setPos = (next) => {
    pos = Math.max(4, Math.min(96, next));
    viewport.style.setProperty('--compare-pos', `${pos}%`);
    handle.setAttribute('aria-valuenow', String(Math.round(pos)));
    syncPresets();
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
    if (e.key === 'ArrowLeft') { e.preventDefault(); setPos(pos - 6); }
    else if (e.key === 'ArrowRight') { e.preventDefault(); setPos(pos + 6); }
    else if (e.key === 'Home') { e.preventDefault(); setPos(4); }
    else if (e.key === 'End') { e.preventDefault(); setPos(96); }
  });

  presets.forEach((btn) => {
    btn.addEventListener('click', () => {
      document.dispatchEvent(new CustomEvent('winprovision:compareinteract'));
      setPos(Number(btn.dataset.comparePreset));
    });
  });

  setPos(pos);
}

// ---------- Galeria Interativa de Telas Reais + Lightbox ----------
const SCREENS = [
  {
    id: 'discover',
    src: '/assets/screenshots/discover-dark.png',
    label: { 'pt-BR': 'Descobrir', 'en': 'Discover' },
    title: { 'pt-BR': 'Descubra aplicativos em 7 fontes oficiais', 'en': 'Discover apps from 7 official sources' },
    desc: { 'pt-BR': 'Pesquise uma vez, filtre pela fonte que preferir e marque vários programas para instalar juntos.', 'en': 'Search once, filter by source, and select multiple apps to install together.' },
    highlights: {
      'pt-BR': [
        'Busca rápida em WinGet, Microsoft Store, Chocolatey e mais',
        'Marque vários programas e instale todos de uma só vez',
        'Veja detalhes completos e versão antes de baixar'
      ],
      'en': [
        'Fast search across WinGet, Microsoft Store, Chocolatey, and more',
        'Check multiple apps and install them all in one go',
        'Inspect package details and versions before downloading'
      ]
    }
  },
  {
    id: 'updates',
    src: '/assets/screenshots/updates-dark.png',
    label: { 'pt-BR': 'Atualizações', 'en': 'Updates' },
    title: { 'pt-BR': 'Mantenha seus programas atualizados com segurança', 'en': 'Keep your apps up to date safely' },
    desc: { 'pt-BR': 'Veja de relance o que tem versão nova, ignore o que não quiser mexer e atualize tudo em um clique.', 'en': 'See available updates at a glance, skip what you want to keep as-is, and update in one click.' },
    highlights: {
      'pt-BR': [
        'Mostra versão atual, nova versão e origem do aplicativo',
        'Política de espera opcional para lançamentos muito recentes',
        'Lista de ignorados para travar versões específicas'
      ],
      'en': [
        'Shows current version, new version, and app source clearly',
        'Optional waiting period for brand-new releases',
        'Ignore list to pin specific versions whenever needed'
      ]
    }
  },
  {
    id: 'installed',
    src: '/assets/screenshots/installed-dark.png',
    label: { 'pt-BR': 'Instalados', 'en': 'Installed' },
    title: { 'pt-BR': 'Veja tudo o que está no seu PC e limpe sobras', 'en': 'See everything on your PC & clean leftovers' },
    desc: { 'pt-BR': 'Lista unificada dos seus programas com opção de reinstalar, desinstalar e remover resíduos com confirmação.', 'en': 'Unified list of installed software with reinstall, uninstall, and guided leftover cleanup.' },
    highlights: {
      'pt-BR': [
        'Encontra programas do Windows, WinGet, Store e mais',
        'Remove sobras de pastas e atalhos só com a sua aprovação',
        'Exporte a lista de programas instalados quando quiser'
      ],
      'en': [
        'Lists apps from Windows, WinGet, Microsoft Store, and more',
        'Removes leftover folders and shortcuts only with your approval',
        'Export your installed app inventory anytime'
      ]
    }
  },
  {
    id: 'bundles',
    src: '/assets/screenshots/bundles-dark.png',
    label: { 'pt-BR': 'Coleções', 'en': 'Collections' },
    title: { 'pt-BR': 'Salve sua lista de apps e leve até sem internet', 'en': 'Save your app stack & take it offline' },
    desc: { 'pt-BR': 'Monte coleções reutilizáveis (.ubundle) para restaurar em outro computador ou exportar como pacote ZIP offline.', 'en': 'Build reusable collections (.ubundle) to restore on another PC or export as an offline ZIP.' },
    highlights: {
      'pt-BR': [
        'Guarde sua seleção de programas para usar de novo',
        'Exporte tudo em um pacote ZIP para instalar sem internet',
        'Compartilhe a mesma lista entre casa e trabalho'
      ],
      'en': [
        'Save your favorite software selection to reuse later',
        'Export into a single ZIP bundle for offline installs',
        'Share the same app list between home and work PCs'
      ]
    }
  },
  {
    id: 'managers',
    src: '/assets/screenshots/managers-dark.png',
    label: { 'pt-BR': 'Fontes', 'en': 'Sources' },
    title: { 'pt-BR': 'Ative, acompanhe e repare cada fonte de apps', 'en': 'Enable, monitor & repair every app source' },
    desc: { 'pt-BR': 'Veja em tempo real quais fontes estão prontas, ative apenas as que você usa e corrija problemas em poucos cliques.', 'en': 'Check which sources are ready at a glance, toggle only what you use, and repair issues easily.' },
    highlights: {
      'pt-BR': [
        'Ligue ou desligue cada fonte com um interruptor simples',
        'Status claro indicando quando o gerenciador está pronto',
        'Diagnóstico e reparo integrados se algo falhar'
      ],
      'en': [
        'Toggle each app source on or off with a simple switch',
        'Clear status badge showing when each manager is ready',
        'Built-in health diagnostics and repair tools'
      ]
    }
  },
  {
    id: 'provisioning',
    src: '/assets/screenshots/provisioning-dark.png',
    label: { 'pt-BR': 'Pós-formatação', 'en': 'Fresh setup' },
    title: { 'pt-BR': 'Prepare um computador recém-formatado em 7 etapas', 'en': 'Prepare a freshly formatted PC in 7 steps' },
    desc: { 'pt-BR': 'Crie perfis completos com idioma, limpeza, personalização e programas — e aplique ou gere um pendrive automático.', 'en': 'Create reusable profiles with language, cleanup, personalization, and apps — apply directly or build automated install media.' },
    highlights: {
      'pt-BR': [
        'Perfis prontos para casa, trabalho ou desenvolvimento',
        'Sincronização opcional na nuvem para guardar seus perfis',
        'Gera autounattend.xml para instalação automática do Windows'
      ],
      'en': [
        'Reusable profiles for home, office, or developer setups',
        'Optional private cloud sync to keep your profiles backed up',
        'Generates autounattend.xml for unattended Windows installs'
      ]
    }
  },
  {
    id: 'office',
    src: '/assets/screenshots/office-dark.png',
    label: { 'pt-BR': 'Microsoft Office', 'en': 'Microsoft Office' },
    title: { 'pt-BR': 'Instale o Microsoft Office oficial do seu jeito', 'en': 'Install official Microsoft Office your way' },
    desc: { 'pt-BR': 'Escolha só os aplicativos que realmente usa, idioma e arquitetura — usando a ferramenta oficial da Microsoft.', 'en': 'Choose only the apps you actually use, plus language and edition — powered by Microsoft’s official tool.' },
    highlights: {
      'pt-BR': [
        'Marque apenas Word, Excel, PowerPoint ou Outlook',
        'Mostra o que já está instalado neste computador',
        'Permite baixar para uso offline ou remover com limpeza completa'
      ],
      'en': [
        'Select only Word, Excel, PowerPoint, or Outlook',
        'Shows which Office apps are already installed on your PC',
        'Download for offline install or run a clean removal'
      ]
    }
  }
];

function initGallery() {
  const tabsHost = document.getElementById('gallery-tabs');
  const titleEl = document.getElementById('gallery-title');
  const descEl = document.getElementById('gallery-desc');
  const counterEl = document.getElementById('gallery-counter');
  const highlightsEl = document.getElementById('gallery-highlights');
  const imgEl = document.getElementById('gallery-img');
  const lightbox = document.getElementById('lightbox');
  const lbImg = document.getElementById('lightbox-img');
  const lbTitle = document.getElementById('lightbox-title');
  if (!tabsHost || !imgEl) return;

  let currentIdx = 0;

  const showScreen = (idx, withFade = true) => {
    currentIdx = (idx + SCREENS.length) % SCREENS.length;
    const s = SCREENS[currentIdx];
    const lang = getLang() === 'en' ? 'en' : 'pt-BR';

    tabsHost.querySelectorAll('.gallery-tab').forEach((btn, i) => {
      const sel = i === currentIdx;
      btn.setAttribute('aria-selected', String(sel));
      btn.tabIndex = sel ? 0 : -1;
    });

    if (titleEl) titleEl.textContent = s.title[lang];
    if (descEl) descEl.textContent = s.desc[lang];
    if (counterEl) counterEl.textContent = `${currentIdx + 1} / ${SCREENS.length}`;

    if (highlightsEl) {
      highlightsEl.innerHTML = s.highlights[lang]
        .map((item) => `<li>${CHECK_SVG}<span>${item}</span></li>`)
        .join('');
    }

    if (withFade) {
      imgEl.classList.add('fading');
      setTimeout(() => {
        imgEl.src = s.src;
        imgEl.alt = s.title[lang];
        imgEl.onload = () => imgEl.classList.remove('fading');
        if (imgEl.complete) imgEl.classList.remove('fading');
      }, 100);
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
      btn.dataset.screenId = s.id;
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

  document.getElementById('gallery-prev')?.addEventListener('click', () => showScreen(currentIdx - 1, true));
  document.getElementById('gallery-next')?.addEventListener('click', () => showScreen(currentIdx + 1, true));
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

  // Permite que outras seções (como Cenários) abram diretamente uma tela específica
  document.addEventListener('winprovision:selectscreen', (e) => {
    const targetId = e.detail?.screenId;
    const idx = SCREENS.findIndex((s) => s.id === targetId);
    if (idx >= 0) showScreen(idx, true);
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

// ---------- Efeito sutil nos cards Bento ----------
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
    }, { rootMargin: '0px 0px -6% 0px', threshold: 0.06 });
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
    }, { rootMargin: '-24% 0px -56% 0px' });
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
initCliPlayground();
initCopyButtons();
initSpotlight();
initShowcase();
initObservers();
initGitHub();
