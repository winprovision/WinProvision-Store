// Componentes interativos: provedores, jornada em 7 etapas, galeria automática,
// barra de progresso, voltar ao topo e brilho que segue o cursor.
import { getLang } from './i18n.js';

const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
const lang = () => (getLang() === 'en' ? 'en' : 'pt-BR');

const PROVIDERS = {
  winget: { source: 'winget', 'pt-BR': 'Gerenciador oficial da Microsoft, pela CLI e pela API COM nativa.', en: "Microsoft's official package manager, via CLI and native COM API." },
  msstore: { source: 'msstore', 'pt-BR': 'Aplicativos da loja oficial do Windows.', en: 'Apps from the official Windows store.' },
  choco: { source: 'choco', 'pt-BR': 'O repositório comunitário clássico para Windows.', en: 'The classic community repository for Windows.' },
  winps: { source: 'winps', 'pt-BR': 'Módulos e scripts da PowerShell Gallery para o Windows PowerShell 5.1.', en: 'PowerShell Gallery modules and scripts for Windows PowerShell 5.1.' },
  pwsh: { source: 'pwsh', 'pt-BR': 'Módulos e scripts da PowerShell Gallery para o PowerShell 7.', en: 'PowerShell Gallery modules and scripts for PowerShell 7.' },
  installer: { source: 'installer', 'pt-BR': 'Seus próprios instaladores .exe e .msi, em uma pasta ou servidor HTTPS.', en: 'Your own .exe and .msi installers, from a folder or HTTPS server.' },
  catalog: { source: null, 'pt-BR': 'Catálogo próprio do projeto, estático e assinado, servido por CDN.', en: "The project's own static, signed catalog, served from a CDN." }
};

const STEPS = [
  { 'pt-BR': ['Perfis', 'Crie, importe, exporte e sincronize perfis. Cada um guarda as escolhas para repetir em outro computador.', ['Importar JSON', 'Nuvem privada']],
    en: ['Profiles', 'Create, import, export and sync profiles. Each one keeps your choices to repeat on another PC.', ['Import JSON', 'Private cloud']] },
  { 'pt-BR': ['Instalação', 'Idioma, teclado, edição do Windows, nome do computador e contas locais.', ['Idioma e teclado', 'Contas locais']],
    en: ['Setup', 'Language, keyboard, Windows edition, computer name and local accounts.', ['Language and keyboard', 'Local accounts']] },
  { 'pt-BR': ['Disco e WinPE', 'Layout EFI/WinRE, particionamento GPT ou MBR e drivers extras para o WinPE.', ['GPT / MBR', 'Drivers WinPE']],
    en: ['Disk and WinPE', 'EFI/WinRE layout, GPT or MBR partitioning and extra WinPE drivers.', ['GPT / MBR', 'WinPE drivers']] },
  { 'pt-BR': ['Sistema e Privacidade', 'Ajustes de registro, limpeza de apps pré-instalados, plano de energia, DNS e variáveis de ambiente.', ['Bloatware', 'DNS', 'Energia']],
    en: ['System and Privacy', 'Registry tweaks, preinstalled app cleanup, power plan, DNS and environment variables.', ['Bloatware', 'DNS', 'Power']] },
  { 'pt-BR': ['Personalização', 'Tema, barra de tarefas com pré-visualização ao vivo, papel de parede e Explorador de Arquivos.', ['Tema', 'Barra de tarefas']],
    en: ['Personalization', 'Theme, taskbar with live preview, wallpaper and File Explorer options.', ['Theme', 'Taskbar']] },
  { 'pt-BR': ['Software e Office', 'Escolha os pacotes e configure o Microsoft Office pela ferramenta oficial (ODT).', ['Pacotes', 'Office ODT']],
    en: ['Software and Office', 'Pick packages and configure Microsoft Office with the official tool (ODT).', ['Packages', 'Office ODT']] },
  { 'pt-BR': ['Revisar e Aplicar', 'Valide tudo e aplique neste computador, ou gere autounattend.xml, pendrive ou ISO.', ['autounattend.xml', 'ISO leve']],
    en: ['Review and Apply', 'Validate everything and apply it here, or generate autounattend.xml, a USB drive or an ISO.', ['autounattend.xml', 'Light ISO']] }
];

