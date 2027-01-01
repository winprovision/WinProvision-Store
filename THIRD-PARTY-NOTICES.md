# Avisos e Licenças de Terceiros (Third-Party Notices)

O código-fonte original do **WinProvision Store** é licenciado sob a **MIT License** (ver [LICENSE](LICENSE)).
Todo código adaptado de projetos da comunidade sob licença permissiva e todos os utilitários distribuídos na pasta `Tools/` mantêm seus direitos autorais, avisos e licenças originais conforme listado abaixo.

## 1. Código e Padrões Adaptados (Licenças Permissivas)

### UniGetUI (`Devolutions/UniGetUI` / `marticliment/UniGetUI`)

- **Copyright:** Copyright (c) 2025 Martí Climent — **MIT License**
- **Origem:** <https://github.com/Devolutions/UniGetUI/blob/main/LICENSE>
- **Escopo de reuso:** parsers de saída de CLI (`store.exe`, `winget.exe`, `choco.exe`), detecção de lock `Global\_MSIExecute` (`WindowsInstallerLock`), reconciliação ARP (registro `Uninstall`), cliente NuGet V3/V2, fluxos de reparo de gerenciadores, elevação, logs, consumo ocioso, notificações, opções de instalação, agendamento, backup GitHub/Gist, integridade de gerenciadores, provedor Installer Packages, PowerShell 5.x/7.x, interface Avalonia, diálogos e extensões. Todo arquivo C# que porta ou adapta algoritmos do UniGetUI preserva o cabeçalho de atribuição ao autor original.

Principais áreas e arquivos adaptados:

- **Núcleo, rede, elevação e diagnóstico:**
  - `src/Foundation/WinProvision.Core/WindowsApi/WindowsInstallerLock.cs` ← `UniGetUI.PackageEngine.Managers.WinGet/Helpers/WindowsInstallerLock.cs`.
  - `src/Foundation/WinProvision.Core/Storage/ArpRegistryReader.cs` ← `UniGetUI.PackageEngine.PackageManagerClasses/Manager/Helpers/ArpRegistryHelper.cs`.
  - `src/Foundation/WinProvision.Core/Storage/IgnoredUpdatesStore.cs` ← `IgnoredUpdatesDatabase`.
  - `src/Foundation/WinProvision.Core/WindowsApi/RestartManagerLockDetector.cs` ← `UniGetUI.PackageEngine.Operations/LockedFiles/RestartManager.cs` (reimplementado com CsWin32).
  - `src/Foundation/WinProvision.Core/WindowsApi/LockingProcessFinder.cs` ← `LockedFiles/LockingProcessFinder`, `LockingProcess` e `CloseLockingProcessesOperation`.
  - `src/Foundation/WinProvision.Core/WindowsApi/ProcessIdleResources.cs` e `src/Apps/WinProvision.Gui/Shared/IdleResourceGovernor.cs` ← `IdleMemoryTrimmer`, `MemoryTrimmer` e `BackgroundEfficiencyMode`.
  - `src/Foundation/WinProvision.Core/Diagnostics/AppLog.cs` e `AppendLogWriter.cs` ← `UniGetUI.Core.Logging.Logger`.
  - `src/Foundation/WinProvision.Core/Diagnostics/ManagerTaskLog.cs` ← `ManagerLogger` / `ProcessTaskLogger`.
  - `src/Foundation/WinProvision.Core/Download/InstallerFileNaming.cs` ← `UniGetUI.Core.Tools/InstallerFileNaming.cs`.
  - `src/Foundation/WinProvision.Core/Download/InstallerDownloadPolicy.cs` ← `UniGetUI.Core.Tools/InstallerDownloadLocation.cs`.
  - `src/Foundation/WinProvision.Core/Elevation/**` ← cache de permissão do elevador (`UniGetUI.Core.Tools/Tools.cs`), modo *piped* (`ElevatorTokenSwitchFallback.cs`), proibição de elevação e fluxo de direitos de administrador.
  - `src/Foundation/WinProvision.Core/Network/InternetConnectivity.cs` ← `UniGetUI.Core.Tools/Tools.cs` (`WaitForInternetConnection`, `HttpConnectivityCheck`).
  - `src/Foundation/WinProvision.Core/Network/ProxyRuntime.cs` ← desenho baseado em `SettingsEngine_Extras.GetProxyUrl/GetProxyCredentials` e `ProcessEnvironmentConfigurator.ApplyProxySettingsToProcess` (implementação própria com `HttpClient.DefaultProxy` e DPAPI).
