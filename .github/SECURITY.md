# Segurança — WinProvision Store

Esta política cobre o aplicativo desktop (Avalonia 12) e a CLI `winprovision` do **WinProvision Store**.

## Relatar uma vulnerabilidade

Não publique detalhes exploráveis, provas de conceito perigosas, credenciais, dados pessoais ou arquivos maliciosos em issues públicas ou pull requests.

Para relatar uma vulnerabilidade de forma privada, utilize os avisos de segurança do repositório:

- <https://github.com/winprovision/WinProvision-Store/security/advisories>

Se precisar apenas abrir um pedido de contato reservado sem expor detalhes técnicos sensíveis, utilize o formulário de contato em `.github/ISSUE_TEMPLATE/contact.yml`.

Inclua no relato privado:

- Versão ou commit afetado (GUI ou CLI).
- Edição do Windows e arquitetura (`x64` ou `ARM64`).
- Pré-condições necessárias, impacto estimado e passos mínimos seguros para reprodução.

Aguarde a análise do mantenedor antes de divulgar detalhes técnicos sensíveis.

## Proteções do cliente

- **Conexões HTTPS:** downloads, consultas de catálogos, feeds de release e integrações GitHub utilizam HTTPS.
- **Verificação obrigatória de SHA-256 em `Tools/`:** os utilitários distribuídos em `Tools/` têm seus hashes fixados tanto nos manifestos `tool.json` quanto no código compilado (`src/Foundation/WinProvision.Core/Tools/ToolPins.cs`), impedindo a substituição silenciosa de binários.
- **Self-update MSI com SHA-256 obrigatório:** o atualizador do aplicativo (`Platform.AutoUpdate`) exige a validação do hash SHA-256 do instalador MSI antes de prosseguir com a atualização.
- **Proteção de tokens via Windows DPAPI:** credenciais opcionais do GitHub (OAuth Device Flow) e segredos de configuração são protegidos localmente com Windows DPAPI, vinculados à conta do usuário do Windows.
- **Elevação centralizada:** operações privilegiadas são executadas exclusivamente através de `WinProvision Elevator` via `IElevationService`, sem chamadas ad-hoc de elevação espalhadas pelos módulos.
- **Assinatura digital em Installer Packages e catálogo:** instaladores de fontes `installer` exigem assinatura digital válida por padrão (salvo exceção explícita por fonte configurada pelo usuário), e os metadados do Catálogo WinProvision são verificados por assinatura ECDSA P-256.
- **Redação de segredos em logs:** o `LogSanitizer` (`src/Foundation/WinProvision.Core/Diagnostics/LogSanitizer.cs`) remove padrões comuns de credenciais (`token`, `password`, `secret`, `api_key`, `Bearer`, tokens do GitHub) e caminhos de perfil (`C:\Users\<usuário>` → `%USERPROFILE%`) antes de exibir ou exportar textos.

> **Importante:** a verificação de integridade de um instalador não garante o comportamento do software de terceiro nem cobre necessariamente arquivos adicionais obtidos por ele após a execução. Revise o pacote e seu fornecedor antes de autorizar uma operação. Da mesma forma, a proteção DPAPI não impede acesso por código malicioso em execução sob os mesmos privilégios da sua conta do Windows.

## Dados de diagnóstico e logs

Logs e históricos podem conter nomes e identificadores de aplicativos, caminhos de sistema e mensagens emitidas por instaladores de terceiros. Embora o `LogSanitizer` oculte formatos comuns de credenciais e caminhos pessoais, essa filtragem pode não reconhecer todos os dados sensíveis. **Sempre revise arquivos de log e diagnóstico antes de compartilhá-los.**

Consulte também a política de privacidade em [PRIVACY.md](../PRIVACY.md).
