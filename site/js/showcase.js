// ============================================================================
// WinProvision Store — Componentes Interativos
// Cenários de uso, jornada de 7 etapas com pausa/navegação, 7 fontes de apps,
// rotação controlada da galeria, barra de progresso e voltar ao topo.
// ============================================================================

import { getLang, t } from './i18n.js';

const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
const lang = () => (getLang() === 'en' ? 'en' : 'pt-BR');
const CHECK_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>';

const SCENARIOS = [
  {
    id: 'daily',
    screenId: 'discover',
    href: '#capturas',
    img: '/assets/screenshots/discover-dark.png',
    'pt-BR': {
      tab: 'Uso no dia a dia',
      badge: 'Casa e trabalho',
      title: 'Encontre, instale e atualize seus programas sem dor de cabeça',
      desc: 'Em vez de procurar instaladores em vários sites diferentes, pesquise uma única vez e deixe o WinProvision Store baixar direto das fontes oficiais.',
      points: [
        'Instale vários programas de uma vez sem telas repetitivas',
        'Receba avisos de atualização em um só lugar',
        'Desinstale com opção de remover sobras e atalhos'
      ],
      cta: 'Ver tela de descoberta'
    },
    en: {
      tab: 'Everyday use',
      badge: 'Home & work',
      title: 'Find, install, and update your apps without the hassle',
      desc: 'Instead of hunting down installers across dozens of sites, search once and let WinProvision Store download straight from official sources.',
      points: [
        'Install multiple programs together without repetitive prompts',
        'See all available updates in one clean screen',
        'Uninstall cleanly with optional leftover cleanup'
      ],
      cta: 'See Discover screen'
    }
  },
  {
    id: 'format',
    screenId: 'provisioning',
    href: '#capturas',
    img: '/assets/screenshots/provisioning-dark.png',
    'pt-BR': {
      tab: 'Depois de formatar',
      badge: 'Pós-formatação',
      title: 'Deixe um PC recém-formatado pronto em poucos minutos',
      desc: 'Escolha seus aplicativos, ajustes do Windows, tema e papel de parede em um perfil salvo e aplique tudo automaticamente.',
      points: [
        'Assistente guiado em 7 etapas simples',
        'Limpa aplicativos pré-instalados que você não usa',
        'Gera autounattend.xml para automatizar novas instalações'
      ],
      cta: 'Ver tela de pós-formatação'
    },
    en: {
      tab: 'After formatting',
      badge: 'Fresh PC setup',
      title: 'Get a freshly formatted PC ready in just a few minutes',
      desc: 'Save your favorite apps, Windows tweaks, theme, and wallpaper in one profile and apply everything automatically.',
      points: [
        'Guided 7-step setup assistant',
        'Cleans up unwanted preinstalled apps safely',
        'Generates autounattend.xml for automated Windows installs'
      ],
      cta: 'See Fresh Setup screen'
    }
  },
  {
    id: 'office',
    screenId: 'office',
    href: '#capturas',
    img: '/assets/screenshots/office-dark.png',
    'pt-BR': {
      tab: 'Instalar o Office',
      badge: 'Microsoft Office (ODT)',
      title: 'Instale só os aplicativos do Office que você realmente usa',
      desc: 'Escolha edição, idioma e marque apenas Word, Excel, PowerPoint ou Outlook — tudo usando a ferramenta oficial da Microsoft.',
      points: [
        'Escolha individualmente cada aplicativo do pacote',
        'Baixe os arquivos para instalar offline quando precisar',
        'Remoção completa disponível em caso de reparo ou troca'
      ],
      cta: 'Ver tela do Office'
    },
    en: {
      tab: 'Install Office',
      badge: 'Microsoft Office (ODT)',
      title: 'Install only the Microsoft Office apps you actually need',
      desc: 'Pick edition, language, and check only Word, Excel, PowerPoint, or Outlook — powered by Microsoft’s official deployment tool.',
      points: [
        'Select each Office app individually',
        'Download files ahead of time for offline installation',
        'Full clean removal available whenever you need a fresh start'
      ],
      cta: 'See Office screen'
    }
  },
  {
    id: 'offline',
    screenId: 'bundles',
    href: '#capturas',
    img: '/assets/screenshots/bundles-dark.png',
    'pt-BR': {
      tab: 'Sem internet / Pendrive',
      badge: 'Offline & Rede Local',
      title: 'Leve seus instaladores no pendrive ou envie pela rede local',
      desc: 'Ideal para computadores sem acesso à internet ou para preparar vários PCs sem baixar tudo de novo.',
      points: [
        'Salve sua coleção em um pacote ZIP com verificação SHA-256',
        'Adicione seus próprios instaladores .exe e .msi em uma pasta',
        'Envie instaladores entre computadores da sua rede local (LAN)'
      ],
      cta: 'Ver tela de coleções'
    },
    en: {
      tab: 'Offline / USB drive',
      badge: 'Offline & LAN',
      title: 'Carry your installers on a USB drive or share over LAN',
      desc: 'Great for computers without internet access or setting up multiple PCs without downloading everything twice.',
      points: [
        'Export your collection as a SHA-256 verified offline ZIP',
        'Include your own .exe and .msi installers from any folder',
        'Transfer installers across computers on your local network'
      ],
      cta: 'See Collections screen'
    }
  },
  {
    id: 'it',
    screenId: null,
    href: '#terminal',
    img: '/assets/screenshots/managers-dark.png',
    'pt-BR': {
      tab: 'Técnicos e TI',
      badge: 'Automação & Scripts',
      title: 'Padronize máquinas e automatize tarefas pelo PowerShell',
      desc: 'Além da interface gráfica, use a CLI rápida em NativeAOT com saída JSON, perfis declarativos e diagnóstico completo.',
      points: [
        'Comandos previsíveis com --json e códigos de saída padronizados',
        'Verificação de saúde de todos os motores com winprovision doctor',
        'Exportação e importação de coleções entre equipes'
      ],
      cta: 'Testar comandos no terminal'
    },
    en: {
      tab: 'IT & Technicians',
      badge: 'Automation & Scripts',
      title: 'Standardize machines and automate workflows in PowerShell',
      desc: 'Beyond the desktop UI, use the fast NativeAOT CLI with structured JSON output, declarative profiles, and built-in diagnostics.',
      points: [
        'Predictable commands with --json and standard exit codes',
        'Full provider health check via winprovision doctor',
        'Export and share collections across teams and workstations'
      ],
      cta: 'Try CLI demo'
    }
  }
];

