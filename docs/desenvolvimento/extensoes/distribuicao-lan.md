# Distribuição LAN (`Platform.LanDistribution`)

O módulo de distribuição em rede local implementa o **protocolo LocalSend v2** (HTTP e HTTPS em LAN). O recurso vem **desativado por padrão** e é restrito à rede local.

Para o guia de uso pela interface e CLI, consulte [Rede local (LAN)](../../uso/manutencao/rede-local-lan.md).

## Descoberta e rotas

- **Descoberta**: anúncio UDP multicast em **`224.0.0.167:53317`** com fallback HTTP em `/api/localsend/v2/register`.
- **Rotas suportadas** (prefixo `/api/localsend/v2`):
  - `/info` — metadados e capacidades do peer.
  - `/register` — registro direto de presença.
  - `/prepare-upload` — negociação de sessão e lista de arquivos.
  - `/upload` — transferência de conteúdo.
  - `/cancel` — cancelamento de sessão ativa.
  - `/download` — download sob demanda em modo Seed.
  - `/seeds` — extensão do **WinProvision Store** que expõe o catálogo de seeds disponíveis na rede local.

## Segurança e cache LAN

- **Proteção por PIN (`LanPinGuard`)**: quando um PIN é configurado, requisições sem PIN retornam `401`; após **3 tentativas inválidas** do mesmo endereço IP, o servidor passa a responder **`429`** até ser reiniciado.
- **Proteção contra *path traversal***: `LanProtocol.IsSafeFileName` recusa separadores de caminho, `..`, caracteres inválidos do Windows, espaços/pontos nas extremidades e nomes reservados (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`).
- **Integridade obrigatória**: todo arquivo transferido tem seu **SHA-256** verificado antes de ser aceito.
- **Cache LAN opcional (`ILanPeerCache`)**: quando habilitado (`lan.enabled`), está integrado ao `DownloadService` na composição da CLI (`CliComposition.cs`) para consultar seeds na rede local antes de baixar instaladores da internet.

Comandos disponíveis na CLI: `winprovision lan peers`, `winprovision lan serve`, `winprovision lan send` e `winprovision lan pull`.

## Referências

- [Guia de uso — Rede local (LAN)](../../uso/manutencao/rede-local-lan.md)
- [Referência da CLI](../../uso/cli/referencia-cli.md)
- [Política de Privacidade](../../../PRIVACY.md)
