// ============================================================================
// WinProvision Store 2.0 — Internacionalização (pt-BR / en)
// ============================================================================

export const translations = {
  'pt-BR': {
    'skip': 'Pular para o conteúdo',
    'nav.simulator': 'Simulador',
    'nav.screenshots': 'Capturas',
    'nav.features': 'Recursos',
    'nav.cli': 'CLI',
    'nav.privacy': 'Privacidade',
    'nav.faq': 'FAQ',
    'nav.download': 'Baixar',
    'header.github': 'GitHub',
    'header.themeToLight': 'Ativar tema claro',
    'header.themeToDark': 'Ativar tema escuro',
    'header.menu': 'Abrir menu',

    'hero.eyebrow': 'WINPROVISION STORE v2.0 · AVALONIA 12 + NATIVEAOT',
    'hero.title.a': 'Todo o seu Windows.',
    'hero.title.b': 'Provisionado em minutos.',
    'hero.subtitle': 'Gerenciador de pacotes multi-provedor, provisionamento em 7 etapas, autounattend.xml, Microsoft Office (ODT), pacotes offline e CLI NativeAOT — sem telemetria e com código aberto sob licença MIT.',
    'hero.cta.download': 'Baixar para Windows',
    'hero.cta.try': 'Testar no navegador',
    'hero.cta.github': 'Ver no GitHub',
    'hero.meta': 'Windows 10 (1809+) e Windows 11 · x64 e ARM64 · Licença MIT · Zero telemetria',
    'hero.compare.dark': 'Tema Escuro',
    'hero.compare.light': 'Tema Claro',
    'hero.compare.caption': 'Arraste a barra para comparar os temas reais do WinProvision Store 2.0 (Avalonia 12 + Mica).',
    'hero.copy': 'Copiar',
    'hero.copied': 'Copiado!',

    'facts.providers': 'Provedores integrados',
    'facts.aot': 'GUI e CLI compiladas',
    'facts.stepsValue': '7 etapas',
    'facts.steps': 'Etapas de provisionamento',
    'facts.telemetry': 'Telemetria ou anúncios',
    'facts.license': 'Código aberto',

    'sim.eyebrow': 'EXPERIÊNCIA INTERATIVA',
    'sim.title.a': 'Experimente',
    'sim.title.b': 'agora no navegador.',
    'sim.desc': 'Navegue pelas abas, instale pacotes na fila paralela animada, monte um perfil declarativo ou gere o XML do Office — nada aqui altera o seu computador.',
    'sim.cliBadge': 'CLI equivalente',

    'shots.eyebrow': 'CAPTURAS REAIS v2.0.0',
    'shots.title.a': 'Por dentro do',
    'shots.title.b': 'WinProvision Store.',
    'shots.desc': 'Capturas reais da nova interface desktop em Avalonia 12 com suporte a tema Mica no Windows 11, alto contraste e navegação por teclado.',
    'shots.expand': 'Ampliar tela',

    'feat.eyebrow': 'ECOSSISTEMA COMPLETO',
    'feat.title.a': 'Sete provedores.',
    'feat.title.b': 'Um só controle.',
    'feat.desc': 'Da descoberta rápida de aplicativos à implantação offline em redes isoladas, cada módulo é isolado, auditável e focado em baixo consumo de memória.',

    'bento.queue.title': 'Fila paralela (1–20) e locks MSI',
    'bento.queue.desc': 'Execute até 20 operações simultâneas com reordenação em tempo real, detecção do mutex Global\\_MSIExecute e processos bloqueadores via Restart Manager.',
    'bento.prov.title': 'Provisionamento em 7 etapas + autounattend.xml',
    'bento.prov.desc': 'Perfis declarativos v2 com validação estrita, limpeza Appx com allowlist, ajustes Machine/User, SetupComplete, FirstLogon e geração de ISO ou pendrive zero-touch.',
    'bento.offline.title': 'Pacotes offline ZIP e rede LAN (LocalSend v2)',
    'bento.offline.desc': 'Exporte coleções .ubundle em pacotes ZIP autônomos com verificação SHA-256 ou distribua instaladores na rede local via multicast — desligado por padrão.',
    'bento.leftovers.title': 'Desinstalação inteligente e sobras',
    'bento.leftovers.desc': 'Reconhece NSIS, InstallShield, Wise e Squirrel, confirma a remoção no registro e permite limpar pastas, atalhos, serviços e tarefas remanescentes seletivamente.',
    'bento.ext.title': '7 extensões opcionais sob demanda',
    'bento.ext.desc': 'Ative apenas o que precisa: Windows Update, Drivers, Agent Skills, Repositórios Git, Provisionamento, LAN e Microsoft Office via ODT oficial.',
    'bento.perf.title': 'NativeAOT + EcoQoS sem daemon',
    'bento.perf.desc': 'Inicialização imediata sem JIT, serialização JSON source-generated, GC conservador e agendamento nativo no Windows — zero processos residentes ocultos.',

    'cli.eyebrow': 'MESMO PODER NO TERMINAL',
    'cli.title.a': 'winprovision CLI.',
    'cli.title.b': 'Rápida e previsível.',
    'cli.desc': 'Compilada em NativeAOT com .NET 10, saída estruturada em JSON, autocompletar para PowerShell, streaming linha a linha e códigos de saída padronizados para automação.',
    'cli.benefit1': 'Suporte completo a --json para scripts e pipelines CI/CD.',
    'cli.benefit2': 'Canal local opcional (winprovision app) sem abrir portas de rede.',
    'cli.benefit3': 'Elevação centralizada via WinProvision Elevator com cache UAC por lote.',
    'cli.docs': 'Ler referência completa da CLI',
    'cli.run': 'Executar simulação',

    'sec.eyebrow': 'SEGURANÇA E PRIVACIDADE',
    'sec.title.a': 'Feito para ser',
    'sec.title.b': 'verificável.',
    'sec.desc': 'Seus dados ficam no seu computador. Nenhuma telemetria oculta, nenhum rastreador e integridade verificada em cada etapa.',
    'sec.card1.badge': 'Zero rastreamento',
    'sec.card1.title': 'Sem telemetria nem anúncios',
    'sec.card1.desc': 'O cliente não envia inventário de apps, preferências ou logs ao mantenedor. A rede só é acessada quando você solicita.',
    'sec.card2.badge': 'SHA-256 obrigatório',
    'sec.card2.title': 'Integridade de ponta a ponta',
    'sec.card2.desc': 'Todos os binários em Tools/ e atualizações MSI exigem hash SHA-256 fixado e verificado antes da execução.',
    'sec.card3.badge': 'Windows DPAPI',
    'sec.card3.title': 'Credenciais protegidas',
    'sec.card3.desc': 'Tokens OAuth do GitHub e segredos de proxy ficam cifrados localmente por usuário. O LogSanitizer oculta padrões sensíveis nos logs.',
    'sec.card4.badge': 'UAC centralizado',
    'sec.card4.title': 'Privilégio mínimo',
    'sec.card4.desc': 'Toda ação elevada passa exclusivamente pelo WinProvision Elevator. Operações de usuário nunca exigem administrador.',
    'sec.link.privacy': 'Política de privacidade',
    'sec.link.security': 'Política de segurança',
    'sec.link.notices': 'Avisos de terceiros',

    'faq.eyebrow': 'PERGUNTAS FREQUENTES',
    'faq.title.a': 'Dúvidas',
    'faq.title.b': 'rápidas.',

    'dl.eyebrow': 'PRONTO PARA COMEÇAR',
    'dl.title': 'Um novo padrão para cuidar do seu Windows.',
    'dl.desc': 'Baixe a versão mais recente no GitHub Releases, confira o hash SHA-256 e tenha GUI Avalonia 12 + CLI NativeAOT prontas no PATH.',
    'dl.cta.releases': 'Ver releases no GitHub',
    'dl.cta.source': 'Explorar código-fonte',
    'dl.reqs': 'Requisitos: Windows 10 (1809+) ou Windows 11 · x64 e ARM64 · Instalador MSI (WiX Toolset 5)',
    'dl.note.prerelease': 'A versão 2.0.0 está em preparação para publicação oficial no GitHub Releases.',

    'footer.tagline': 'Gerenciador de aplicativos e provisionamento automatizado para Windows. Código aberto sob licença MIT.',
    'footer.col.product': 'Produto',
    'footer.col.docs': 'Documentação',
    'footer.col.project': 'Projeto',
    'footer.doc.gui': 'Interface Gráfica',
    'footer.doc.prov': 'Provisionamento e Unattend',
    'footer.copyright': '© 2026 WinProvision Store · Licença MIT · winprovisionstore.com.br',
    'footer.disclaimer': 'Sem telemetria. Código-fonte público no GitHub.'
  },

  'en': {
    'skip': 'Skip to content',
    'nav.simulator': 'Simulator',
    'nav.screenshots': 'Screenshots',
    'nav.features': 'Features',
    'nav.cli': 'CLI',
    'nav.privacy': 'Privacy',
    'nav.faq': 'FAQ',
    'nav.download': 'Download',
    'header.github': 'GitHub',
    'header.themeToLight': 'Switch to light theme',
    'header.themeToDark': 'Switch to dark theme',
    'header.menu': 'Open menu',

    'hero.eyebrow': 'WINPROVISION STORE v2.0 · AVALONIA 12 + NATIVEAOT',
    'hero.title.a': 'Your entire Windows.',
    'hero.title.b': 'Provisioned in minutes.',
    'hero.subtitle': 'Multi-provider package manager, 7-step provisioning, autounattend.xml generator, Microsoft Office (ODT), offline ZIP bundles, and NativeAOT CLI — zero telemetry and MIT open source.',
    'hero.cta.download': 'Download for Windows',
    'hero.cta.try': 'Try in browser',
    'hero.cta.github': 'View on GitHub',
    'hero.meta': 'Windows 10 (1809+) & Windows 11 · x64 & ARM64 · MIT License · Zero telemetry',
    'hero.compare.dark': 'Dark Theme',
    'hero.compare.light': 'Light Theme',
    'hero.compare.caption': 'Drag the handle to compare the real WinProvision Store 2.0 themes (Avalonia 12 + Mica).',
    'hero.copy': 'Copy',
    'hero.copied': 'Copied!',

    'facts.providers': 'Built-in providers',
    'facts.aot': 'GUI & CLI compiled',
    'facts.stepsValue': '7 steps',
    'facts.steps': 'Provisioning steps',
    'facts.telemetry': 'Telemetry or ads',
    'facts.license': 'Open source',

    'sim.eyebrow': 'INTERACTIVE EXPERIENCE',
    'sim.title.a': 'Try it',
    'sim.title.b': 'right in your browser.',
    'sim.desc': 'Browse tabs, queue packages in the live parallel operations panel, build a declarative profile, or generate Office XML — nothing touches your PC.',
    'sim.cliBadge': 'Equivalent CLI',

    'shots.eyebrow': 'REAL v2.0.0 SCREENSHOTS',
    'shots.title.a': 'Inside',
    'shots.title.b': 'WinProvision Store.',
    'shots.desc': 'Real captures of the new Avalonia 12 desktop interface with native Windows 11 Mica styling, high contrast, and keyboard navigation.',
    'shots.expand': 'Expand screen',

    'feat.eyebrow': 'COMPLETE ECOSYSTEM',
    'feat.title.a': 'Seven providers.',
    'feat.title.b': 'One control center.',
    'feat.desc': 'From instant package discovery to offline air-gapped deployment, every module is strictly isolated, auditable, and memory-conscious.',

    'bento.queue.title': 'Parallel queue (1–20) & MSI locks',
    'bento.queue.desc': 'Run up to 20 concurrent operations with live reordering, Global\\_MSIExecute mutex awareness, and Restart Manager locking-process detection.',
    'bento.prov.title': '7-step provisioning + autounattend.xml',
    'bento.prov.desc': 'Declarative v2 profiles with strict validation, allowlisted Appx cleanup, Machine/User tweaks, SetupComplete, FirstLogon, and zero-touch ISO/USB media.',
    'bento.offline.title': 'Offline ZIP bundles & LAN P2P (LocalSend v2)',
    'bento.offline.desc': 'Export .ubundle collections into self-contained SHA-256 verified ZIPs or share installers across your LAN via multicast — off by default.',
    'bento.leftovers.title': 'Smart uninstall & leftover cleanup',
    'bento.leftovers.desc': 'Handles NSIS, InstallShield, Wise, and Squirrel installers, verifies registry removal, and selectively cleans folders, shortcuts, services, and tasks.',
    'bento.ext.title': '7 optional on-demand extensions',
    'bento.ext.desc': 'Enable only what you need: Windows Update, Drivers, Agent Skills, Git Repositories, Provisioning, LAN, and Microsoft Office via official ODT.',
    'bento.perf.title': 'NativeAOT + EcoQoS, zero daemon',
    'bento.perf.desc': 'Instant startup without JIT, source-generated JSON, conservative GC, and native Windows Task Scheduler — no hidden background service.',

    'cli.eyebrow': 'SAME POWER IN THE TERMINAL',
    'cli.title.a': 'winprovision CLI.',
    'cli.title.b': 'Fast and predictable.',
    'cli.desc': 'Compiled with .NET 10 NativeAOT, structured JSON output, PowerShell completion, line-by-line streaming, and standardized exit codes.',
    'cli.benefit1': 'Full --json envelope support for scripts and CI/CD pipelines.',
    'cli.benefit2': 'Optional local app channel (winprovision app) with no open network ports.',
    'cli.benefit3': 'Centralized elevation via WinProvision Elevator with batch UAC caching.',
    'cli.docs': 'Read full CLI reference',
    'cli.run': 'Run simulation',

    'sec.eyebrow': 'SECURITY & PRIVACY',
    'sec.title.a': 'Built to be',
    'sec.title.b': 'verifiable.',
    'sec.desc': 'Your data stays on your PC. Zero hidden telemetry, no trackers, and integrity checks at every step.',
    'sec.card1.badge': 'Zero tracking',
    'sec.card1.title': 'No telemetry or ads',
    'sec.card1.desc': 'The client never sends app inventories, settings, or logs to the maintainer. Network requests happen only on demand.',
    'sec.card2.badge': 'Mandatory SHA-256',
    'sec.card2.title': 'End-to-end integrity',
    'sec.card2.desc': 'Every binary in Tools/ and every MSI self-update requires a pinned SHA-256 hash verified before execution.',
    'sec.card3.badge': 'Windows DPAPI',
    'sec.card3.title': 'Protected credentials',
    'sec.card3.desc': 'Optional GitHub OAuth tokens and proxy secrets are encrypted per Windows user. LogSanitizer redacts sensitive patterns.',
    'sec.card4.badge': 'Centralized UAC',
    'sec.card4.title': 'Least privilege',
    'sec.card4.desc': 'Every privileged action routes exclusively through WinProvision Elevator. User-scope actions never prompt for admin.',
    'sec.link.privacy': 'Privacy policy',
    'sec.link.security': 'Security policy',
    'sec.link.notices': 'Third-party notices',

    'faq.eyebrow': 'FAQ',
    'faq.title.a': 'Quick',
    'faq.title.b': 'answers.',

    'dl.eyebrow': 'READY TO START',
    'dl.title': 'A new standard for managing Windows.',
    'dl.desc': 'Grab the latest release on GitHub Releases, verify the SHA-256 checksum, and get the Avalonia 12 GUI plus NativeAOT CLI ready on PATH.',
    'dl.cta.releases': 'View GitHub Releases',
    'dl.cta.source': 'Browse source code',
    'dl.reqs': 'Requirements: Windows 10 (1809+) or Windows 11 · x64 & ARM64 · MSI Installer (WiX Toolset 5)',
    'dl.note.prerelease': 'Version 2.0.0 is being prepared for its official GitHub Release.',

    'footer.tagline': 'Application manager and automated provisioning for Windows. Open source under the MIT License.',
    'footer.col.product': 'Product',
    'footer.col.docs': 'Documentation',
    'footer.col.project': 'Project',
    'footer.doc.gui': 'Desktop UI',
    'footer.doc.prov': 'Provisioning & Unattend',
    'footer.copyright': '© 2026 WinProvision Store · MIT License · winprovisionstore.com.br',
    'footer.disclaimer': 'Zero telemetry. Public source code on GitHub.'
  }
};