const PROVIDERS = {
  winget: {
    source: 'winget',
    'pt-BR': 'Catálogo oficial da Microsoft com milhares de programas conhecidos e sempre atualizados.',
    en: "Microsoft's official catalog with thousands of popular, up-to-date Windows apps.",
    examples: { 'pt-BR': 'Exemplos: Google Chrome, Firefox, 7-Zip, VLC, VS Code, Discord', en: 'Examples: Google Chrome, Firefox, 7-Zip, VLC, VS Code, Discord' }
  },
  msstore: {
    source: 'msstore',
    'pt-BR': 'Aplicativos diretamente da loja oficial do Windows, sem precisar abrir outra janela.',
    en: 'Apps straight from the official Windows Store without switching windows.',
    examples: { 'pt-BR': 'Exemplos: WhatsApp, Spotify, PowerToys, Windows Terminal', en: 'Examples: WhatsApp, Spotify, PowerToys, Windows Terminal' }
  },
  choco: {
    source: 'choco',
    'pt-BR': 'Repositório comunitário muito popular no Windows, ótimo para utilitários e ferramentas extras.',
    en: 'Well-known Windows community repository, great for utilities and specialized tools.',
    examples: { 'pt-BR': 'Exemplos: utilitários técnicos, drivers auxiliares e ferramentas open source', en: 'Examples: system utilities, helper tools, and open-source packages' }
  },
  winps: {
    source: 'winps',
    'pt-BR': 'Módulos e scripts prontos da PowerShell Gallery para o Windows PowerShell 5.1.',
    en: 'Ready-to-use PowerShell Gallery modules and scripts for Windows PowerShell 5.1.',
    examples: { 'pt-BR': 'Ideal para tarefas administrativas e scripts clássicos do Windows', en: 'Ideal for Windows administration tasks and classic scripts' }
  },
  pwsh: {
    source: 'pwsh',
    'pt-BR': 'Módulos modernos da PowerShell Gallery voltados para o PowerShell 7.',
    en: 'Modern PowerShell Gallery modules designed for PowerShell 7.',
    examples: { 'pt-BR': 'Ideal para automação moderna e ambientes multiplataforma', en: 'Ideal for modern automation and scripting workflows' }
  },
  installer: {
    source: 'installer',
    'pt-BR': 'Use seus próprios arquivos .exe e .msi guardados em uma pasta local, rede ou servidor HTTPS.',
    en: 'Use your own .exe and .msi installers hosted in a local folder, network share, or HTTPS feed.',
    examples: { 'pt-BR': 'Ideal para programas internos da empresa ou instaladores que você já baixou', en: 'Great for company tools or installers you already keep on hand' }
  },
  catalog: {
    source: null,
    'pt-BR': 'Catálogo próprio e estático do projeto servido por CDN, pensado para descoberta rápida e confiável.',
    en: "The project's own static CDN catalog, built for fast and reliable app discovery.",
    examples: { 'pt-BR': 'Atualizado de forma transparente e sem rastreamento do usuário', en: 'Maintained transparently with zero user tracking' }
  }
};