- **Motor base, bundles e orquestração:**
  - `src/Foundation/WinProvision.Engine.Base/Parsing/ProgressLineCollapser.cs` ← `UniGetUI.PackageOperations/ProgressLineCollapser.cs`.
  - `src/Foundation/WinProvision.Engine.Base/Parsing/BoxDrawingTableParser.cs` ← `UniGetUI.PackageEngine.Managers.MicrosoftStore/MicrosoftStoreOutput.cs` (`ParseBoxTable` e helpers de tabela).
  - `src/Foundation/WinProvision.Engine.Base/Bundles/PackageBundleCodec.cs` ← esquema JSON `.ubundle` de `UniGetUI.PackageEngine.Serializable/SerializableBundle.cs` e `SerializablePackage.cs` (`export_version` 3, `InstallationOptions`, `Updates`, `incompatible_packages`). Apenas o formato de dados foi reproduzido.
  - `src/Foundation/WinProvision.Orchestration/OperationRun.cs` e `OperationHistory.cs` ← `UniGetUI.PackageOperations.AbstractOperation` e `OperationHistoryStore` (limite de 1000 registros).
  - `src/Foundation/WinProvision.Orchestration/OperationQueue.cs` ← `AbstractOperation` (fila, limite paralelo, prioridade de execução).
  - `src/Foundation/WinProvision.Orchestration/OperationDiagnostics.cs` e `src/Apps/WinProvision.Gui/Features/History/OperationActions.cs` ← explicações de falha e modos de repetição de `PackageOperation`.
  - `src/Foundation/WinProvision.Orchestration/RetryAfterRestartStore.cs` ← `Reboot/RetryAfterRestartStore` e `BootSession`.
  - Operações adicionais adaptadas: `DownloadOperation`, `Reboot/PendingRebootStore`, `SystemRestartService`, `SourceOperations`, fechamento de aplicativos em execução, reinstalação ao atualizar e remoção de versões anteriores.
- **Provedores:**
  - `src/Providers/WinGet/WinGet.Bootstrap/WinGetBootstrap.cs` ← `UniGetUI.PackageEngine.Managers.WinGet/WinGetRepair.cs`.
  - `src/Providers/WinGet/WinGet.Interop/WinRt/WinRtActivator.cs` ← `UniGetUI.WindowsPackageManager.Interop/WindowsPackageManagerElevatedFactory.cs`.
  - `src/Providers/MicrosoftStore/MicrosoftStore.Catalog/StoreCatalog.cs` ← `MicrosoftStoreOutput.cs` (`ParseShow`, `ParseKeyValues`).
  - `src/Providers/MicrosoftStore/MicrosoftStore.Catalog/StoreProductIdLookup.cs` ← `UniGetUI.PackageEngine.Managers.MicrosoftStore/Internal/MicrosoftStoreCatalog.cs`.
  - `src/Providers/MicrosoftStore/MicrosoftStore.Inventory/StoreInventory.cs` ← `MicrosoftStoreOutput.cs` (`ParseInstalled`, `ParseUpdates`).
  - `src/Providers/MicrosoftStore/MicrosoftStore.Inventory/InstalledAppxIndex.cs` ← `UniGetUI.PackageEngine.Managers.MicrosoftStore/Internal/InstalledAppxIndex.cs`.
  - `src/Providers/MicrosoftStore/MicrosoftStore.Installer/StoreOperationOutput.cs` ← `MicrosoftStoreOutput.cs` e `MicrosoftStore.cs` (códigos `0xC000013A`, `0x40010004` e `1067`).
  - `src/Providers/MicrosoftStore/MicrosoftStore.Installer/StoreStallWatch.cs` ← `WaitingStageRegex` e `OperationStallPolicy`/`WatchForStallAsync`.
  - Fixtures de `tests/WinProvision.Providers.Tests/MicrosoftStoreTests.cs` ← `UniGetUI.PackageEngine.Tests/Fixtures/MicrosoftStore/`.
  - `src/Providers/PowerShell/**` e `src/Providers/PowerShell7/**` ← `PowerShell.PrepareProcessEnvironment`, `WindowsPowerShellModulePath`, `PowerShellGetDependency`, `PowerShell7.InstalledListingCommand` e helpers `*PkgOperationHelper`. (O instalador do PowerShell 7.6.11 — MIT, Microsoft — é baixado do GitHub oficial com verificação SHA-256 e não é redistribuído.)
  - `src/Providers/InstallerPackages/**` ← `UniGetUI.PackageEngine.Managers.WinInstaller` e `UniGetUI.PackageEngine.Managers.Generic.InstallerFeeds` (mesmo formato de `index.json` e manifesto).