let currentLang = 'pt-BR';

export function getLang() {
  return currentLang;
}

export function t(key) {
  return translations[currentLang]?.[key] ?? translations['pt-BR'][key] ?? key;
}

export function applyLanguage(lang, { persist = true } = {}) {
  const next = lang === 'en' ? 'en' : 'pt-BR';
  currentLang = next;
  document.documentElement.lang = next;

  if (persist) {
    try { localStorage.setItem('winprovision-lang', next); } catch { /* noop */ }
  }

  document.querySelectorAll('[data-i18n]').forEach((el) => {
    const key = el.getAttribute('data-i18n');
    const val = translations[next]?.[key];
    if (val) el.textContent = val;
  });

  document.querySelectorAll('[data-i18n-aria]').forEach((el) => {
    const key = el.getAttribute('data-i18n-aria');
    const val = translations[next]?.[key];
    if (val) el.setAttribute('aria-label', val);
  });

  const langBtn = document.getElementById('lang-toggle');
  if (langBtn) {
    langBtn.textContent = next === 'pt-BR' ? 'EN' : 'PT';
    langBtn.setAttribute('aria-label', next === 'pt-BR' ? 'Switch to English' : 'Mudar para Português');
  }

  document.dispatchEvent(new CustomEvent('winprovision:langchange', { detail: { lang: next } }));
}

export function initLanguage() {
  let saved = 'pt-BR';
  try {
    const stored = localStorage.getItem('winprovision-lang');
    if (stored === 'en' || stored === 'pt-BR') saved = stored;
  } catch { /* noop */ }
  applyLanguage(saved, { persist: false });
}
