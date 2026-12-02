using System.Windows;
using WinForms = System.Windows.Forms;
using Sentinela.Servicos;
using System.Windows.Threading;

namespace Sentinela;

public partial class App : Application
{
    private const string NomeUnico = "Sentinela_Instancia";
    private Mutex? _mutex;
    private EventWaitHandle? _sinalMostrar;
    private WinForms.NotifyIcon? _bandeja;
    private MainWindow? _janela;
    private Dictionary<NivelStatus, System.Drawing.Icon> _icones = new();
    private NivelStatus? _nivelStatus;
    private VigiaDefender? _vigia;
    private VigiaInicializacao? _vigiaInicializacao;
    private bool _balaoInicializacao;
    private bool _balaoRelatorio;
    private bool _balaoAtualizacao;
    private readonly DispatcherTimer _timerSemanal = new() { Interval = TimeSpan.FromMinutes(5) };
    private bool _checandoSemana;
    private DateTime? _semanaRelatorioDecidida;
    private System.Threading.Timer? _timerReinicio;
    private int _checandoReinicio;
    private CancellationTokenSource? _ctsAtualizacao;
    private System.Threading.Timer? _timerAtualizacao;
    private int _consultandoAtualizacao;
    private CaixaDePedidos? _pedidos;
    private Pedido? _verificarPendente;
    private int _mostrarPendente;
    private int _atendendoPedidos;
    private long _ultimoMostrar;
    private readonly DispatcherTimer _timerAvisos = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly System.Diagnostics.Stopwatch _desdeAviso = new();
    private readonly List<(string Texto, bool Erro, bool Inicializacao, bool Relatorio, bool Atualizacao)> _avisosPendentes = [];

    /// <summary>Iniciado pelo Windows: fica só na bandeja, sem abrir a janela.</summary>
    public static bool IniciarNaBandeja { get; private set; }
    /// <summary>Modo de teste: salva uma imagem da janela e fecha.</summary>
    public static string? CapturaArquivo { get; private set; }
    public static string? CapturaAba { get; private set; }
    public static int? CapturaLargura { get; private set; }
    public static int? CapturaAltura { get; private set; }
    public bool Saindo { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (TarefasDoInstalador.ContemComandoInstalador(e.Args))
        {
            if (!TarefasDoInstalador.InterpretarArgumentos(e.Args, out var comando))
            {
                Shutdown(2);
                return;
            }

            var ok = await Task.Run(() => comando.Acao switch
            {
                TarefasDoInstalador.AcaoInstalador.InstalarTarefas => TarefasDoInstalador.Criar(comando.Sid),
                TarefasDoInstalador.AcaoInstalador.RemoverTarefas => TarefasDoInstalador.Remover(),
                _ => false,
            });
            Shutdown(ok ? 0 : 1);
            return;
        }

        string? caminhoVerificar = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            switch (e.Args[i].ToLowerInvariant())
            {
                case "--verificar" when i + 1 < e.Args.Length: caminhoVerificar = e.Args[++i]; break;
                case "--bandeja": IniciarNaBandeja = true; break;
                case "--captura" when i + 1 < e.Args.Length: CapturaArquivo = e.Args[++i]; break;
                case "--aba" when i + 1 < e.Args.Length: CapturaAba = e.Args[++i]; break;
                case "--captura-largura" when i + 1 < e.Args.Length:
                    CapturaLargura = int.TryParse(e.Args[++i], out var largura) ? largura : -1; break;
                case "--captura-altura" when i + 1 < e.Args.Length:
                    CapturaAltura = int.TryParse(e.Args[++i], out var altura) ? altura : -1; break;
            }
        }