const STEPS = [
  {
    'pt-BR': ['Perfis', 'Crie, importe ou sincronize seu perfil. Ele guarda todas as suas escolhas para repetir em qualquer outro computador.', ['Perfis prontos', 'Importar JSON', 'Nuvem opcional']],
    en: ['Profiles', 'Create, import, or sync your profile. It keeps all your choices ready to reuse on another PC.', ['Ready profiles', 'Import JSON', 'Optional cloud']]
  },
  {
    'pt-BR': ['Instalação', 'Defina idioma, teclado, edição do Windows, nome do computador e contas locais antes mesmo do primeiro uso.', ['Idioma e teclado', 'Contas locais', 'Nome do PC']],
    en: ['Setup', 'Set language, keyboard, Windows edition, PC name, and local accounts cleanly from the start.', ['Language & keyboard', 'Local accounts', 'PC name']]
  },
  {
    'pt-BR': ['Disco e WinPE', 'Configure o layout de disco (GPT ou MBR) e adicione drivers extras caso o computador precise durante a instalação.', ['GPT / MBR', 'Drivers extras']],
    en: ['Disk & WinPE', 'Choose disk layout (GPT or MBR) and include extra drivers if your hardware needs them during setup.', ['GPT / MBR', 'Extra drivers']]
  },
  {
    'pt-BR': ['Sistema e Privacidade', 'Remova aplicativos pré-instalados indesejados e ajuste energia, DNS e preferências de privacidade com segurança.', ['Limpeza de bloatware', 'Privacidade', 'Energia e DNS']],
    en: ['System & Privacy', 'Safely remove preinstalled bloatware and configure power plan, DNS, and privacy preferences.', ['Bloatware cleanup', 'Privacy', 'Power & DNS']]
  },
  {
    'pt-BR': ['Personalização', 'Escolha tema claro ou escuro, organize a barra de tarefas com pré-visualização ao vivo e defina o papel de parede.', ['Tema claro/escuro', 'Barra de tarefas', 'Papel de parede']],
    en: ['Personalization', 'Pick light or dark theme, customize the taskbar with a live preview, and set your wallpaper.', ['Light/dark theme', 'Taskbar preview', 'Wallpaper']]
  },
  {
    'pt-BR': ['Software e Office', 'Selecione seus programas favoritos e configure o Microsoft Office oficial para instalar tudo automaticamente.', ['Seus programas', 'Microsoft Office (ODT)']],
    en: ['Software & Office', 'Select your favorite apps and configure official Microsoft Office so everything installs automatically.', ['Your apps', 'Microsoft Office (ODT)']]
  },
  {
    'pt-BR': ['Revisar e Aplicar', 'Confira um resumo claro antes de rodar: aplique neste computador agora ou gere autounattend.xml, pendrive ou ISO.', ['Resumo claro', 'autounattend.xml', 'Pendrive / ISO']],
    en: ['Review & Apply', 'Check a clear summary before running: apply directly to this PC or generate autounattend.xml, USB, or ISO.', ['Clear summary', 'autounattend.xml', 'USB / ISO']]
  }
];

