# Bandeja de Impressoras

Programa para Windows 10/11 que fica **só na bandeja do sistema** e abre a fila de impressão da sua impressora com um clique.

| Ação | O que acontece |
|---|---|
| **Clique esquerdo** no ícone | Abre direto a **fila de trabalhos** da impressora padrão. |
| **Clique direito** no ícone | Abrir a fila da padrão · **Trocar impressora padrão** (lista todas as impressoras instaladas) · **Iniciar com o Windows** · **Verificar atualizações** · Sair |
| **Primeira execução** | Pergunta qual impressora será a padrão e salva a escolha. |
| **Impressora salva sumiu** | Espera até 30 segundos, porque no logon as impressoras de rede podem demorar a aparecer. Se ela não voltar, avisa e pede outra. O programa continua funcionando mesmo se você cancelar. |
| **Programa aberto de novo** | Se ele já está na bandeja, mostra um balão apontando para o ícone em vez de abrir uma segunda cópia. |
| **Verificar atualizações** | Consulta a última versão em [Releases](../../releases). Se houver uma mais nova, pergunta se pode baixar e instalar o `.msi`. O programa se fecha ao abrir o instalador, e o instalador o abre de novo ao terminar. |
| **Aviso de atualização** | Quando você manda o aviso (veja [Avisar os usuários de uma versão nova](#avisar-os-usuários-de-uma-versão-nova)), cada computador confere no GitHub se a versão é mesmo mais nova e mostra o balão *"Clique aqui para atualizar"*. O item do menu passa a ser **Atualizar para a versão x.y.z**. |
| **Toda vez que o programa abre** | Remove a impressora virtual **OneNote (Desktop)**, se ela estiver instalada. Com "Iniciar com o Windows" ligado, isso acontece a cada logon. |

> **Padrão do programa e padrão do Windows andam juntas.** A impressora escolhida no programa vira a padrão do Windows, e o programa desmarca "Deixar o Windows gerenciar minha impressora padrão". Se o usuário trocar a padrão nas Configurações do Windows, o programa adota a nova impressora em até 2 segundos. Se a opção "Deixar o Windows gerenciar" for marcada de novo, o programa a desmarca e reaplica a padrão dele.

O topo do menu do clique direito mostra a versão instalada.

## Instalação

Baixe o **`BandejaImpressoras-x.y.z.msi`** em **[Releases](../../releases)** e dê dois cliques nele.

É um instalador padrão do Windows (Windows Installer). Não precisa de administrador nem de runtime, porque o .NET Framework 4.8 já vem no Windows 10/11. O instalador:

- instala o programa em `C:\Atlas\bandeja-impressoras`, criando a pasta se ela não existir;
- liga **Iniciar com o Windows**;
- remove a impressora virtual **OneNote (Desktop)**, se ela existir (se faltar permissão, a instalação continua e a impressora fica);
- abre o programa ao terminar.

Para não iniciar com o Windows, desligue pelo menu do clique direito. Essa escolha fica salva e é mantida nas atualizações e reinstalações.

O programa aparece em *Configurações › Aplicativos › Aplicativos instalados*, de onde é desinstalado. Para atualizar, use **Verificar atualizações** no menu ou instale o `.msi` da versão nova: ele fecha o programa e substitui a versão anterior.

### Avisar os usuários de uma versão nova

O programa não procura atualizações sozinho. Depois de publicar a release no GitHub, rode:

```powershell
powershell -ExecutionPolicy Bypass -File tools\avisar-atualizacao.ps1
```

Os computadores com o programa aberto recebem o aviso na hora. Quem estiver com o computador desligado recebe ao abrir o programa, se for nas 12 horas seguintes. Depois disso, só pelo menu **Verificar atualizações**.

Para não sobrecarregar o GitHub, cada computador espera até 1 minuto, em um tempo sorteado, antes de conferir a versão.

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

Tudo usa APIs nativas do Windows, sem software de terceiros (o único serviço externo, além do GitHub, é o ntfy.sh para os avisos):

- **Listagem:** `EnumPrinters` (winspool.drv), nível 4, com impressoras locais e conexões de rede. O nível 4 só lê o registro, então não trava quando uma impressora de rede está desligada.
- **Padrão do Windows:** `SetDefaultPrinter` (winspool.drv), mais o valor `LegacyDefaultPrinterMode = 1` em `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Windows`, que é a opção "Deixar o Windows gerenciar minha impressora padrão" desmarcada.
- **Fila:** `rundll32 printui.dll,PrintUIEntry /o /n "<impressora>"` abre a janela nativa "Ver o que está sendo impresso".
- **Sincronização com o Windows:** a cada 2 segundos, o programa compara a padrão do Windows (`GetDefaultPrinter`) com a dele. Isso custa só duas leituras do registro.
- **Configuração:** `C:\Atlas\bandeja-impressoras\config.json`. As versões até a 1.0.7 usavam `%APPDATA%\BandejaImpressoras\config.json`, e esse arquivo é migrado automaticamente na primeira abertura.
- **Log:** `C:\Atlas\bandeja-impressoras\log.txt`. Registra início, impressoras encontradas, trocas de padrão e erros. Ao passar de 1 MB, o conteúdo vai para `log.anterior.txt`. A desinstalação mantém `config.json` e `log.txt`, para uma atualização não perder a escolha.
- **Iniciar com o Windows:** atalho `Bandeja de Impressoras.lnk` na pasta Inicializar do usuário (`shell:startup`). O instalador cria o atalho, a não ser que `config.json` registre que o usuário o desligou (`"iniciarComWindows": false`). O desinstalador apaga o atalho.
- **Atualizações:** `https://api.github.com/repos/jozielalencar/bandeja-impressoras/releases/latest`, comparando a tag da release com a versão instalada. O `.msi` é baixado para `%TEMP%\BandejaImpressoras` e só é aberto, com `msiexec /i`, se o SHA-256 for igual ao informado pelo GitHub. Se o GitHub não informar o SHA-256, o programa oferece apenas abrir a página de download.
- **Avisos de atualização:** o programa mantém uma conexão aberta com o serviço gratuito [ntfy.sh](https://ntfy.sh), no tópico definido em `AvisoAtualizacao.Topico` (o mesmo de `tools\avisar-atualizacao.ps1`). Não há consultas periódicas: o ntfy.sh só manda um sinal de vida a cada 45 segundos. Se a internet cair ou um firewall bloquear `ntfy.sh`, o programa tenta de novo, esperando cada vez mais (até 10 minutos), e registra o erro no log uma vez só. O texto do aviso é ignorado e funciona apenas como gatilho. O programa só oferece a versão publicada nas Releases do GitHub, então quem descobrir o nome do tópico consegue no máximo disparar uma conferência à toa. Para conferir, o programa lê o redirecionamento de `github.com/.../releases/latest`, sem usar a API do GitHub, que permite só 60 consultas por hora por IP.

Todo o código está em [`src/BandejaImpressoras/Program.cs`](src/BandejaImpressoras/Program.cs).

## Compilar

Requer o [.NET SDK](https://dotnet.microsoft.com/download) (6 ou superior). O [WiX Toolset 5](https://wixtoolset.org/), que gera o `.msi`, é baixado automaticamente pelo NuGet.

```powershell
.\build.cmd 1.0.0
```

O resultado fica em `dist\BandejaImpressoras-1.0.0.msi`. O instalador está definido em [`installer/Package.wxs`](installer/Package.wxs).

> Se a compilação falhar com "não foi possível copiar ... withSupportedRuntime.config", o caminho da pasta é longo demais (mais de 260 caracteres). Clone o repositório em um caminho mais curto, como `C:\src`.

## Publicar uma versão

O GitHub Actions compila a cada push. Ao enviar uma tag `v*`, ele também cria a Release com o `.msi`:

```powershell
git tag v1.0.1
git push origin v1.0.1
```
