# Bandeja de Impressoras

Programa para Windows 10/11 que fica **só na bandeja do sistema** e abre a fila de impressão da sua impressora com um clique.

| Ação | O que acontece |
|---|---|
| **Clique esquerdo** no ícone | Abre direto a **fila de trabalhos** da impressora padrão. |
| **Clique direito** no ícone | Abrir a fila da padrão · **Trocar impressora padrão** (lista todas as impressoras instaladas) · **Iniciar com o Windows** · Sair |
| **Primeira execução** | Pergunta qual impressora será a padrão e salva a escolha. |
| **Impressora salva sumiu** | Espera até 30 segundos, porque no logon as impressoras de rede podem demorar a aparecer. Se ela não voltar, avisa e pede outra. O programa continua funcionando mesmo se você cancelar. |
| **Programa aberto de novo** | Se ele já está na bandeja, mostra um balão apontando para o ícone em vez de abrir uma segunda cópia. |
| **Toda vez que o programa abre** | Remove a impressora virtual **OneNote (Desktop)**, se ela estiver instalada. Com "Iniciar com o Windows" ligado, isso acontece a cada logon. |

> **Padrão do programa e padrão do Windows andam juntas.** A impressora escolhida no programa vira a padrão do Windows, e o programa desmarca "Deixar o Windows gerenciar minha impressora padrão". Se o usuário trocar a padrão nas Configurações do Windows, o programa adota a nova impressora em até 2 segundos. Se a opção "Deixar o Windows gerenciar" for marcada de novo, o programa a desmarca e reaplica a padrão dele.

O topo do menu do clique direito mostra a versão instalada.

## Instalação

Baixe o **`BandejaImpressoras-x.y.z.msi`** em **[Releases](../../releases)** e dê dois cliques nele.

É um instalador padrão do Windows (Windows Installer). Não precisa de administrador nem de runtime, porque o .NET Framework 4.8 já vem no Windows 10/11. O instalador:

- instala o programa em `C:\Atlas\bandeja-impressoras`, criando a pasta se ela não existir;
- remove a impressora virtual **OneNote (Desktop)**, se ela existir (se faltar permissão, a instalação continua e a impressora fica);
- abre o programa ao terminar.

"Iniciar com o Windows" fica desligado depois de instalar. Ligue pelo menu do clique direito.

O programa aparece em *Configurações › Aplicativos › Aplicativos instalados*, de onde é desinstalado. Para atualizar, basta instalar o `.msi` da versão nova: ele fecha o programa e substitui a versão anterior.

Instalação silenciosa (para scripts de logon, GPO ou ferramentas de distribuição):

```powershell
msiexec /i BandejaImpressoras-x.y.z.msi /qn
```

## Antivírus e SmartScreen

O executável não é assinado digitalmente.

- **SmartScreen:** só avisa sobre arquivos baixados da internet. Para distribuir internamente sem aviso, coloque o `.msi` em uma pasta compartilhada da rede (`\\servidor\apps\...`, usando o nome curto do servidor) ou desbloqueie-o depois de baixar: *Propriedades › Desbloquear*.
- **Antivírus corporativo:** a primeira versão instalava por scripts PowerShell, e o Advanced Threat Control do Bitdefender bloqueou o PowerShell por "comportamento suspeito" (`ATC.SuspiciousBehavior`). O instalador `.msi` não usa PowerShell. O antivírus também barra a gravação da entrada `BandejaImpressoras` em `HKCU\...\Run`, por isso "Iniciar com o Windows" usa um atalho na pasta Inicializar.

Se o ícone não aparecer, ele está em "ícones ocultos" (a setinha ^ da barra de tarefas). Para deixá-lo sempre visível, ative-o em *Configurações › Personalização › Barra de tarefas › Outros ícones da bandeja do sistema*.

## Como funciona

Tudo usa APIs nativas do Windows, sem software de terceiros:

- **Listagem:** `EnumPrinters` (winspool.drv), nível 4, com impressoras locais e conexões de rede. O nível 4 só lê o registro, então não trava quando uma impressora de rede está desligada.
- **Padrão do Windows:** `SetDefaultPrinter` (winspool.drv), mais o valor `LegacyDefaultPrinterMode = 1` em `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Windows`, que é a opção "Deixar o Windows gerenciar minha impressora padrão" desmarcada.
- **Fila:** `rundll32 printui.dll,PrintUIEntry /o /n "<impressora>"` abre a janela nativa "Ver o que está sendo impresso".
- **Sincronização com o Windows:** a cada 2 segundos, o programa compara a padrão do Windows (`GetDefaultPrinter`) com a dele. Isso custa só duas leituras do registro.
- **Configuração:** `C:\Atlas\bandeja-impressoras\config.json`. As versões até a 1.0.7 usavam `%APPDATA%\BandejaImpressoras\config.json`, e esse arquivo é migrado automaticamente na primeira abertura.
- **Log:** `C:\Atlas\bandeja-impressoras\log.txt`. Registra início, impressoras encontradas, trocas de padrão e erros. Ao passar de 1 MB, o conteúdo vai para `log.anterior.txt`. A desinstalação mantém `config.json` e `log.txt`, para uma atualização não perder a escolha.
- **Iniciar com o Windows:** atalho `Bandeja de Impressoras.lnk` na pasta Inicializar do usuário (`shell:startup`). O desinstalador apaga esse atalho.

Todo o código está em [`src/BandejaImpressoras/Program.cs`](src/BandejaImpressoras/Program.cs).

## Compilar

Requer o [.NET SDK](https://dotnet.microsoft.com/download) (6 ou superior). O [WiX Toolset 5](https://wixtoolset.org/), que gera o `.msi`, é baixado automaticamente pelo NuGet.

```powershell
.\build.cmd 1.0.0
```

O resultado fica em `dist\BandejaImpressoras-1.0.0.msi`. O instalador está definido em [`installer/Package.wxs`](installer/Package.wxs).

> Se a compilação falhar com "não foi possível copiar ... withSupportedRuntime.config", o caminho da pasta é longo demais (mais de 260 caracteres). Clone o repositório em um caminho mais curto, como `C:\src`.

### Testar a impressora padrão do Windows

Não teste pelo terminal de um app empacotado (MSIX), como o app desktop do Claude ou o Windows Terminal da Microsoft Store. O Windows dá a esses apps uma **cópia privada do registro do usuário (HKCU)**, e todo programa aberto por eles herda essa cópia. O resultado é um teste enganoso:

- um `reg add` ou `printui /y` rodado nesse terminal muda só a cópia, não o Windows de verdade;
- o programa aberto pelo instalador, pelo Explorer ou pela pasta Inicializar usa o registro real e não enxerga essa mudança;
- o mesmo programa aberto pelo terminal enxerga só a cópia e "corrige" algo que não existe no Windows real.

Para conferir o estado real, olhe em *Configurações › Bluetooth e dispositivos › Impressoras e scanners* ou use um terminal comum, como o `cmd.exe` aberto pelo menu Iniciar.

## Publicar uma versão

O GitHub Actions compila a cada push. Ao enviar uma tag `v*`, ele também cria a Release com o `.msi`:

```powershell
git tag v1.0.1
git push origin v1.0.1
```