function initScenarios() {
  const tabsEl = document.getElementById('scenario-tabs');
  const panelEl = document.getElementById('scenario-panel');
  const badgeEl = document.getElementById('scenario-badge');
  const titleEl = document.getElementById('scenario-title');
  const descEl = document.getElementById('scenario-desc');
  const listEl = document.getElementById('scenario-list');
  const ctaEl = document.getElementById('scenario-cta');
  const ctaLabelEl = document.getElementById('scenario-cta-label');
  const imgEl = document.getElementById('scenario-img');
  if (!tabsEl || !panelEl) return;

  let activeIdx = 0;

  const render = (idx, animate = false) => {
    activeIdx = (idx + SCENARIOS.length) % SCENARIOS.length;
    const item = SCENARIOS[activeIdx];
    const copy = item[lang()];

    tabsEl.querySelectorAll('.scenario-tab').forEach((btn, i) => {
      const sel = i === activeIdx;
      btn.setAttribute('aria-selected', String(sel));
      btn.tabIndex = sel ? 0 : -1;
    });

    badgeEl.textContent = copy.badge;
    titleEl.textContent = copy.title;
    descEl.textContent = copy.desc;
    listEl.innerHTML = copy.points.map((p) => `<li>${CHECK_SVG}<span>${p}</span></li>`).join('');
    ctaEl.setAttribute('href', item.href);
    ctaLabelEl.textContent = copy.cta;
    ctaEl.dataset.screenId = item.screenId || '';
    imgEl.src = item.img;
    imgEl.alt = copy.title;

    if (animate && !reduceMotion) {
      panelEl.classList.remove('swap');
      void panelEl.offsetWidth;
      panelEl.classList.add('swap');
    }
  };

  const buildTabs = () => {
    tabsEl.innerHTML = '';
    SCENARIOS.forEach((item, i) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'scenario-tab';
      btn.setAttribute('role', 'tab');
      btn.setAttribute('aria-controls', 'scenario-panel');
      btn.textContent = item[lang()].tab;
      btn.addEventListener('click', () => render(i, true));
      btn.addEventListener('keydown', (e) => {
        if (e.key === 'ArrowRight') { e.preventDefault(); render(activeIdx + 1, true); tabsEl.children[activeIdx]?.focus(); }
        if (e.key === 'ArrowLeft') { e.preventDefault(); render(activeIdx - 1, true); tabsEl.children[activeIdx]?.focus(); }
      });
      tabsEl.appendChild(btn);
    });
    render(activeIdx, false);
  };

  ctaEl?.addEventListener('click', () => {
    const sid = ctaEl.dataset.screenId;
    if (sid) {
      document.dispatchEvent(new CustomEvent('winprovision:selectscreen', { detail: { screenId: sid } }));
    }
  });

  document.addEventListener('winprovision:langchange', buildTabs);
  buildTabs();
}