function initProviders() {
  const chips = [...document.querySelectorAll('[data-provider]')];
  const desc = document.getElementById('provider-desc');
  const cmd = document.getElementById('provider-cmd');
  const row = document.getElementById('provider-cmd-row');
  if (!chips.length || !desc || !cmd || !row) return;
  let current = 'winget';

  const render = () => {
    const p = PROVIDERS[current];
    chips.forEach((c) => c.setAttribute('aria-pressed', String(c.dataset.provider === current)));
    desc.textContent = p[lang()];
    row.hidden = !p.source;
    if (p.source) cmd.textContent = `winprovision search "7-zip" --source ${p.source}`;
  };
  chips.forEach((c) => c.addEventListener('click', () => { current = c.dataset.provider; render(); }));
  document.addEventListener('winprovision:langchange', render);
  render();
}

// Avança sozinho só enquanto visível e sem o mouse ou o foco em cima.
function autoplay(host, interval, next) {
  if (reduceMotion || !('IntersectionObserver' in window)) return () => {};
  let visible = false;
  let held = false;
  let timer = 0;
  const update = () => {
    clearInterval(timer);
    const run = visible && !held && !document.querySelector('dialog[open]');
    host.classList.toggle('playing', run);
    if (run) timer = setInterval(next, interval);
  };
  new IntersectionObserver(([e]) => { visible = e.isIntersecting; update(); }, { threshold: 0.45 }).observe(host);
  host.addEventListener('pointerenter', () => { held = true; update(); });
  host.addEventListener('pointerleave', () => { held = false; update(); });
  host.addEventListener('focusin', () => { held = true; update(); });
  host.addEventListener('focusout', () => { held = false; update(); });
  host.style.setProperty('--autoplay', `${interval}ms`);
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
    panel.classList.remove('swap');
    void panel.offsetWidth;
    panel.classList.add('swap');
  }

  document.addEventListener('winprovision:langchange', () => show(idx));
  show(0);
  restart = autoplay(host, 4200, () => show(idx + 1));
}

function initGalleryAutoplay() {
  const section = document.getElementById('capturas');
  const tabs = document.getElementById('gallery-tabs');
  if (!section || !tabs) return;
  autoplay(section.querySelector('.container'), 5000, () => {
    const all = [...tabs.children];
    const i = all.findIndex((t) => t.getAttribute('aria-selected') === 'true');
    all[(i + 1) % all.length]?.click();
  });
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
  document.querySelectorAll('.security-card, .fact-card, .journey-panel').forEach((card) => {
    card.classList.add('glow');
    card.addEventListener('pointermove', (e) => {
      const r = card.getBoundingClientRect();
      card.style.setProperty('--mx', `${e.clientX - r.left}px`);
      card.style.setProperty('--my', `${e.clientY - r.top}px`);
    });
  });
}

// Uma passada da barra de comparação para mostrar que ela se arrasta.
function hintCompare() {
  const view = document.getElementById('compare-viewport');
  const handle = document.getElementById('compare-handle');
  if (!view || !handle || reduceMotion) return;
  let cancelled = false;
  view.addEventListener('pointerdown', () => { cancelled = true; }, { once: true });
  handle.addEventListener('keydown', () => { cancelled = true; }, { once: true });
  new IntersectionObserver(([e], obs) => {
    if (!e.isIntersecting) return;
    obs.disconnect();
    const start = performance.now();
    const frame = (now) => {
      if (cancelled) return;
      const t = Math.min(1, (now - start) / 2200);
      view.style.setProperty('--compare-pos', `${52 + Math.sin(t * Math.PI * 2) * 30}%`);
      if (t < 1) requestAnimationFrame(frame);
    };
    requestAnimationFrame(frame);
  }, { threshold: 0.6 }).observe(view);
}

export function initShowcase() {
  initProviders();
  initJourney();
  initGalleryAutoplay();
  initScrollAids();
  initPointerEffects();
  hintCompare();
}
