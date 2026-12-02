using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Sentinela.Servicos;
using Xunit.Abstractions;

namespace Sentinela.Testes;

[Collection("Diário")]
public sealed class AtualizadorTestes : IDisposable
{
    private const string UrlMsiPadrao =
        "https://github.com/nilknarfsam/sentinela/releases/download/v1.9.0/Sentinela.Instalador.msi";

    private const string UrlSomasPadrao =
        "https://github.com/nilknarfsam/sentinela/releases/download/v1.9.0/SHA256SUMS";

    private const string UrlHtmlPadrao =
        "https://github.com/nilknarfsam/sentinela/releases/tag/v1.9.0";

    private readonly ITestOutputHelper _saida;
    private readonly string _pastaTemp = Path.Combine(
        Path.GetTempPath(),
        "SentinelaTesteAtualizador_" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _juncoesCriadas = [];
    private readonly bool _diarioDesligadoAnterior;
    private readonly string? _diarioPastaAnterior;

    public AtualizadorTestes(ITestOutputHelper saida)
    {
        _saida = saida;
        _diarioDesligadoAnterior = Diario.Desligado;
        _diarioPastaAnterior = Diario.PastaTeste;
        Diario.PastaTeste = Path.Combine(_pastaTemp, "diario");
        Diario.Desligado = true;
    }

    public void Dispose()
    {
        Diario.PastaTeste = _diarioPastaAnterior;
        Diario.Desligado = _diarioDesligadoAnterior;

        for (var i = _juncoesCriadas.Count - 1; i >= 0; i--)
        {
            var juncao = _juncoesCriadas[i];
            try
            {
                if (Directory.Exists(juncao))
                    Directory.Delete(juncao);
            }
            catch { /* Melhor esforço na limpeza de junctions temporárias. */ }
        }

        try
        {
            if (Directory.Exists(_pastaTemp))
                Directory.Delete(_pastaTemp, recursive: true);
        }
        catch { /* Melhor esforço na limpeza da pasta temporária. */ }
    }

    // 1. Versão maior / igual / menor e normalização

    [Fact]
    public void AnalisarRespostaRelease_VersaoMaiorDevolveDisponivelComDadosCompletos()
    {
        var json = JsonRelease(
            tag: "v1.9.0",
            body: "## Novidades\n* Correção rápida",
            tamanhoMsi: 123_456);

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.Disponivel, resultado.Estado);
        Assert.Equal(new Version(1, 8, 0, 0), resultado.VersaoAtual);
        Assert.Equal(new Version(1, 9, 0, 0), resultado.VersaoNova);
        Assert.Equal(UrlMsiPadrao, resultado.UrlMsi);
        Assert.Equal(UrlSomasPadrao, resultado.UrlSomas);
        Assert.Equal(123_456L, resultado.TamanhoMsi);
        Assert.Equal(UrlHtmlPadrao, resultado.UrlPaginaRelease);
        Assert.Equal("Novidades\n• Correção rápida", resultado.Notas);
    }

    [Theory]
    [InlineData(1, 8, 0, -1)]
    [InlineData(1, 8, 0, 0)]
    public void AnalisarRespostaRelease_VersaoIgualDevolveSemNovidade(int major, int minor, int build, int revision)
    {
        var instalada = revision < 0
            ? new Version(major, minor, build)
            : new Version(major, minor, build, revision);

        var resultado = Atualizador.AnalisarRespostaRelease(JsonRelease("v1.8.0"), instalada);

        Assert.Equal(EstadoConsultaAtualizacao.SemNovidade, resultado.Estado);
        Assert.Null(resultado.VersaoNova);
        Assert.Equal(new Version(1, 8, 0, 0), resultado.VersaoAtual);
    }

    [Fact]
    public void AnalisarRespostaRelease_VersaoMenorRecusaDowngrade()
    {
        var resultado = Atualizador.AnalisarRespostaRelease(JsonRelease("v1.7.1"), new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.SemNovidade, resultado.Estado);
        Assert.Null(resultado.VersaoNova);
    }

    [Fact]
    public void VersaoInstalada_RetornaVersaoNormalizadaComQuatroComponentes()
    {
        var versao = Atualizador.VersaoInstalada();

        Assert.Equal(new Version(1, 8, 0, 0), versao);
        Assert.Equal(0, versao.Revision);
    }

    // 2. prerelease e draft ignorados