function initProviders() {
  const chips = [...document.querySelectorAll('[data-provider]')];
  const desc = document.getElementById('provider-desc');
  const examples = document.getElementById('provider-examples');
  const cmd = document.getElementById('provider-cmd');
  const row = document.getElementById('provider-cmd-row');
  if (!chips.length || !desc || !cmd || !row) return;
  let current = 'winget';

  const render = () => {
    const p = PROVIDERS[current];
    chips.forEach((c) => c.setAttribute('aria-pressed', String(c.dataset.provider === current)));
    desc.textContent = p[lang()];
    if (examples) examples.textContent = p.examples[lang()];
    row.hidden = !p.source;
    if (p.source) cmd.textContent = `winprovision search "7-zip" --source ${p.source}`;
  };

  chips.forEach((c) => c.addEventListener('click', () => { current = c.dataset.provider; render(); }));
  document.addEventListener('winprovision:langchange', render);
  render();
}

// Rotação automática acessível: pausa quando fora da tela, em hover/foco,
// sob movimento reduzido, ou quando o usuário clicar em "Pausar".
function createAutoplay(host, interval, next, toggleBtn, toggleLabel) {
  let visible = false;
  let held = false;
  let userPaused = reduceMotion;
  let timer = 0;

  const syncToggleUI = () => {
    if (!toggleBtn) return;
    toggleBtn.setAttribute('aria-pressed', String(userPaused));
    if (toggleLabel) toggleLabel.textContent = userPaused ? t('controls.resume') : t('controls.pause');
  };

  const update = () => {
    clearInterval(timer);
    const run = !userPaused && !reduceMotion && visible && !held && !document.querySelector('dialog[open]');
    host.classList.toggle('playing', run);
    if (run) timer = setInterval(next, interval);
    syncToggleUI();
  };

  if ('IntersectionObserver' in window) {
    new IntersectionObserver(([e]) => { visible = e.isIntersecting; update(); }, { threshold: 0.4 }).observe(host);
  }
  host.addEventListener('pointerenter', () => { held = true; update(); });
  host.addEventListener('pointerleave', () => { held = false; update(); });
  host.addEventListener('focusin', () => { held = true; update(); });
  host.addEventListener('focusout', () => { held = false; update(); });
  host.style.setProperty('--autoplay', `${interval}ms`);

  toggleBtn?.addEventListener('click', () => {
    userPaused = !userPaused;
    update();
  });

  document.addEventListener('winprovision:langchange', syncToggleUI);
  syncToggleUI();
  return update;
}

function initJourney() {
  const host = document.getElementById('journey');
  const list = document.getElementById('journey-steps');
  if (!host || !list) return;
  const num = document.getElementById('journey-num');
  const title = document.getElementById('journey-title');
  const desc = document.getElementById('journey-desc');
  const tags = document.getElementById('journey-tags');
  const panel = document.getElementById('journey-panel');
  const prevBtn = document.getElementById('journey-prev');
  const nextBtn = document.getElementById('journey-next');
  const toggleBtn = document.getElementById('journey-play-toggle');
  const toggleLabel = document.getElementById('journey-play-label');

  let idx = 0;
  let restart = () => {};

  const buttons = STEPS.map((_, i) => {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'journey-step';
    b.setAttribute('role', 'tab');
    b.setAttribute('aria-controls', 'journey-panel');
    b.innerHTML = '<span class="journey-dot"></span><span class="journey-label"></span>';
    b.firstChild.textContent = i + 1;
    b.addEventListener('click', () => { show(i); restart(); });
    b.addEventListener('keydown', (e) => {
      const d = e.key === 'ArrowRight' || e.key === 'ArrowDown' ? 1 : e.key === 'ArrowLeft' || e.key === 'ArrowUp' ? -1 : 0;
      if (!d) return;
      e.preventDefault();
      show(idx + d);
      buttons[idx].focus();
    });
    list.appendChild(b);
    return b;
  });

  function show(i) {
    idx = (i + STEPS.length) % STEPS.length;
    const [name, text, chips] = STEPS[idx][lang()];
    buttons.forEach((b, n) => {
      b.lastChild.textContent = STEPS[n][lang()][0];
      b.setAttribute('aria-selected', String(n === idx));
      b.classList.toggle('done', n < idx);
      b.tabIndex = n === idx ? 0 : -1;
    });
    list.style.setProperty('--progress', idx / (STEPS.length - 1));
    num.textContent = String(idx + 1).padStart(2, '0');
    title.textContent = name;
    desc.textContent = text;
    tags.replaceChildren(...chips.map((c) => Object.assign(document.createElement('span'), { className: 'mini-pill', textContent: c })));
    if (!reduceMotion) {
      panel.classList.remove('swap');
      void panel.offsetWidth;
      panel.classList.add('swap');
    }
  }

  prevBtn?.addEventListener('click', () => { show(idx - 1); restart(); });
  nextBtn?.addEventListener('click', () => { show(idx + 1); restart(); });

  document.addEventListener('winprovision:langchange', () => show(idx));
  show(0);
  restart = createAutoplay(host, 4800, () => show(idx + 1), toggleBtn, toggleLabel);
}

