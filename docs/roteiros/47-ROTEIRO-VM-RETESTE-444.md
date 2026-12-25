# Roteiro de reteste em VM: Chocolatey e tela (BLOCO-444)

Continuação do [roteiro do BLOCO-442](46-ROTEIRO-VM-PROVISIONAMENTO-442.md). V1, V2 e a retomada do V3 já passaram e **não** precisam ser repetidos. Faltam:

- **R1**: repetir o V4 com a correção do Chocolatey (`[BLOCO-444]`, commit `e7f9f66`);
- **R2**: os quatro itens do V5 que ficaram sem confirmação.

Usa **uma** VM nova, `WP444-C`, com uma só instalação do Windows.

## Prompt para o Antigravity

```text
Você vai repetir a parte que faltou do teste em VM do WinProvision.Next. Trabalhe na raiz do repositório
C:\Users\Gabriel\Documents\WinProvision_Store\WinProvision.Next e responda sempre em português do Brasil.

Leia docs/roteiros/47-ROTEIRO-VM-RETESTE-444.md por inteiro e execute na ordem: Preparação, R1 e R2.

Regras:
1. É só teste. Não altere código, testes nem documentos do repositório, não faça commit nem push e não troque de
   branch. Isso vale mais que a regra de commit do CLAUDE.md. Se achar um defeito, descreva-o no relatório.
2. Crie e altere somente a pasta C:\VMs\wp-444 e a VM WP444-C. A única exceção é installer\artifacts, que o build
   do MSI recria. De C:\VMs\wp-442, só leia o lab.ps1. Não abra, ligue nem altere as outras VMs do PC.
3. Nunca rode "winprovision apply" sem --dry-run, nem o MSI, no Windows do PC. Só dentro da VM.
4. Não baixe nada de chocolatey.org no PC durante o teste: o PC e a VM usam o mesmo IP, e poucos pedidos bastam
   para bloqueá-lo por 1 hora.
5. Não marque um item como aprovado sem evidência (saída de comando, trecho de log ou captura de tela).
   "No geral deu certo" não é evidência: em R2, pergunte item por item e capture a tela de cada um.
6. Se algo falhar, colete as evidências e siga em frente. Não repita a instalação do Windows e não contorne a
   falha para o teste passar.
7. Se precisar de mim (tecla de boot, cliques dentro da VM), pare e diga exatamente o que fazer.
8. Não apague a VM no fim: desligue-a e pergunte.

Ao terminar, grave C:\VMs\wp-444\RELATORIO.md no modelo do roteiro e mostre um resumo: o que passou, o que falhou
e o que não foi verificado.
```

## O que falhou da primeira vez

O relatório atribuiu o `HTTP 429` a um limite temporário do servidor, sem defeito no app. O limite existe (cerca de 5 downloads por minuto do `chocolatey.nupkg`, com bloqueio do IP por 1 hora), mas era o app que o provocava: o aria2c fazia 6 pedidos num único download. Agora é um pedido só, sem aria2c, e um 429 não é repetido.

## Preparação

- [ ] `git log --oneline -20` contém `e7f9f66`, e `git status --short` não mostra mudanças em `src`.
- [ ] Há pelo menos 60 GB livres em `C:` e nenhuma VM ligada (`vmrun list`).
- [ ] `C:\VMs\wp-444` não existe. Se existir, pergunte antes de reaproveitar ou apagar.