- **Plataforma e extensões:**
  - `src/Foundation/WinProvision.Contracts/Packages/InstallOptions.cs`, `src/Platform/Platform.InstallOptions/` (`EnvironmentVariableExpander.cs` e políticas de herança/saneamento) e formulários correspondentes ← `InstallOptions`, `InstallOptionsFactory`, `PackageOperation`, `InstallOptionsControl` e helpers `*PkgOperationHelper`.
  - `src/Platform/Platform.Notifications` e `src/Apps/WinProvision.Gui/Features/Notifications/OperationNotifier.cs` ← `WindowsAppNotificationBridge` e `AvaloniaOperationRegistry`.
  - `src/Platform/Platform.CloudBackup/` e página de backup ← `GitHubAuthService`, `GHAuthApiRunner`, `GitHubApiClient`, `GitHubCloudBackupService`, `LocalBackupManager`, `BackupViewModel` e `Backup.axaml`.
  - `src/Platform/Platform.Icons/PackageMediaDatabase.cs` ← `UniGetUI.Core.IconStore/IconDatabase.cs` e identificadores de `Package.GenerateIconId` (lê o esquema `screenshot-database-v2.json` sem embutir base externa).
  - `src/Foundation/WinProvision.Contracts/Health`, `src/Platform/Platform.ManagerHealth` e `src/Apps/WinProvision.Gui/Features/ManagerIntegrity` ← `ManagerHealth`, `ManagerHealthEvaluator`, `ManagerHealthStore`, `ManagerHealthViewModel` e `ManagerHealthPage`.
  - `src/Extensions/Extensions.GitRepositories/{GitError.cs,Services/GitRunner.cs,Operations/GitRepositoryService.cs}` e `src/Foundation/WinProvision.Contracts/Extensions/GitContracts.cs` ← `UniGetUI.Extensions.GitRepositories/`.
  - `src/Foundation/WinProvision.Core/WindowsUpdate/WindowsUpdateAgent.cs`, `src/Foundation/WinProvision.Contracts/Extensions/WindowsUpdateContracts.cs` e `src/Extensions/Extensions.Drivers/` ← `UniGetUI.Extensions.Drivers/`.
  - `src/Extensions/Extensions.AgentSkills/` ← `UniGetUI.Extensions.AgentSkills/` (`src/Languages/pt-BR/Modules/AgentSkills.json` adaptado de `Languages/lang_pt_BR.json`).