function initGalleryAutoplay() {
  const section = document.getElementById('capturas');
  const tabs = document.getElementById('gallery-tabs');
  const toggleBtn = document.getElementById('gallery-play-toggle');
  const toggleLabel = document.getElementById('gallery-play-label');
  if (!section || !tabs) return;

  createAutoplay(
    section.querySelector('.container'),
    5500,
    () => {
      const all = [...tabs.children];
      const i = all.findIndex((tab) => tab.getAttribute('aria-selected') === 'true');
      all[(i + 1) % all.length]?.click();
    },
    toggleBtn,
    toggleLabel
  );
}

function initScrollAids() {
  const bar = document.getElementById('scroll-progress');
  const top = document.getElementById('back-to-top');
  const update = () => {
    const max = document.documentElement.scrollHeight - innerHeight;
    if (bar) bar.style.transform = `scaleX(${max > 0 ? Math.min(1, scrollY / max) : 0})`;
    top?.classList.toggle('show', scrollY > 700);
  };
  addEventListener('scroll', update, { passive: true });
  addEventListener('resize', update, { passive: true });
  update();
}

function initPointerEffects() {
  if (reduceMotion || window.matchMedia('(pointer: coarse)').matches) return;
  document.querySelectorAll('.security-card, .fact-card, .step-card').forEach((card) => {
    card.classList.add('glow');
    card.addEventListener('pointermove', (e) => {
      const r = card.getBoundingClientRect();
      card.style.setProperty('--mx', `${e.clientX - r.left}px`);
      card.style.setProperty('--my', `${e.clientY - r.top}px`);
    });
  });
}

// Dica visual única e sutil mostrando que a barra de comparação se arrasta.
function hintCompare() {
  const view = document.getElementById('compare-viewport');
  const handle = document.getElementById('compare-handle');
  if (!view || !handle || reduceMotion) return;
  let cancelled = false;
  const cancel = () => { cancelled = true; };
  view.addEventListener('pointerdown', cancel, { once: true });
  handle.addEventListener('keydown', cancel, { once: true });
  document.addEventListener('winprovision:compareinteract', cancel, { once: true });

  new IntersectionObserver(([e], obs) => {
    if (!e.isIntersecting) return;
    obs.disconnect();
    const start = performance.now();
    const frame = (now) => {
      if (cancelled) return;
      const progress = Math.min(1, (now - start) / 2000);
      view.style.setProperty('--compare-pos', `${50 + Math.sin(progress * Math.PI * 2) * 24}%`);
      if (progress < 1) requestAnimationFrame(frame);
    };
    requestAnimationFrame(frame);
  }, { threshold: 0.6 }).observe(view);
}

export function initShowcase() {
  initScenarios();
  initProviders();
  initJourney();
  initGalleryAutoplay();
  initScrollAids();
  initPointerEffects();
  hintCompare();
}
