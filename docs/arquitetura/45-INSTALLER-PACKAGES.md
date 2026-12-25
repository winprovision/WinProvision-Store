# 45 — Installer packages (BLOCO-429)

Gerenciador `installer`: instala, atualiza e remove `.exe` e `.msi` que você ou sua empresa publica. Não traz catálogo próprio;
sem fontes cadastradas, não lista nada. Porte do UniGetUI (MIT), com o mesmo formato de manifesto e de índice.

## Fontes

| Tipo | Endereço | Como é lido |
| --- | --- | --- |
| Pasta | `C:\Instaladores` ou `\\servidor\apps` | Direto, até 3 níveis de subpasta. Arquivos com `uninst` no nome são ignorados. |
| Web | `https://…/pasta` ou `https://…/index.json` | Pelo `index.json`. `http` é recusado. |

- Interface: **Gerenciadores → Installer packages → Gerenciar fontes**.
- CLI: `winprovision source add --provider installer --name Empresa --url \\servidor\apps [--allow-unsigned]`,
  `source list --provider installer`, `source remove --provider installer --name Empresa`.
- Arquivos: `%LOCALAPPDATA%\WinProvision\installer-packages\` (`sources.json`, `receipts.json`, `cache\`).

## Publicar por https

`winprovision pkg-index <pasta>` grava o `index.json` com id, versão, tamanho e SHA-256 de cada instalador. Execute de novo a cada
mudança. Código de saída `4` quando algum arquivo foi ignorado (o motivo é mostrado).

## Manifesto opcional

Um `.json` com o mesmo nome do instalador (`app.exe` → `app.json`) completa o que o arquivo não informa:

```json
{
  "id": "Empresa.App",
  "name": "App",
  "version": "2.1",
  "installer": "nsis",
  "installArguments": "/S",
  "uninstallArguments": "/S",
  "uninstallKey": "ChaveNoRegistro",
  "displayName": "Nome em Aplicativos do Windows",
  "architectures": ["x64"],
  "scope": "machine",
  "customArguments": "/ALLUSERS",
  "successCodes": [7],
  "rebootCodes": [8]
}
```

`customArguments` vai sempre, com ou sem janela. `successCodes` e `rebootCodes` somam-se aos códigos padrão (BLOCO-463).

`installer` aceita `msi`, `inno`, `nsis`, `burn`, `installshield` e `exe`. MSI, Inno Setup, NSIS e WiX Burn têm parâmetros silenciosos
conhecidos. Os demais, numa pasta, aparecem sem instalação silenciosa: só instalam com a janela do próprio instalador (interface ou
`--interactive`), a menos que o manifesto traga `installArguments` (BLOCO-458). No índice web eles ficam de fora. Um `.msi` precisa ter os gabinetes embutidos.

## Reconhecer o instalado

Vale, nesta ordem: `uninstallKey`, códigos do MSI e o nome. Quando nada disso bate, o app guarda a entrada que a instalação feita
por ele criou no Windows, se for uma só (BLOCO-462). Programas instalados fora do app, ou antes disso, precisam de `uninstallKey`
ou `displayName` no manifesto.

## Segurança

1. O instalador é copiado ou baixado para uma pasta própria e fica preso contra gravação da conferência até o fim da execução.
2. Feed web: SHA-256 obrigatório no índice; caminhos do índice não saem do feed.
3. Pasta: confere se o arquivo copiado ainda é o pacote e a versão que foram listados.
4. Assinatura Authenticode válida exigida. "Permitir instaladores sem assinatura" vale por fonte e vem desligado.
5. Com a fonte inacessível, a última listagem mantém o estado dos instalados, mas nunca autoriza instalar.
6. Elevação só pelo WinProvision Elevator: MSI por máquina, `"scope": "machine"` ou instalador que a exige.

## Limites atuais

- O ícone declarado no índice ainda não é exibido, e `pkg-index` não extrai ícones.
- Perfis de provisionamento não aceitam pacotes deste gerenciador. Para instalar no provisionamento, use um
  [pacote offline](../blocos/distribuicao/49-BLOCOS-PACOTE-OFFLINE.md) com `offline install --phase`.
- O mesmo programa pode aparecer também na lista do WinGet.