        if (CapturaLargura.HasValue || CapturaAltura.HasValue)
        {
            if (CapturaArquivo == null || !CapturaLargura.HasValue || !CapturaAltura.HasValue
                || CapturaLargura is < 900 or > 3000 || CapturaAltura is < 600 or > 2000)
            {
                MessageBox.Show("As opções --captura-largura e --captura-altura só funcionam juntas com --captura. Use largura de 900 a 3000 e altura de 600 a 2000.", "Sentinela", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }
        }

        Diario.Desligado = CapturaArquivo != null;

        if (CapturaArquivo == null)
        {
            // Uma instância só. Se já estiver aberto, pede para a outra mostrar a janela.
            bool primeira;
            try
            {
                _mutex = new Mutex(true, NomeUnico, out primeira);
                _sinalMostrar = new EventWaitHandle(false, EventResetMode.AutoReset, NomeUnico + "_Mostrar");
            }
            catch (UnauthorizedAccessException)
            {
                EnviarPedido(new Pedido(caminhoVerificar != null ? "verificar" : "mostrar", caminhoVerificar));
                Shutdown();
                return;
            }
            if (!primeira && e.Args.Contains("--elevado"))
            {
                // Reaberto como admin: espera a instância antiga terminar de fechar.
                try { primeira = _mutex.WaitOne(8000); }
                catch (AbandonedMutexException) { primeira = true; }
            }
            if (!primeira)
            {
                if (caminhoVerificar != null) EnviarPedido(new Pedido("verificar", caminhoVerificar));
                else { try { _sinalMostrar.Set(); } catch { AvisarFalhaEnvio(); } }
                Shutdown();
                return;
            }
            var t = new Thread(() =>
            {
                try
                {
                    while (_sinalMostrar.WaitOne())
                        if (!Dispatcher.HasShutdownStarted) AtenderPedido(new Pedido("mostrar", null));
                }
                catch (ObjectDisposedException) { }
            }) { IsBackground = true };
            t.Start();
            CriarBandeja();
        }

        _janela = new MainWindow();
        if (CapturaArquivo == null)
        {
            _pedidos = new CaixaDePedidos();
            _pedidos.Chegou += AtenderPedido;
            _pedidos.Iniciar();
            if (_pedidos.Erro is { } erroPedidos)
                Diario.Registrar("alerta", "Caixa de pedidos desligada: " + erroPedidos);
            _timerAvisos.Tick += (_, _) => MostrarAvisosPendentes();
            _vigia = new VigiaDefender();
            _vigia.Chegou += evento =>
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(() => ReceberEventoDefender(evento)));
            };
            _vigia.Iniciar();
            _vigiaInicializacao = new VigiaInicializacao();
            _vigiaInicializacao.Chegou += texto =>
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(() => { if (!Saindo) Avisar("Sentinela", texto, inicializacao: true); }));
            };
            _vigiaInicializacao.Iniciar();
            _timerReinicio = new System.Threading.Timer(_ => ChecarReinicio(), null, TimeSpan.Zero, TimeSpan.FromHours(6));
            _ctsAtualizacao = new CancellationTokenSource();
            var tokenAtualizacao = _ctsAtualizacao.Token;
            _ = IniciarConsultaAtualizacaoAutomaticaAsync(tokenAtualizacao);
            _timerAtualizacao = new System.Threading.Timer(
                _ => _ = ConsultarAtualizacaoAutomaticaAsync(tokenAtualizacao),
                null, TimeSpan.FromHours(6), TimeSpan.FromHours(6));
            _timerSemanal.Tick += async (_, _) => await ChecarSemana();
            _timerSemanal.Start();
        }
        Diario.Registrar("inicio", IniciarNaBandeja ? "Sentinela iniciado na bandeja" : "Sentinela iniciado");
        _ = _janela.Iniciar();
        if (CapturaArquivo == null) _ = ChecarSemana();
        if (!IniciarNaBandeja || CapturaArquivo != null) _janela.Show();
        if (CapturaArquivo == null && caminhoVerificar != null)
            AtenderPedido(new Pedido("verificar", caminhoVerificar));
    }

    private static void AvisarFalhaEnvio()
        => MessageBox.Show("O Sentinela já está aberto como administrador.\n\n" +
            "Clique no escudo perto do relógio, ou use o atalho \"Sentinela\" do menu Iniciar.",
            "Sentinela", MessageBoxButton.OK, MessageBoxImage.Information);

    private static void EnviarPedido(Pedido pedido)
    {
        if (!Pedidos.Enviar(pedido)) AvisarFalhaEnvio();
    }

    private void AtenderPedido(Pedido pedido)
    {
        if (Pedidos.Validar(pedido) == null) return;
        if (pedido.Acao == "verificar") Interlocked.Exchange(ref _verificarPendente, pedido);
        else Interlocked.Exchange(ref _mostrarPendente, 1);
        AgendarPedidos();
    }

    private void AgendarPedidos()
    {
        if (Dispatcher.HasShutdownStarted || Interlocked.CompareExchange(ref _atendendoPedidos, 1, 0) != 0) return;
        Dispatcher.BeginInvoke(new Action(ConsumirPedidos));
    }

    private async void ConsumirPedidos()
    {
        try
        {
            if (Saindo) return;
            if (Interlocked.Exchange(ref _mostrarPendente, 0) != 0)
            {
                var agora = Environment.TickCount64;
                if (_ultimoMostrar == 0 || agora - _ultimoMostrar >= 2000)
                {
                    _ultimoMostrar = agora;
                    MostrarJanela();
                }
            }
            var pedido = Interlocked.Exchange(ref _verificarPendente, null);
            if (pedido == null) return;
            if (_janela?.VarreduraEmAndamento == true)
            {
                MostrarJanela();
                _janela.AvisarVarreduraEmAndamento();
                return;
            }
            bool existe;
            try
            {
                existe = await Task.Run(() => Pedidos.UnidadePermitida(pedido.Caminho!)
                    && (File.Exists(pedido.Caminho) || Directory.Exists(pedido.Caminho)))
                    .WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch { return; }
            if (!existe || Saindo) return;
            MostrarJanela();
            _janela?.IniciarVarredura(TipoVarredura.Personalizada, pedido.Caminho);
        }
        finally
        {
            Interlocked.Exchange(ref _atendendoPedidos, 0);
            if (!Saindo && (Volatile.Read(ref _verificarPendente) != null || Volatile.Read(ref _mostrarPendente) != 0))
                AgendarPedidos();
        }
    }

    private void ChecarReinicio()
    {
        if (Interlocked.Exchange(ref _checandoReinicio, 1) != 0) return;
        try
        {
            if (Saindo || CapturaArquivo != null) return;
            var config = Configuracoes.Atual;
            var agora = DateTime.Now;
            var leitura = LembreteReinicio.Ler();
            if (!config.AvisosDeRotina || !LembreteReinicio.DeveLembrar(leitura.Pendente, leitura.TempoLigado, config.UltimoLembreteReinicio, agora)) return;
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // Na thread da tela: mostra e só então grava a data, para não
                    // perder o lembrete do dia nem disputar o Salvar com os Ajustes.
                    try
                    {
                        if (Saindo || _bandeja == null) return;
                        Avisar("Sentinela", $"Há atualização esperando e o PC está ligado há {(int)leitura.TempoLigado.TotalDays} dias. Reinicie quando puder.", rotina: true);
                        config.UltimoLembreteReinicio = agora.Date;
                        config.Salvar();
                    }
                    catch { /* O lembrete não interrompe o aplicativo. */ }
                }));
        }
        catch { /* O lembrete não interrompe o aplicativo. */ }
        finally { Volatile.Write(ref _checandoReinicio, 0); }
    }

    private async Task ChecarSemana()
    {
        if (_checandoSemana || Saindo || CapturaArquivo != null) return;
        _checandoSemana = true;
        try
        {
            if (_janela != null) await _janela.Iniciar();
            var config = Configuracoes.Atual;
            if (config.PrepararRotinaSemanal(DateTime.Now)) await Task.Run(config.Salvar);
            var leitura = await Task.Run(() => (Ocioso: RotinaSemanal.LerTempoOcioso(), Status: LerStatusSemFalhar()));
            var agora = DateTime.Now;
            if (Saindo || _janela == null) return;
            var semana = Relatorio.Periodo(agora, true).Fim;
            if (_semanaRelatorioDecidida != semana && _bandeja != null
                && Relatorio.DeveAvisar(agora, config.UltimoRelatorioAvisado, config.AvisosDeRotina, true))
            {
                var relatorio = await Task.Run(() => Relatorio.Ler(agora, true));
                if (Saindo) return;
                if (relatorio.TotalEntradas == 0) _semanaRelatorioDecidida = semana;
                else if (Avisar("Relatório da semana", relatorio.Resumo, rotina: true, relatorio: true))
                {
                    if (await Task.Run(() => config.MarcarRelatorioAvisado(semana, true, config.TentarSalvar)))
                        _semanaRelatorioDecidida = semana;
                }
            }
            if (leitura.Status != null && RotinaSemanal.DeveVarrer(agora, config.DiaVarreduraSemanal,
                config.HoraVarreduraSemanal, leitura.Status.UltimaVarreduraCompleta, config.UltimaTentativaVarreduraSemanal,
                leitura.Ocioso, _janela.VarreduraEmAndamento, config.VarreduraSemanalLigada))
            {
                config.UltimaTentativaVarreduraSemanal = agora;
                await Task.Run(config.TentarSalvar);
                if (Saindo || _janela.VarreduraEmAndamento || !config.VarreduraSemanalLigada) return;
                _janela.IniciarVarredura(TipoVarredura.Completa);
                Avisar("Sentinela", "Varredura completa semanal começou. Você pode continuar usando o PC.");
            }
        }
        catch { /* As rotinas nunca interrompem o aplicativo. */ }
        finally { _checandoSemana = false; }
    }

    private static StatusDefender? LerStatusSemFalhar()
    {
        try { return Defender.LerStatus(); }
        catch { return null; }
    }

    private async Task IniciarConsultaAtualizacaoAutomaticaAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
            await ConsultarAtualizacaoAutomaticaAsync(ct);
        }
        catch { /* Cancelamento ou falha silenciosa na consulta automática. */ }
    }

    private async Task ConsultarAtualizacaoAutomaticaAsync(CancellationToken ct)
    {
        if (Saindo || CapturaArquivo != null || ct.IsCancellationRequested) return;
        var config = Configuracoes.Atual;
        if (!Atualizador.DeveConsultar(config.UltimaConsultaAtualizacao, DateTime.Now, config.ProcurarAtualizacoes)) return;
        if (Interlocked.Exchange(ref _consultandoAtualizacao, 1) != 0) return;

        try
        {
            var resultado = await Atualizador.ConsultarAsync(ct);
            if (Saindo || ct.IsCancellationRequested) return;

            if (resultado.Estado is EstadoConsultaAtualizacao.SemNovidade or EstadoConsultaAtualizacao.Disponivel)
            {
                config.UltimaConsultaAtualizacao = DateTime.Now;
                await Task.Run(config.TentarSalvar);
            }

            if (resultado.Estado == EstadoConsultaAtualizacao.Erro) return;

            if (resultado.Estado == EstadoConsultaAtualizacao.Disponivel && resultado.VersaoNova != null
                && !Dispatcher.HasShutdownStarted)
            {
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (Saindo) return;
                        _janela?.MostrarAtualizacaoDisponivel(resultado);
                        var versaoTexto = Atualizador.FormatarVersao(resultado.VersaoNova);
                        if (!string.Equals(config.UltimaVersaoAvisada, versaoTexto, StringComparison.OrdinalIgnoreCase))
                        {
                            if (Avisar("Atualização do Sentinela", $"Versão {versaoTexto} disponível. Clique para ver nos Ajustes.", atualizacao: true))
                            {
                                config.UltimaVersaoAvisada = versaoTexto;
                                _ = Task.Run(config.TentarSalvar);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Diario.Registrar("atualizacao", $"Falha ao exibir aviso de atualização: {ex.Message}");
                    }
                }));
            }
        }
        catch { /* Consulta automática nunca interrompe o aplicativo. */ }
        finally { Volatile.Write(ref _consultandoAtualizacao, 0); }
    }

    private void CriarBandeja()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Abrir o Sentinela", null, (_, _) => MostrarJanela());
        menu.Items.Add("Varredura rápida", null, (_, _) => { MostrarJanela(); _janela?.IniciarVarredura(Servicos.TipoVarredura.Rapida); });
        menu.Items.Add("Verificar desempenho", null, async (_, _) =>
        {
            try { MostrarJanela(); if (_janela != null) await _janela.VerificarDesempenho(); }
            catch { Avisar("Sentinela", "Não consegui verificar o desempenho agora. Tente novamente."); }
        });
        menu.Items.Add("Verificar segurança", null, async (_, _) =>
        {
            try { MostrarJanela(); if (_janela != null) await _janela.VerificarSeguranca(); }
            catch { Avisar("Sentinela", "Não consegui verificar a segurança agora. Tente novamente."); }
        });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => Sair());

        _bandeja = new WinForms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Shield,
            Text = "Sentinela",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _bandeja.MouseClick += (_, a) => { if (a.Button == WinForms.MouseButtons.Left) MostrarJanela(); };
        _bandeja.BalloonTipClicked += (_, _) =>
        {
            MostrarJanela();
            if (_balaoRelatorio) _janela?.IrPara("historico");
            else if (_balaoInicializacao) _janela?.IrPara("inicializacao");
            else if (_balaoAtualizacao) _janela?.IrParaAtualizacoes();
        };
    }

    public void MostrarJanela()
    {
        if (_janela == null)
        {
            _janela = new MainWindow();
            _ = _janela.Iniciar();
        }
        _janela.Show();
        if (_janela.WindowState == WindowState.Minimized) _janela.WindowState = WindowState.Normal;
        _janela.Activate();
    }

    public bool Avisar(string titulo, string texto, bool erro = false, bool rotina = false, bool inicializacao = false, bool relatorio = false, bool atualizacao = false)
    {
        if (_bandeja == null || (rotina && !Configuracoes.Atual.AvisosDeRotina)) return false;
        if (_desdeAviso.IsRunning && _desdeAviso.Elapsed < TimeSpan.FromSeconds(5))
        {
            _avisosPendentes.Add((texto, erro, inicializacao, relatorio, atualizacao));
            if (!_timerAvisos.IsEnabled)
            {
                _timerAvisos.Interval = TimeSpan.FromSeconds(5) - _desdeAviso.Elapsed;
                _timerAvisos.Start();
            }
            return true;
        }
        if (_avisosPendentes.Count > 0)
        {
            _avisosPendentes.Add((texto, erro, inicializacao, relatorio, atualizacao));
            MostrarAvisosPendentes();
            return true;
        }
        _balaoInicializacao = inicializacao;
        _balaoRelatorio = relatorio;
        _balaoAtualizacao = atualizacao;
        _bandeja.ShowBalloonTip(5000, titulo, texto, erro ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
        _desdeAviso.Restart();
        return true;
    }

    private void MostrarAvisosPendentes()
    {
        _timerAvisos.Stop();
        if (_avisosPendentes.Count == 0 || _bandeja == null) return;
        var restante = TimeSpan.FromSeconds(5) - _desdeAviso.Elapsed;
        if (restante > TimeSpan.Zero)
        {
            _timerAvisos.Interval = restante;
            _timerAvisos.Start();
            return;
        }
        var erro = _avisosPendentes.Any(a => a.Erro);
        _balaoInicializacao = _avisosPendentes.Any(a => a.Inicializacao);
        _balaoRelatorio = _avisosPendentes.Any(a => a.Relatorio);
        _balaoAtualizacao = _avisosPendentes.Any(a => a.Atualizacao);
        var texto = erro ? _avisosPendentes.First(a => a.Erro).Texto : _avisosPendentes[^1].Texto;
        if (texto.Length > 150) texto = texto[..149] + "…";
        var outros = _avisosPendentes.Count - 1;
        if (outros > 0)
            texto += $" (e mais {outros} {(outros == 1 ? "aviso" : "avisos")}. Abra o Histórico.)";
        _bandeja.ShowBalloonTip(5000, "Sentinela", texto,
            erro ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
        _avisosPendentes.Clear();
        _desdeAviso.Restart();
    }

    private void ReceberEventoDefender(EventoDefender evento)
    {
        if (Saindo) return;
        if (evento.Id is 1000 or 1001 or 1002 && _janela?.IgnorarEventoDeVarredura == true) return;
        var relerStatus = false;
        var relerAmeacas = false;
        switch (evento.Tipo)
        {
            case TipoEvento.Ameaca:
                Avisar("Sentinela", "Ameaça detectada: " + evento.Detalhe, erro: true);
                relerStatus = relerAmeacas = true;
                break;
            case TipoEvento.AmeacaTratada:
                Avisar("Sentinela", "O Defender tratou: " + evento.Detalhe, rotina: false);
                relerStatus = relerAmeacas = true;
                break;
            case TipoEvento.Protecao:
                relerStatus = true;
                if (evento.Id is 5001 or 5010 or 5012)
                {
                    Avisar("Sentinela", evento.Titulo, erro: true);
                }
                break;
            case TipoEvento.Configuracao:
                Avisar("Sentinela", "Configuração do Defender mudou: " + evento.Detalhe + ". Se não foi você, abra a Segurança do Windows.", erro: true);
                break;
            case TipoEvento.Varredura when evento.Id == 1001:
                Avisar("Sentinela", evento.Titulo + ": " + evento.Detalhe, rotina: true);
                relerStatus = true;
                break;
            case TipoEvento.Assinaturas:
                relerStatus = true;
                if (evento.Id == 2001) Avisar("Sentinela", evento.Titulo, erro: true);
                break;
        }
        _janela?.ReceberEventoDefender(relerStatus, relerAmeacas);
    }

    public void AtualizarIcone(NivelStatus nivel, string texto, string? aviso = null)
    {
        try
        {
            var anterior = _nivelStatus;
            var mudou = anterior != nivel;
            _nivelStatus = nivel;

            if (mudou)
            {
                if (anterior is { } previo ? nivel > previo : nivel != NivelStatus.Ok)
                    Diario.Registrar("alerta", $"Status mudou de {anterior?.ToString() ?? "desconhecido"} para {nivel}: {texto}");
                else if (anterior != null)
                    Diario.Registrar("status", $"Status voltou para {nivel}");
            }

            if (_bandeja == null) return;
            _bandeja.Text = texto.Length > 63 ? texto[..63] : texto;
            if (!mudou) return;

            try
            {
                if (_icones.Count == 0)
                {
                    var icones = new Dictionary<NivelStatus, System.Drawing.Icon>();
                    try
                    {
                        foreach (var (status, nome) in new[] { (NivelStatus.Ok, "ok"), (NivelStatus.Atencao, "atencao"), (NivelStatus.Alerta, "alerta") })
                        {
                            using var stream = GetResourceStream(new Uri($"pack://application:,,,/Icones/status-{nome}.ico")).Stream;
                            using var icone = new System.Drawing.Icon(stream);
                            icones.Add(status, (System.Drawing.Icon)icone.Clone());
                        }
                    }
                    catch
                    {
                        foreach (var icone in icones.Values) icone.Dispose();
                        throw;
                    }
                    _icones = icones;
                }
                _bandeja.Icon = _icones[nivel];
            }
            catch { /* Mantém o ícone atual se os recursos não puderem ser carregados. */ }

            if (nivel == NivelStatus.Alerta)
                Avisar("Sentinela", aviso ?? "Atenção: uma proteção do Windows Defender está desligada. Abra o Sentinela para ver.", erro: true);
        }
        catch { /* A atualização da bandeja não pode interromper o aplicativo. */ }
    }

    public void Sair()
    {
        Saindo = true;
        if (_bandeja != null) { _bandeja.Visible = false; _bandeja.Dispose(); }
        _janela?.Close();
        Shutdown();
    }

    public void AtualizarAndamentoVarredura(string texto)
    {
        if (_bandeja != null) _bandeja.Text = texto.Length > 63 ? texto[..63] : texto;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Saindo = true;
        _timerSemanal.Stop();
        _timerReinicio?.Dispose();
        _timerAtualizacao?.Dispose();
        _timerAtualizacao = null;
        try { _ctsAtualizacao?.Cancel(); _ctsAtualizacao?.Dispose(); } catch { }
        _ctsAtualizacao = null;
        _pedidos?.Dispose();
        _vigia?.Dispose();
        _vigiaInicializacao?.Dispose();
        _timerAvisos.Stop();
        _bandeja?.Dispose();
        foreach (var icone in _icones.Values) icone.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
