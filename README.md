<div align="center">

<img src="docs/banner.png" alt="Banner do VivoWave" width="100%" />

<br />

<img src="VivoWave/Assets/vivowave.png" width="84" height="84" alt="Logo do VivoWave" />

# VivoWave

**Central de controle, telemetria Win32 e gerenciamento de energia para notebooks ASUS no Windows 10 e Windows 11 que utilizam MyASUS.**

![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D6?style=for-the-badge)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4?style=for-the-badge)
![ASUS](https://img.shields.io/badge/ASUS-MyASUS%20%2F%20ATKACPI-00539B?style=for-the-badge)
![Versão](https://img.shields.io/badge/Vers%C3%A3o-1.0.1-0EA5E9?style=for-the-badge)
![Licença](https://img.shields.io/badge/Licen%C3%A7a-MIT-22C55E?style=for-the-badge)
![Driver](https://img.shields.io/badge/Sem-WinRing0-16A34A?style=for-the-badge)
[![VirusTotal](https://img.shields.io/badge/VirusTotal-0%2F53%20v1.0.1-16A34A?style=for-the-badge)](https://www.virustotal.com/gui/file/0ad986552db5bfc2df55936f2b8df86a11efbc259fbceec7c63a686cbc004de1)

[Baixar Instalador (v1.0.1)](https://github.com/welderporto/VivoWave/releases/download/v1.0.1/VivoWave-Setup-1.0.1.exe) · [Código-Fonte (.zip)](https://github.com/welderporto/VivoWave/releases/download/v1.0.1/VivoWave-1.0.1-source.zip) · [Release Oficial](https://github.com/welderporto/VivoWave/releases)

</div>

---

## Capturas de Tela

<table>
  <tr>
    <td align="center" width="50%">
      <strong>Painel Início (Tema Escuro)</strong><br />
      <img src="docs/screenshots/home-dark.png" alt="Início — Tema Escuro" />
    </td>
    <td align="center" width="50%">
      <strong>Painel Início (Tema Claro)</strong><br />
      <img src="docs/screenshots/home-light.png" alt="Início — Tema Claro" />
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <strong>Jogos &amp; Overlay de Métricas (OSD)</strong><br />
      <img src="docs/screenshots/games-dark.png" alt="Jogos & Overlay — Tema Escuro" />
    </td>
    <td align="center" width="50%">
      <strong>Periféricos ASUS &amp; Iluminação Aura</strong><br />
      <img src="docs/screenshots/peripherals-dark.png" alt="Periféricos ASUS — Tema Escuro" />
    </td>
  </tr>
</table>

---

## Compatibilidade com Notebooks ASUS (MyASUS)

O **VivoWave** foi projetado para substituir ou complementar os controles do **MyASUS** com leveza, trabalhando diretamente com o driver oficial **ASUS System Control Interface (`ATKACPI`)** e com APIs nativas Win32 de energia e telemetria do Windows. Na inicialização, o aplicativo identifica automaticamente o modelo do notebook, a versão da BIOS, o processador e os endpoints expostos pelo firmware.

| Linha ASUS | Processadores | Endpoint Térmico | Recursos Suportados | Observações |
| :--- | :--- | :--- | :--- | :--- |
| **ASUS Vivobook** | AMD Ryzen e Intel Core | `0x00110019` | Perfis da ventoinha, RPM em tempo real, 2ª ventoinha quando presente, limite de bateria, teclado retroiluminado, `Fn-Lock`, Splendid, Hz automático, EcoQoS, monitor externo e jogos | Modelo de referência testado em produção: **M1502YA** (Ryzen 7 5825U, BIOS 316) |
| **ASUS Zenbook** | AMD Ryzen e Intel Core | `0x00110019` | Perfis da ventoinha, RPM, limite de bateria, teclado retroiluminado (`0x00050021`), `Fn-Lock`, Splendid, pausa dos serviços do MyASUS e monitor externo | Suporte total aos controles padrão da interface `ASUS System Control Interface` |
| **ASUS ExpertBook / ProArt** | AMD Ryzen e Intel Core | `0x00110019` | Modos térmicos, proteção de bateria, perfis AC/DC, hibernação na bateria, modo Apresentação e tampa fechada | Controle completo sem conflitos quando os serviços residentes do MyASUS são pausados |
| **ASUS TUF Gaming / ROG** | AMD Ryzen e Intel Core | `0x00120075` | Detecção automática do endpoint `0x00120075` (Equilibrado, Silencioso e Desempenho/Turbo), 2ª ventoinha GPU (`0x00110014`), limite de bateria, Hz automático e jogos | Foco nos controles essenciais de energia e ventoinha sem depender de suítes pesadas |

> **Requisito base:** Windows 10/11 (64 bits) com o driver oficial **ASUS System Control Interface** instalado (o mesmo driver base utilizado pelo MyASUS). Em notebooks com processador **Intel**, o módulo opcional `PawnIO / RyzenSMU` é bloqueado automaticamente por segurança, mantendo 100% funcionais o **Modo Adaptativo**, os perfis de energia **Windows PPM** e os controles **ATKACPI**.

---

## Visão Geral dos Módulos

| Aba | Função Principal | Destaques |
| :--- | :--- | :--- |
| **Início** | Visão geral e atalhos rápidos | Medidores circulares (gauges), mini-gráficos (sparklines), selos de status ao vivo, RPM da CPU e GPU, troca da ventoinha e **Modo Economia Extrema / Apresentação em 1 clique** |
| **Desempenho** | Perfis automáticos AC / DC e GPU | Troca automática entre tomada e bateria para Overlay, Turbo (`PERFBOOSTMODE`), teto de frequência (`PROCFREQMAX`) e seletor de **Modo de GPU (Eco / Padrão / Otimizado / Ultimate)** em modelos dual-GPU |
| **Processador** | Ajuste térmico e estabilidade | Presets calibrados, Modo Adaptativo automático sem driver, diagnóstico de estabilidade e PawnIO SMU opcional (AMD) |
| **Ventoinha** | Controle e curva ao vivo | Seleção dos 3 modos oficiais do firmware, RPM da CPU e 2ª ventoinha GPU (`0x00110014`), gráfico ao vivo e alertas térmicos |
| **Bateria** | Longevidade e proteção S0 | Limite em 80% ou 100%, viagem 24h, reaplicação ao ligar, hibernação na bateria e leitura direta via `IOCTL_BATTERY` |
| **Jogos** | Identificador automático e Overlay | **Overlay de Métricas 2.0 (OSD)** em 5 modos (inclui **Completo** e **Personalizado** item a item), botão **Destravar para arrastar**, `1% Low`, `VRAM`, Clock real, SSD, Rede e varredura Steam/Epic/Riot/GOG/Xbox |
| **Histórico** | Gráficos e exportação CSV | Gráficos históricos locais e exportação diária para Excel em português do Brasil (`;` e `,`) |
| **Tela & Teclado** | Cor, Hz, Flicker-Free e teclas | Perfis Splendid, troca automática de Hz AC/DC, **Escurecimento Sem Cintilação (Flicker-Free)**, Overdrive do painel (`0x00050019`), Boot Sound (`0x00130022`), brilho do teclado (`0x00050021`), `Fn-Lock` e `Fn+F12` |
| **Periféricos** | USB HID ASUS & Aura RGB | Detecção e controle direto via USB HID (`HidSharp`) de **Mouses ROG/TUF** (DPI, polling rate, lift-off, RGB, bateria), **Teclados ROG** (Aura, bateria), **Headsets ROG** (EQ 10 bandas, sidetone, redução de ruído, ANC), receptor **ROG OMNI** e **Aura RGB do notebook** |
| **2º Plano** | Eficiência com `EcoQoS` | Aplicação individual ou automática do modo de eficiência do Windows 11 para reduzir aquecimento e consumo |
| **Atualizações** | Central de Atualizações | Status direto do VivoWave e da BIOS/Drivers oficiais ASUS com filtros, busca e explicação de cada pacote |
| **Configurações** | Preferências, backup e bandeja | Temas Claro/Escuro, ícone dinâmico na bandeja, backup `.json`, Modo Monitor Externo, Controle Completo e atalho para Atualizações |

---

## Detalhes das Funcionalidades

1. **Telemetria Win32 Direta (Zero Polling WMI Periódico):** leituras contínuas em segundo plano otimizadas com `GetSystemTimes` (uso da CPU), `CallNtPowerInformation` (frequência real), `IOCTL_BATTERY_QUERY_STATUS` / `IOCTL_BATTERY_QUERY_INFORMATION` (bateria, ciclos, tensão e potência) e contadores PDH nativos para temperatura ACPI, reduzindo o uso de CPU e alocações de memória.
2. **Automação de Tela e Hardware ASUS:** troca automática de taxa de atualização (Hz) entre tomada e bateria via `ChangeDisplaySettingsExW`, controle em 4 níveis do brilho do teclado retroiluminado (`0x00050021`) quando suportado pelo modelo e leitura automática da 2ª ventoinha GPU (`0x00110014`) em notebooks dual-fan.
3. **Modo Economia Extrema / Apresentação em 1 Clique:** ativa perfil silencioso, reduz consumo com `EcoQoS` em aplicativos de segundo plano e mantém a tela acesa durante apresentações, restaurando tudo automaticamente ao desativar.
4. **Ícone Dinâmico na Bandeja, Backup JSON e Verificador de Atualizações:** acompanhe a temperatura ou a carga da bateria diretamente perto do relógio, faça backup e restauração completa das configurações em `.json` e verifique novas versões no GitHub com 1 clique.
5. **Modo Monitor Externo (Tampa Fechada):** ativo por padrão nas Configurações. Detecta monitores externos conectados (HDMI, DisplayPort ou USB-C) via `QueryDisplayConfig` e, enquanto o notebook estiver na tomada, evita desligamento ou suspensão ociosa ao fechar a tampa, restaurando os valores originais ao desconectar o monitor ou entrar na bateria.
6. **Elevação Imediata de Administrador (UAC) e Controle Completo Reversível:** qualquer ação protegida solicita o UAC na hora e executa automaticamente ao reabrir na mesma aba, pausando apenas os serviços residentes do MyASUS e preservando o touchpad (`AsusPTPService`).
8. **Overlay de Métricas 2.0 (OSD) Sem Injeção, Personalizável e Arrastável:** calcula FPS, frametime e `1% Low` via ETW nativo (`Microsoft-Windows-DxgKrnl`) em 5 modos (`Leve`, `Padrão`, `Expandido`, **Completo** com tudo do PC e **Personalizado** com caixas de seleção individuais), leitura real de clock de boost, `iGPU/GPU`, `VRAM`, `RAM`, `SSD`, `Rede`, `Bateria` e botão **Destravar para arrastar** (além de `Ctrl+Shift+Alt + Mouse`).
9. **Verificador Oficial de BIOS e Drivers ASUS:** consulta diretamente os servidores oficiais da ASUS para o modelo do notebook, compara com os drivers locais via `cfgmgr32.dll` (ignorando bloatware) e oferece download oficial em 1 clique.
10. **Periféricos ASUS USB HID (Mouses, Teclados, Headsets & ROG OMNI):** comunicação USB HID direta com `VID 0x0B05` para ajustar bateria, DPI, polling rate, lift-off, iluminação Aura RGB, equalizador de 10 bandas, sidetone e ANC sem instalar Armoury Crate.
11. **Otimização de Memória RAM ao Minimizar:** libera o working set do processo (`SetProcessWorkingSetSize`) ao ocultar para a bandeja do sistema.

---

## Instalação (Recomendado)

1. Acesse a página de [Releases](https://github.com/welderporto/VivoWave/releases).
2. Baixe o instalador **[VivoWave-Setup-1.0.1.exe](https://github.com/welderporto/VivoWave/releases/download/v1.0.1/VivoWave-Setup-1.0.1.exe)**.
3. Execute o arquivo, confira o diagnóstico automático na lateral (modelo, driver `ATKACPI` e espaço livre), escolha a pasta se desejar, leia e aceite os **Termos de Uso e Política de Privacidade** e — em notebooks AMD Ryzen — responda sobre jogos com anti-cheat FACEIT para instalar o driver oficial assinado `PawnIO` (em processadores Intel, essa etapa é pulada automaticamente). O VivoWave também oferece desinstalação padrão em **Aplicativos Instalados** do Windows.

### PC recém-formatado (o que precisa instalar)

- **Não precisa instalar `.NET 8.0`:** o instalador `VivoWave-Setup-1.0.1.exe` já traz o runtime `.NET 8`, o `PawnIO` e o módulo `RyzenSMU.bin` embutidos. Em um Windows 10 ou Windows 11 (64 bits) recém-formatado, basta baixar e instalar diretamente.
- **Driver ASUS System Control Interface (`ATKACPI`):** único componente oficial da ASUS necessário para controlar ventoinha, limite de bateria em 80% e teclas `Fn`. Se você acabou de formatar o notebook e o Windows Update ainda não instalou esse driver, o próprio instalador do VivoWave detecta a ausência na tela inicial e mostra os links diretos para baixar no [Centro de Downloads da ASUS](https://www.asus.com/br/support/download-center/) ou pelo [MyASUS na Microsoft Store](https://www.microsoft.com/store/apps/9N7R5S6B0ZZH).

### Aviso do Windows Defender SmartScreen ("O Windows protegeu o computador")

Como o **VivoWave** é um projeto independente e gratuito de código aberto (sem certificado comercial pago de assinatura digital), o Microsoft Defender SmartScreen pode exibir o aviso de **Fornecedor desconhecido** ao executar o instalador pela primeira vez. Todo o código-fonte é público neste repositório e pode ser auditado ou compilado manualmente.

Para prosseguir com a instalação:
1. Na janela azul do Windows SmartScreen, clique em **Mais informações**.
2. Verifique o nome do arquivo (`VivoWave-Setup-1.0.1.exe`) e clique em **Executar assim mesmo**.

<table>
  <tr>
    <td align="center" width="50%">
      <strong>1. Clique em "Mais informações"</strong><br />
      <img src="docs/screenshots/smartscreen-1.png" alt="Windows SmartScreen — Mais informações" width="420" />
    </td>
    <td align="center" width="50%">
      <strong>2. Clique em "Executar assim mesmo"</strong><br />
      <img src="docs/screenshots/smartscreen-2.png" alt="Windows SmartScreen — Executar assim mesmo" width="420" />
    </td>
  </tr>
</table>

### Verificação de Segurança no VirusTotal (0 / 53 — v1.0.1)

O instalador oficial da versão **1.0.1** (`VivoWave-Setup-1.0.1.exe`) foi analisado por **53 antivírus** no VirusTotal com **0 detecções**.

- **SHA-256 (v1.0.1):** `0ad986552db5bfc2df55936f2b8df86a11efbc259fbceec7c63a686cbc004de1`
- **Relatório completo da v1.0.1:** [Abrir análise oficial no VirusTotal](https://www.virustotal.com/gui/file/0ad986552db5bfc2df55936f2b8df86a11efbc259fbceec7c63a686cbc004de1)

<p align="center">
  <img src="docs/screenshots/virustotal-audit.png" alt="VirusTotal — 0 de 53 detecções para VivoWave-Setup-1.0.1.exe" width="820" />
</p>

---

## Código-Fonte e Compilação Manual

### Requisitos (apenas para compilar o código-fonte manualmente)
- Windows 10 ou Windows 11 (x64)
- .NET 8.0 SDK (necessário somente para quem for editar e compilar o projeto; não é exigido pelo instalador pronto)

### Compilar o aplicativo
```powershell
dotnet build .\VivoWave\VivoWave.csproj -c Release
dotnet publish .\VivoWave\VivoWave.csproj -c Release -r win-x64 --self-contained true -o .\dist\app
```

### Gerar o instalador
Na raiz do repositório, execute no PowerShell:
```powershell
.\Build-Installer.ps1
```
O script publica o aplicativo, empacota os arquivos e grava o instalador em `dist\installer\VivoWave-Setup-1.0.1.exe`. Utilize `-Verify` para validar automaticamente as telas e a integridade do pacote, e `-Dotnet` se o SDK estiver fora do `PATH`.

O código-fonte completo empacotado também está disponível na aba **Releases** no arquivo `VivoWave-1.0.1-source.zip`.

---

## Lançamento Oficial

- **1.0.1:** correções pontuais.
  - Corrigida a janela vazia ao clicar em **Ativar Controle Completo** (e no aviso ao sair): os diálogos agora têm tamanho fixo e abrem centralizados na tela.
  - Proteção térmica de emergência e limites de temperatura da aba **Processador** ampliados de 88 °C para 95 °C (saída da proteção em 85 °C).
  - Potência contínua (STAPM) liberada até 30 W, potência média (Slow PPT) até 32 W, pico curto (Fast PPT) até 35 W e temperatura da carcaça até 60 °C na tomada (com aviso obrigatório de riscos a longo prazo, isenção de responsabilidade e registro do ID do dispositivo ao ultrapassar a faixa padrão segura; tampa fechada continua protegida).
  - Aba **Bateria** agora informa o motivo quando a carga está pausada pelo limite ou quando a bateria descarrega mesmo na tomada.
- **1.0.0:**
  - **Painel Início e Telemetria Win32 Direta:** medidores circulares (gauges), mini-gráficos (sparklines), selos ao vivo, suporte à 2ª ventoinha GPU (`0x00110014`), ícone dinâmico de temperatura ou bateria na bandeja do relógio e **Modo Economia Extrema / Apresentação em 1 clique** com `GetSystemTimes`, `CallNtPowerInformation`, `IOCTL_BATTERY_QUERY_STATUS` e PDH sem polling WMI periódico.
  - **Desempenho AC/DC & GPU:** perfis independentes na tomada e na bateria para Overlay do Windows, Turbo (`PERFBOOSTMODE`), teto de frequência (`PROCFREQMAX`) e seletor automático de **Modo de GPU (Eco / Padrão / Otimizado / Ultimate MUX)** em modelos dual-GPU.
  - **Ajuste do Processador:** presets calibrados, **Modo Adaptativo** sem driver, adaptação automática para tampa fechada e suporte opcional ao driver oficial assinado WHQL **PawnIO (`RyzenSMU.bin`)** em notebooks AMD Ryzen (com escolha guiada no instalador caso o usuário jogue com anti-cheat FACEIT e bloqueio automático em processadores Intel).
  - **Ventoinha & Proteção Térmica:** controle direto dos 3 modos oficiais ASUS (`0x00110019` em Vivobook/Zenbook/ExpertBook ou `0x00120075` em TUF/ROG), curva ao vivo, alerta de temperatura máxima / 0 RPM e redução térmica automática com tampa fechada (`NativeWindow` + `GUID_LIDSWITCH_STATE_CHANGE`).
  - **Bateria & Monitor Externo:** limite de carga em 80%, carga completa temporária de 24 horas, saúde e ciclos reais via `IOCTL_BATTERY`, hibernação automática na bateria e **Modo Monitor Externo (Tampa Fechada)** ativo por padrão na tomada.
  - **Overlay de Métricas 2.0 (OSD) & Identificador Automático de Jogos:** contador de FPS, frametime e `1% Low` via ETW nativo (`Microsoft-Windows-DxgKrnl`, zero injeção de DLL) em 5 modos incluindo **Completo (Tudo do PC)** e **Personalizado (Escolher itens)**, botão **Destravar para arrastar**, varredura de bibliotecas Steam/Epic/Riot/GOG/Xbox e regras por jogo.
  - **Tela, Teclado, Periféricos USB HID & EcoQoS:** troca automática de Hz AC/DC, Escurecimento Sem Cintilação (Flicker-Free OLED), ASUS Splendid, Overdrive (`0x00050019`), Boot Sound (`0x00130022`), brilho do teclado (`0x00050021`), `Fn-Lock`, suporte direto USB HID (`HidSharp`, `VID 0x0B05`) para mouses/teclados/headsets ROG/TUF, receptor ROG OMNI (`0x1ACE`) e Aura RGB interno, além de `EcoQoS` em segundo plano e histórico CSV local.
  - **Central de Atualizações & BIOS/Drivers ASUS:** atualização obrigatória com instalador direto em 1 clique no app e verificação em tempo real de BIOS e drivers oficiais ASUS comparados contra `cfgmgr32.dll`.
  - **Governança, Instalador e Segurança:** instalador em duas colunas (`780x520`) com `.NET 8` embutido, etapa integrada de **Termos de Uso e Política de Privacidade**, elevação obrigatória como **Administrador** (`requireAdministrator`), reativação segura dos serviços ASUS ao sair quando pausados, backup `.json` e envio opcional/sanitizado de logs anônimos de erro via HTTPS para servidores seguros somente-escrita.

---

## Referências Técnicas e Melhorias Inspiradas

O desenvolvimento do VivoWave contou com estudo técnico e inspiração direta nos seguintes projetos de código aberto e documentações oficiais:

- **G-Helper (`seerge` e colaboradores como `@IceStormNG`):** referência para comunicação `ASUS ATKACPI` (perfis térmicos, modos GPU Eco/MUX, bateria, Overdrive e Boot Sound), medidor de FPS por ETW `DxgKrnl`, protocolo da WebAPI oficial de BIOS/drivers ASUS e mapeamento dos protocolos USB HID de periféricos ROG/TUF.
  - Repositório: https://github.com/seerge/g-helper

- **Universal x86 Tuning Utility (UXTU) / AMD APU Tuning Utility (`JamesCJ60`):** referência técnica para calibração de processadores AMD Ryzen mobile (arquitetura Cezanne/Barcelo socket FP6), limites térmicos e energéticos (`Tctl`, `STAPM`, `Slow PPT`, `Fast PPT`) e segurança para plataformas de 15 W.
  - Repositório: https://github.com/JamesCJ60/Universal-x86-Tuning-Utility

- **PawnIO e PawnIO.Modules (`namazso`):** driver assinado WHQL compatível com VBS/HVCI adotado como alternativa moderna, isolada e opcional ao legado `WinRing0` para leitura e escrita segura no SMU da AMD (`RyzenSMU.bin`).
  - Site oficial: https://pawnio.eu
  - Driver PawnIO: https://github.com/namazso/PawnIO
  - Módulos oficiais (`RyzenSMU.bin`): https://github.com/namazso/PawnIO.Modules

- **WPF-UI (`lepoco`):** biblioteca de componentes nativos no padrão Fluent Design do Windows 11 (efeito Mica, suporte a tema claro/escuro e controles modernos).
  - Repositório: https://github.com/lepoco/wpfui

- **TaskScheduler Managed Wrapper (`dahall`):** biblioteca utilizada para gerenciar a tarefa agendada de inicialização automática com o Windows.
  - Repositório: https://github.com/dahall/TaskScheduler

- **Documentação Oficial Microsoft Windows Power Management / Win32 APIs:** referência para gerenciamento nativo de planos e perfis AC/DC (`powrprof.dll`, `CallNtPowerInformation`, `PERFBOOSTMODE`, `PROCFREQMAX`, `HIBERNATEIDLE`), telemetria Win32 (`GetSystemTimes`, `IOCTL_BATTERY_QUERY_STATUS`, PDH), monitores externos (`QueryDisplayConfig`, `ChangeDisplaySettingsExW`, `LIDACTION`, `UNATTENDSLEEP`, `SetThreadExecutionState`), modo de eficiência por processo (`EcoQoS` / `ProcessPowerThrottling`) e diagnóstico via Event Log.
  - Portal oficial: https://learn.microsoft.com/en-us/windows/win32/power/power-management-portal

---

## Créditos, Licença e Aviso Legal

- **Licença:** MIT — veja o arquivo [LICENSE](LICENSE).
- **Desenvolvimento e manutenção:** Welder Porto — https://github.com/welderporto/VivoWave
- **Agradecimentos:** aos autores e comunidades dos projetos `seerge` (G-Helper), `JamesCJ60` (UXTU / AMD APU Tuning Utility), `namazso` (PawnIO), `lepoco` (WPF-UI) e `dahall` (TaskScheduler).
- **Aviso legal:** o VivoWave é um projeto independente e de código aberto, sem qualquer vínculo, patrocínio ou afiliação oficial com a ASUS, AMD ou Microsoft.

---

## Versionamento

- `1.0.0`: lançamento oficial inicial.
- `1.0.1`: correções de diálogos, limites até 95 °C / 30 W / 32 W / 35 W / 60 °C com termo de responsabilidade e registro de dispositivo, e aviso de carga pausada.
- `1.1.0`, `1.2.0`, `1.3.0`, ...: novas funcionalidades, suporte expandido de hardware e melhorias maiores.
- `1.0.1`, `1.0.2`, ...: correções pequenas e ajustes pontuais.

## Segurança e Privacidade

- O aplicativo solicita elevação obrigatória de **Administrador** na inicialização para acessar sensores ACPI, perfis de ventoinha, controle térmico e Overlay ETW sem injeção de DLL, mantendo o **Modo Seguro** (MyASUS ativo) até que o usuário opte pelo **Controle Completo**. Quando os serviços da ASUS estiverem pausados, o fechamento do aplicativo exibe confirmação e os reativa automaticamente por segurança.
- O driver `WinRing0` não é utilizado; o controle avançado de SMU em processadores AMD Ryzen utiliza exclusivamente o driver oficial assinado WHQL `PawnIO` (compatível com HVCI), com escolha guiada durante a instalação caso o usuário utilize anti-cheat FACEIT.
- Durante a instalação (e revisável a qualquer momento em **Configurações**), o VivoWave apresenta os **Termos de Uso e Política de Privacidade**. Caso o usuário autorize o diagnóstico anônimo (pode ser alternado em 1 clique nas configurações), logs de erro sanitizados (sem nome de usuário nos caminhos), versão do app, modelo do notebook, BIOS, CPU e eventos de compatibilidade são enviados com segurança via HTTPS para servidores seguros somente-escrita (sem leitura externa por terceiros).
- **Política de Privacidade online:** https://vivowave.web.app/privacy.html

## Code signing policy

Free code signing provided by SignPath.io, certificate by SignPath Foundation

- **Authors:** Welder Porto (`@welderporto`)
- **Committers and reviewers:** Welder Porto (`@welderporto`)
- **Approvers:** Welder Porto (`@welderporto`)
- **Privacy Policy:** https://vivowave.web.app/privacy.html
