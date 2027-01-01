# Contexto do provisionamento

Resumo para retomar o trabalho em outra conversa: objetivo, decisões e estado na branch `feat/provisionamento-ecossistema`. É um retrato do commit `517b5c4f`; os guias continuam sendo a referência de comportamento ([uso](../uso/provisionamento/instalacao-automatizada-windows.md), [perfis](provisionamento/perfis-e-fases.md), [unattend e mídia](provisionamento/unattend-e-midia.md)).

## Objetivo

- Provisionamento previsível, simples e modular, para quem é de TI e para quem é amador.
- Referência de experiência: NTLite.
- Foco em melhorar o que já existe.

## Fluxo

1. O aplicativo gera a mídia com o que está nas abas.
2. O WinPE instala o Windows e copia a pasta `WinProvision\App\`.
3. O `autounattend.xml` cuida só da instalação e do OOBE.
4. No primeiro logon, o aplicativo é instalado, aplica a pasta e mostra o resumo.

## Decisões

- Quem aplica ajustes, programas e Office é o aplicativo, não o arquivo de resposta.
- A página Provisionamento tem quatro abas: **Configurações**, **Programas**, **Windows** e **Gerar mídia**.
- Programas **Online** é o padrão; **Offline** é uma opção.
- Conta local: a primeira é administradora e o Windows entra uma vez sozinho. Depois de um reinício, ele pede a senha.
- Numa conta comum, a preparação espera o logon de um administrador.
- O WinProvision não reinicia o computador sozinho: só pelo botão.
- Mídia da Microsoft com o `autounattend.xml` instala só o Windows; o aplicativo e o perfil não vão nela.
- A mídia WinPE exige UEFI.
- Interface em Avalonia, com Microsoft Fluent Icons.

## Código

- Último bloco de código: `[BLOCO-721]`, com 3373 testes aprovados.
- Sem pull request nem merge na `main`.
- A release 2.0.0 publicada é anterior a este trabalho: não aplica a pasta App. Para testar, gere o MSI desta branch.

## Testado em VM

- Windows 11: primeiro logon concluído com todos os itens, inclusive um teste completo com mídia online acompanhado pelo usuário.
- Windows 10 Pro: tela do primeiro logon, com código anterior ao ajuste de primeiro plano e do menu Iniciar.
- Mídia offline sem rede, no Windows 11: antes do `[BLOCO-721]` e com o teste de rede desmarcado à mão.

## Falta testar

- Computador físico, geração e boot por pendrive, Secure Boot em hardware real e drivers.
- Botões da aba **Gerar mídia** gerando a mídia até o fim.
- Queda de internet, falha de um pacote e nova tentativa (a retomada tem até 3 tentativas).
- Conta comum, Office e computador com chave OEM.
- **Aplicar neste PC agora**.
- Login automático numa VM sem a sessão avançada do Hyper-V.
- Reinício e segundo logon depois da limpeza do `StartShownOnUpgrade`.
- Tema claro, inglês e janela estreita.

## Falta fazer

- Mensagem de disco com tipo de mídia desconhecido: mostra o nome interno `allowUnknownMediaType` em vez do rótulo da tela e do que fazer.
- Imagem do Provisionamento no `README.md`: é anterior às quatro abas atuais.
- `Measure-Footprint.ps1`: `doctor --json` passou do limite de 35 MB (36,5 a 36,6 MB), sem linha de base comparável.
- Baixar o Windows 10 pelo aplicativo: o catálogo de download só tem Windows 11.
- Tela do primeiro logon: é a primeira versão.
- Merge e release.

## Estilo de trabalho

As regras estão em [AGENTS.md](../../AGENTS.md): português, blocos pequenos com um commit cada e prova do que foi testado.
