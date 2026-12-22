# Taskbar Studio

App desktop para personalizar a barra de tarefas do Windows 11.

**Executável:** `dist\TaskbarStudio.exe` (não precisa instalar nada: usa o .NET Framework 4.8, que já vem no Windows).

## O que dá para fazer

| Página | Opções |
|---|---|
| **Aparência** | Formato: barra inteira ou **dock estilo Mac** (só do tamanho dos ícones, flutuando, cantos arredondados, relógio em um dock separado ou escondido) · fundo da barra: padrão do Windows, transparente, cor (com opacidade) ou acrílico · paleta de cores e seletor livre · visual diferente quando há janela maximizada · modo claro/escuro, transparência e cor de destaque do Windows · pré-visualização ao vivo |
| **Layout** | Posição (embaixo, em cima, laterais) · alinhamento · ocultar automaticamente · tamanho da barra · botões menores · agrupamento · opções para vários monitores |
| **Itens da barra** | Pesquisa (oculta, ícone, ícone e rótulo, caixa) · Visão de Tarefas · Widgets · data e hora · segundos no relógio · canto "mostrar área de trabalho" · selos · piscar · compartilhar janela · "Finalizar tarefa" |
| **Perfis e estilos** | 7 estilos prontos (inclui "Dock") · salvar, aplicar, exportar e importar perfis · restaurar a configuração original |
| **Configurações** | Iniciar com o Windows · minimizar para a bandeja · reiniciar o Explorer |

O ícone na bandeja (perto do relógio) troca o efeito, liga o modo dock e aplica estilos sem abrir a janela.

## Como funciona

- **Efeitos de fundo** (transparente, cor, acrílico): aplicados ao vivo na janela da barra pela API de composição do Windows e reaplicados continuamente, porque o Explorer volta ao visual padrão em vários momentos. Por isso o app continua rodando na bandeja. Ao sair, a barra volta ao padrão.
- **Layout, itens e cores**: nas versões atuais do Windows 11 a barra **não lê mais** os valores antigos do registro (`TaskbarAl`, `SearchboxTaskbarMode` etc.); quem manda é o app Configurações. O Taskbar Studio aplica essas opções **pelo próprio Configurações**, via automação de interface (os mesmos IDs usados por leitores de tela). A janela do Configurações abre fora da tela por um instante e é fechada no fim. Se ela já estava aberta, o app só navega nela e não a fecha. Em Windows mais antigos, se o Configurações não tiver a opção, o app grava o valor no registro.
- **Modo dock**: o app lê pela automação de interface onde estão os ícones e o relógio na barra, recorta a janela da barra nesse formato (`SetWindowRgn`, o resto vira área livre e os cliques passam para trás) e desenha logo abaixo dela uma janela transparente com o fundo arredondado (cantos suaves, borda e sombra). O dock acompanha quando apps abrem e fecham, some junto com a barra escondida e some em apps de tela cheia.
- **Ocultar automaticamente**: API oficial `SHAppBarMessage`.
- **Backup**: na primeira leitura das configurações do Windows (ao abrir Layout ou Itens), o app salva a configuração original em `%APPDATA%\TaskbarStudio\backup-original.ini`.

## Limitações conhecidas

- **Outro app pintando a barra** (TranslucentTB, TaskbarX, RoundedTB): os dois disputam o fundo da barra. O app avisa e oferece encerrar o outro.
- **Dock com TranslucentTB**: funciona junto se o TranslucentTB estiver em "Clear"; em outro estilo a barra inteira reaparece atrás do dock. O dock não tem desfoque (acrílico): o fundo é cor com opacidade.
- **Desfoque sem tom** não existe: no Windows 11 atual ele fica preto. Use **Acrílico** com opacidade baixa.
- Em versões de teste do Windows, várias mudanças seguidas às vezes deixam a barra sem o relógio ou a pesquisa até reiniciar o Explorer (botão na barra lateral do app). A configuração em si fica salva certinho.
- Opções de vários monitores ficam desativadas quando há só um monitor (o próprio Windows as desativa).

## Compilar

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Usa o `csc.exe` do .NET Framework 4.8 (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319`). Na primeira vez também gera o ícone em `assets\app.ico`. Gera em `dist\`: `TaskbarStudio.exe` (o app), `TaskbarStudio-Setup.exe` (instalador .exe) e `TaskbarStudio-<versão>.msi` (pacote MSI).

## Instalador

`dist\TaskbarStudio-Setup.exe` instala só para o usuário atual, sem pedir administrador:

- copia o app para `%LOCALAPPDATA%\Programs\Taskbar Studio`;
- cria atalho no Menu Iniciar e, se marcado, na área de trabalho;
- opcionalmente inicia com o Windows;
- registra em **Configurações > Aplicativos > Aplicativos instalados**, de onde dá para desinstalar.

Rodar o instalador de novo atualiza a versão instalada (ele fecha o app aberto antes de copiar). Ao desinstalar, a barra volta ao padrão e o app pergunta se apaga também as configurações e perfis em `%APPDATA%\TaskbarStudio`.

Opções de linha de comando: `/silent` (sem janelas), `/desktop` (atalho na área de trabalho), `/startup` (iniciar com o Windows). O desinstalador é `Desinstalar.exe /uninstall [/silent]`.

O instalador não tem assinatura digital: se você copiar para outro PC pela internet, o SmartScreen pode avisar "Editor desconhecido". Clique em **Mais informações > Executar assim mesmo**.

## Pacote MSI

`dist\TaskbarStudio-<versão>.msi` é gerado por `installer\BuildMsi.cs` direto pela API do Windows Installer (`msi.dll`) e pelo `makecab`, sem WiX. Também é por usuário e não pede administrador:

- instala em `%LOCALAPPDATA%\Programs\Taskbar Studio` (mude com `INSTALLDIR=...`; a pasta escolhida é lembrada para atualizar e desinstalar);
- atalho no Menu Iniciar e na área de trabalho (`DESKTOPSHORTCUT=0` para não criar);
- abre o app ao terminar quando instalado com duplo clique;
- uma versão nova substitui a anterior automaticamente (mesmo `UpgradeCode`);
- antes de instalar, atualizar ou remover, fecha o app aberto (`TaskbarStudio.exe --exit`), para a barra voltar ao normal; ao remover, também desliga o "iniciar com o Windows".

Exemplos:

```powershell
msiexec /i TaskbarStudio-1.1.0.msi /qn DESKTOPSHORTCUT=0
msiexec /x TaskbarStudio-1.1.0.msi /qn
```

Use o MSI **ou** o instalador .exe, não os dois: eles instalam na mesma pasta.

## Estrutura

```
src/Program.cs          entrada, instância única, tratamento de erros
src/MainUi.cs           janela, páginas, bandeja, perfis
src/MainWindow.xaml     interface (carregada em tempo de execução)
src/Tweaks.cs           catálogo de opções (IDs do Configurações + alternativa no registro)
src/SettingsBridge.cs   leitura/escrita pelo app Configurações (UI Automation)
src/AccentEngine.cs     efeitos ao vivo na barra
src/Dock.cs             modo dock (recorte da barra + fundo arredondado)
src/Native.cs           chamadas Win32
src/Store.cs            arquivos em %APPDATA%, estilos prontos, iniciar com o Windows
installer/Setup.cs      instalador e desinstalador (um exe só, com o app embutido)
installer/BuildMsi.cs   gerador do .msi (msi.dll + makecab)
```

## Licença

[MIT](LICENSE)