- **Interface gráfica (`src/Apps/WinProvision.Gui/`):**
  - Estilos, shell e controles base ← `src/UniGetUI.Avalonia/`: `Shared/Styles/{Styles.Common,Styles.ScrollBars,Styles.WindowsMica,Styles.Options}.axaml`, `Shared/Controls/{SvgIcon,StatusBadge,LinkTextBlock,ToolbarOverflowPanel,PackageRowControls}.cs`, `Shared/Controls/Settings/{SettingsCard,SettingsCards}.cs`, `Shared/Controls/{FilterPane,PageToolbar}.axaml`, `Shared/MarkupExtensions/TranslateExtension.cs`, `Shared/Converters/ScaleClampConverter.cs`, `Shell/{MainWindow,SidebarView}.axaml(.cs)`, `Shell/MainWindow.Modal.cs`, `Shell/ModalLayer.cs`, `Shell/OperationItemViewModel.cs`, `Shell/RenderingPolicy.cs`, `Shell/Navigation/NavigationDrag.cs`, `App.axaml(.cs)`, `Program.cs` e `app.manifest`.
  - Modelo e página base de pacotes: `Shared/ViewModels/PackagesPageViewModel.cs`, `Shared/Models/{PackageRow,ObservablePackageCollection,PageModels,PackageIcons,InstallOptionsStore,PackageLink}.cs`, `Shared/AbstractPackagesPage.axaml(.cs)` e `Shared/AbstractPackagesPage.DetailsPane.cs`, `Shared/Search/` e `Shared/Interfaces/PageInterfaces.cs`.
  - Páginas e diálogos de pacotes: `Features/Discover/{DiscoverSoftwarePage,PackageLinkOpener}.cs`, `Features/Updates/{UpdatesSoftwarePage,ManageIgnoredUpdatesDialog,UpdatesAutoInstaller,AutomaticQuit}.cs`, `Features/Installed/{InstalledSoftwarePage,InstalledPackagesService}.cs`, `Features/Bundles/{BundlesSoftwarePage,BundlesService,BundleImportFilter,BundleSecurityReportDialog,BundleInstallScript}.cs`, `Features/History/`, `Features/Managers/`, `Features/Manual/`, `Features/More/`, `Features/Shortcuts/{ShortcutVerdictStore,ShortcutManager,ManageShortcutsDialog,StartMenuFolderStore,StartMenuRelocator}.cs`, `Shared/Dialogs/{PackageDetailsView,InstallOptionsControl}.axaml(.cs)`, `Shared/Dialogs/{PackageDetailsViewModel,InstallOptionsViewModel,ModalDialog,OptionsSheet,OptionsTabControl,PackageFileActions}.cs`.
  - Configurações, bandeja e páginas relacionadas: `Features/Settings/` (incluindo `ExtensionsPage.axaml`, `NotificationsPage.axaml`, `SchedulerPage.axaml`, `ScheduledTaskViewModel.cs` e `ManageAutoUpdatesDialog.cs`), `Shared/Models/ManagerPreferencesStore.cs` e desenho de `Shell/{BackgroundHost,BackgroundMode}.cs` (inspirado em `Infrastructure/TrayService.cs`).
  - Casos de teste em `PackageLinkTests.cs` ← `UniGetUI.Tests/PackageLinkTests.cs`.

### Windows Package Manager (`microsoft/winget-cli`)

- **Copyright:** Copyright (c) Microsoft Corporation — **MIT License**
- **Origem:** <https://github.com/microsoft/winget-cli/blob/master/LICENSE>
- **Escopo de reuso:** tabelas oficiais de `HRESULT` (`0x8A1500XX`), contratos COM (`Microsoft.WindowsPackageManager.ComInterop`), semântica de opções de CLI e regras de seleção de instaladores.
  - `src/Providers/WinGet/WinGet.Interop/WinRt/WinRtActivator.cs` — assinatura de `WinGetServerManualActivation_CreateInstance` e CLSID de produção de `Microsoft.Management.Deployment.PackageManager` referenciados em `winget-cli/src/WinGetServer/WinGetServerManualActivation_Client.cpp` (reimplementado com ponteiros de função e vtable).
  - `src/Providers/WinGet/WinGet.Interop/WinGetReturnCodes.cs` ← tabela `returnCodes.md` (commit `000f6b55151cb0f1afd2933bb54c62a4724b9ca8`, 202 códigos `APPINSTALLER_CLI_ERROR_*`).
  - `src/Providers/WinGet/WinGet.Catalog/WinGetShowLabels.cs` ← textos `ShowLabel*` de `Localization/Resources/<idioma>/winget.resw` e `src/AppInstallerCLIPackage/Shared/Strings/en-us/winget.resw`.
  - `src/Providers/WinGet/WinGet.Bootstrap/WinGetReleasePins.cs` — fixa por SHA-256 os arquivos oficiais da release `microsoft/winget-cli` v1.30.320 (`DesktopAppInstaller_Dependencies.zip` e `Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle`), baixados em tempo de execução e não redistribuídos pelo repositório.
  - `src/Foundation/WinProvision.Engine.Base/Bundles/PackageBundleCodec.cs` — reproduz o esquema JSON público `winget export` 2.0 (`https://aka.ms/winget-packages.schema.2.0.json`) sem código copiado.
  - `src/Providers/WinProvisionCatalog/WinProvisionCatalog.Installer/CatalogInstallerSelector.cs` ← compatibilidade de arquitetura e idioma de `src/AppInstallerCommonCore/Manifest/ManifestComparator.cpp` e `src/AppInstallerCommonCore/Architecture.cpp` (commit `3cd30920bb9b603bf350f92ec8578a9be9d68543`).
  - `src/Providers/WinProvisionCatalog/WinProvisionCatalog.Installer/CatalogPackageInstaller.cs` ← códigos de retorno padrão (`GetDefaultKnownReturnCodes`) de `src/AppInstallerCommonCore/Manifest/ManifestCommon.cpp` e semântica de `AlreadyInstalled`/reinício de `src/AppInstallerCLICore/Workflows/InstallFlow.cpp` (commit `3cd30920bb9b603bf350f92ec8578a9be9d68543`).