Gere um MSI **novo**; o do primeiro teste não tem a correção:

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0
```

- [ ] A data do MSI é posterior a este build e o SHA-256 **não** é `92997e22a65b61849947ed69e40ea92debf812dccfe984f42cc79a386eda47ee`.

Crie o laboratório a partir do anterior, trocando só a pasta:

```powershell
$null = New-Item -ItemType Directory C:\VMs\wp-444; (Get-Content C:\VMs\wp-442\lab.ps1 -Raw).Replace('C:\VMs\wp-442', 'C:\VMs\wp-444') | Set-Content C:\VMs\wp-444\lab.ps1 -Encoding utf8BOM
```

Em **cada** janela nova do `pwsh`, na raiz do repositório, carregue com `. C:\VMs\wp-444\lab.ps1`. Depois monte a mídia:

```powershell
. C:\VMs\wp-444\lab.ps1; $Lab; New-Media
```

- [ ] `$Lab` mostra `C:\VMs\wp-444`.
- [ ] `Get-FileHash` do MSI em `C:\VMs\wp-444\midia\WinProvision` é igual ao de `installer\artifacts`.

`senha.txt`, `plano.json` e a mídia têm a senha descartável da VM. Não os copie para o repositório nem para o relatório.

## R1: Primeiro logon com internet

```powershell
New-TestVm 'WP444-C'; Vmrun start (Vmx 'WP444-C') gui
```

Se o `start` falhar com `There was an error in communication`, tente mais uma vez. Se o Workstation mostrar o aviso *side channel mitigations*, peça ao usuário para clicar em **OK**.

Na janela da VM, clique na tela e pressione uma tecla em `Press any key to boot from CD or DVD`, só na primeira partida. A instalação segue sozinha até a área de trabalho da conta `Admin`. Antes de o VMware Tools ser instalado, o `vmrun` não entra na VM. Repita a cada minuto ou dois, até o log mostrar `winprovision exit code`:

```powershell
Get-State 'WP444-C'
```

- [ ] `computador: WP-VM-442` e `msi exit code: 0`.
- [ ] `winprovision exit code: 0` (ou `3010`); 7-Zip, Notepad++ e jq: `True`.
- [ ] Depois de `Baixando chocolatey.nupkg 2.8.0...`, o log **não** mostra `Baixando via aria2c` nem `HTTP 429`, e o Chocolatey é instalado na primeira tentativa.
- [ ] O log **não** tem `No internet connection`; `tarefa:` e `pasta:` estão vazias.

Salve a saída em `C:\VMs\wp-444\evidencias\R1\state.txt`. Se ainda houver `HTTP 429`, confira que a mensagem explica o bloqueio e que houve **uma** tentativa só, e marque R1 como falhou: algum outro programa pode ter usado a cota do IP. Espere mais de 1 hora antes de concluir qualquer coisa sobre o servidor.

Com R1 terminado, guarde o estado: `Vmrun snapshot (Vmx 'WP444-C') instalado`.

## R2: Tela do app

Na mesma VM, sem reinstalar nada. Precisa de cliques: se você não controla a tela da VM, passe **um passo por vez** ao usuário, espere a resposta e capture a tela antes de seguir:

```powershell
function Save-Shot([string]$Item) { $null = New-Item -ItemType Directory -Force "$Lab\evidencias\R2"; Vmrun -gu Admin -gp $Senha captureScreen (Vmx 'WP444-C') "$Lab\evidencias\R2\$Item.png" }
```

Crie antes as duas pastas vazias de destino:

```powershell
Invoke-Guest 'WP444-C' 'New-Item -ItemType Directory -Force C:\Users\Public\M1, C:\Users\Public\M2 | Select-Object -ExpandProperty FullName'
```

Abra o **WinProvision Store** pelo menu Iniciar e vá em **Mais > Provisionamento**. **Não aplique nenhum perfil.**

### a) As escolhas sobrevivem ao fechar o app

1. Crie o perfil `Teste A`. Em **2. Instalação**, digite o nome de PC `PC-TELA`, desligue **Pular telas do OOBE** e, em **Gerenciar contas**, defina uma senha de teste. `Save-Shot a1-antes`.
2. Feche pelo menu **Mais > Sair do WinProvision Store**, abra de novo e volte ao `Teste A`, em **2. Instalação**. `Save-Shot a2-depois`.

- [ ] O nome de PC continua `PC-TELA`.
- [ ] **Pular telas do OOBE** continua desligado.
- [ ] A conta continua com senha definida.

### b) O nome não passa para outro perfil

1. Crie o perfil `Teste B` e abra **2. Instalação**. `Save-Shot b1`.
2. Volte ao `Teste A`. `Save-Shot b2`.

- [ ] `Teste B` não mostra `PC-TELA`.
- [ ] `Teste A` ainda mostra `PC-TELA`.

### c) Mesma pasta: não pergunta de novo

1. No `Teste A`, em **7. Revisar e Aplicar**, use **Preparar pendrive / pasta zero-touch** com `C:\Users\Public\M1`. Quando o app perguntar pelo instalador, escolha o MSI do DVD `WINPROVISION`, pasta `WinProvision`. `Save-Shot c1`.
2. Repita com a mesma pasta `M1`. `Save-Shot c2`.

- [ ] Na primeira vez, o app pergunta pelo instalador.
- [ ] Na segunda, não pergunta e a mídia é criada.

### d) Outra pasta, recusando a pergunta

1. Repita com `C:\Users\Public\M2` e **recuse** a pergunta do instalador. `Save-Shot d1`, com a mensagem visível.

- [ ] A mídia é criada mesmo assim.
- [ ] O app avisa que falta o instalador e diz para onde copiá-lo.

### Conferência em disco

```powershell
Invoke-Guest 'WP444-C' @'
foreach ($m in 'M1', 'M2') {
    $d = "C:\Users\Public\$m"
    "$m xml: " + (Test-Path "$d\autounattend.xml") + "  PC-TELA: " + [bool](Select-String -Path "$d\autounattend.xml" -Pattern 'PC-TELA' -Quiet -ErrorAction SilentlyContinue)
    "$m msi: " + ((Get-ChildItem "$d\WinProvision" -Filter *.msi -ErrorAction SilentlyContinue).Name -join ', ')
}
Get-ChildItem "$env:LOCALAPPDATA\WinProvision\ProvisioningProfiles" -Filter *.json | ForEach-Object { "$($_.Name): PC-TELA " + [bool](Select-String -Path $_.FullName -Pattern 'PC-TELA' -Quiet) }
'@ | Tee-Object C:\VMs\wp-444\evidencias\R2\disco.txt
```

- [ ] `M1` e `M2` têm `autounattend.xml` com `PC-TELA`; só `M1` tem o MSI.
- [ ] Só o perfil `Teste A` contém `PC-TELA`.

Desligue no fim: `Vmrun stop (Vmx 'WP444-C') soft`.

## Relatório

Grave `C:\VMs\wp-444\RELATORIO.md`:

```markdown
# Reteste em VM do BLOCO-444

Data, commit testado, SHA-256 do MSI, build do Windows.

| Item | Resultado (passou / falhou / não verificado) | Evidência |
|---|---|---|
| R1 Primeiro logon com internet | | |
| R2 a) Escolhas ao reabrir | | |
| R2 b) Outro perfil | | |
| R2 c) Mesma pasta | | |
| R2 d) Outra pasta, sem instalador | | |

## Falhas
Para cada uma: o que era esperado, o que aconteceu, o trecho do log e a causa provável (dizendo se é hipótese).

## Não verificado
Item e motivo.

## Observações
Qualquer passo feito à mão, repetido ou diferente do roteiro, e qualquer coisa estranha vista na tela.
```

## Limpeza

Só depois de o usuário confirmar: desligue as VMs, remova-as da biblioteca do Workstation e apague `C:\VMs\wp-444` e `C:\VMs\wp-442`.