    [Fact]
    public void AnalisarRespostaRelease_PrereleaseComVersaoMaiorIgnorado()
    {
        var json = JsonRelease("v9.9.0", prerelease: true);

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.SemNovidade, resultado.Estado);
        Assert.Null(resultado.VersaoNova);
    }

    [Fact]
    public void AnalisarRespostaRelease_DraftComVersaoMaiorIgnorado()
    {
        var json = JsonRelease("v9.9.0", draft: true);

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.SemNovidade, resultado.Estado);
        Assert.Null(resultado.VersaoNova);
    }

    // 3. JSON malformado

    [Theory]
    [InlineData("{invalido")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("""{"tag_name": 190, "assets": []}""")]
    [InlineData("""{"tag_name": null, "assets": []}""")]
    [InlineData("""{"tag_name": "v1.9.0", "assets": "nao-array"}""")]
    [InlineData("""{"tag_name": "v1.9.0", "assets": {}}""")]
    [InlineData("""{"draft": "true", "tag_name": "v1.9.0", "assets": []}""")]
    [InlineData("""{"prerelease": 1, "tag_name": "v1.9.0", "assets": []}""")]
    public void AnalisarRespostaRelease_JsonMalformadoDevolveErroSemExcecao(string json)
    {
        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
        Assert.Null(resultado.VersaoNova);
    }

    // 4. Tag sem "v" ou inválida

    [Theory]
    [InlineData("1.9.0")]
    [InlineData("v1.9")]
    [InlineData("v1.9.0-beta")]
    [InlineData("vx.y.z")]
    [InlineData("")]
    [InlineData(null)]
    public void ConverterTagVersao_EAnalise_RecusamTagInvalida(string? tag)
    {
        Assert.Null(Atualizador.ConverterTagVersao(tag));

        if (tag != null)
        {
            var json = JsonRelease(tag);
            var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));
            Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
        }
        else
        {
            var json = """{"tag_name": null, "assets": []}""";
            var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));
            Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
        }
    }

    // 5. Asset faltando ou inválido

    [Fact]
    public void AnalisarRespostaRelease_SemMsiDevolveErro()
    {
        var json = JsonSerializer.Serialize(new
        {
            tag_name = "v1.9.0",
            draft = false,
            prerelease = false,
            assets = new object[]
            {
                new { name = Atualizador.NomeAssetSomas, browser_download_url = UrlSomasPadrao, size = 128 }
            }
        });

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
    }

    [Fact]
    public void AnalisarRespostaRelease_SemSha256SumsDevolveErro()
    {
        var json = JsonSerializer.Serialize(new
        {
            tag_name = "v1.9.0",
            draft = false,
            prerelease = false,
            assets = new object[]
            {
                new { name = Atualizador.NomeAssetMsi, browser_download_url = UrlMsiPadrao, size = 1024 }
            }
        });

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
    }

    [Fact]
    public void AnalisarRespostaRelease_AssetsVazioDevolveErro()
    {
        var json = """{"tag_name":"v1.9.0","draft":false,"prerelease":false,"assets":[]}""";

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
    }

    [Theory]
    [InlineData("https://evil.com/Sentinela.Instalador.msi", 1024L)]
    [InlineData("http://github.com/nilknarfsam/sentinela/releases/download/v1.9.0/Sentinela.Instalador.msi", 1024L)]
    [InlineData("https://github.com/outro/repo/releases/download/v1.9.0/Sentinela.Instalador.msi", 1024L)]
    [InlineData("https://github.com/Nilknarfsam/sentinela/releases/download/v1.9.0/Sentinela.Instalador.msi", 1024L)]
    [InlineData("https://objects.githubusercontent.com/nilknarfsam/sentinela/releases/download/v1.9.0/Sentinela.Instalador.msi", 1024L)]
    [InlineData(UrlMsiPadrao, 0L)]
    [InlineData(UrlMsiPadrao, -10L)]
    [InlineData(UrlMsiPadrao, Atualizador.TamanhoMaximoMsi + 1)]
    public void AnalisarRespostaRelease_AssetComUrlOuTamanhoInvalidoDevolveErro(string urlMsi, long tamanhoMsi)
    {
        var json = JsonRelease("v1.9.0", urlMsi: urlMsi, tamanhoMsi: tamanhoMsi);

        var resultado = Atualizador.AnalisarRespostaRelease(json, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
    }

    [Theory]
    [InlineData("https://github.com/outro/repo/releases/download/v1.9.0/SHA256SUMS")]
    [InlineData("https://github.com/nilknarfsam/outro/releases/download/v1.9.0/SHA256SUMS")]
    [InlineData("https://github.com/Nilknarfsam/sentinela/releases/download/v1.9.0/SHA256SUMS")]
    [InlineData("https://release-assets.githubusercontent.com/nilknarfsam/sentinela/releases/download/v1.9.0/SHA256SUMS")]
    [InlineData("https://github.com/nilknarfsam/sentinela/releases/download/../../../../outro/repo/releases/download/v1.9.0/SHA256SUMS")]
    [InlineData("https://github.com/nilknarfsam/sentinela/releases/download/%2e%2e/SHA256SUMS")]
    public async Task UrlAssetInicial_RecusaOutroRepositorioHostNaoGitHubOuTraversal(string urlInvalida)
    {
        Assert.Null(Atualizador.ValidarUrlAssetInicial(urlInvalida));

        var jsonSomas = JsonRelease("v1.9.0", urlSomas: urlInvalida);
        var resConsulta = Atualizador.AnalisarRespostaRelease(jsonSomas, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resConsulta.Estado);

        var handler = new HandlerHttpFalso((_, _) =>
            throw new InvalidOperationException("Não deveria requisitar URL inicial inválida."));
        var consultaForjada = ConsultaDisponivel(1024) with { UrlMsi = urlInvalida };
        var resDownload = await Atualizador.BaixarEConferirInternoAsync(
            consultaForjada,
            handler,
            CriarSubpasta("url-inicial-invalida"),
            ehAdmin: () => true,
            aplicarAcl: false);
        Assert.False(resDownload.Sucesso);
        Assert.Empty(handler.Requisicoes);
    }

    // 6. Validação de host/URL

    [Fact]
    public void UrlPermitida_ConsultaAceitaSomenteApiGitHub()
    {
        Assert.True(Atualizador.UrlPermitida(Atualizador.UrlUltimoRelease, consulta: true));
        Assert.NotNull(Atualizador.ValidarUrl(Atualizador.UrlUltimoRelease, consulta: true));

        Assert.False(Atualizador.UrlPermitida("https://github.com/nilknarfsam/sentinela/releases/latest", consulta: true));
        Assert.False(Atualizador.UrlPermitida("https://objects.githubusercontent.com/arquivo", consulta: true));
        Assert.False(Atualizador.UrlPermitida("https://release-assets.githubusercontent.com/arquivo", consulta: true));
    }

    [Fact]
    public void UrlPermitida_DownloadAceitaHostsGitHubERecusaApi()
    {
        Assert.True(Atualizador.UrlPermitida("https://github.com/nilknarfsam/sentinela/releases/download/v1.9.0/Sentinela.Instalador.msi", consulta: false));
        Assert.True(Atualizador.UrlPermitida("https://objects.githubusercontent.com/github-production-release-asset/123", consulta: false));
        Assert.True(Atualizador.UrlPermitida("https://release-assets.githubusercontent.com/github-production-release-asset/123", consulta: false));

        Assert.False(Atualizador.UrlPermitida("https://api.github.com/repos/nilknarfsam/sentinela/releases/latest", consulta: false));
    }

    [Theory]
    [InlineData("https://github.com.evil.com/x")]
    [InlineData("https://evil.com/github.com")]
    [InlineData("https://sub.github.com/x")]
    [InlineData("http://github.com/x")]
    [InlineData("https://user@github.com/x")]
    [InlineData("https://user:senha@github.com/x")]
    [InlineData("https://github.com:8443/x")]
    [InlineData(" https://github.com/x")]
    [InlineData("https://github.com/x\n")]
    [InlineData("https://github.com/\"x")]
    [InlineData("https://api.github.com.evil.com/x")]
    [InlineData("https://user@api.github.com/x")]
    [InlineData("https://api.github.com:8443/x")]
    [InlineData("https://@github.com/x")]
    [InlineData(@"https://github.com\@evil.com/x")]
    public void UrlPermitida_RecusaUrlsMaliciosasOuMalformadasEmAmbosModos(string url)
    {
        Assert.False(Atualizador.UrlPermitida(url, consulta: true));
        Assert.False(Atualizador.UrlPermitida(url, consulta: false));
        Assert.Null(Atualizador.ValidarUrl(url, consulta: true));
        Assert.Null(Atualizador.ValidarUrl(url, consulta: false));
    }

    // 7. Redirecionamento manual

    [Fact]
    public async Task BaixarEConferirInternoAsync_AceitaRedirecionamentosValidosAteCincoSaltos()
    {
        var conteudoMsi = Encoding.UTF8.GetBytes("MSI-FAKE-CONTEUDO-VALIDO");
        var hash = CalcularSha256Hex(conteudoMsi);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("redir-ok");

        var saltosMsi = new[]
        {
            "https://release-assets.githubusercontent.com/salto1/Sentinela.Instalador.msi",
            "https://objects.githubusercontent.com/salto2/Sentinela.Instalador.msi",
            "https://github.com/salto3/Sentinela.Instalador.msi",
            "https://release-assets.githubusercontent.com/salto4/Sentinela.Instalador.msi",
            "https://objects.githubusercontent.com/final/Sentinela.Instalador.msi"
        };

        var indiceSalto = 0;
        var handler = new HandlerHttpFalso((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == UrlSomasPadrao)
                return Task.FromResult(RespostaTexto(HttpStatusCode.OK, somas));

            if (indiceSalto < saltosMsi.Length)
            {
                var destino = saltosMsi[indiceSalto++];
                return Task.FromResult(RespostaRedirecionamento(HttpStatusCode.Found, destino));
            }

            Assert.Equal(saltosMsi[^1], url);
            return Task.FromResult(RespostaBytes(HttpStatusCode.OK, conteudoMsi));
        });

        var consulta = ConsultaDisponivel(conteudoMsi.Length);
        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            consulta,
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.NotNull(resultado.CaminhoMsi);
        Assert.True(File.Exists(resultado.CaminhoMsi));
        Assert.Equal(hash, resultado.Sha256Esperado);
    }

    [Theory]
    [InlineData("https://evil.com/a.msi")]
    [InlineData("http://github.com/a.msi")]
    [InlineData("https://api.github.com/a.msi")]
    public async Task BaixarEConferirInternoAsync_RecusaRedirecionamentoParaHostProibido(string destinoProibido)
    {
        var conteudoMsi = Encoding.UTF8.GetBytes("MSI-FAKE");
        var hash = CalcularSha256Hex(conteudoMsi);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("redir-proibido");

        var handler = new HandlerHttpFalso((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == UrlSomasPadrao)
                return Task.FromResult(RespostaTexto(HttpStatusCode.OK, somas));

            return Task.FromResult(RespostaRedirecionamento(HttpStatusCode.Found, destinoProibido));
        });

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudoMsi.Length),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.False(resultado.Sucesso);
        Assert.DoesNotContain(handler.Requisicoes, r => r.Uri!.AbsoluteUri == destinoProibido);
        Assert.Empty(Directory.EnumerateFiles(pastaDestino));
    }

    [Fact]
    public async Task ConsultarInternoAsync_RecusaRedirecionamentoParaHostProibido()
    {
        var handler = new HandlerHttpFalso((_, _) =>
            Task.FromResult(RespostaRedirecionamento(HttpStatusCode.Found, "https://github.com/nilknarfsam/sentinela")));

        var resultado = await Atualizador.ConsultarInternoAsync(handler, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
        Assert.Single(handler.Requisicoes);
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_RecusaMaisDeCincoRedirecionamentos()
    {
        var conteudoMsi = Encoding.UTF8.GetBytes("MSI-FAKE");
        var hash = CalcularSha256Hex(conteudoMsi);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("redir-limite");

        var contadorMsi = 0;
        var handler = new HandlerHttpFalso((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == UrlSomasPadrao)
                return Task.FromResult(RespostaTexto(HttpStatusCode.OK, somas));

            contadorMsi++;
            return Task.FromResult(RespostaRedirecionamento(
                HttpStatusCode.Found,
                $"https://objects.githubusercontent.com/salto/{contadorMsi}"));
        });

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudoMsi.Length),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.False(resultado.Sucesso);
        Assert.Equal(Atualizador.MaximoRedirecionamentos + 1, contadorMsi);
        Assert.Empty(Directory.EnumerateFiles(pastaDestino));
    }

    // 8. SHA256SUMS e integridade

    [Fact]
    public void ExtrairSha256_AceitaFormatosValidosBomECaseInsensitive()
    {
        const string hashMsiUpper = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        const string hashOutro = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        var conteudoPadrao = $"\uFEFF{hashOutro}  OutroArquivo.zip\r\n{hashMsiUpper}  {Atualizador.NomeAssetMsi}\r\n";
        Assert.Equal(hashMsiUpper.ToLowerInvariant(), Atualizador.ExtrairSha256(conteudoPadrao, Atualizador.NomeAssetMsi));

        var conteudoAsterisco = $"{hashOutro} *Outro.msi\n{hashMsiUpper.ToLowerInvariant()} *{Atualizador.NomeAssetMsi}\n";
        Assert.Equal(hashMsiUpper.ToLowerInvariant(), Atualizador.ExtrairSha256(conteudoAsterisco, Atualizador.NomeAssetMsi));
    }

    [Fact]
    public void ExtrairSha256_RecusaEntradasInvalidasOuConflitantes()
    {
        var hashValido = new string('a', 64);
        var hashOutro = new string('b', 64);
        var hashCurto = new string('a', 63);
        var hashNaoHex = new string('a', 63) + "g";

        Assert.Null(Atualizador.ExtrairSha256($"{hashCurto}  {Atualizador.NomeAssetMsi}", Atualizador.NomeAssetMsi));
        Assert.Null(Atualizador.ExtrairSha256($"{hashNaoHex}  {Atualizador.NomeAssetMsi}", Atualizador.NomeAssetMsi));
        Assert.Null(Atualizador.ExtrairSha256($"{hashValido}  Outro.msi", Atualizador.NomeAssetMsi));
        Assert.Null(Atualizador.ExtrairSha256(
            $"{hashValido}  {Atualizador.NomeAssetMsi}\n{hashOutro}  {Atualizador.NomeAssetMsi}",
            Atualizador.NomeAssetMsi));
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_HashCertoCriaMsiFinalERemoveAntigosEParcial()
    {
        var conteudoMsi = Encoding.UTF8.GetBytes("CONTEUDO-MSI-1.9.0");
        var hash = CalcularSha256Hex(conteudoMsi);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("hash-certo");

        var msiAntigo = Path.Combine(pastaDestino, "Sentinela-1.7.0.msi");
        var parcialAntigo = Path.Combine(pastaDestino, "Sentinela-1.7.0.msi.parcial");
        await File.WriteAllTextAsync(msiAntigo, "antigo");
        await File.WriteAllTextAsync(parcialAntigo, "parcial-antigo");

        var handler = CriarHandlerDownload(somas, conteudoMsi);
        var ultimoProgresso = 0.0;
        var progresso = new Progress<double>(v => ultimoProgresso = v);

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudoMsi.Length),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false,
            progresso: progresso);

        var caminhoEsperado = Path.Combine(pastaDestino, "Sentinela-1.9.0.msi");
        Assert.True(resultado.Sucesso, resultado.Mensagem);
        Assert.Equal(caminhoEsperado, resultado.CaminhoMsi);
        Assert.Equal(hash, resultado.Sha256Esperado);
        Assert.True(File.Exists(caminhoEsperado));
        Assert.Equal(conteudoMsi, await File.ReadAllBytesAsync(caminhoEsperado));
        Assert.False(File.Exists(caminhoEsperado + ".parcial"));
        Assert.False(File.Exists(msiAntigo));
        Assert.False(File.Exists(parcialAntigo));
        Assert.True(ultimoProgresso >= 0);
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_HashErradoApagaParcialENaoDeixaMsiFinal()
    {
        var conteudoMsi = Encoding.UTF8.GetBytes("CONTEUDO-ADULTERADO");
        var hashErrado = new string('f', 64);
        var somas = $"{hashErrado}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("hash-errado");

        var handler = CriarHandlerDownload(somas, conteudoMsi);

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudoMsi.Length),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        var caminhoFinal = Path.Combine(pastaDestino, "Sentinela-1.9.0.msi");
        Assert.False(resultado.Sucesso);
        Assert.Null(resultado.CaminhoMsi);
        Assert.False(File.Exists(caminhoFinal));
        Assert.False(File.Exists(caminhoFinal + ".parcial"));
    }

    // 9. Limite de tamanho

    [Fact]
    public async Task BaixarEConferirInternoAsync_CortaMsiQueExcedeTamanhoEmStreamingEApagaParcial()
    {
        const int tamanhoInformado = 90_000;
        var corpoMaior = new byte[95_000];
        Random.Shared.NextBytes(corpoMaior);
        var hash = CalcularSha256Hex(corpoMaior);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("limite-streaming");

        var handler = new HandlerHttpFalso((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == UrlSomasPadrao)
                return Task.FromResult(RespostaTexto(HttpStatusCode.OK, somas));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ConteudoStreamSemTamanho(corpoMaior)
            });
        });

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(tamanhoInformado),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        var caminhoFinal = Path.Combine(pastaDestino, "Sentinela-1.9.0.msi");
        Assert.False(resultado.Sucesso);
        Assert.False(File.Exists(caminhoFinal));
        Assert.False(File.Exists(caminhoFinal + ".parcial"));
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_RecusaContentLengthMaiorQueEsperado()
    {
        const int tamanhoInformado = 100;
        var corpoMaior = new byte[120];
        var hash = CalcularSha256Hex(corpoMaior);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("limite-content-length");

        var handler = CriarHandlerDownload(somas, corpoMaior);

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(tamanhoInformado),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.False(resultado.Sucesso);
        Assert.Empty(Directory.EnumerateFiles(pastaDestino));
    }

    [Fact]
    public async Task ConsultarInternoAsync_RecusaJsonAcimaDeUmMegabyte()
    {
        var jsonGigante = Encoding.UTF8.GetBytes(new string(' ', Atualizador.TamanhoMaximoJson + 1));
        var handler = new HandlerHttpFalso((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ConteudoStreamSemTamanho(jsonGigante)
        }));

        var resultado = await Atualizador.ConsultarInternoAsync(handler, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.Erro, resultado.Estado);
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_RecusaSha256SumsAcimaDeSessentaEQuatroKilobytes()
    {
        var somasGigante = new byte[Atualizador.TamanhoMaximoSomas + 1];
        Array.Fill(somasGigante, (byte)'a');
        var pastaDestino = CriarSubpasta("limite-somas");

        var handler = new HandlerHttpFalso((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ConteudoStreamSemTamanho(somasGigante)
        }));

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(1024),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.False(resultado.Sucesso);
        Assert.Single(handler.Requisicoes);
    }

    // 10. DeveConsultar

    [Fact]
    public void DeveConsultar_RespeitaLigadoEIntervaloDe24Horas()
    {
        var agora = new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Local);

        Assert.False(Atualizador.DeveConsultar(null, agora, ligado: false));
        Assert.False(Atualizador.DeveConsultar(agora.AddDays(-10), agora, ligado: false));
        Assert.False(Atualizador.DeveConsultar(agora.AddHours(2), agora, ligado: false));

        Assert.True(Atualizador.DeveConsultar(null, agora, ligado: true));
        Assert.False(Atualizador.DeveConsultar(agora, agora, ligado: true));
        Assert.False(Atualizador.DeveConsultar(agora.AddHours(-23).AddMinutes(-59), agora, ligado: true));
        Assert.True(Atualizador.DeveConsultar(agora.AddHours(-24), agora, ligado: true));
        Assert.True(Atualizador.DeveConsultar(agora.AddHours(-30), agora, ligado: true));
        // Relógio voltou (ultimaConsulta no futuro): deve consultar novamente.
        Assert.True(Atualizador.DeveConsultar(agora.AddMinutes(1), agora, ligado: true));
        Assert.True(Atualizador.DeveConsultar(agora.AddDays(5), agora, ligado: true));
    }

    // 11. Erro de rede e cancelamento

    [Fact]
    public async Task ConsultarInternoAsync_ErroDeRedeECancelamentoDevolvemErroSemExcecao()
    {
        var handlerRede = new HandlerHttpFalso((_, _) => throw new HttpRequestException("sem rede"));
        var resRede = await Atualizador.ConsultarInternoAsync(handlerRede, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resRede.Estado);

        var handlerTimeout = new HandlerHttpFalso((_, _) => throw new TaskCanceledException("timeout"));
        var resTimeout = await Atualizador.ConsultarInternoAsync(handlerTimeout, new Version(1, 8, 0));
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resTimeout.Estado);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handlerCancelado = new HandlerHttpFalso((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct));
        var resCancelado = await Atualizador.ConsultarInternoAsync(handlerCancelado, new Version(1, 8, 0), cts.Token);
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resCancelado.Estado);
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_ErroDeRedeECancelamentoDevolvemFalhaSemExcecao()
    {
        var pastaDestino = CriarSubpasta("erro-rede-download");
        var consulta = ConsultaDisponivel(1024);

        var handlerRede = new HandlerHttpFalso((_, _) => throw new HttpRequestException("sem rede"));
        var resRede = await Atualizador.BaixarEConferirInternoAsync(
            consulta, handlerRede, pastaDestino, ehAdmin: () => true, aplicarAcl: false);
        Assert.False(resRede.Sucesso);

        var handlerTimeout = new HandlerHttpFalso((_, _) => throw new TaskCanceledException("timeout"));
        var resTimeout = await Atualizador.BaixarEConferirInternoAsync(
            consulta, handlerTimeout, pastaDestino, ehAdmin: () => true, aplicarAcl: false);
        Assert.False(resTimeout.Sucesso);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handlerCancelado = new HandlerHttpFalso((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct));
        var resCancelado = await Atualizador.BaixarEConferirInternoAsync(
            consulta, handlerCancelado, pastaDestino, ehAdmin: () => true, aplicarAcl: false, ct: cts.Token);
        Assert.False(resCancelado.Sucesso);
    }

    [Fact]
    public async Task ConsultarAsyncEBaixarEConferirAsync_TokenJaCanceladoDevolvemResultadoSemExcecao()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var resConsulta = await Atualizador.ConsultarAsync(cts.Token);
        Assert.Equal(EstadoConsultaAtualizacao.Erro, resConsulta.Estado);
        Assert.Contains("cancelada", resConsulta.Mensagem, StringComparison.OrdinalIgnoreCase);

        var resDownload = await Atualizador.BaixarEConferirAsync(ConsultaDisponivel(1024), ct: cts.Token);
        Assert.False(resDownload.Sucesso);
        Assert.Contains("cancelado", resDownload.Mensagem, StringComparison.OrdinalIgnoreCase);
    }

    // 12. Download sem admin

    [Fact]
    public async Task BaixarEConferirInternoAsync_SemAdminRecusaSemFazerRequisicaoHttp()
    {
        var handler = new HandlerHttpFalso((_, _) =>
            throw new InvalidOperationException("Não deveria fazer requisição HTTP sem administrador."));

        var resultado = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(1024),
            handler,
            CriarSubpasta("sem-admin"),
            ehAdmin: () => false,
            aplicarAcl: false);

        Assert.False(resultado.Sucesso);
        Assert.Equal("Abra o Sentinela como administrador para atualizar.", resultado.Mensagem);
        Assert.Empty(handler.Requisicoes);
    }

    // 13. Conferência dupla de SHA-256 em InstalarInterno e MontarComandoInstalacao

    [Fact]
    public void MontarComandoInstalacao_UsaMsiExecComArgumentListExatoESemShell()
    {
        const string msi = @"C:\ProgramData\Sentinela\Atualizacoes\Sentinela-1.9.0.msi";
        const string log = @"C:\ProgramData\Sentinela\Atualizacoes\instalacao-1.9.0.log";

        var inicio = Atualizador.MontarComandoInstalacao(msi, log);

        Assert.Equal(CaminhosSistema.MsiExec, inicio.FileName);
        Assert.True(Path.IsPathFullyQualified(inicio.FileName));
        Assert.EndsWith("msiexec.exe", inicio.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.False(inicio.UseShellExecute);
        Assert.Equal(Environment.SystemDirectory, inicio.WorkingDirectory);
        Assert.Equal(["/i", msi, "/passive", "/norestart", "/l*v", log], inicio.ArgumentList);
    }

    [Fact]
    public async Task InstalarInterno_ComHashValidoIniciaProcessoERetornaSucesso()
    {
        var pasta = CriarSubpasta("instalar-ok");
        var caminhoMsi = Path.Combine(pasta, "Sentinela-1.9.0.msi");
        var bytes = Encoding.UTF8.GetBytes("MSI-VALIDO");
        await File.WriteAllBytesAsync(caminhoMsi, bytes);
        var hash = CalcularSha256Hex(bytes);

        ProcessStartInfo? capturado = null;
        var escritaBloqueadaDuranteInicio = false;
        var exclusaoBloqueadaDuranteInicio = false;
        var leituraPermitidaDuranteInicio = false;

        var resultado = Atualizador.InstalarInterno(
            caminhoMsi,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pasta,
            ehAdmin: () => true,
            iniciarProcesso: psi =>
            {
                capturado = psi;

                try
                {
                    using var _ = new FileStream(caminhoMsi, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                }
                catch (IOException)
                {
                    escritaBloqueadaDuranteInicio = true;
                }

                try
                {
                    File.Delete(caminhoMsi);
                }
                catch (IOException)
                {
                    exclusaoBloqueadaDuranteInicio = true;
                }

                using (var leitura = new FileStream(caminhoMsi, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    leituraPermitidaDuranteInicio = leitura.Length == bytes.Length;
                }

                return true;
            });

        Assert.True(resultado.Iniciada);
        Assert.True(escritaBloqueadaDuranteInicio);
        Assert.True(exclusaoBloqueadaDuranteInicio);
        Assert.True(leituraPermitidaDuranteInicio);
        Assert.Equal(Path.Combine(pasta, "instalacao-1.9.0.log"), resultado.CaminhoLog);
        Assert.NotNull(capturado);
        Assert.Equal(CaminhosSistema.MsiExec, capturado!.FileName);
        Assert.Equal(Environment.SystemDirectory, capturado.WorkingDirectory);
        Assert.Equal(["/i", caminhoMsi, "/passive", "/norestart", "/l*v", resultado.CaminhoLog!], capturado.ArgumentList);
        Assert.True(File.Exists(caminhoMsi));
    }

    [Fact]
    public async Task InstalarInterno_MsiAdulteradoEmDiscoRecusaExecucaoEApagaArquivo()
    {
        var pasta = CriarSubpasta("instalar-adulterado");
        var caminhoMsi = Path.Combine(pasta, "Sentinela-1.9.0.msi");
        var bytesOriginais = Encoding.UTF8.GetBytes("MSI-ORIGINAL");
        var hashOriginal = CalcularSha256Hex(bytesOriginais);
        await File.WriteAllBytesAsync(caminhoMsi, Encoding.UTF8.GetBytes("MSI-ADULTERADO"));

        var chamado = false;
        var resultado = Atualizador.InstalarInterno(
            caminhoMsi,
            hashOriginal,
            new Version(1, 9, 0),
            pastaEsperada: pasta,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                chamado = true;
                return true;
            });

        Assert.False(resultado.Iniciada);
        Assert.False(chamado);
        Assert.False(File.Exists(caminhoMsi));
    }

    [Fact]
    public async Task InstalarInterno_RecusaCaminhoForaDaPastaSeguraESemAdmin()
    {
        var pastaSegura = CriarSubpasta("instalar-segura");
        var pastaFora = CriarSubpasta("instalar-fora");
        var msiFora = Path.Combine(pastaFora, "Sentinela-1.9.0.msi");
        var bytes = Encoding.UTF8.GetBytes("MSI");
        await File.WriteAllBytesAsync(msiFora, bytes);
        var hash = CalcularSha256Hex(bytes);

        var chamado = false;
        var resFora = Atualizador.InstalarInterno(
            msiFora,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pastaSegura,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                chamado = true;
                return true;
            });

        Assert.False(resFora.Iniciada);
        Assert.False(chamado);

        var msiDentro = Path.Combine(pastaSegura, "Sentinela-1.9.0.msi");
        await File.WriteAllBytesAsync(msiDentro, bytes);

        var resSemAdmin = Atualizador.InstalarInterno(
            msiDentro,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pastaSegura,
            ehAdmin: () => false,
            iniciarProcesso: _ =>
            {
                chamado = true;
                return true;
            });

        Assert.False(resSemAdmin.Iniciada);
        Assert.Equal("Abra o Sentinela como administrador para atualizar.", resSemAdmin.Mensagem);
        Assert.False(chamado);
    }

    [Fact]
    public async Task InstalarInterno_ComValidarAclRecusaPastaComPermissaoAberta()
    {
        var pastaAberta = CriarSubpasta("instalar-acl-aberta");
        var msi = Path.Combine(pastaAberta, "Sentinela-1.9.0.msi");
        var bytes = Encoding.UTF8.GetBytes("MSI-ACL");
        await File.WriteAllBytesAsync(msi, bytes);
        var hash = CalcularSha256Hex(bytes);

        var iniciou = false;
        var res = Atualizador.InstalarInterno(
            msi,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pastaAberta,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                iniciou = true;
                return true;
            },
            validarAcl: true);

        Assert.False(res.Iniciada);
        Assert.False(iniciou);
    }

    // 14. ACL e dono (funções puras)

    [Fact]
    public void ConfigurarRegrasAcesso_EAclSomenteAdminESystem_ValidamDonoProtecaoESids()
    {
        var existente = new DirectorySecurity();
        existente.SetOwner(new SecurityIdentifier("S-1-5-21-123456789-123456789-123456789-1001"));
        existente.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(Atualizador.SidUsuarios),
            FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        var configurada = Atualizador.ConfigurarRegrasAcesso(existente);

        Assert.Equal(Atualizador.SidAdministradores, configurada.GetOwner(typeof(SecurityIdentifier))?.Value);
        Assert.True(configurada.AreAccessRulesProtected);
        Assert.True(Atualizador.AclSomenteAdminESystem(configurada));

        var regras = configurada.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        Assert.Equal(3, regras.Count);
        Assert.Contains(regras, r =>
            r.IdentityReference.Value == Atualizador.SidAdministradores
            && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)
            && r.AccessControlType == AccessControlType.Allow);
        Assert.Contains(regras, r =>
            r.IdentityReference.Value == Atualizador.SidSystem
            && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)
            && r.AccessControlType == AccessControlType.Allow);
        Assert.Contains(regras, r =>
            r.IdentityReference.Value == Atualizador.SidOwnerRights
            && r.FileSystemRights.HasFlag(FileSystemRights.ReadPermissions)
            && !r.FileSystemRights.HasFlag(FileSystemRights.ChangePermissions)
            && r.AccessControlType == AccessControlType.Allow);
    }

    [Fact]
    public void AclSomenteAdminESystem_RecusaDonoComumOutroSidHerancaDesprotegidaESemOwnerRights()
    {
        var sidComum = new SecurityIdentifier("S-1-5-21-123456789-123456789-123456789-1001");

        var donoComum = Atualizador.ConfigurarRegrasAcesso();
        donoComum.SetOwner(sidComum);
        Assert.False(Atualizador.AclSomenteAdminESystem(donoComum));

        var donoSystem = Atualizador.ConfigurarRegrasAcesso();
        donoSystem.SetOwner(new SecurityIdentifier(Atualizador.SidSystem));
        Assert.True(Atualizador.AclSomenteAdminESystem(donoSystem));

        var donoTrustedInstaller = Atualizador.ConfigurarRegrasAcesso();
        donoTrustedInstaller.SetOwner(new SecurityIdentifier(Atualizador.SidTrustedInstaller));
        Assert.False(Atualizador.AclSomenteAdminESystem(donoTrustedInstaller));

        var semOwnerRights = new DirectorySecurity();
        semOwnerRights.SetSecurityDescriptorSddlForm("O:BAG:SYD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)");
        Assert.False(Atualizador.AclSomenteAdminESystem(semOwnerRights));

        var ownerRightsComWriteDac = Atualizador.ConfigurarRegrasAcesso();
        ownerRightsComWriteDac.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(Atualizador.SidOwnerRights),
            FileSystemRights.ChangePermissions,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        Assert.False(Atualizador.AclSomenteAdminESystem(ownerRightsComWriteDac));

        var comUsers = Atualizador.ConfigurarRegrasAcesso();
        comUsers.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(Atualizador.SidUsuarios),
            FileSystemRights.Read,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        Assert.False(Atualizador.AclSomenteAdminESystem(comUsers));

        var comSidQualquer = Atualizador.ConfigurarRegrasAcesso();
        comSidQualquer.AddAccessRule(new FileSystemAccessRule(
            sidComum,
            FileSystemRights.Read,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        Assert.False(Atualizador.AclSomenteAdminESystem(comSidQualquer));

        var desprotegida = Atualizador.ConfigurarRegrasAcesso();
        desprotegida.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
        Assert.False(Atualizador.AclSomenteAdminESystem(desprotegida));

        var comHeranca = new DirectorySecurity();
        comHeranca.SetSecurityDescriptorSddlForm("O:BAG:SYD:PAI(A;OICIID;FA;;;BA)(A;OICIID;FA;;;SY)(A;OICIID;RC;;;OW)");
        Assert.False(Atualizador.AclSomenteAdminESystem(comHeranca));
    }

    [Fact]
    public void AclPastaPaiSegura_ValidaDonoELeituraDeUsuarios()
    {
        var sidComum = new SecurityIdentifier("S-1-5-21-123456789-123456789-123456789-1001");

        // Configuração gerada pelo próprio Atualizador (dono Admin + Users somente leitura/execução)
        var paiPadrao = Atualizador.ConfigurarRegrasAcessoPai();
        Assert.Equal(Atualizador.SidAdministradores, paiPadrao.GetOwner(typeof(SecurityIdentifier))?.Value);
        Assert.True(paiPadrao.AreAccessRulesProtected);
        Assert.True(Atualizador.AclPastaPaiSegura(paiPadrao));

        // Dono SYSTEM e TrustedInstaller também são aceitos na pasta-pai
        var paiSystem = Atualizador.ConfigurarRegrasAcessoPai();
        paiSystem.SetOwner(new SecurityIdentifier(Atualizador.SidSystem));
        Assert.True(Atualizador.AclPastaPaiSegura(paiSystem));

        var paiTrusted = Atualizador.ConfigurarRegrasAcessoPai();
        paiTrusted.SetOwner(new SecurityIdentifier(Atualizador.SidTrustedInstaller));
        Assert.True(Atualizador.AclPastaPaiSegura(paiTrusted));

        // Herança normal do ProgramData (Admin, SYSTEM, CREATOR OWNER + Users ReadAndExecute) aceita
        var herancaProgramData = new DirectorySecurity();
        herancaProgramData.SetSecurityDescriptorSddlForm(
            "O:BAG:SYD:AI(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIIOID;FA;;;CO)(A;OICIID;0x1200a9;;;BU)");
        Assert.True(Atualizador.AclPastaPaiSegura(herancaProgramData));

        // Dono comum recusado
        var paiDonoComum = Atualizador.ConfigurarRegrasAcessoPai();
        paiDonoComum.SetOwner(sidComum);
        Assert.False(Atualizador.AclPastaPaiSegura(paiDonoComum));

        // ACE para SID qualquer (mesmo só leitura ou com escrita) recusada
        var paiSidQualquerLeitura = Atualizador.ConfigurarRegrasAcessoPai();
        paiSidQualquerLeitura.AddAccessRule(new FileSystemAccessRule(
            sidComum,
            FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        Assert.False(Atualizador.AclPastaPaiSegura(paiSidQualquerLeitura));

        var paiSidQualquerEscrita = Atualizador.ConfigurarRegrasAcessoPai();
        paiSidQualquerEscrita.AddAccessRule(new FileSystemAccessRule(
            sidComum,
            FileSystemRights.WriteData,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        Assert.False(Atualizador.AclPastaPaiSegura(paiSidQualquerEscrita));
    }

    [Theory]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.AppendData)]
    [InlineData(FileSystemRights.WriteExtendedAttributes)]
    [InlineData(FileSystemRights.WriteAttributes)]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    public void AclPastaPaiSegura_RecusaAceDeEscritaOuExclusaoParaUsuarios(FileSystemRights direitoProibido)
    {
        var pai = Atualizador.ConfigurarRegrasAcessoPai();
        pai.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(Atualizador.SidUsuarios),
            direitoProibido,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        Assert.False(Atualizador.AclPastaPaiSegura(pai));
    }

    [Fact]
    public async Task LimparConteudoPastaSemSeguirReparsePoint_ApagaTudoERecusaJunctionSemApagarAlvo()
    {
        var pasta = CriarSubpasta("limpar-tudo");
        var arq1 = Path.Combine(pasta, "estranho.exe");
        var sub = Directory.CreateDirectory(Path.Combine(pasta, "sub")).FullName;
        var arq2 = Path.Combine(sub, "interno.bin");
        await File.WriteAllTextAsync(arq1, "x");
        await File.WriteAllTextAsync(arq2, "y");
        File.SetAttributes(arq2, FileAttributes.ReadOnly);

        var erroOk = Atualizador.LimparConteudoPastaSemSeguirReparsePoint(new DirectoryInfo(pasta));
        Assert.Null(erroOk);
        Assert.Empty(Directory.EnumerateFileSystemEntries(pasta));

        // Agora coloca uma junction apontando para um alvo externo com arquivo importante
        var alvoExterno = CriarSubpasta("limpar-alvo-externo");
        var arqAlvo = Path.Combine(alvoExterno, "preservar.txt");
        await File.WriteAllTextAsync(arqAlvo, "nao-apagar");
        var juncaoInterna = Path.Combine(pasta, "link-malicioso");
        if (!TentarCriarJunction(juncaoInterna, alvoExterno))
            return;

        var erroJuncao = Atualizador.LimparConteudoPastaSemSeguirReparsePoint(new DirectoryInfo(pasta));
        Assert.NotNull(erroJuncao);
        Assert.True(File.Exists(arqAlvo));
    }

    [Fact]
    public async Task BaixarEConferirInternoAsync_SempreLimpaTodoConteudoAnteriorERecusaReparsePointInterno()
    {
        var conteudoMsi = Encoding.UTF8.GetBytes("CONTEUDO-MSI-LIMPEZA-TOTAL");
        var hash = CalcularSha256Hex(conteudoMsi);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";
        var pastaDestino = CriarSubpasta("limpeza-total-antes-download");

        var arquivoEstranho = Path.Combine(pastaDestino, "sobra.txt");
        var logAntigo = Path.Combine(pastaDestino, "instalacao-1.7.0.log");
        var subpastaAntiga = Directory.CreateDirectory(Path.Combine(pastaDestino, "sub-velha")).FullName;
        var arquivoNaSubpasta = Path.Combine(subpastaAntiga, "lixo.bin");
        await File.WriteAllTextAsync(arquivoEstranho, "sobra");
        await File.WriteAllTextAsync(logAntigo, "log antigo");
        await File.WriteAllTextAsync(arquivoNaSubpasta, "lixo");

        var handler = CriarHandlerDownload(somas, conteudoMsi);
        var res = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudoMsi.Length),
            handler,
            pastaDestino,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.True(res.Sucesso, res.Mensagem);
        Assert.False(File.Exists(arquivoEstranho));
        Assert.False(File.Exists(logAntigo));
        Assert.False(Directory.Exists(subpastaAntiga));
        Assert.Single(Directory.EnumerateFileSystemEntries(pastaDestino));

        // Agora testa recusa se houver junction dentro da pasta antes do download
        var pastaComJuncao = CriarSubpasta("limpeza-total-juncao");
        var alvoExterno = CriarSubpasta("limpeza-total-alvo");
        var arquivoPreservado = Path.Combine(alvoExterno, "manter.txt");
        await File.WriteAllTextAsync(arquivoPreservado, "intacto");
        var juncao = Path.Combine(pastaComJuncao, "link");
        if (!TentarCriarJunction(juncao, alvoExterno))
            return;

        var handlerSemChamada = new HandlerHttpFalso((_, _) =>
            throw new InvalidOperationException("Não deveria baixar se a pasta contém reparse point."));
        var resJuncao = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudoMsi.Length),
            handlerSemChamada,
            pastaComJuncao,
            ehAdmin: () => true,
            aplicarAcl: false);

        Assert.False(resJuncao.Sucesso);
        Assert.Empty(handlerSemChamada.Requisicoes);
        Assert.True(File.Exists(arquivoPreservado));
    }

    [Fact]
    public async Task LimparConteudoPastaSemSeguirReparsePoint_HardlinkReadOnlyApagaLinkSemAlterarAlvo()
    {
        var pastaAlvo = CriarSubpasta("hardlink-alvo");
        var pastaAtualizacoes = CriarSubpasta("hardlink-pasta");
        var arquivoAlvo = Path.Combine(pastaAlvo, "protegido.txt");
        await File.WriteAllTextAsync(arquivoAlvo, "conteudo-original");
        File.SetAttributes(arquivoAlvo, FileAttributes.ReadOnly);

        try
        {
            var sddlAntes = new FileInfo(arquivoAlvo)
                .GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access)
                .GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access);

            var caminhoHardlink = Path.Combine(pastaAtualizacoes, "link-malicioso.dat");
            if (!TentarCriarHardlink(caminhoHardlink, arquivoAlvo))
                return;

            var erro = Atualizador.LimparConteudoPastaSemSeguirReparsePoint(
                new DirectoryInfo(pastaAtualizacoes),
                corrigirPermissoes: true);

            Assert.Null(erro);
            Assert.False(File.Exists(caminhoHardlink));
            Assert.True(File.Exists(arquivoAlvo));
            Assert.Equal("conteudo-original", await File.ReadAllTextAsync(arquivoAlvo));
            Assert.True((File.GetAttributes(arquivoAlvo) & FileAttributes.ReadOnly) != 0);

            var sddlDepois = new FileInfo(arquivoAlvo)
                .GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access)
                .GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access);
            Assert.Equal(sddlAntes, sddlDepois);
        }
        finally
        {
            if (File.Exists(arquivoAlvo))
                File.SetAttributes(arquivoAlvo, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task InstalarInterno_RecusaMsiComMaisDeUmHardlink()
    {
        var pasta = CriarSubpasta("instalar-hardlink-msi");
        var pastaExterna = CriarSubpasta("instalar-hardlink-externo");
        var arquivoExterno = Path.Combine(pastaExterna, "origem.msi");
        var bytes = Encoding.UTF8.GetBytes("MSI-HARDLINK");
        await File.WriteAllBytesAsync(arquivoExterno, bytes);
        var hash = CalcularSha256Hex(bytes);

        var msiHardlink = Path.Combine(pasta, "Sentinela-1.9.0.msi");
        if (!TentarCriarHardlink(msiHardlink, arquivoExterno))
            return;

        var iniciou = false;
        var res = Atualizador.InstalarInterno(
            msiHardlink,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pasta,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                iniciou = true;
                return true;
            });

        Assert.False(res.Iniciada);
        Assert.False(iniciou);
    }

    [Fact]
    public async Task InstalarInterno_ApagaLogAnteriorAntesDeIniciarERecusaSeLogBloqueado()
    {
        var pasta = CriarSubpasta("instalar-log");
        var caminhoMsi = Path.Combine(pasta, "Sentinela-1.9.0.msi");
        var bytes = Encoding.UTF8.GetBytes("MSI-COM-LOG");
        await File.WriteAllBytesAsync(caminhoMsi, bytes);
        var hash = CalcularSha256Hex(bytes);
        var caminhoLog = Path.Combine(pasta, "instalacao-1.9.0.log");

        // Caso 1: log anterior existe e é apagado antes de iniciar msiexec
        await File.WriteAllTextAsync(caminhoLog, "log-antigo");
        var logExistiaAoIniciar = true;
        var resOk = Atualizador.InstalarInterno(
            caminhoMsi,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pasta,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                logExistiaAoIniciar = File.Exists(caminhoLog);
                return true;
            });

        Assert.True(resOk.Iniciada, resOk.Mensagem);
        Assert.False(logExistiaAoIniciar);
        Assert.False(File.Exists(caminhoLog));

        // Caso 2: log anterior bloqueado impede iniciar a instalação
        await File.WriteAllTextAsync(caminhoLog, "log-bloqueado");
        var iniciouBloqueado = false;
        using (var _ = new FileStream(caminhoLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var resBloqueado = Atualizador.InstalarInterno(
                caminhoMsi,
                hash,
                new Version(1, 9, 0),
                pastaEsperada: pasta,
                ehAdmin: () => true,
                iniciarProcesso: _ =>
                {
                    iniciouBloqueado = true;
                    return true;
                });

            Assert.False(resBloqueado.Iniciada);
            Assert.False(iniciouBloqueado);
        }
    }

    [Fact]
    public async Task InstalarInterno_TentaNovamenteQuandoMsiEstaTemporariamenteBloqueado()
    {
        var pasta = CriarSubpasta("instalar-retry-av");
        var caminhoMsi = Path.Combine(pasta, "Sentinela-1.9.0.msi");
        var bytes = Encoding.UTF8.GetBytes("MSI-RETRY-AV");
        await File.WriteAllBytesAsync(caminhoMsi, bytes);
        var hash = CalcularSha256Hex(bytes);

        var bloqueioAberto = new ManualResetEventSlim(false);
        var tarefaBloqueio = Task.Run(() =>
        {
            using var trava = new FileStream(caminhoMsi, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            bloqueioAberto.Set();
            Thread.Sleep(150);
        });

        Assert.True(bloqueioAberto.Wait(TimeSpan.FromSeconds(2)));

        var iniciou = false;
        var res = Atualizador.InstalarInterno(
            caminhoMsi,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pasta,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                iniciou = true;
                return true;
            });

        await tarefaBloqueio;
        Assert.True(res.Iniciada, res.Mensagem);
        Assert.True(iniciou);

        // Quando o bloqueio persiste além das tentativas, devolve handle inválido sem lançar exceção.
        using (var _ = new FileStream(caminhoMsi, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var handle = Atualizador.AbrirMsiParaLeituraComTentativas(caminhoMsi, maxTentativas: 3, intervaloMs: 20);
            Assert.True(handle.IsInvalid);
        }
    }

    // 15. Proteção contra junction/reparse point

    [Fact]
    public async Task BaixarEConferirEInstalar_RecusamPastaOuPaiJunction()
    {
        var raiz = CriarSubpasta("juncao-teste");
        var alvo = Directory.CreateDirectory(Path.Combine(raiz, "alvo")).FullName;
        var pastaDestinoJuncao = Path.Combine(raiz, "destino-juncao");

        if (!TentarCriarJunction(pastaDestinoJuncao, alvo))
            return;

        var conteudo = Encoding.UTF8.GetBytes("MSI-JUNCTION");
        var hash = CalcularSha256Hex(conteudo);
        var somas = $"{hash}  {Atualizador.NomeAssetMsi}\n";

        // Caso 1: pastaDestino é uma junction
        var handler1 = CriarHandlerDownload(somas, conteudo);
        var resDestinoJuncao = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudo.Length),
            handler1,
            pastaDestinoJuncao,
            ehAdmin: () => true,
            aplicarAcl: false);
        Assert.False(resDestinoJuncao.Sucesso);
        Assert.Empty(handler1.Requisicoes);
        Assert.Empty(Directory.EnumerateFiles(alvo));

        // Caso 2: pastaPai é uma junction
        var subDentroDaJuncao = Path.Combine(pastaDestinoJuncao, "Atualizacoes");
        var handler2 = CriarHandlerDownload(somas, conteudo);
        var resPaiJuncao = await Atualizador.BaixarEConferirInternoAsync(
            ConsultaDisponivel(conteudo.Length),
            handler2,
            subDentroDaJuncao,
            ehAdmin: () => true,
            aplicarAcl: false);
        Assert.False(resPaiJuncao.Sucesso);
        Assert.Empty(handler2.Requisicoes);

        // Caso 3: InstalarInterno recusa quando pastaEsperada é uma junction
        var msiNoAlvo = Path.Combine(alvo, "Sentinela-1.9.0.msi");
        await File.WriteAllBytesAsync(msiNoAlvo, conteudo);
        var msiViaJuncao = Path.Combine(pastaDestinoJuncao, "Sentinela-1.9.0.msi");

        var iniciou = false;
        var resInstalar = Atualizador.InstalarInterno(
            msiViaJuncao,
            hash,
            new Version(1, 9, 0),
            pastaEsperada: pastaDestinoJuncao,
            ehAdmin: () => true,
            iniciarProcesso: _ =>
            {
                iniciou = true;
                return true;
            });

        Assert.False(resInstalar.Iniciada);
        Assert.False(iniciou);
    }

    // 16. Cabeçalhos HTTP e limpeza de notas

    [Fact]
    public async Task ConsultarInternoAsync_EnviaCabecalhosEsperadosSemAuthorization()
    {
        var handler = new HandlerHttpFalso((_, _) =>
            Task.FromResult(RespostaTexto(HttpStatusCode.OK, JsonRelease("v1.9.0"))));

        var resultado = await Atualizador.ConsultarInternoAsync(handler, new Version(1, 8, 0));

        Assert.Equal(EstadoConsultaAtualizacao.Disponivel, resultado.Estado);
        var req = Assert.Single(handler.Requisicoes);
        Assert.Equal(Atualizador.UrlUltimoRelease, req.Uri!.AbsoluteUri);
        Assert.Equal("Sentinela/1.8.0", req.UserAgent);
        Assert.Contains("application/vnd.github+json", req.Accept);
        Assert.False(req.TemAuthorization);
    }

    [Fact]
    public void LimparNotasParaTextoPuro_RemoveMarcadoresMarkdownECaracteresDeControle()
    {
        const string bruto = "## Novidades da versão\r\n"
            + "* Correção\u0007 de segurança\r\n"
            + "- Melhoria \u202Ena limpeza\r\n"
            + "   *Aviso importante\u200B";

        var limpo = Atualizador.LimparNotasParaTextoPuro(bruto);

        Assert.Equal(
            "Novidades da versão\n• Correção de segurança\n• Melhoria na limpeza\nAviso importante",
            limpo);
    }

    // 17. Propriedades de Configuracoes

    [Fact]
    public void Configuracoes_PropriedadesAtualizacaoTemPadroesCorretosEFazemRoundTripJson()
    {
        var config = new Configuracoes(_ => false);

        Assert.True(config.ProcurarAtualizacoes);
        Assert.Null(config.UltimaConsultaAtualizacao);
        Assert.Null(config.UltimaVersaoAvisada);

        var dataConsulta = new DateTime(2026, 11, 15, 14, 30, 0, DateTimeKind.Utc);
        config.ProcurarAtualizacoes = false;
        config.UltimaConsultaAtualizacao = dataConsulta;
        config.UltimaVersaoAvisada = "1.9.0";

        var json = JsonSerializer.Serialize(config);
        var lida = JsonSerializer.Deserialize<Configuracoes>(json);

        Assert.NotNull(lida);
        Assert.False(lida!.ProcurarAtualizacoes);
        Assert.Equal(dataConsulta, lida.UltimaConsultaAtualizacao);
        Assert.Equal("1.9.0", lida.UltimaVersaoAvisada);
    }

    // Auxiliares

    private string CriarSubpasta(string nome)
        => Directory.CreateDirectory(Path.Combine(_pastaTemp, nome)).FullName;

    private bool TentarCriarJunction(string juncao, string alvo)
    {
        using var processo = Process.Start(new ProcessStartInfo(CaminhosSistema.Cmd, $"/c mklink /J \"{juncao}\" \"{alvo}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        if (processo == null)
        {
            _saida.WriteLine("Teste de junction dispensado: cmd.exe não iniciou.");
            return false;
        }

        processo.WaitForExit();
        if (processo.ExitCode != 0)
        {
            _saida.WriteLine("Teste de junction dispensado: mklink /J falhou. " + processo.StandardError.ReadToEnd());
            return false;
        }

        _juncoesCriadas.Add(juncao);
        return true;
    }

    private bool TentarCriarHardlink(string novoLink, string arquivoExistente)
    {
        if (CreateHardLink(novoLink, arquivoExistente, IntPtr.Zero))
            return true;

        _saida.WriteLine($"Teste de hardlink dispensado: CreateHardLink falhou com erro {Marshal.GetLastWin32Error()}.");
        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    private static string JsonRelease(
        string tag,
        bool draft = false,
        bool prerelease = false,
        string body = "Notas",
        string urlMsi = UrlMsiPadrao,
        long tamanhoMsi = 1024,
        string urlSomas = UrlSomasPadrao)
        => JsonSerializer.Serialize(new
        {
            tag_name = tag,
            draft,
            prerelease,
            body,
            html_url = UrlHtmlPadrao,
            assets = new object[]
            {
                new { name = Atualizador.NomeAssetMsi, browser_download_url = urlMsi, size = tamanhoMsi },
                new { name = Atualizador.NomeAssetSomas, browser_download_url = urlSomas, size = 128 }
            }
        });

    private static ResultadoConsultaAtualizacao ConsultaDisponivel(long tamanhoMsi)
        => new(
            EstadoConsultaAtualizacao.Disponivel,
            new Version(1, 8, 0, 0),
            new Version(1, 9, 0, 0),
            "Notas",
            UrlMsiPadrao,
            UrlSomasPadrao,
            tamanhoMsi,
            UrlHtmlPadrao,
            "Versão 1.9.0 disponível.");

    private static HandlerHttpFalso CriarHandlerDownload(string somas, byte[] conteudoMsi)
        => new((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == UrlSomasPadrao)
                return Task.FromResult(RespostaTexto(HttpStatusCode.OK, somas));
            if (url == UrlMsiPadrao)
                return Task.FromResult(RespostaBytes(HttpStatusCode.OK, conteudoMsi));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

    private static HttpResponseMessage RespostaTexto(HttpStatusCode status, string texto)
        => new(status) { Content = new StringContent(texto, Encoding.UTF8, "text/plain") };

    private static HttpResponseMessage RespostaBytes(HttpStatusCode status, byte[] bytes)
        => new(status) { Content = new ByteArrayContent(bytes) };

    private static HttpResponseMessage RespostaRedirecionamento(HttpStatusCode status, string destino)
    {
        var resp = new HttpResponseMessage(status);
        resp.Headers.Location = new Uri(destino, UriKind.Absolute);
        return resp;
    }

    private static string CalcularSha256Hex(byte[] dados)
        => Convert.ToHexStringLower(SHA256.HashData(dados));

    private sealed record RequisicaoCapturada(
        HttpMethod Metodo,
        Uri? Uri,
        string UserAgent,
        string[] Accept,
        bool TemAuthorization);

    private sealed class HandlerHttpFalso(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public List<RequisicaoCapturada> Requisicoes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requisicoes.Add(new RequisicaoCapturada(
                request.Method,
                request.RequestUri,
                request.Headers.UserAgent.ToString(),
                request.Headers.Accept.Select(a => a.MediaType).Where(m => m != null).Cast<string>().ToArray(),
                request.Headers.Authorization != null));

            return await responder(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ConteudoStreamSemTamanho(byte[] dados) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(dados, 0, dados.Length);

        protected override Task<Stream> CreateContentReadStreamAsync()
            => Task.FromResult<Stream>(new MemoryStream(dados, writable: false));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