### `unattend-generator` (`cschneegans/unattend-generator`)

- **Copyright:** Copyright (c) 2024-2026 Christoph Schneegans — **MIT License**
- **Origem:** <https://github.com/cschneegans/unattend-generator>
- **Escopo de reuso:** tabelas, scripts de apoio e lógica de geração do arquivo de resposta em `src/Extensions/Provisioning/Provisioning.Unattend/` (catálogos e comandos por estágio), catálogos de aplicativos removíveis, ícones da Área de Trabalho e pastas do Iniciar em `src/Foundation/WinProvision.Contracts/Provisioning/WindowsCatalogs.cs` e, adaptados para um Windows já instalado, os comandos e tarefas agendadas de `src/Extensions/Provisioning/Provisioning.Profile/` (`WindowsActions.cs`, `ProfileChanges.cs` e `Resources/`).

```text
MIT License

Copyright (c) 2024-2026 Christoph Schneegans

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### LocalSend — protocolo v2 (`localsend/protocol` / `localsend/localsend`)

- **Copyright:** autores do projeto LocalSend — **Apache License 2.0**
- **Origem:** <https://github.com/localsend/protocol> (especificação) e <https://github.com/localsend/localsend/blob/main/LICENSE>
- **Escopo de reuso:** somente a especificação do protocolo v2 (rotas `info`, `register`, `prepare-upload`, `upload`, `cancel`, anúncio UDP multicast `224.0.0.167:53317`, códigos de status e formato de `info`/manifesto). Nenhum código-fonte do LocalSend foi copiado: a implementação em `src/Extensions/Lan/Platform.LanDistribution/` (`Protocol/`, `Discovery/`, `Transport/`, `Server/`, `Client/`, `Storage/`) é própria em C# compatível com NativeAOT. As rotas `GET /seeds` e `GET /download?fileId=` são extensões próprias e nomes de arquivo com subpastas são recusados. A Apache-2.0 exige cópia integral da licença apenas na redistribuição de código do projeto, que não ocorre aqui; a atribuição fica registrada.

### `Devolutions.AgentSkills` (Vercel)

- **Origem:** `src/Vendor/Devolutions.AgentSkills/` ← `UniGetUI.AgentSkills` (`0.1.0`, `Devolutions/UniGetUI`, **MIT License**), sem alterações.
- **Copyright:** preserva **`Copyright (c) 2026 Vercel, Inc.`** (**MIT License**) conforme o arquivo `LICENSE` interno da pasta.

---

## 2. Bibliotecas NuGet e Ferramentas de Build

Gerenciadas centralmente em `Directory.Packages.props` (exceto pacotes exclusivos de teste):

- **`Avalonia`**, **`Avalonia.Desktop`**, **`Avalonia.Themes.Fluent`**, **`Avalonia.Fonts.Inter`** (`12.2.2`; a fonte **Inter**, usada na interface do WinPE, é **SIL Open Font License 1.1**, Rasmus Andersson) — **MIT License** — AvaloniaUI — <https://github.com/AvaloniaUI/Avalonia>
- **`Avalonia.Controls.DataGrid`** (`12.1.2`) — **MIT License** — AvaloniaUI — <https://github.com/AvaloniaUI/Avalonia.Controls.DataGrid>
  - *Nota:* `src/Apps/WinProvision.Gui/WinProvision.Gui.csproj` suprime `IL2104;IL3053` via `NoWarn` porque o pacote emite esses avisos de trimming/AOT durante a análise de terceiros; a compatibilidade é verificada na execução do binário NativeAOT.
- **`CommunityToolkit.Mvvm`** (`8.4.2`) — **MIT License** — .NET Foundation / Microsoft — <https://github.com/CommunityToolkit/dotnet>
- **`YamlDotNet`** (`18.1.2`) — **MIT License** — Copyright (c) Antoine Aubry e colaboradores — <https://github.com/aaubry/YamlDotNet>
- **`Microsoft.Windows.CsWin32`** (`0.3.382`, dependência de build com `PrivateAssets="all"`) — **MIT License** — Copyright (c) Microsoft Corporation — <https://github.com/microsoft/CsWin32>
  - Declarações nativas restritas a `src/Foundation/WinProvision.Core/NativeMethods.txt` (Restart Manager, `InternetGetConnectedState` e `SHQueryUserNotificationState`).
  - *Exceção documentada (`Shell_NotifyIconW`):* `Shell_NotifyIconW` e `NOTIFYICONDATAW` são declarados manualmente com `LibraryImport` em `src/Foundation/WinProvision.Core/WindowsApi/ShellNotificationSink.cs`, porque o CsWin32 não gera essas APIs para AnyCPU (`PInvoke005`). O layout segue `shellapi.h` (976 bytes em 64 bits) e é coberto por teste automatizado; nenhum código de terceiros foi copiado.
- **`Microsoft.WindowsPackageManager.ComInterop`** (`1.29.380`) — **MIT License** — Microsoft Corporation
- **`Microsoft.Windows.CsWinRT`** (`2.3.1`) — **MIT License** — Microsoft Corporation
- **WiX Toolset** (`WixToolset.Sdk`, `WixToolset.UI.wixext` e `WixToolset.Util.wixext` `5.0.2`, usados apenas para gerar o instalador em `installer/`) — **Microsoft Reciprocal License (MS-RL)** — <https://github.com/wixtoolset/wix>
- **`WixToolset.BootstrapperApplicationApi`** (`5.0.2`, inclui `mbanative.dll`) e o motor **WiX Burn** — **Microsoft Reciprocal License (MS-RL)** — <https://github.com/wixtoolset/wix>
  - **Redistribuídos** dentro de `WinProvision.Store-<versão>-x64-Setup.exe`, sem modificação. O código-fonte está no repositório oficial, na tag `v5.0.2`, e a licença em <https://github.com/wixtoolset/wix/blob/v5.0.2/LICENSE.TXT>.

---

## 3. Ícones e Recursos Visuais

- **Microsoft Fluent UI System Icons** (`microsoft/fluentui-system-icons`, pacote `@fluentui/svg-icons` `1.1.341`)
  - **Copyright:** Copyright (c) 2020 Microsoft Corporation — **MIT License**
  - **Origem:** <https://github.com/microsoft/fluentui-system-icons> (licença em `src/Platform/Platform.Icons/Assets/Icons/ui/LICENSE`; aviso em `ui/NOTICE.md`).
  - **Uso:** SVGs em `src/Platform/Platform.Icons/Assets/Icons/fluent/` (`mcp/` com `source-manifest.json` e SHA-256 por arquivo; `owner/` com ícones monocromáticos de `currentColor`), manifestos `icons.json`, `icons.schema.json`, `icon-sources.json` e `icon-manifest.json`, além dos ícones em `src/Apps/WinProvision.Gui/Assets/Symbols/` (com `LICENSE`). Embutidos em `WinProvision.Gui.csproj` como `AvaloniaResource` (`avares://WinProvision.Gui/Assets/Icons/fluent/...`).
  - `ui/actions/subtract.svg` e `ui/status/wifi-off.svg` são contornos dos glifos da fonte distribuída no pacote NuGet `FluentIcons.WinUI` `2.2.344` (<https://github.com/davidxuang/FluentIcons>, MIT), com os mesmos desenhos do Fluent UI System Icons.
  - Os SVGs `Assets/Symbols/open_folder.svg` e `clipboard_list.svg` provêm do UniGetUI (`src/UniGetUI.Avalonia/`, MIT, Copyright (c) 2025 Martí Climent).
- **GitHub Octicons** (`primer/octicons`)
  - **Copyright:** Copyright (c) GitHub Inc. — **MIT License**
  - **Origem:** <https://github.com/primer/octicons>
  - **Uso:** marca `mark-github` exibida na página Conta (`src/Apps/WinProvision.Gui/Features/Account/AccountView.axaml`).
- **Ícones próprios de provedor**
  - `src/Platform/Platform.Icons/Assets/Icons/brands/` (`chocolatey.svg`, `msstore.svg`, `powershell.svg`, `winget.svg`), `Assets/Acessorios/caixa-generica.svg` e `installer/assets/package-logo.png`: arte própria do projeto, licenciada junto com o **WinProvision Store** (MIT). Não são logotipos oficiais dos produtos; os nomes Chocolatey, WinGet, PowerShell e Microsoft Store pertencem aos respectivos titulares.

---

## 4. Ferramentas Isoladas em `Tools/` (Agregação de Binários)

Cada utilitário de terceiro reside exclusivamente em `Tools/<nome>/` com seu próprio arquivo `LICENSE` / `LICENSE.txt` e manifesto `tool.json` (versão, URL oficial e hash SHA-256 conferido contra `ToolPins.cs`):

- **`Tools/gsudo/`** — `WinProvision Elevator.exe` v`2.6.1.2`, fork <https://github.com/winprovision-services/gsudo> baseado no upstream `gerardog/gsudo` v2.6.1 (Gerardo Grignoli), **MIT License**. SHA-256 `806c1160adcc50f168dd9037880a593d12aace9601206368368b8288689238e0` declarado em `Tools/gsudo/tool.json` e conferido contra o binário.
- **`Tools/winget-com/`** — `Microsoft.Management.Deployment.InProc.dll` e `WindowsPackageManager.dll` (`Microsoft.WindowsPackageManager.InProcCom` `1.29.380`), **MIT License**. Origem: <https://www.nuget.org/packages/Microsoft.WindowsPackageManager.InProcCom/1.29.380>. Avisos em `Tools/winget-com/NOTICE.txt`.
- **`Tools/winget-interop/`** — `winrtact.dll` (`Microsoft.WinGet.Client` `1.29.380`), **MIT License**. Origem: <https://www.powershellgallery.com/packages/Microsoft.WinGet.Client/1.29.380>. Avisos de terceiros incorporados pela Microsoft registrados em `Tools/winget-interop/NOTICE.txt`.
- **`Tools/pinget/`** — `Devolutions/pinget` v`0.15.0` (`pinget.exe` `win-x64` e `win-arm64`, assets oficiais `pinget-windows-x64.zip` e `pinget-windows-arm64.zip`), **MIT License**. `LICENSE.txt` original e SHA-256 registrados em `Tools/pinget/tool.json`.
- **`Tools/aria2/`** — `aria2c.exe` `1.37.0` (`aria2/aria2`, release <https://github.com/aria2/aria2/releases/tag/release-1.37.0>, asset oficial `aria2-1.37.0-win-64bit-build1.zip`), **GPL-2.0-or-later**. `LICENSE.txt` (GPL-2.0 integral) e SHA-256 registrados em `Tools/aria2/tool.json`.
  - *Nota de conformidade MIT + GPL-2.0:* `aria2c.exe` nunca é linkado estática ou dinamicamente ao código do **WinProvision Store**. É distribuído sem modificações em subpasta isolada como *mera agregação* e invocado exclusivamente fora de processo (CLI / stdio / JSON-RPC), acompanhado da licença GPL-2.0 integral e referência oficial ao código-fonte da versão exata em `Tools/aria2/tool.json`.
- **`Tools/7zip-extra/`** — `7zr.exe` `24.09` (Igor Pavlov / 7-Zip Extra), **Domínio Público / BSD / LGPL-2.1+** (executável standalone não modificado invocado fora de processo). Origem: <https://www.7-zip.org/download.html> (`https://www.7-zip.org/a/7zr.exe`); licença oficial registrada em `Tools/7zip-extra/LICENSE.txt`.
