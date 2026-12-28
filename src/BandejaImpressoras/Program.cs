// Bandeja de Impressoras — ícone na bandeja do sistema para abrir a fila de impressão.
// Clique esquerdo: abre a fila de impressão da impressora padrão.
// Clique direito: trocar a impressora padrão, iniciar com o Windows, verificar atualizações, sair.
// Avisos de atualização chegam pelo ntfy.sh (tools/avisar-atualizacao.ps1).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BandejaImpressoras
{
    static class Program
    {
        /// <summary>Pasta do programa: também guarda o config.json e o log.txt.</summary>
        public const string Pasta = @"C:\Atlas\bandeja-impressoras";

        /// <summary>Sinal que uma segunda cópia do programa manda para a que já está aberta.</summary>
        const string EventoJaAberto = @"Local\BandejaImpressoras.JaAberto";

        public static string Versao => Application.ProductVersion;

        [STAThread]
        static int Main(string[] args)
        {
            // Chamado pelo instalador: remove a impressora virtual do OneNote, liga "Iniciar com o Windows"
            // (a menos que o usuário tenha desligado antes) e sai, sem abrir a bandeja.
            if (args.Any(a => string.Equals(a, "/instalar", StringComparison.OrdinalIgnoreCase)))
            {
                AplicarInicioNaInstalacao();
                return RemoverOneNote("instalador");
            }
            if (args.Any(a => string.Equals(a, "/remover-onenote", StringComparison.OrdinalIgnoreCase)))
                return RemoverOneNote("instalador");

            // Apenas uma instância por usuário.
            using (var mutex = new Mutex(true, @"Local\BandejaImpressoras", out bool primeiraInstancia))
            {
                if (!primeiraInstancia)
                {
                    // Avisa a cópia aberta, que mostra um balão apontando para o ícone.
                    if (EventWaitHandle.TryOpenExisting(EventoJaAberto, out var aberto))
                        using (aberto) aberto.Set();
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // Qualquer erro inesperado vira um aviso simples, sem derrubar o programa.
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) =>
                {
                    Log.Escrever("Erro inesperado: " + e.Exception);
                    MessageBox.Show("Ocorreu um erro:\n" + e.Exception.Message, "Bandeja de Impressoras",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                };

                Log.Escrever($"Início da versão {Versao} (usuário {Environment.UserName}).");

                // A cada início (inclusive no logon), remove a impressora do OneNote se ela tiver
                // voltado (ex.: reparo do Office). Em segundo plano, para não atrasar o ícone.
                ThreadPool.QueueUserWorkItem(_ => RemoverOneNote("início"));

                using (var jaAberto = new EventWaitHandle(false, EventResetMode.AutoReset, EventoJaAberto))
                    Application.Run(new TrayApp(jaAberto));
                Log.Escrever("Programa encerrado.");
            }
            return 0;
        }

        /// <summary>
        /// Na instalação, "Iniciar com o Windows" fica ligado. Se o usuário desligou pelo menu, a escolha
        /// fica no config.json e é mantida ao atualizar ou reinstalar.
        /// (A atualização desinstala a versão anterior, que apaga o atalho; por isso ele é recriado aqui.)
        /// </summary>
        static void AplicarInicioNaInstalacao()
        {
            var config = Config.Carregar();
            if (config.IniciarComWindows == false)
            {
                Log.Escrever("Instalação: \"Iniciar com o Windows\" continua desligado (escolha do usuário).");
                return;
            }
            try
            {
                Autostart.Definir(true);
                if (config.IniciarComWindows != true)
                {
                    config.IniciarComWindows = true;
                    config.Salvar(avisar: false);
                }
                Log.Escrever("Instalação: \"Iniciar com o Windows\" ligado.");
            }
            catch (Exception ex)
            {
                Log.Escrever("Instalação: não foi possível ligar \"Iniciar com o Windows\": " + ex.Message);
            }
        }

        static int RemoverOneNote(string origem)
        {
            int erro = Spooler.RemoverImpressora(Spooler.ImpressoraOneNote);
            if (erro != 0)
                Log.Escrever($"Não foi possível remover \"{Spooler.ImpressoraOneNote}\" ({origem}): " +
                             new Win32Exception(erro).Message + $" (código {erro}).");
            return erro;
        }
    }

    /// <summary>Log em C:\Atlas\bandeja-impressoras\log.txt (passando de 1 MB, vira log.anterior.txt).</summary>
    static class Log
    {
        static readonly string Arquivo = Path.Combine(Program.Pasta, "log.txt");
        static readonly object trava = new object();

        public static void Escrever(string mensagem)
        {
            try
            {
                lock (trava)
                {
                    Directory.CreateDirectory(Program.Pasta);
                    var info = new FileInfo(Arquivo);
                    if (info.Exists && info.Length > 1024 * 1024)
                        File.Copy(Arquivo, Path.Combine(Program.Pasta, "log.anterior.txt"), true);
                    string linha = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {mensagem}\r\n";
                    if (info.Exists && info.Length > 1024 * 1024) File.WriteAllText(Arquivo, linha, Encoding.UTF8);
                    else File.AppendAllText(Arquivo, linha, Encoding.UTF8);
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); } // o log nunca derruba o programa
        }
    }

    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon icone;
        readonly ContextMenuStrip menuDireito = new ContextMenuStrip();
        readonly Config config = Config.Carregar();
        bool dialogoAberto;
        bool verificandoAtualizacao;
        DateTime ultimaAbertura;

        // Início: impressoras de rede podem demorar a aparecer no logon.
        const int TentativasNoInicio = 10;
        const int IntervaloTentativa = 3000;
        readonly System.Windows.Forms.Timer timerInicio = new System.Windows.Forms.Timer();
        int tentativas;

        // Acompanha a padrão do Windows para adotar trocas feitas nas Configurações.
        readonly System.Windows.Forms.Timer timerWindows = new System.Windows.Forms.Timer { Interval = 2000 };
        string ultimoErroAplicar;

        readonly RegisteredWaitHandle esperaJaAberto;

        // Aviso de atualização enviado pelo ntfy.sh.
        readonly AvisoAtualizacao aviso;
        bool conferindoAviso;
        bool balaoAtualizacao;      // o balão na tela é o de atualização (clicar nele atualiza)
        string versaoDisponivel;    // versão nova confirmada no GitHub depois de um aviso

        public TrayApp(EventWaitHandle jaAberto)
        {
            icone = new NotifyIcon
            {
                Icon = CarregarIcone(),
                ContextMenuStrip = menuDireito,
                Visible = true,
            };
            icone.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) AbrirFilaPadrao(); };
            icone.BalloonTipClicked += (s, e) => { if (balaoAtualizacao) VerificarAtualizacao(); };
            menuDireito.Opening += (s, e) => { MontarMenuDireito(); e.Cancel = false; };
            AtualizarDica();

            // Outra cópia foi aberta: avisa que o programa já está na bandeja.
            var contexto = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            esperaJaAberto = ThreadPool.RegisterWaitForSingleObject(jaAberto,
                (estado, tempoEsgotado) => contexto.Post(_ => AvisarJaAberto(), null), null, Timeout.Infinite, false);

            aviso = new AvisoAtualizacao(() => contexto.Post(_ => ConferirAviso(), null));

            timerWindows.Tick += (s, e) => Sincronizar("troca no Windows");

            // Verifica a impressora padrão logo depois que o loop de mensagens começa.
            timerInicio.Interval = 300;
            timerInicio.Tick += (s, e) => { timerInicio.Stop(); VerificarPadrao(); };
            timerInicio.Start();
        }

        void AvisarJaAberto()
        {
            Log.Escrever("O programa foi aberto de novo; ele já estava na bandeja.");
            Balao(5000, "Bandeja de Impressoras",
                "O programa já está aberto. Clique neste ícone para abrir a fila da impressora padrão.", ToolTipIcon.Info);
        }

        // ---------- Clique esquerdo ----------

        void AbrirFilaPadrao()
        {
            // Um duplo clique gera dois cliques: abre a fila uma vez só.
            if ((DateTime.Now - ultimaAbertura).TotalSeconds < 1) return;
            ultimaAbertura = DateTime.Now;

            var impressoras = Spooler.ListarImpressoras();
            if (impressoras.Count == 0)
            {
                Balao(5000, "Bandeja de Impressoras", "Nenhuma impressora instalada.", ToolTipIcon.Warning);
                return;
            }

            // Sem padrão válida: pede uma e só então abre a fila.
            if (!Contem(impressoras, config.ImpressoraPadrao))
            {
                EscolherPadrao(impressoras, MensagemEscolha());
                if (!Contem(impressoras, config.ImpressoraPadrao)) return;
            }
            Sincronizar("clique", impressoras);
            AbrirFila(config.ImpressoraPadrao);
        }

        // ---------- Clique direito ----------

        void MontarMenuDireito()
        {
            var impressoras = Spooler.ListarImpressoras();
            menuDireito.Items.Clear();

            menuDireito.Items.Add(new ToolStripMenuItem("Bandeja de Impressoras " + Program.Versao) { Enabled = false });
            menuDireito.Items.Add(new ToolStripSeparator());

            string atual = config.ImpressoraPadrao ?? "(nenhuma)";
            menuDireito.Items.Add(new ToolStripMenuItem("Padrão: " + atual) { Enabled = false });

            var abrir = new ToolStripMenuItem("Abrir fila da impressora padrão")
            {
                Enabled = config.ImpressoraPadrao != null && Contem(impressoras, config.ImpressoraPadrao),
            };
            abrir.Click += (s, e) => AbrirFila(config.ImpressoraPadrao);
            menuDireito.Items.Add(abrir);

            var trocar = new ToolStripMenuItem("Trocar impressora padrão");
            if (impressoras.Count == 0)
                trocar.DropDownItems.Add(new ToolStripMenuItem("Nenhuma impressora instalada") { Enabled = false });
            foreach (var nome in impressoras)
            {
                var item = ItemImpressora(nome);
                item.Click += (s, e) => DefinirPadrao(nome);
                trocar.DropDownItems.Add(item);
            }
            menuDireito.Items.Add(trocar);

            menuDireito.Items.Add(new ToolStripSeparator());

            var iniciar = new ToolStripMenuItem("Iniciar com o Windows") { Checked = Autostart.Ativo() };
            iniciar.Click += (s, e) =>
            {
                try
                {
                    bool ligar = !iniciar.Checked;
                    Autostart.Definir(ligar);
                    config.IniciarComWindows = ligar;
                    config.Salvar();
                    Log.Escrever("Iniciar com o Windows: " + (ligar ? "ligado." : "desligado."));
                }
                catch (Exception ex)
                {
                    Log.Escrever("Falha ao alterar \"Iniciar com o Windows\": " + ex.Message);
                    Balao(8000, "Iniciar com o Windows",
                        "Não foi possível alterar a inicialização automática: " + ex.Message +
                        " Um antivírus pode estar bloqueando a alteração.", ToolTipIcon.Warning);
                }
            };
            menuDireito.Items.Add(iniciar);

            var atualizar = new ToolStripMenuItem(
                verificandoAtualizacao ? "Verificando atualizações..." :
                versaoDisponivel != null ? $"Atualizar para a versão {versaoDisponivel}" : "Verificar atualizações")
            {
                Enabled = !verificandoAtualizacao,
            };
            if (versaoDisponivel != null && !verificandoAtualizacao)
                atualizar.Font = new Font(atualizar.Font, FontStyle.Bold);
            atualizar.Click += (s, e) => VerificarAtualizacao();
            menuDireito.Items.Add(atualizar);

            menuDireito.Items.Add(new ToolStripSeparator());

            var sair = new ToolStripMenuItem("Sair");
            sair.Click += (s, e) => { icone.Visible = false; Application.Exit(); };
            menuDireito.Items.Add(sair);
        }

        ToolStripMenuItem ItemImpressora(string nome)
        {
            bool padrao = string.Equals(nome, config.ImpressoraPadrao, StringComparison.OrdinalIgnoreCase);
            var item = new ToolStripMenuItem(nome.Replace("&", "&&")) { Checked = padrao };
            if (padrao) item.Font = new Font(item.Font, FontStyle.Bold);
            return item;
        }

        // ---------- Atualizações ----------

        async void VerificarAtualizacao()
        {
            if (verificandoAtualizacao) return;
            verificandoAtualizacao = true;
            try
            {
                Log.Escrever("Verificando atualizações.");
                var release = await Task.Run(() => Atualizacao.UltimaVersao());
                var instalada = Atualizacao.ParseVersao(Program.Versao);
                var nova = Atualizacao.ParseVersao(release.Tag);

                if (nova == null || instalada == null || nova <= instalada)
                {
                    Log.Escrever($"Sem atualização: instalada {Program.Versao}, mais recente {release.Tag}.");
                    MessageBox.Show($"Você já está com a versão mais recente ({Program.Versao}).",
                                    "Bandeja de Impressoras", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Log.Escrever($"Atualização disponível: {release.Tag} (instalada {Program.Versao}).");
                string texto = $"A versão {nova} está disponível (instalada: {Program.Versao}).\n\n";
                if (release.UrlMsi == null || release.Sha256 == null)
                {
                    // Sem o SHA-256 não dá para conferir o arquivo: o programa não instala sozinho.
                    Log.Escrever("A release não tem " + (release.UrlMsi == null ? "o .msi" : "o SHA-256 do .msi") +
                                 "; oferecendo a página de download.");
                    if (MessageBox.Show(texto + "Abrir a página de download?", "Bandeja de Impressoras",
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        Process.Start(release.Pagina);
                    return;
                }

                if (MessageBox.Show(texto + "Baixar e instalar agora? O programa será fechado e aberto de novo pelo instalador.",
                                    "Bandeja de Impressoras", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                    return;

                Balao(3000, "Bandeja de Impressoras", $"Baixando a versão {nova}...", ToolTipIcon.Info);
                string arquivo = await Task.Run(() => Atualizacao.Baixar(release.UrlMsi, release.Sha256));
                Log.Escrever($"Instalador baixado em {arquivo}; iniciando a instalação.");
                Process.Start("msiexec.exe", $"/i \"{arquivo}\"");

                // Sai antes de o instalador perguntar se pode fechar o programa; ele o abre de novo ao terminar.
                Log.Escrever("Programa fechado para a atualização.");
                icone.Visible = false;
                Application.Exit();
            }
            catch (Exception ex)
            {
                Log.Escrever("Falha ao verificar atualizações: " + ex.Message);
                MessageBox.Show("Não foi possível verificar atualizações:\n" + ex.Message, "Bandeja de Impressoras",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { verificandoAtualizacao = false; }
        }

        /// <summary>
        /// Chegou um aviso pelo ntfy.sh. O texto do aviso não é usado: o programa confere no GitHub se
        /// existe mesmo uma versão nova e só então mostra o balão. Um aviso falso não instala nada.
        /// </summary>
        async void ConferirAviso()
        {
            if (conferindoAviso) return;
            conferindoAviso = true;
            try
            {
                // Espalha as consultas: em uma rede com muitos computadores, nem todos vão ao GitHub no mesmo segundo.
                await Task.Delay(new Random().Next(0, 60000));
                for (int tentativa = 1; ; tentativa++)
                {
                    string tag = await Task.Run(() => Atualizacao.TagMaisRecente());
                    var nova = Atualizacao.ParseVersao(tag);
                    var instalada = Atualizacao.ParseVersao(Program.Versao);
                    if (nova != null && instalada != null && nova > instalada)
                    {
                        Log.Escrever($"Aviso de atualização: versão {nova} disponível (instalada {Program.Versao}).");
                        versaoDisponivel = nova.ToString();
                        Balao(30000, "Atualização disponível",
                              $"A versão {nova} da Bandeja de Impressoras está disponível. Clique aqui para atualizar.",
                              ToolTipIcon.Info, atualizacao: true);
                        return;
                    }
                    if (tentativa == 2)
                    {
                        Log.Escrever($"Aviso de atualização ignorado: a versão instalada ({Program.Versao}) já é a mais recente ({tag}).");
                        return;
                    }
                    // O GitHub pode levar um pouco para mostrar a release recém-publicada.
                    await Task.Delay(120000);
                }
            }
            catch (Exception ex)
            {
                Log.Escrever("Falha ao conferir o aviso de atualização: " + ex.Message);
            }
            finally { conferindoAviso = false; }
        }

        void Balao(int tempo, string titulo, string texto, ToolTipIcon tipo, bool atualizacao = false)
        {
            balaoAtualizacao = atualizacao;
            icone.ShowBalloonTip(tempo, titulo, texto, tipo);
        }

        // ---------- Ações ----------

        void VerificarPadrao()
        {
            var impressoras = Spooler.ListarImpressoras();
            bool encontrada = Contem(impressoras, config.ImpressoraPadrao);

            // No logon, impressoras de rede podem ainda não ter aparecido: espera um pouco
            // antes de dizer que a impressora salva sumiu. (Na primeira execução não há o que esperar.)
            bool aguardar = impressoras.Count == 0 || (config.ImpressoraPadrao != null && !encontrada);
            if (aguardar && tentativas < TentativasNoInicio)
            {
                if (tentativas == 0)
                    Log.Escrever(impressoras.Count == 0
                        ? "Nenhuma impressora encontrada; tentando de novo."
                        : $"Impressora \"{config.ImpressoraPadrao}\" não encontrada; tentando de novo.");
                tentativas++;
                timerInicio.Interval = IntervaloTentativa;
                timerInicio.Start();
                return;
            }

            Log.Escrever($"{impressoras.Count} impressora(s) encontrada(s)" +
                         (tentativas > 0 ? $" após {tentativas} nova(s) tentativa(s)." : ".") +
                         $" Padrão do programa: {config.ImpressoraPadrao ?? "(nenhuma)"}.");

            if (impressoras.Count == 0)
                Balao(5000, "Bandeja de Impressoras", "Nenhuma impressora instalada.", ToolTipIcon.Warning);
            else if (!encontrada)
                EscolherPadrao(impressoras, MensagemEscolha());
            else
                Sincronizar("início", impressoras);

            timerWindows.Start();
        }

        /// <summary>
        /// Mantém a padrão do programa e a do Windows iguais:
        /// - se o usuário trocou a padrão no Windows (com o gerenciamento automático desligado), o programa adota a nova;
        /// - senão (Windows gerenciando, sem padrão ou com uma impressora que não existe), aplica a do programa no Windows.
        /// </summary>
        void Sincronizar(string motivo, List<string> impressoras = null)
        {
            if (dialogoAberto || config.ImpressoraPadrao == null) return;

            string doWindows = Spooler.PadraoDoWindows();
            bool modoManual = Spooler.ModoManual();
            if (modoManual && string.Equals(doWindows, config.ImpressoraPadrao, StringComparison.OrdinalIgnoreCase))
                return; // já está tudo igual (caso comum: custa duas leituras do registro)

            impressoras = impressoras ?? Spooler.ListarImpressoras();
            if (modoManual && doWindows != null && Contem(impressoras, doWindows))
            {
                Log.Escrever($"A padrão do Windows foi trocada para \"{doWindows}\" ({motivo}); o programa adotou essa impressora.");
                config.ImpressoraPadrao = doWindows;
                config.Salvar();
                AtualizarDica();
                return;
            }

            if (Contem(impressoras, config.ImpressoraPadrao))
                AplicarNoWindows(config.ImpressoraPadrao, motivo);
        }

        string MensagemEscolha() => config.ImpressoraPadrao == null
            ? "Escolha a impressora padrão:"
            : $"A impressora \"{config.ImpressoraPadrao}\" não foi encontrada.\nEscolha outra impressora padrão:";

        void EscolherPadrao(List<string> impressoras, string mensagem)
        {
            if (dialogoAberto) return;
            dialogoAberto = true;
            try
            {
                using (var dlg = new DialogoEscolha(impressoras, config.ImpressoraPadrao, mensagem))
                {
                    if (dlg.ShowDialog() == DialogResult.OK && dlg.Escolhida != null)
                        DefinirPadrao(dlg.Escolhida);
                }
            }
            finally { dialogoAberto = false; }
        }

        void DefinirPadrao(string nome)
        {
            Log.Escrever($"Padrão escolhida no programa: \"{nome}\".");
            config.ImpressoraPadrao = nome;
            config.Salvar();
            AtualizarDica();
            AplicarNoWindows(nome, "escolha no programa");
        }

        // A padrão do programa também vira a padrão do Windows.
        void AplicarNoWindows(string nome, string motivo)
        {
            try
            {
                if (Spooler.DefinirPadraoDoWindows(nome))
                    Log.Escrever($"\"{nome}\" aplicada como padrão do Windows ({motivo}).");
                ultimoErroAplicar = null;
            }
            catch (Exception ex)
            {
                // A verificação periódica tentaria de novo a cada 2 s: avisa só uma vez por erro.
                string erro = nome + ex.Message;
                if (erro == ultimoErroAplicar) return;
                ultimoErroAplicar = erro;
                Log.Escrever($"Falha ao aplicar \"{nome}\" como padrão do Windows ({motivo}): {ex.Message}");
                Balao(8000, "Impressora padrão do Windows",
                    $"Não foi possível definir \"{nome}\" como padrão do Windows: {ex.Message}", ToolTipIcon.Warning);
            }
        }

        // Quem chama já conferiu que a impressora existe (clique esquerdo e item do menu).
        void AbrirFila(string nome)
        {
            try
            {
                // Janela nativa "Ver o que está sendo impresso" (fila de trabalhos) da impressora.
                Process.Start("rundll32.exe", $"printui.dll,PrintUIEntry /o /n \"{nome}\"");
            }
            catch (Exception ex)
            {
                Log.Escrever($"Falha ao abrir a fila de \"{nome}\": {ex.Message}");
                Balao(5000, "Erro ao abrir a fila", ex.Message, ToolTipIcon.Error);
            }
        }

        void AtualizarDica()
        {
            string dica = "Impressora padrão: " + (config.ImpressoraPadrao ?? "(nenhuma)");
            icone.Text = dica.Length > 63 ? dica.Substring(0, 60) + "..." : dica; // limite do Windows
        }

        static bool Contem(List<string> impressoras, string nome) =>
            nome != null && impressoras.Any(i => string.Equals(i, nome, StringComparison.OrdinalIgnoreCase));

        static Icon CarregarIcone()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                return s != null ? new Icon(s, SystemInformation.SmallIconSize) : SystemIcons.Application;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                esperaJaAberto.Unregister(null);
                aviso.Dispose();
                timerInicio.Dispose();
                timerWindows.Dispose();
                icone.Dispose();
                menuDireito.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Janela pequena de seleção (primeira execução / impressora removida).</summary>
    class DialogoEscolha : Form
    {
        readonly ListBox lista = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        public string Escolhida => lista.SelectedItem as string;

        public DialogoEscolha(List<string> impressoras, string atual, string mensagem)
        {
            Text = "Bandeja de Impressoras";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(380, 300);
            Padding = new Padding(10);

            var rotulo = new Label { Text = mensagem, Dock = DockStyle.Top, AutoSize = false, Height = 40 };
            lista.Items.AddRange(impressoras.ToArray());
            int i = atual == null ? -1 : impressoras.FindIndex(p => string.Equals(p, atual, StringComparison.OrdinalIgnoreCase));
            lista.SelectedIndex = i >= 0 ? i : 0;
            lista.DoubleClick += (s, e) => { if (Escolhida != null) DialogResult = DialogResult.OK; };

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
            var cancelar = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Width = 90 };
            var botoes = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
                Height = 42, Padding = new Padding(0, 8, 0, 0),
            };
            botoes.Controls.Add(cancelar);
            botoes.Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = cancelar;

            Controls.Add(lista);
            Controls.Add(botoes);
            Controls.Add(rotulo);
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); lista.Focus(); }
    }

    /// <summary>
    /// Escuta o tópico do ntfy.sh por uma conexão HTTP que fica aberta (sem consultas periódicas).
    /// Para avisar todos os computadores: tools\avisar-atualizacao.ps1, depois de publicar a release.
    /// Ao abrir, o programa também recebe os avisos das últimas 12 horas (o ntfy.sh os guarda por esse tempo),
    /// para quem estava com o computador desligado na hora do aviso.
    /// </summary>
    sealed class AvisoAtualizacao : IDisposable
    {
        public const string Topico = "bandeja-impressoras-3bfd00a68371c36472f5bbc4";
        const string Url = "https://ntfy.sh/" + Topico + "/json";

        readonly Action recebido;
        readonly ManualResetEvent parar = new ManualResetEvent(false);
        volatile HttpWebRequest conexao;

        [DataContract]
        class Evento
        {
            [DataMember(Name = "id")] public string Id { get; set; }
            [DataMember(Name = "time")] public long Hora { get; set; }
            [DataMember(Name = "event")] public string Tipo { get; set; }
        }

        public AvisoAtualizacao(Action recebido)
        {
            this.recebido = recebido;
            new Thread(Escutar) { IsBackground = true, Name = "AvisoAtualizacao" }.Start();
        }

        void Escutar()
        {
            string desde = "12h";
            string ultimoId = null;
            string ultimoErro = null;
            int espera = 5;
            var leitorJson = new DataContractJsonSerializer(typeof(Evento));

            while (!parar.WaitOne(0))
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var req = (HttpWebRequest)WebRequest.Create(Url + "?since=" + Uri.EscapeDataString(desde));
                    req.UserAgent = "BandejaImpressoras/" + Program.Versao;
                    req.Timeout = 30000;
                    req.ReadWriteTimeout = 120000; // o ntfy.sh manda um "keepalive" a cada 45 s; sem nada em 2 min, reconecta
                    conexao = req;
                    using (var resp = req.GetResponse())
                    using (var leitor = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        if (ultimoErro != null || desde == "12h")
                            Log.Escrever("Aguardando avisos de atualização (ntfy.sh).");
                        ultimoErro = null;
                        espera = 5;
                        string linha;
                        while (!parar.WaitOne(0) && (linha = leitor.ReadLine()) != null)
                        {
                            if (linha.Length == 0) continue;
                            Evento ev;
                            using (var s = new MemoryStream(Encoding.UTF8.GetBytes(linha)))
                                ev = (Evento)leitorJson.ReadObject(s);
                            // Ao reconectar, pede só o que veio depois do último evento visto.
                            if (ev.Hora > 0) desde = ev.Hora.ToString();
                            if (ev.Tipo != "message" || ev.Id == ultimoId) continue;
                            ultimoId = ev.Id;
                            Log.Escrever("Aviso de atualização recebido.");
                            recebido();
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (parar.WaitOne(0)) break;
                    // Sem internet ou ntfy.sh bloqueado: registra uma vez e tenta de novo, cada vez esperando mais (até 10 min).
                    if (ex.Message != ultimoErro)
                        Log.Escrever("Sem conexão para avisos de atualização (ntfy.sh): " + ex.Message);
                    ultimoErro = ex.Message;
                    if (parar.WaitOne(espera * 1000)) break;
                    espera = Math.Min(espera * 2, 600);
                    continue;
                }
                parar.WaitOne(5000); // o servidor encerrou a conexão: reconecta em instantes
            }
        }

        public void Dispose()
        {
            parar.Set();
            try { conexao?.Abort(); } catch (Exception) { }
        }
    }

    /// <summary>Consulta a última versão publicada nas Releases do GitHub.</summary>
    static class Atualizacao
    {
        const string Api = "https://api.github.com/repos/jozielalencar/bandeja-impressoras/releases/latest";
        const string Pagina = "https://github.com/jozielalencar/bandeja-impressoras/releases";

        [DataContract]
        class Release
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "html_url")] public string Pagina { get; set; }
            [DataMember(Name = "assets")] public List<Arquivo> Arquivos { get; set; }
        }

        [DataContract]
        class Arquivo
        {
            [DataMember(Name = "name")] public string Nome { get; set; }
            [DataMember(Name = "browser_download_url")] public string Url { get; set; }
            /// <summary>Calculado pelo GitHub no envio do arquivo: "sha256:" + 64 dígitos hexadecimais.</summary>
            [DataMember(Name = "digest")] public string Digest { get; set; }
        }

        public class Info
        {
            public string Tag, Pagina, UrlMsi, Sha256;
        }

        static WebClient NovoCliente()
        {
            // O .NET Framework 4.8 pode não oferecer TLS 1.2 por padrão, e o GitHub exige.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var cliente = new WebClient();
            cliente.Headers[HttpRequestHeader.UserAgent] = "BandejaImpressoras/" + Program.Versao;
            return cliente;
        }

        public static Info UltimaVersao()
        {
            using (var cliente = NovoCliente())
            {
                cliente.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                byte[] json = cliente.DownloadData(Api);
                using (var s = new MemoryStream(json))
                {
                    var r = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(s);
                    var msi = r.Arquivos?.FirstOrDefault(a => a.Nome != null &&
                                  a.Nome.EndsWith(".msi", StringComparison.OrdinalIgnoreCase));
                    return new Info { Tag = r.Tag, Pagina = r.Pagina, UrlMsi = msi?.Url, Sha256 = LerSha256(msi?.Digest) };
                }
            }
        }

        /// <summary>
        /// Tag da última release pelo redirecionamento de github.com/.../releases/latest.
        /// Não usa a API, que permite só 60 consultas por hora por IP (pouco para uma rede inteira atrás do mesmo IP).
        /// </summary>
        public static string TagMaisRecente()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(Pagina + "/latest");
            req.Method = "HEAD";
            req.AllowAutoRedirect = false;
            req.UserAgent = "BandejaImpressoras/" + Program.Versao;
            req.Timeout = 30000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                string destino = resp.Headers[HttpResponseHeader.Location];
                int i = destino?.LastIndexOf("/tag/", StringComparison.Ordinal) ?? -1;
                if (i < 0) throw new InvalidOperationException("Resposta inesperada do GitHub (" + (int)resp.StatusCode + ").");
                return Uri.UnescapeDataString(destino.Substring(i + 5));
            }
        }

        /// <summary>Extrai o SHA-256 de "sha256:..."; ausente ou em outro formato vira null.</summary>
        static string LerSha256(string digest)
        {
            const string prefixo = "sha256:";
            if (digest == null || !digest.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase)) return null;
            string hash = digest.Substring(prefixo.Length);
            return hash.Length == 64 && hash.All(Uri.IsHexDigit) ? hash : null;
        }

        /// <summary>Baixa o instalador e confere o SHA-256. Se não bater, apaga o arquivo e lança uma exceção.</summary>
        public static string Baixar(string url, string sha256)
        {
            string pasta = Path.Combine(Path.GetTempPath(), "BandejaImpressoras");
            Directory.CreateDirectory(pasta);
            string arquivo = Path.Combine(pasta, Path.GetFileName(new Uri(url).LocalPath));
            using (var cliente = NovoCliente())
                cliente.DownloadFile(url, arquivo);

            string calculado;
            using (var s = File.OpenRead(arquivo))
            using (var sha = SHA256.Create())
                calculado = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
            if (!string.Equals(calculado, sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Escrever($"SHA-256 do instalador não confere: esperado {sha256}, calculado {calculado}.");
                File.Delete(arquivo);
                throw new InvalidDataException("O instalador baixado está corrompido ou foi alterado e não será instalado. Tente de novo.");
            }
            return arquivo;
        }

        /// <summary>"v1.0.9" ou "1.0.9" vira Version; texto inválido vira null.</summary>
        public static Version ParseVersao(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return null;
            texto = texto.Trim().TrimStart('v', 'V');
            int fim = texto.IndexOfAny(new[] { '-', '+', ' ' });
            if (fim >= 0) texto = texto.Substring(0, fim);
            return Version.TryParse(texto, out var v) ? v : null;
        }
    }

    /// <summary>Lista de impressoras via API do spooler (winspool.drv / EnumPrinters).</summary>
    static class Spooler
    {
        const int PRINTER_ENUM_LOCAL = 0x2;
        const int PRINTER_ENUM_CONNECTIONS = 0x4;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PRINTER_INFO_4
        {
            public string pPrinterName;
            public string pServerName;
            public int Attributes;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool EnumPrinters(int flags, string name, int level, IntPtr buffer, int cbBuf,
                                        out int pcbNeeded, out int pcReturned);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetDefaultPrinter(StringBuilder buffer, ref int size);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetDefaultPrinter(string name);

        public static string PadraoDoWindows()
        {
            int tamanho = 0;
            GetDefaultPrinter(null, ref tamanho);
            if (tamanho == 0) return null;
            var buffer = new StringBuilder(tamanho);
            return GetDefaultPrinter(buffer, ref tamanho) ? buffer.ToString() : null;
        }

        const string ChaveWindows = @"Software\Microsoft\Windows NT\CurrentVersion\Windows";

        /// <summary>True se "Deixar o Windows gerenciar minha impressora padrão" está desmarcada.</summary>
        public static bool ModoManual()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(ChaveWindows))
                return k?.GetValue("LegacyDefaultPrinterMode") is int modo && modo == 1;
        }

        /// <summary>
        /// Desmarca "Deixar o Windows gerenciar minha impressora padrão" e define a impressora
        /// como padrão do Windows. Só grava o que estiver diferente; devolve true se mudou algo.
        /// </summary>
        public static bool DefinirPadraoDoWindows(string nome)
        {
            bool mudou = false;
            if (!ModoManual())
            {
                using (var k = Registry.CurrentUser.CreateSubKey(ChaveWindows))
                    k.SetValue("LegacyDefaultPrinterMode", 1, RegistryValueKind.DWord);
                mudou = true;
            }

            if (!string.Equals(PadraoDoWindows(), nome, StringComparison.OrdinalIgnoreCase))
            {
                if (!SetDefaultPrinter(nome)) throw new Win32Exception(Marshal.GetLastWin32Error());
                mudou = true;
            }
            return mudou;
        }

        const int ERROR_INSUFFICIENT_BUFFER = 122;

        /// <summary>Última falha registrada, para não repetir a mesma linha no log a cada 2 segundos.</summary>
        static string ultimoErroListar;

        // Nível 4 só lê o registro (não consulta servidores de rede), por isso é rápido e não trava
        // quando uma impressora compartilhada está desligada.
        public static List<string> ListarImpressoras()
        {
            var nomes = new List<string>();
            const int flags = PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS;
            try
            {
                // Com impressoras instaladas, a primeira chamada falha com "buffer insuficiente" e informa o tamanho.
                if (!EnumPrinters(flags, null, 4, IntPtr.Zero, 0, out int necessario, out _))
                {
                    int erro = Marshal.GetLastWin32Error();
                    if (erro != ERROR_INSUFFICIENT_BUFFER) throw new Win32Exception(erro);
                }
                if (necessario <= 0)
                {
                    ultimoErroListar = null;
                    return nomes; // nenhuma impressora instalada
                }

                IntPtr buffer = Marshal.AllocHGlobal(necessario);
                try
                {
                    if (!EnumPrinters(flags, null, 4, buffer, necessario, out necessario, out int total))
                        throw new Win32Exception(Marshal.GetLastWin32Error());

                    int tamanho = Marshal.SizeOf(typeof(PRINTER_INFO_4));
                    for (int i = 0; i < total; i++)
                    {
                        var info = (PRINTER_INFO_4)Marshal.PtrToStructure(IntPtr.Add(buffer, i * tamanho), typeof(PRINTER_INFO_4));
                        if (!string.IsNullOrEmpty(info.pPrinterName)) nomes.Add(info.pPrinterName);
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
                ultimoErroListar = null;
            }
            catch (Exception ex)
            {
                // Spooler parado, por exemplo: registra a causa e devolve lista vazia em vez de derrubar o programa.
                string erro = ex.Message + (ex is Win32Exception w ? $" (código {w.NativeErrorCode})" : "");
                if (erro != ultimoErroListar) Log.Escrever("Falha ao listar as impressoras: " + erro);
                ultimoErroListar = erro;
            }
            return nomes.Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Impressora virtual "Enviar para o OneNote" que o Office instala.</summary>
        public const string ImpressoraOneNote = "OneNote (Desktop)";

        const int PRINTER_ALL_ACCESS = 0x000F000C;
        const int ERROR_INVALID_PRINTER_NAME = 1801;

        [StructLayout(LayoutKind.Sequential)]
        struct PRINTER_DEFAULTS
        {
            public IntPtr pDatatype;
            public IntPtr pDevMode;
            public int DesiredAccess;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, ref PRINTER_DEFAULTS pDefault);

        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool DeletePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool ClosePrinter(IntPtr hPrinter);

        /// <summary>
        /// Remove uma impressora local. Devolve 0 se ela foi removida ou não existe;
        /// senão, o código de erro do Windows (ex.: 5 = acesso negado).
        /// </summary>
        public static int RemoverImpressora(string nome)
        {
            var acesso = new PRINTER_DEFAULTS { DesiredAccess = PRINTER_ALL_ACCESS };
            if (!OpenPrinter(nome, out IntPtr h, ref acesso))
            {
                int erro = Marshal.GetLastWin32Error();
                return erro == ERROR_INVALID_PRINTER_NAME ? 0 : erro;
            }
            try { return DeletePrinter(h) ? 0 : Marshal.GetLastWin32Error(); }
            finally { ClosePrinter(h); }
        }
    }

    /// <summary>Configuração em C:\Atlas\bandeja-impressoras\config.json.</summary>
    [DataContract]
    class Config
    {
        static readonly string Arquivo = Path.Combine(Program.Pasta, "config.json");

        // Versões até a 1.0.7 salvavam em %APPDATA%; o arquivo antigo é lido uma vez e migrado.
        static readonly string ArquivoAntigo = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BandejaImpressoras", "config.json");

        [DataMember(Name = "impressoraPadrao")]
        public string ImpressoraPadrao { get; set; }

        /// <summary>null = nunca escolhido (o instalador liga); false = o usuário desligou pelo menu.</summary>
        [DataMember(Name = "iniciarComWindows", EmitDefaultValue = false)]
        public bool? IniciarComWindows { get; set; }

        public static Config Carregar()
        {
            var config = Ler(Arquivo);
            if (config == null && (config = Ler(ArquivoAntigo)) != null)
            {
                Log.Escrever($"Configuração migrada de {ArquivoAntigo}.");
                config.Salvar();
            }
            return config ?? new Config();
        }

        static Config Ler(string arquivo)
        {
            try
            {
                if (File.Exists(arquivo))
                    using (var s = File.OpenRead(arquivo))
                        return (Config)new DataContractJsonSerializer(typeof(Config)).ReadObject(s);
            }
            catch (Exception ex) { Log.Escrever($"Configuração ilegível em {arquivo}: {ex.Message}"); } // começa do zero
            return null;
        }

        public void Salvar(bool avisar = true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Arquivo));
                // Grava em um arquivo temporário e só depois troca: se o computador desligar no meio
                // da gravação, o config.json anterior continua inteiro.
                string temporario = Arquivo + ".tmp";
                using (var s = File.Create(temporario))
                {
                    new DataContractJsonSerializer(typeof(Config)).WriteObject(s, this);
                    s.Flush(true); // garante que o conteúdo foi para o disco antes da troca
                }
                if (File.Exists(Arquivo)) File.Replace(temporario, Arquivo, null, true);
                else File.Move(temporario, Arquivo);
            }
            catch (Exception ex)
            {
                Log.Escrever("Falha ao salvar a configuração: " + ex.Message);
                if (avisar) MessageBox.Show("Não foi possível salvar a configuração:\n" + ex.Message, "Bandeja de Impressoras",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    /// <summary>
    /// Atalho na pasta Inicializar do usuário (shell:startup).
    /// Não usa HKCU\...\Run porque o antivírus corporativo bloqueia a gravação nessa chave.
    /// </summary>
    static class Autostart
    {
        const string ChaveRun = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValorRun = "BandejaImpressoras";

        static string Atalho => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Bandeja de Impressoras.lnk");

        public static bool Ativo() => File.Exists(Atalho) || EntradaRunAntiga();

        public static void Definir(bool ativo)
        {
            if (ativo)
            {
                var link = (IShellLinkW)new ShellLink();
                link.SetPath(Application.ExecutablePath);
                link.SetWorkingDirectory(Path.GetDirectoryName(Application.ExecutablePath));
                link.SetDescription("Bandeja de Impressoras");
                ((IPersistFile)link).Save(Atalho, true);
            }
            else
            {
                if (File.Exists(Atalho)) File.Delete(Atalho);
                // Entrada criada por versões antigas; se o antivírus barrar a remoção, o atalho já foi apagado.
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(ChaveRun, true))
                        k?.DeleteValue(ValorRun, false);
                }
                catch (Exception) { }
            }
        }

        static bool EntradaRunAntiga()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(ChaveRun))
                return k?.GetValue(ValorRun) != null;
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFolder([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }
    }
}
