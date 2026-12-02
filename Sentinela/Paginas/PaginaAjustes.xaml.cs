using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Sentinela.Servicos;
using static Sentinela.Servicos.Formatos;

namespace Sentinela.Paginas;

public partial class PaginaAjustes : UserControl
{
    public bool Carregada { get; private set; }
    private bool _preparandoSemanal;
    private ResultadoConsultaAtualizacao? _ultimoResultadoAtualizacao;
    private bool _consultandoAtualizacao;
    private bool _atualizando;
    private CancellationTokenSource? _ctsAtualizacao;

    public event Action<ResultadoConsultaAtualizacao?>? ResultadoAtualizacaoMudou;

    internal static bool AlvoAjudaPermitido(string? alvo) => alvo is
        "https://github.com/nilknarfsam" or
        "https://samfieldsoak.com.br" or
        "https://www.instagram.com/samfieldsoak" or
        "https://www.linkedin.com/in/franklin-carvalho-45032a164/";

    public PaginaAjustes() => InitializeComponent();

    internal void SelecionarAbaSobreAjuda() => AbasAjustes.SelectedItem = AbaSobreAjuda;

    internal void SelecionarSecaoAtualizacoes()
    {
        AbasAjustes.SelectedIndex = 0;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsVisible) CartaoAtualizacoes.BringIntoView();
        }));
    }

    public void AplicarResultadoConsulta(ResultadoConsultaAtualizacao? resultado)
    {
        _ultimoResultadoAtualizacao = resultado;
        if (_atualizando) return;

        if (resultado == null)
        {
            TxtEstadoAtualizacao.Text = $"Versão atual: {Atualizador.FormatarVersao(Atualizador.VersaoInstalada())}.";
            BtnAtualizarAgora.Visibility = Visibility.Collapsed;
            TxtAvisoAdminAtualizacao.Visibility = Visibility.Collapsed;
            TxtNotasAtualizacao.Text = "";
            PainelNotasAtualizacao.Visibility = Visibility.Collapsed;
            return;
        }

        TxtEstadoAtualizacao.Text = resultado.Mensagem;
        if (resultado.Estado == EstadoConsultaAtualizacao.Disponivel)
        {
            var ehAdmin = Sistema.EhAdmin();
            BtnAtualizarAgora.Visibility = Visibility.Visible;
            BtnAtualizarAgora.IsEnabled = ehAdmin && !_consultandoAtualizacao;
            TxtAvisoAdminAtualizacao.Visibility = ehAdmin ? Visibility.Collapsed : Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(resultado.Notas))
            {
                TxtNotasAtualizacao.Text = resultado.Notas;
                PainelNotasAtualizacao.Visibility = Visibility.Visible;
            }
            else
            {
                TxtNotasAtualizacao.Text = "";
                PainelNotasAtualizacao.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            BtnAtualizarAgora.Visibility = Visibility.Collapsed;
            TxtAvisoAdminAtualizacao.Visibility = Visibility.Collapsed;
            TxtNotasAtualizacao.Text = "";
            PainelNotasAtualizacao.Visibility = Visibility.Collapsed;
        }
    }

    internal void CancelarAtualizacao()
    {
        try
        {
            _ctsAtualizacao?.Cancel();
            _ctsAtualizacao?.Dispose();
            _ctsAtualizacao = null;
        }
        catch { }
    }

    public async Task Carregar()
    {
        Carregada = true;
        _preparandoSemanal = true;
        DiaSemanal.ItemsSource = new[] { "Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira", "Quinta-feira", "Sexta-feira", "Sábado" };
        HoraSemanal.ItemsSource = Enumerable.Range(0, 24).Select(h => $"{h:00}:00");
        ChkSemanal.IsChecked = Configuracoes.Atual.VarreduraSemanalLigada;
        DiaSemanal.SelectedIndex = (int)Configuracoes.Atual.DiaVarreduraSemanal;
        HoraSemanal.SelectedIndex = Configuracoes.Atual.HoraVarreduraSemanal;
        _preparandoSemanal = false;
        AjustarControlesSemanais();
        await AtualizarUltimaCompleta();
        ListaProjetos.ItemsSource = Configuracoes.Atual.ListarPastasProjetos();
        // schtasks pode demorar: roda fora da thread da tela.
        MostrarInicializacao(await Task.Run(TarefaInicializacao.EstaLigada));
        ChkBandeja.IsChecked = Configuracoes.Atual.FecharParaBandeja;
        ChkAvisos.IsChecked = Configuracoes.Atual.AvisosDeRotina;
        ChkProcurarAtualizacoes.IsChecked = Configuracoes.Atual.ProcurarAtualizacoes;
        if (!_atualizando) AplicarResultadoConsulta(_ultimoResultadoAtualizacao);
        TxtDiario.Text = $"{await Task.Run(() => Diario.Ler(30).Count)} entrada(s) nos últimos 30 dias.";
        TxtVersao.Text = $"Versão {Versao}";
        TxtExecutavel.Text = Environment.ProcessPath;
    }

    public async Task AtualizarUltimaCompleta()
    {
        var status = await Task.Run(() => { try { return Defender.LerStatus(); } catch { return null; } });
        TxtUltimaCompleta.Text = "Última varredura completa: " + (status == null ? "não consegui consultar" :
            status.UltimaVarreduraCompleta is { } data ? data.ToString("dd/MM/yyyy HH:mm") : "nunca feita");
    }

    private void AjustarControlesSemanais() => DiaSemanal.IsEnabled = HoraSemanal.IsEnabled = ChkSemanal.IsChecked == true;

    private async void Semanal_Changed(object sender, RoutedEventArgs e)
    {
        if (_preparandoSemanal || DiaSemanal == null || HoraSemanal == null || DiaSemanal.SelectedIndex < 0 || HoraSemanal.SelectedIndex < 0) return;
        var config = Configuracoes.Atual;
        config.AlterarRotinaSemanal(ChkSemanal.IsChecked == true,
            (DayOfWeek)DiaSemanal.SelectedIndex, HoraSemanal.SelectedIndex, DateTime.Now);
        AjustarControlesSemanais();
        await Task.Run(config.Salvar);
    }

    private void MostrarInicializacao(bool? ligada)
    {
        ChkInicializacao.IsChecked = ligada == true;
        ChkInicializacao.IsEnabled = ligada != null && Sistema.EhAdmin();
        TxtInicializacao.Text = ligada == null
            ? "O Sentinela não está instalado. Rode o instalar-sentinela.bat como administrador."
            : !Sistema.EhAdmin() ? "Abra como administrador para mudar."
            : "Abre na bandeja, perto do relógio.";
    }

    private async void Inicializacao_Click(object sender, RoutedEventArgs e)
    {
        var ligar = ChkInicializacao.IsChecked == true;
        ChkInicializacao.IsEnabled = false;
        var resultado = await Task.Run(() => TarefaInicializacao.Definir(ligar));
        MostrarInicializacao(await Task.Run(TarefaInicializacao.EstaLigada));
        TxtInicializacao.Text = resultado.mensagem;
        Configuracoes.Atual.Salvar();
    }

    private void Bandeja_Click(object sender, RoutedEventArgs e)
    {
        Configuracoes.Atual.FecharParaBandeja = ChkBandeja.IsChecked == true;
        Configuracoes.Atual.Salvar();
    }

    private void Avisos_Click(object sender, RoutedEventArgs e)
    {
        Configuracoes.Atual.AvisosDeRotina = ChkAvisos.IsChecked == true;
        Configuracoes.Atual.Salvar();
    }

    private async void ProcurarAtualizacoes_Click(object sender, RoutedEventArgs e)
    {
        Configuracoes.Atual.ProcurarAtualizacoes = ChkProcurarAtualizacoes.IsChecked == true;
        await Task.Run(Configuracoes.Atual.Salvar);
    }

    private async void ProcurarAtualizacaoAgora_Click(object sender, RoutedEventArgs e)
    {
        if (_consultandoAtualizacao || _atualizando) return;
        _consultandoAtualizacao = true;
        try
        {
            BtnProcurarAtualizacao.IsEnabled = false;
            if (BtnAtualizarAgora.Visibility == Visibility.Visible) BtnAtualizarAgora.IsEnabled = false;
            TxtEstadoAtualizacao.Text = "Procurando atualizações...";

            CancelarAtualizacao();
            _ctsAtualizacao = new CancellationTokenSource();
            var ct = _ctsAtualizacao.Token;

            var resultado = await Atualizador.ConsultarAsync(ct);
            if (ct.IsCancellationRequested) return;

            if (resultado.Estado is EstadoConsultaAtualizacao.SemNovidade or EstadoConsultaAtualizacao.Disponivel)
            {
                Configuracoes.Atual.UltimaConsultaAtualizacao = DateTime.Now;
                await Task.Run(Configuracoes.Atual.Salvar);
            }

            AplicarResultadoConsulta(resultado);
            ResultadoAtualizacaoMudou?.Invoke(resultado);
        }
        catch (Exception ex)
        {
            Diario.Registrar("atualizacao", $"Falha ao procurar atualizações: {ex.Message}");
            TxtEstadoAtualizacao.Text = "Não foi possível procurar atualizações agora. Tente novamente.";
        }
        finally
        {
            _consultandoAtualizacao = false;
            BtnProcurarAtualizacao.IsEnabled = true;
            if (_ultimoResultadoAtualizacao?.Estado == EstadoConsultaAtualizacao.Disponivel)
                BtnAtualizarAgora.IsEnabled = Sistema.EhAdmin();
        }
    }

    private async void AtualizarAgora_Click(object sender, RoutedEventArgs e)
    {
        if (_atualizando || _consultandoAtualizacao) return;
        if (_ultimoResultadoAtualizacao is not { Estado: EstadoConsultaAtualizacao.Disponivel } resultado) return;

        _atualizando = true;
        var instalacaoIniciada = false;
        var baixando = true;
        try
        {
            BtnProcurarAtualizacao.IsEnabled = false;
            BtnAtualizarAgora.IsEnabled = false;
            BarraProgressoAtualizacao.Value = 0;
            BarraProgressoAtualizacao.Visibility = Visibility.Visible;
            TxtProgressoAtualizacao.Text = "Baixando e conferindo... 0%";
            TxtProgressoAtualizacao.Visibility = Visibility.Visible;

            CancelarAtualizacao();
            _ctsAtualizacao = new CancellationTokenSource();
            var ct = _ctsAtualizacao.Token;
            var progresso = new Progress<double>(p =>
            {
                if (ct.IsCancellationRequested || !_atualizando || !baixando) return;
                BarraProgressoAtualizacao.Value = p;
                TxtProgressoAtualizacao.Text = $"Baixando e conferindo... {p:0}%";
            });

            var download = await Atualizador.BaixarEConferirAsync(resultado, progresso, ct);
            baixando = false;
            if (ct.IsCancellationRequested) return;
            if (!download.Sucesso || download.CaminhoMsi == null || download.Sha256Esperado == null || download.VersaoNova == null)
            {
                TxtEstadoAtualizacao.Text = download.Mensagem;
                return;
            }

            TxtProgressoAtualizacao.Text = "Iniciando instalador...";
            var inst = await Task.Run(() => Atualizador.Instalar(download.CaminhoMsi, download.Sha256Esperado, download.VersaoNova));
            instalacaoIniciada = inst.Iniciada;
            if (instalacaoIniciada)
            {
                TxtEstadoAtualizacao.Text = "Instalador iniciado. O Sentinela será atualizado em instantes.";
                TxtProgressoAtualizacao.Text = "Instalando atualização... O Sentinela vai fechar e abrir de novo. Se nada acontecer em alguns minutos, reabra o Sentinela.";
                TxtProgressoAtualizacao.Visibility = Visibility.Visible;
                return;
            }

            if (ct.IsCancellationRequested) return;
            TxtEstadoAtualizacao.Text = inst.Mensagem;
        }
        catch (Exception ex)
        {
            Diario.Registrar("atualizacao", $"Falha ao atualizar: {ex.Message}");
            if (!instalacaoIniciada)
                TxtEstadoAtualizacao.Text = "Não foi possível atualizar agora. Tente novamente.";
        }
        finally
        {
            baixando = false;
            BarraProgressoAtualizacao.Visibility = Visibility.Collapsed;
            if (!instalacaoIniciada)
            {
                _atualizando = false;
                TxtProgressoAtualizacao.Visibility = Visibility.Collapsed;
                BtnProcurarAtualizacao.IsEnabled = true;
                if (_ultimoResultadoAtualizacao?.Estado == EstadoConsultaAtualizacao.Disponivel)
                    BtnAtualizarAgora.IsEnabled = Sistema.EhAdmin();
            }
        }
    }

    private void AbrirDiario_Click(object sender, RoutedEventArgs e) => Tentar(() =>
    {
        var pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sentinela");
        if (!ArquivosSeguros.PastaSegura(pasta)) return;
        Process.Start(new ProcessStartInfo(CaminhosSistema.Explorer, $"\"{pasta}\"") { UseShellExecute = true });
    });

    private async void AbrirLinkAjuda_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string alvo } || !AlvoAjudaPermitido(alvo))
        {
            TxtResultadoLinkAjuda.Text = "Este link não está disponível.";
            return;
        }

        TxtResultadoLinkAjuda.Text = "";
        // Sem elevação: o navegador não herda o administrador do Sentinela (CONFERENCIAS.md, C1.1).
        var abriu = await Task.Run(() => NavegadorSeguro.Abrir(alvo));
        if (!abriu) TxtResultadoLinkAjuda.Text = "Não foi possível abrir o link. Confira o navegador padrão e tente novamente.";
    }

    private async void AdicionarPasta_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta dos seus projetos" };
        if (dialogo.ShowDialog() != true) return;
        if (!Configuracoes.ValidarPastaProjeto(dialogo.FolderName, out var pasta, out var motivo))
        {
            MessageBox.Show(Window.GetWindow(this), motivo, "Pasta ignorada", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Configuracoes.Atual.AdicionarPastaProjeto(pasta);
        ListaProjetos.ItemsSource = Configuracoes.Atual.ListarPastasProjetos();
        await Task.Run(Configuracoes.Atual.Salvar);
    }
    private async void RemoverPasta_Click(object sender, RoutedEventArgs e)
    {
        if (ListaProjetos.SelectedItem is not Configuracoes.PastaProjeto pasta) return;
        if (MessageBox.Show(Window.GetWindow(this), $"Remover esta pasta da lista de projetos?\n\n{pasta.Caminho}",
            "Remover pasta", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Configuracoes.Atual.RemoverPastaProjeto(pasta);
        ListaProjetos.ItemsSource = Configuracoes.Atual.ListarPastasProjetos();
        await Task.Run(Configuracoes.Atual.Salvar);
    }
}
