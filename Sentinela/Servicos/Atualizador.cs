using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Sentinela.Servicos;

public enum EstadoConsultaAtualizacao { SemNovidade, Disponivel, Erro }

public sealed record ResultadoConsultaAtualizacao(
    EstadoConsultaAtualizacao Estado,
    Version? VersaoAtual,
    Version? VersaoNova,
    string? Notas,
    string? UrlMsi,
    string? UrlSomas,
    long TamanhoMsi,
    string? UrlPaginaRelease,
    string Mensagem);

public sealed record ResultadoDownloadAtualizacao(
    bool Sucesso,
    string? CaminhoMsi,
    string? Sha256Esperado,
    Version? VersaoNova,
    string Mensagem);

public sealed record ResultadoInstalacaoAtualizacao(
    bool Iniciada,
    string? CaminhoLog,
    string Mensagem);

/// <summary>
/// Consulta, baixa com verificação de integridade (SHA-256) e inicia a instalação
/// das atualizações do Sentinela via Releases públicos do GitHub.
/// Nunca envia dados do usuário nem lança exceções para a interface.
/// </summary>
public static class Atualizador
{
    internal const string Repositorio = "nilknarfsam/sentinela";
    internal const string UrlUltimoRelease = "https://api.github.com/repos/nilknarfsam/sentinela/releases/latest";
    internal const string PrefixoDownloadRelease = "/nilknarfsam/sentinela/releases/download/";
    internal const string NomeAssetMsi = "Sentinela.Instalador.msi";
    internal const string NomeAssetSomas = "SHA256SUMS";
    internal const long TamanhoMaximoMsi = 300L * 1024 * 1024;
    internal const int TamanhoMaximoSomas = 64 * 1024;
    internal const int TamanhoMaximoJson = 1 * 1024 * 1024;
    internal const int MaximoRedirecionamentos = 5;
    internal const string SidAdministradores = "S-1-5-32-544";
    internal const string SidSystem = "S-1-5-18";
    internal const string SidOwnerRights = "S-1-3-4";
    internal const string SidUsuarios = "S-1-5-32-545";
    internal const string SidCreatorOwner = "S-1-3-0";
    internal const string SidTrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private const FileSystemRights DireitosPermitidosOwnerRights =
        FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;

    private const FileSystemRights DireitosPermitidosLeituraExecucao =
        FileSystemRights.ReadAndExecute
        | FileSystemRights.Synchronize
        | (FileSystemRights)unchecked((int)0x80000000) // GENERIC_READ
        | (FileSystemRights)0x20000000;                // GENERIC_EXECUTE

    private const FileSystemRights DireitosPerigososPai =
        FileSystemRights.WriteData
        | FileSystemRights.AppendData
        | FileSystemRights.WriteExtendedAttributes
        | FileSystemRights.WriteAttributes
        | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.Delete
        | FileSystemRights.ChangePermissions
        | FileSystemRights.TakeOwnership;

    internal static readonly TimeSpan TimeoutConsulta = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan TimeoutSomas = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan TimeoutDownloadMsi = TimeSpan.FromMinutes(15);

    private const uint GenericRead = 0x80000000;
    private const uint AcessoDelete = 0x00010000;
    private const uint ReadAttributes = 0x80;
    private const uint ShareRead = 1;
    private const uint ShareReadWriteDelete = 7;
    private const uint OpenExisting = 3;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint FlagBackupAndOpenReparsePoint = 0x02200000;
    private const int FileDispositionInfoEx = 21;
    private const uint FlagDispositionDelete = 0x00000001;
    private const uint FlagDispositionIgnoreReadOnly = 0x00000010;
    private const int ErroArquivoNaoEncontrado = 2;
    private const int ErroCaminhoNaoEncontrado = 3;
    internal const int MaxTentativasAberturaMsi = 3;
    internal const int IntervaloTentativaAberturaMsiMs = 300;
    private const int TamanhoBufferStream = 81920;
    private const int LimiteCaracteresNotas = 8000;

    internal static string PastaAtualizacoesPadrao => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Sentinela",
        "Atualizacoes");

    internal static Version VersaoInstalada()
        => NormalizarVersao(typeof(Atualizador).Assembly.GetName().Version ?? new Version(0, 0, 0, 0));

    /// <summary>
    /// Garante 4 componentes não-negativos para evitar o comportamento do .NET em que
    /// new Version(1, 8, 0) &lt; new Version(1, 8, 0, 0) porque Revision é -1.
    /// </summary>
    internal static Version NormalizarVersao(Version v)
        => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static string FormatarVersao(Version v)
    {
        var normalizada = NormalizarVersao(v);
        return normalizada.Revision > 0 ? normalizada.ToString(4) : normalizada.ToString(3);
    }

    internal static Version? ConverterTagVersao(string? tag)
    {
        if (string.IsNullOrEmpty(tag) || tag.Length < 6) return null;
        if (tag[0] is not ('v' or 'V')) return null;

        var corpo = tag[1..];
        var partes = corpo.Split('.');
        if (partes.Length is not (3 or 4)) return null;

        Span<int> numeros = stackalloc int[4];
        for (var i = 0; i < partes.Length; i++)
        {
            var parte = partes[i];
            if (parte.Length == 0 || !TodosDigitosAscii(parte)) return null;
            if (!int.TryParse(parte, NumberStyles.None, CultureInfo.InvariantCulture, out var numero) || numero < 0)
                return null;
            numeros[i] = numero;
        }

        return new Version(numeros[0], numeros[1], numeros[2], partes.Length == 4 ? numeros[3] : 0);
    }

    private static bool TodosDigitosAscii(string texto)
    {
        foreach (var c in texto)
        {
            if (c is < '0' or > '9') return false;
        }
        return true;
    }

    internal static bool UrlPermitida(string? url, bool consulta) => ValidarUrl(url, consulta) != null;

    internal static Uri? ValidarUrl(string? url, bool consulta)
    {
        if (string.IsNullOrWhiteSpace(url) || url != url.Trim() || url.Contains('"')) return null;
        foreach (var c in url)
        {
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) return null;
        }

        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        var fimAutoridade = url.IndexOfAny(['/', '?', '#'], 8);
        var autoridade = fimAutoridade < 0 ? url[8..] : url[8..fimAutoridade];
        if (string.IsNullOrEmpty(autoridade) || autoridade.Contains('@') || autoridade.Contains('\\')) return null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return null;
        if (uri.HostNameType != UriHostNameType.Dns || string.IsNullOrEmpty(uri.Host)) return null;

        var host = uri.Host;
        var hostPermitido = consulta
            ? host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
            : host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
              || host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
              || host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

        return hostPermitido ? uri : null;
    }

    internal static Uri? ValidarUrlAssetInicial(string? url)
    {
        var uri = ValidarUrl(url, consulta: false);
        if (uri == null) return null;
        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.AbsolutePath.StartsWith(PrefixoDownloadRelease, StringComparison.Ordinal)) return null;
        if (uri.AbsolutePath.Length <= PrefixoDownloadRelease.Length) return null;
        if (url!.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || url.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || url.Contains("%5c", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return uri;
    }

    internal static bool DeveConsultar(DateTime? ultimaConsulta, DateTime agora, bool ligado)
        => ligado && (ultimaConsulta == null
            || ultimaConsulta.Value > agora
            || agora - ultimaConsulta.Value >= TimeSpan.FromHours(24));

    public static Task<ResultadoConsultaAtualizacao> ConsultarAsync(CancellationToken ct = default)
        => Task.Run(() => ConsultarInternoAsync(null, null, ct));

    internal static async Task<ResultadoConsultaAtualizacao> ConsultarInternoAsync(
        HttpMessageHandler? handler,
        Version? versaoInstalada,
        CancellationToken ct = default)
    {
        var versaoAtual = NormalizarVersao(versaoInstalada ?? VersaoInstalada());
        if (ct.IsCancellationRequested)
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Consulta de atualização cancelada.");
        }

        var uriInicial = ValidarUrl(UrlUltimoRelease, consulta: true);
        if (uriInicial == null)
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Endereço de atualização inválido.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeoutConsulta);

        try
        {
            using var cliente = CriarHttpClient(handler);
            var (resposta, erroEnvio) = await EnviarComRedirecionamentoAsync(
                cliente, uriInicial, consulta: true, versaoAtual, cts.Token).ConfigureAwait(false);

            if (resposta == null)
            {
                return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                    erroEnvio ?? "Não foi possível consultar atualizações agora.");
            }

            using (resposta)
            {
                if (resposta.StatusCode == HttpStatusCode.NotFound)
                {
                    return new(EstadoConsultaAtualizacao.SemNovidade, versaoAtual, null, null, null, null, 0, null,
                        $"Você está com a versão mais nova ({FormatarVersao(versaoAtual)}).");
                }

                if (!resposta.IsSuccessStatusCode)
                {
                    var mensagemStatus = resposta.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                        ? "O servidor de atualizações pediu para aguardar um pouco antes de tentar novamente."
                        : "Não foi possível consultar atualizações no momento.";
                    return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null, mensagemStatus);
                }

                var (bytes, erroLeitura) = await LerBytesComLimiteAsync(
                    resposta.Content, TamanhoMaximoJson, cts.Token).ConfigureAwait(false);
                if (bytes == null)
                {
                    return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                        erroLeitura ?? "A resposta do servidor de atualizações excedeu o limite permitido.");
                }

                var json = Encoding.UTF8.GetString(bytes);
                return AnalisarRespostaRelease(json, versaoAtual);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Consulta de atualização cancelada.");
        }
        catch (OperationCanceledException)
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Tempo esgotado ao consultar atualizações.");
        }
        catch (HttpRequestException)
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Sem conexão com o servidor de atualizações.");
        }
        catch
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Não foi possível verificar atualizações agora.");
        }
    }

    internal static ResultadoConsultaAtualizacao AnalisarRespostaRelease(string json, Version versaoInstalada)
    {
        var versaoAtual = NormalizarVersao(versaoInstalada);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Resposta de atualização vazia.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var raiz = doc.RootElement;
            if (raiz.ValueKind != JsonValueKind.Object)
            {
                return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                    "Formato inesperado na resposta de atualização.");
            }

            if (raiz.TryGetProperty("draft", out var propDraft))
            {
                if (propDraft.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                        "Formato inesperado na resposta de atualização.");
                }
                if (propDraft.GetBoolean())
                {
                    return new(EstadoConsultaAtualizacao.SemNovidade, versaoAtual, null, null, null, null, 0, null,
                        $"Você está com a versão mais nova ({FormatarVersao(versaoAtual)}).");
                }
            }

            if (raiz.TryGetProperty("prerelease", out var propPrerelease))
            {
                if (propPrerelease.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                        "Formato inesperado na resposta de atualização.");
                }
                if (propPrerelease.GetBoolean())
                {
                    return new(EstadoConsultaAtualizacao.SemNovidade, versaoAtual, null, null, null, null, 0, null,
                        $"Você está com a versão mais nova ({FormatarVersao(versaoAtual)}).");
                }
            }

            if (!raiz.TryGetProperty("tag_name", out var propTag) || propTag.ValueKind != JsonValueKind.String)
            {
                return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                    "Versão da atualização ausente na resposta.");
            }

            var versaoNova = ConverterTagVersao(propTag.GetString());
            if (versaoNova == null)
            {
                return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                    "Número de versão inválido na resposta de atualização.");
            }

            if (versaoNova <= versaoAtual)
            {
                return new(EstadoConsultaAtualizacao.SemNovidade, versaoAtual, null, null, null, null, 0, null,
                    $"Você está com a versão mais nova ({FormatarVersao(versaoAtual)}).");
            }

            var notas = "";
            if (raiz.TryGetProperty("body", out var propBody) && propBody.ValueKind == JsonValueKind.String)
                notas = LimparNotasParaTextoPuro(propBody.GetString());

            string? urlPagina = null;
            if (raiz.TryGetProperty("html_url", out var propHtml) && propHtml.ValueKind == JsonValueKind.String)
            {
                var uriHtml = ValidarUrl(propHtml.GetString(), consulta: false);
                if (uriHtml != null && uriHtml.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                    urlPagina = uriHtml.AbsoluteUri;
            }

            if (!raiz.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                    "Arquivos da atualização ausentes na resposta.");
            }

            string? urlMsi = null;
            long tamanhoMsi = 0;
            string? urlSomas = null;

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                if (!asset.TryGetProperty("name", out var propNome) || propNome.ValueKind != JsonValueKind.String) continue;
                var nome = propNome.GetString();

                if (string.Equals(nome, NomeAssetMsi, StringComparison.Ordinal))
                {
                    if (urlMsi != null)
                    {
                        return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                            "Resposta de atualização contém instaladores duplicados.");
                    }

                    if (!asset.TryGetProperty("browser_download_url", out var propUrlMsi)
                        || propUrlMsi.ValueKind != JsonValueKind.String
                        || ValidarUrlAssetInicial(propUrlMsi.GetString()) is not { } uriMsi)
                    {
                        return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                            "Endereço do instalador inválido ou não permitido.");
                    }

                    if (!asset.TryGetProperty("size", out var propTamMsi)
                        || propTamMsi.ValueKind != JsonValueKind.Number
                        || !propTamMsi.TryGetInt64(out tamanhoMsi)
                        || tamanhoMsi <= 0
                        || tamanhoMsi > TamanhoMaximoMsi)
                    {
                        return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                            "Tamanho do instalador inválido ou acima do limite permitido.");
                    }

                    urlMsi = uriMsi.AbsoluteUri;
                }
                else if (string.Equals(nome, NomeAssetSomas, StringComparison.Ordinal))
                {
                    if (urlSomas != null)
                    {
                        return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                            "Resposta de atualização contém arquivos de verificação duplicados.");
                    }

                    if (!asset.TryGetProperty("browser_download_url", out var propUrlSomas)
                        || propUrlSomas.ValueKind != JsonValueKind.String
                        || ValidarUrlAssetInicial(propUrlSomas.GetString()) is not { } uriSomas)
                    {
                        return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                            "Endereço de verificação (SHA256SUMS) inválido ou não permitido.");
                    }

                    if (asset.TryGetProperty("size", out var propTamSomas))
                    {
                        if (propTamSomas.ValueKind != JsonValueKind.Number
                            || !propTamSomas.TryGetInt64(out var tamSomas)
                            || tamSomas < 0
                            || tamSomas > TamanhoMaximoSomas)
                        {
                            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                                "Tamanho do arquivo de verificação (SHA256SUMS) inválido.");
                        }
                    }

                    urlSomas = uriSomas.AbsoluteUri;
                }
            }

            if (urlMsi == null || urlSomas == null)
            {
                return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                    "A atualização publicada ainda está incompleta (faltam arquivos obrigatórios).");
            }

            return new(
                EstadoConsultaAtualizacao.Disponivel,
                versaoAtual,
                versaoNova,
                notas,
                urlMsi,
                urlSomas,
                tamanhoMsi,
                urlPagina,
                $"Versão {FormatarVersao(versaoNova)} disponível.");
        }
        catch (JsonException)
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Resposta de atualização malformada.");
        }
        catch
        {
            return new(EstadoConsultaAtualizacao.Erro, versaoAtual, null, null, null, null, 0, null,
                "Não foi possível interpretar os dados da atualização.");
        }
    }

    internal static string LimparNotasParaTextoPuro(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return "";

        var limpo = new StringBuilder(Math.Min(texto.Length, LimiteCaracteresNotas + 64));
        foreach (var c in texto)
        {
            if (c == '\r') continue;
            if (c != '\n' && (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)) continue;
            limpo.Append(c);
        }

        var linhas = limpo.ToString().Split('\n');
        var resultado = new StringBuilder(limpo.Length);
        for (var i = 0; i < linhas.Length; i++)
        {
            var linha = linhas[i].TrimStart(' ', '\t');
            if (linha.StartsWith('#'))
                linha = linha.TrimStart('#').TrimStart(' ', '\t');
            else if (linha.StartsWith("* ", StringComparison.Ordinal) || linha.StartsWith("- ", StringComparison.Ordinal))
                linha = "• " + linha[2..].TrimStart(' ', '\t');
            else if (linha.StartsWith('*'))
                linha = linha.TrimStart('*').TrimStart(' ', '\t');

            if (i > 0) resultado.Append('\n');
            resultado.Append(linha.TrimEnd());
        }

        var final = resultado.ToString().Trim();
        return final.Length > LimiteCaracteresNotas ? final[..LimiteCaracteresNotas] : final;
    }

    internal static string? ExtrairSha256(string conteudo, string nomeArquivo)
    {
        if (string.IsNullOrWhiteSpace(conteudo) || string.IsNullOrWhiteSpace(nomeArquivo)) return null;

        var texto = conteudo.TrimStart('\uFEFF');
        string? encontrado = null;

        using var leitor = new StringReader(texto);
        while (leitor.ReadLine() is { } linha)
        {
            if (string.IsNullOrWhiteSpace(linha)) continue;
            if (linha.Length <= 65) continue;

            var hash = linha[..64];
            if (!EhSha256Valido(hash)) continue;
            if (linha[64] is not (' ' or '\t')) continue;

            var resto = linha[65..].TrimStart(' ', '\t');
            if (resto.StartsWith('*'))
                resto = resto[1..];
            resto = resto.TrimEnd(' ', '\t');

            if (!string.Equals(resto, nomeArquivo, StringComparison.Ordinal)) continue;

            var hashNormalizado = hash.ToLowerInvariant();
            if (encontrado != null && !string.Equals(encontrado, hashNormalizado, StringComparison.Ordinal))
                return null;

            encontrado = hashNormalizado;
        }

        return encontrado;
    }

    internal static bool EhSha256Valido(string? hash)
    {
        if (string.IsNullOrEmpty(hash) || hash.Length != 64) return false;
        foreach (var c in hash)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
                return false;
        }
        return true;
    }

    internal static DirectorySecurity ConfigurarRegrasAcesso(DirectorySecurity? existente = null)
    {
        var seguranca = existente ?? new DirectorySecurity();
        seguranca.SetOwner(new SecurityIdentifier(SidAdministradores));
        seguranca.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        foreach (FileSystemAccessRule regra in seguranca.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            seguranca.RemoveAccessRuleAll(regra);

        const InheritanceFlags heranca = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        seguranca.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(SidAdministradores),
            FileSystemRights.FullControl,
            heranca,
            PropagationFlags.None,
            AccessControlType.Allow));
        seguranca.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(SidSystem),
            FileSystemRights.FullControl,
            heranca,
            PropagationFlags.None,
            AccessControlType.Allow));
        // Substitui o WRITE_DAC implícito do dono (OWNER RIGHTS) por somente leitura de permissões.
        seguranca.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(SidOwnerRights),
            FileSystemRights.ReadPermissions,
            heranca,
            PropagationFlags.None,
            AccessControlType.Allow));

        return seguranca;
    }

    internal static DirectorySecurity ConfigurarRegrasAcessoPai(DirectorySecurity? existente = null)
    {
        var seguranca = ConfigurarRegrasAcesso(existente);
        const InheritanceFlags heranca = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        seguranca.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(SidUsuarios),
            FileSystemRights.ReadAndExecute,
            heranca,
            PropagationFlags.None,
            AccessControlType.Allow));
        return seguranca;
    }

    internal static bool DonoSomenteAdminOuSystem(SecurityIdentifier? dono)
        => dono != null
           && (dono.Value.Equals(SidAdministradores, StringComparison.OrdinalIgnoreCase)
               || dono.Value.Equals(SidSystem, StringComparison.OrdinalIgnoreCase));

    internal static bool DonoPastaPaiSeguro(SecurityIdentifier? dono)
        => DonoSomenteAdminOuSystem(dono)
           || (dono != null && dono.Value.Equals(SidTrustedInstaller, StringComparison.OrdinalIgnoreCase));

    internal static bool AclSomenteAdminESystem(DirectorySecurity seguranca)
    {
        if (!DonoSomenteAdminOuSystem(ObterDonoSid(seguranca))) return false;
        if (!seguranca.AreAccessRulesProtected) return false;

        var adminSid = new SecurityIdentifier(SidAdministradores);
        var systemSid = new SecurityIdentifier(SidSystem);
        var ownerRightsSid = new SecurityIdentifier(SidOwnerRights);
        var temAdmin = false;
        var temSystem = false;
        var temOwnerRights = false;

        foreach (AuthorizationRule regraBase in seguranca.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (regraBase is not FileSystemAccessRule regra) return false;
            if (regra.IsInherited) return false;
            if (regra.AccessControlType != AccessControlType.Allow) return false;

            var sid = regra.IdentityReference as SecurityIdentifier;
            if (sid == null) return false;

            var ehFullControl = (regra.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl;
            if (sid.Equals(adminSid))
            {
                if (ehFullControl) temAdmin = true;
            }
            else if (sid.Equals(systemSid))
            {
                if (ehFullControl) temSystem = true;
            }
            else if (sid.Equals(ownerRightsSid))
            {
                if ((regra.FileSystemRights & ~DireitosPermitidosOwnerRights) != 0) return false;
                temOwnerRights = true;
            }
            else
            {
                return false;
            }
        }

        return temAdmin && temSystem && temOwnerRights;
    }

    internal static bool AclPastaPaiSegura(DirectorySecurity seguranca)
    {
        if (!DonoPastaPaiSeguro(ObterDonoSid(seguranca))) return false;

        var adminSid = new SecurityIdentifier(SidAdministradores);
        var systemSid = new SecurityIdentifier(SidSystem);
        var creatorOwnerSid = new SecurityIdentifier(SidCreatorOwner);
        var trustedInstallerSid = new SecurityIdentifier(SidTrustedInstaller);
        var ownerRightsSid = new SecurityIdentifier(SidOwnerRights);
        var usuariosSid = new SecurityIdentifier(SidUsuarios);
        var temAdmin = false;
        var temSystem = false;

        foreach (AuthorizationRule regraBase in seguranca.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (regraBase is not FileSystemAccessRule regra) return false;
            if (regra.AccessControlType != AccessControlType.Allow) continue;

            var sid = regra.IdentityReference as SecurityIdentifier;
            if (sid == null) return false;

            if (sid.Equals(adminSid))
            {
                if ((regra.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                    temAdmin = true;
            }
            else if (sid.Equals(systemSid))
            {
                if ((regra.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                    temSystem = true;
            }
            else if (sid.Equals(creatorOwnerSid) || sid.Equals(trustedInstallerSid))
            {
                // Identidades privilegiadas do sistema permitidas na pasta-pai.
            }
            else if (sid.Equals(ownerRightsSid))
            {
                if ((regra.FileSystemRights & ~DireitosPermitidosOwnerRights) != 0) return false;
            }
            else if (sid.Equals(usuariosSid))
            {
                if ((regra.FileSystemRights & DireitosPerigososPai) != 0) return false;
                if ((regra.FileSystemRights & ~DireitosPermitidosLeituraExecucao) != 0) return false;
            }
            else
            {
                return false;
            }
        }

        return temAdmin && temSystem;
    }

    private static SecurityIdentifier? ObterDonoSid(DirectorySecurity seguranca)
    {
        try
        {
            return seguranca.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch
        {
            return null;
        }
    }

    internal static bool EhReparsePoint(FileSystemInfo info)
    {
        info.Refresh();
        return info.LinkTarget != null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0);
    }

    public static Task<ResultadoDownloadAtualizacao> BaixarEConferirAsync(
        ResultadoConsultaAtualizacao consulta,
        IProgress<double>? progresso = null,
        CancellationToken ct = default)
        => Task.Run(() => BaixarEConferirInternoAsync(consulta, null, null, null, true, progresso, ct));

    internal static async Task<ResultadoDownloadAtualizacao> BaixarEConferirInternoAsync(
        ResultadoConsultaAtualizacao consulta,
        HttpMessageHandler? handler = null,
        string? pastaDestino = null,
        Func<bool>? ehAdmin = null,
        bool aplicarAcl = true,
        IProgress<double>? progresso = null,
        CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return new(false, null, null, consulta?.VersaoNova,
                "Download da atualização cancelado.");
        }

        if (!(ehAdmin ?? Sistema.EhAdmin)())
        {
            return new(false, null, null, consulta?.VersaoNova,
                "Abra o Sentinela como administrador para atualizar.");
        }

        if (consulta == null
            || consulta.Estado != EstadoConsultaAtualizacao.Disponivel
            || consulta.VersaoNova == null
            || ValidarUrlAssetInicial(consulta.UrlMsi) is not { } uriMsi
            || ValidarUrlAssetInicial(consulta.UrlSomas) is not { } uriSomas
            || consulta.TamanhoMsi <= 0
            || consulta.TamanhoMsi > TamanhoMaximoMsi)
        {
            return new(false, null, null, consulta?.VersaoNova,
                "Informações de atualização inválidas ou incompletas.");
        }

        var versaoNova = NormalizarVersao(consulta.VersaoNova);
        var versaoTexto = FormatarVersao(versaoNova);
        var versaoAtual = NormalizarVersao(consulta.VersaoAtual ?? VersaoInstalada());
        var pasta = Path.GetFullPath(pastaDestino ?? PastaAtualizacoesPadrao);
        string? caminhoParcial = null;
        string? caminhoFinal = null;
        var moveConcluido = false;

        try
        {
            if (PrepararPastaAtualizacoes(pasta, aplicarAcl) is { } erroPasta)
            {
                Diario.Registrar("atualizacao", $"Falha ao preparar pasta de atualização: {erroPasta}");
                return new(false, null, null, versaoNova, erroPasta);
            }

            caminhoFinal = Path.Combine(pasta, $"Sentinela-{versaoTexto}.msi");
            caminhoParcial = caminhoFinal + ".parcial";

            using var cliente = CriarHttpClient(handler);

            // 1. Baixa SHA256SUMS com limite de 64 KB e timeout de 20 s.
            string? sha256Esperado;
            using (var ctsSomas = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                ctsSomas.CancelAfter(TimeoutSomas);
                var (respSomas, erroEnvioSomas) = await EnviarComRedirecionamentoAsync(
                    cliente, uriSomas, consulta: false, versaoAtual, ctsSomas.Token).ConfigureAwait(false);

                if (respSomas == null)
                {
                    var msg = erroEnvioSomas ?? "Não foi possível baixar o arquivo de verificação (SHA256SUMS).";
                    Diario.Registrar("atualizacao", msg);
                    return new(false, null, null, versaoNova, msg);
                }

                using (respSomas)
                {
                    if (!respSomas.IsSuccessStatusCode)
                    {
                        const string msg = "Não foi possível baixar o arquivo de verificação (SHA256SUMS).";
                        Diario.Registrar("atualizacao", msg);
                        return new(false, null, null, versaoNova, msg);
                    }

                    var (bytesSomas, erroLeituraSomas) = await LerBytesComLimiteAsync(
                        respSomas.Content, TamanhoMaximoSomas, ctsSomas.Token).ConfigureAwait(false);
                    if (bytesSomas == null)
                    {
                        var msg = erroLeituraSomas ?? "O arquivo de verificação (SHA256SUMS) ultrapassou o tamanho permitido.";
                        Diario.Registrar("atualizacao", msg);
                        return new(false, null, null, versaoNova, msg);
                    }

                    sha256Esperado = ExtrairSha256(Encoding.UTF8.GetString(bytesSomas), NomeAssetMsi);
                    if (sha256Esperado == null)
                    {
                        const string msg = "O arquivo de verificação (SHA256SUMS) não traz um código válido para o instalador.";
                        Diario.Registrar("atualizacao", msg);
                        return new(false, null, null, versaoNova, msg);
                    }
                }
            }

            // 2. Baixa o MSI em streaming com timeout de 15 minutos.
            var limiteMsi = Math.Min(TamanhoMaximoMsi, consulta.TamanhoMsi);
            using var ctsMsi = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ctsMsi.CancelAfter(TimeoutDownloadMsi);

            var (respMsi, erroEnvioMsi) = await EnviarComRedirecionamentoAsync(
                cliente, uriMsi, consulta: false, versaoAtual, ctsMsi.Token).ConfigureAwait(false);

            if (respMsi == null)
            {
                var msg = erroEnvioMsi ?? "Não foi possível iniciar o download do instalador.";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, null, versaoNova, msg);
            }

            string hashCalculado;
            using (respMsi)
            {
                if (!respMsi.IsSuccessStatusCode)
                {
                    const string msg = "O servidor recusou o download do instalador.";
                    Diario.Registrar("atualizacao", msg);
                    return new(false, null, null, versaoNova, msg);
                }

                if (respMsi.Content.Headers.ContentLength is { } informado && informado > limiteMsi)
                {
                    const string msg = "O instalador informado pelo servidor ultrapassa o tamanho esperado.";
                    Diario.Registrar("atualizacao", msg);
                    return new(false, null, null, versaoNova, msg);
                }

                await using var origem = await respMsi.Content.ReadAsStreamAsync(ctsMsi.Token).ConfigureAwait(false);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                await using (var destino = new FileStream(
                    caminhoParcial, FileMode.CreateNew, FileAccess.Write, FileShare.None, TamanhoBufferStream, useAsync: true))
                {
                    if (EhReparsePoint(new FileInfo(caminhoParcial))
                        || (File.GetAttributes(destino.SafeFileHandle) & FileAttributes.ReparsePoint) != 0)
                    {
                        const string msg = "Arquivo de destino inseguro (redirecionamento não permitido).";
                        Diario.Registrar("atualizacao", msg);
                        return new(false, null, null, versaoNova, msg);
                    }

                    var buffer = new byte[TamanhoBufferStream];
                    long totalLido = 0;

                    while (true)
                    {
                        var lidos = await origem.ReadAsync(buffer, ctsMsi.Token).ConfigureAwait(false);
                        if (lidos == 0) break;

                        if (totalLido + lidos > limiteMsi)
                        {
                            const string msg = "O arquivo baixado ultrapassou o tamanho esperado e foi descartado.";
                            Diario.Registrar("atualizacao", msg);
                            return new(false, null, null, versaoNova, msg);
                        }

                        await destino.WriteAsync(buffer.AsMemory(0, lidos), ctsMsi.Token).ConfigureAwait(false);
                        hasher.AppendData(buffer, 0, lidos);
                        totalLido += lidos;

                        progresso?.Report(Math.Clamp(100.0 * totalLido / limiteMsi, 0, 100));
                    }

                    await destino.FlushAsync(ctsMsi.Token).ConfigureAwait(false);
                }

                hashCalculado = Convert.ToHexStringLower(hasher.GetHashAndReset());
            }

            if (!string.Equals(hashCalculado, sha256Esperado, StringComparison.OrdinalIgnoreCase))
            {
                const string msg = "A verificação de integridade (SHA-256) falhou. O arquivo baixado foi apagado por segurança.";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, null, versaoNova, msg);
            }

            // Gancho da etapa 8.10: quando houver assinatura Authenticode oficial do Sentinela,
            // validar a assinatura do MSI via Assinaturas antes de mover/instalar.

            if (EhReparsePoint(new FileInfo(caminhoParcial)) || EhReparsePoint(new FileInfo(caminhoFinal)))
            {
                const string msg = "Arquivo de destino inseguro (redirecionamento não permitido).";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, null, versaoNova, msg);
            }

            File.Move(caminhoParcial, caminhoFinal, overwrite: true);
            moveConcluido = true;
            progresso?.Report(100);
            Diario.Registrar("atualizacao", $"Atualização {versaoTexto} baixada e conferida com sucesso.");

            return new(true, caminhoFinal, sha256Esperado, versaoNova,
                $"Atualização {versaoTexto} pronta para instalar.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            const string msg = "Download da atualização cancelado.";
            Diario.Registrar("atualizacao", msg);
            return new(false, null, null, versaoNova, msg);
        }
        catch (OperationCanceledException)
        {
            const string msg = "Tempo esgotado ao baixar a atualização.";
            Diario.Registrar("atualizacao", msg);
            return new(false, null, null, versaoNova, msg);
        }
        catch (HttpRequestException)
        {
            const string msg = "Falha de conexão ao baixar a atualização.";
            Diario.Registrar("atualizacao", msg);
            return new(false, null, null, versaoNova, msg);
        }
        catch
        {
            const string msg = "Não foi possível baixar e conferir a atualização.";
            Diario.Registrar("atualizacao", msg);
            return new(false, null, null, versaoNova, msg);
        }
        finally
        {
            if (!moveConcluido)
            {
                ApagarSeExistirSemSeguirLink(caminhoParcial);
                ApagarSeExistirSemSeguirLink(caminhoFinal);
            }
        }
    }

    public static ResultadoInstalacaoAtualizacao Instalar(string caminhoMsi, string sha256Esperado, Version versaoNova)
        => InstalarInterno(caminhoMsi, sha256Esperado, versaoNova);

    internal static ProcessStartInfo MontarComandoInstalacao(string caminhoMsi, string caminhoLog)
    {
        var inicio = new ProcessStartInfo(CaminhosSistema.MsiExec)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory
        };
        inicio.ArgumentList.Add("/i");
        inicio.ArgumentList.Add(caminhoMsi);
        inicio.ArgumentList.Add("/passive");
        inicio.ArgumentList.Add("/norestart");
        inicio.ArgumentList.Add("/l*v");
        inicio.ArgumentList.Add(caminhoLog);
        return inicio;
    }

    internal static ResultadoInstalacaoAtualizacao InstalarInterno(
        string caminhoMsi,
        string sha256Esperado,
        Version versaoNova,
        string? pastaEsperada = null,
        Func<bool>? ehAdmin = null,
        Func<ProcessStartInfo, bool>? iniciarProcesso = null,
        bool? validarAcl = null)
    {
        FileStream? streamMsi = null;
        try
        {
            if (!(ehAdmin ?? Sistema.EhAdmin)())
                return new(false, null, "Abra o Sentinela como administrador para atualizar.");

            if (!EhSha256Valido(sha256Esperado))
                return new(false, null, "Código de verificação (SHA-256) inválido.");

            if (string.IsNullOrWhiteSpace(caminhoMsi))
                return new(false, null, "Caminho do instalador não informado.");

            var pastaBase = Path.GetFullPath(pastaEsperada ?? PastaAtualizacoesPadrao)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var completo = Path.GetFullPath(caminhoMsi);
            var pastaDoArquivo = Path.GetDirectoryName(completo)?
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (!string.Equals(pastaDoArquivo, pastaBase, StringComparison.OrdinalIgnoreCase)
                || !completo.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                return new(false, null, "O instalador está fora da pasta segura de atualizações.");
            }

            if (ValidarPastasExistentesSemReparsePoint(pastaBase) is { } erroPasta)
            {
                Diario.Registrar("atualizacao", $"Instalação bloqueada: {erroPasta}");
                return new(false, null, erroPasta);
            }

            if (validarAcl ?? (pastaEsperada == null))
            {
                var pastaPai = Path.GetDirectoryName(pastaBase);
                if (pastaPai != null
                    && (!TentarLerSeguranca(new DirectoryInfo(pastaPai), out var segPai) || !AclPastaPaiSegura(segPai)))
                {
                    const string msgAclPai = "Permissões ou dono inseguros na pasta de dados de atualização.";
                    Diario.Registrar("atualizacao", $"Instalação bloqueada: {msgAclPai}");
                    return new(false, null, msgAclPai);
                }

                if (!TentarLerSeguranca(new DirectoryInfo(pastaBase), out var segFilha) || !AclSomenteAdminESystem(segFilha))
                {
                    const string msgAcl = "Permissões ou dono inseguros na pasta de atualizações.";
                    Diario.Registrar("atualizacao", $"Instalação bloqueada: {msgAcl}");
                    return new(false, null, msgAcl);
                }
            }

            var infoArquivo = new FileInfo(completo);
            if (!infoArquivo.Exists || EhReparsePoint(infoArquivo))
            {
                const string msg = "Arquivo do instalador não encontrado ou é um link não permitido.";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, msg);
            }

            var handle = AbrirMsiParaLeituraComTentativas(completo);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                const string msg = "Não foi possível abrir o instalador com segurança.";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, msg);
            }

            // Mantém o mesmo handle aberto com FileShare.Read desde a conferência do SHA-256
            // até o msiexec terminar, evitando troca ou exclusão do arquivo no intervalo.
            try
            {
                streamMsi = new FileStream(handle, FileAccess.Read);
            }
            catch
            {
                handle.Dispose();
                throw;
            }

            if (!GetFileInformationByHandle(streamMsi.SafeFileHandle, out var infoHandle)
                || (infoHandle.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0
                || (infoHandle.FileAttributes & (uint)FileAttributes.Directory) != 0)
            {
                const string msg = "Não foi possível abrir o instalador com segurança.";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, msg);
            }

            if (infoHandle.NumberOfLinks != 1)
            {
                const string msg = "Arquivo do instalador inseguro (múltiplos vínculos não permitidos).";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, msg);
            }

            var bytesHash = SHA256.HashData(streamMsi);
            var hashAtual = Convert.ToHexStringLower(bytesHash);

            if (!string.Equals(hashAtual, sha256Esperado, StringComparison.OrdinalIgnoreCase))
            {
                streamMsi.Dispose();
                streamMsi = null;
                ApagarSeExistirSemSeguirLink(completo);
                const string msg = "O instalador falhou na conferência final (SHA-256) e foi removido por segurança.";
                Diario.Registrar("atualizacao", msg);
                return new(false, null, msg);
            }

            var versaoTexto = FormatarVersao(NormalizarVersao(versaoNova));
            var caminhoLog = Path.Combine(pastaBase, $"instalacao-{versaoTexto}.log");
            if (PrepararCaminhoLogInstalacao(caminhoLog) is { } erroLog)
            {
                Diario.Registrar("atualizacao", erroLog);
                return new(false, null, erroLog);
            }

            var inicio = MontarComandoInstalacao(completo, caminhoLog);
            if (iniciarProcesso != null)
            {
                if (!iniciarProcesso(inicio))
                {
                    const string msg = "Não foi possível iniciar o instalador do Windows.";
                    Diario.Registrar("atualizacao", msg);
                    return new(false, caminhoLog, msg);
                }
            }
            else
            {
                var processo = Process.Start(inicio);
                if (processo == null)
                {
                    const string msg = "Não foi possível iniciar o instalador do Windows.";
                    Diario.Registrar("atualizacao", msg);
                    return new(false, caminhoLog, msg);
                }

                var streamRetido = streamMsi;
                streamMsi = null;
                ManterHandleAteProcessoTerminar(streamRetido, processo);
            }

            Diario.Registrar("atualizacao", $"Instalação da versão {versaoTexto} iniciada.");
            return new(true, caminhoLog, "Instalador iniciado.");
        }
        catch
        {
            const string msg = "Não foi possível iniciar a instalação da atualização.";
            Diario.Registrar("atualizacao", msg);
            return new(false, null, msg);
        }
        finally
        {
            streamMsi?.Dispose();
        }
    }

    private static void ManterHandleAteProcessoTerminar(FileStream streamMsi, Process processo)
    {
        try
        {
            _ = Task.Run(() =>
            {
                try
                {
                    using (streamMsi)
                    using (processo)
                    {
                        processo.WaitForExit();
                    }
                }
                catch { /* Encerramento do instalador ou fechamento do aplicativo. */ }
            });
        }
        catch
        {
            streamMsi.Dispose();
            processo.Dispose();
        }
    }

    private static HttpClient CriarHttpClient(HttpMessageHandler? handler)
    {
        var cliente = handler == null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: true)
            : new HttpClient(handler, disposeHandler: false);
        cliente.Timeout = Timeout.InfiniteTimeSpan;
        return cliente;
    }

    private static async Task<(HttpResponseMessage? Resposta, string? Erro)> EnviarComRedirecionamentoAsync(
        HttpClient cliente,
        Uri uriInicial,
        bool consulta,
        Version versaoInstalada,
        CancellationToken ct)
    {
        var uriAtual = uriInicial;
        var userAgent = $"Sentinela/{FormatarVersao(NormalizarVersao(versaoInstalada))}";

        for (var salto = 0; salto <= MaximoRedirecionamentos; salto++)
        {
            using var requisicao = new HttpRequestMessage(HttpMethod.Get, uriAtual);
            requisicao.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            if (consulta)
                requisicao.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            var resposta = await cliente.SendAsync(
                requisicao, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (EhRedirecionamento(resposta.StatusCode))
            {
                var location = resposta.Headers.Location;
                if (location == null)
                {
                    resposta.Dispose();
                    return (null, "O servidor retornou um redirecionamento sem destino.");
                }

                var destinoBruto = location.IsAbsoluteUri
                    ? location.AbsoluteUri
                    : new Uri(uriAtual, location).AbsoluteUri;
                var destinoValidado = ValidarUrl(destinoBruto, consulta);
                resposta.Dispose();

                if (destinoValidado == null)
                    return (null, "Redirecionamento para endereço não permitido.");

                if (salto == MaximoRedirecionamentos)
                    return (null, "Muitos redirecionamentos ao consultar o servidor de atualizações.");

                uriAtual = destinoValidado;
                continue;
            }

            return (resposta, null);
        }

        return (null, "Muitos redirecionamentos ao consultar o servidor de atualizações.");
    }

    private static bool EhRedirecionamento(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently
        or HttpStatusCode.Found
        or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    private static async Task<(byte[]? Dados, string? Erro)> LerBytesComLimiteAsync(
        HttpContent content,
        int limiteBytes,
        CancellationToken ct)
    {
        if (content.Headers.ContentLength is { } anunciado && anunciado > limiteBytes)
            return (null, "Os dados recebidos excederam o tamanho máximo permitido.");

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var memoria = new MemoryStream();
        var buffer = new byte[8192];

        while (true)
        {
            var lidos = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (lidos == 0) break;

            if (memoria.Length + lidos > limiteBytes)
                return (null, "Os dados recebidos excederam o tamanho máximo permitido.");

            memoria.Write(buffer, 0, lidos);
        }

        return (memoria.ToArray(), null);
    }

    private static string? PrepararPastaAtualizacoes(string pasta, bool aplicarAcl)
    {
        var pastaPai = Path.GetDirectoryName(pasta);
        var paiEstavaInseguro = false;

        if (pastaPai != null)
        {
            if ((Directory.Exists(pastaPai) && EhPastaReparsePoint(pastaPai)) || EntradaExisteComoReparsePoint(pastaPai))
                return "Pasta de dados de atualização insegura (redirecionamento não permitido).";

            var paiExistia = Directory.Exists(pastaPai);
            if (!paiExistia) Directory.CreateDirectory(pastaPai);

            if (EhPastaReparsePoint(pastaPai))
                return "Pasta de dados de atualização insegura (redirecionamento não permitido).";

            if (aplicarAcl)
            {
                var dirPai = new DirectoryInfo(pastaPai);
                var paiSeguro = paiExistia
                    && TentarLerSeguranca(dirPai, out var segPaiAtual)
                    && AclPastaPaiSegura(segPaiAtual);

                if (!paiSeguro)
                {
                    if (paiExistia) paiEstavaInseguro = true;
                    if (!TentarAplicarDonoEAcl(dirPai, ConfigurarRegrasAcessoPai())
                        || EhPastaReparsePoint(pastaPai)
                        || !TentarLerSeguranca(dirPai, out var segPaiCorrigida)
                        || !AclPastaPaiSegura(segPaiCorrigida))
                    {
                        return "Não foi possível garantir permissões e dono seguros na pasta de dados de atualização.";
                    }
                }
            }
        }

        if ((Directory.Exists(pasta) && EhPastaReparsePoint(pasta)) || EntradaExisteComoReparsePoint(pasta))
            return "Pasta de atualizações insegura (redirecionamento não permitido).";

        var pastaExistia = Directory.Exists(pasta);
        if (!pastaExistia) Directory.CreateDirectory(pasta);

        if (pastaPai != null && EhPastaReparsePoint(pastaPai))
            return "Pasta de dados de atualização insegura (redirecionamento não permitido).";
        if (EhPastaReparsePoint(pasta))
            return "Pasta de atualizações insegura (redirecionamento não permitido).";

        var dirInfo = new DirectoryInfo(pasta);
        var corrigirPermissoes = false;

        if (aplicarAcl)
        {
            var filhaJaSegura = pastaExistia
                && !paiEstavaInseguro
                && TentarLerSeguranca(dirInfo, out var segFilhaAtual)
                && AclSomenteAdminESystem(segFilhaAtual);

            if (!filhaJaSegura)
            {
                if (pastaExistia) corrigirPermissoes = true;

                if (!TentarAplicarDonoEAcl(dirInfo, ConfigurarRegrasAcesso())
                    || EhPastaReparsePoint(pasta)
                    || !TentarLerSeguranca(dirInfo, out var segFilhaFinal)
                    || !AclSomenteAdminESystem(segFilhaFinal))
                {
                    return "Não foi possível garantir permissões e dono seguros na pasta de atualizações.";
                }
            }
        }

        // Sempre limpa todo o conteúdo da pasta antes de baixar, recusando qualquer reparse point.
        return LimparConteudoPastaSemSeguirReparsePoint(dirInfo, corrigirPermissoes);
    }

    internal static string? LimparConteudoPastaSemSeguirReparsePoint(DirectoryInfo pasta, bool corrigirPermissoes = false)
    {
        try
        {
            if (EhPastaReparsePoint(pasta.FullName))
                return "Pasta de atualizações insegura (redirecionamento não permitido).";

            foreach (var entrada in pasta.EnumerateFileSystemInfos())
            {
                if (entrada is DirectoryInfo subpasta)
                {
                    if (EhPastaReparsePoint(subpasta.FullName))
                        return "Subpasta de redirecionamento inesperada encontrada na pasta de atualizações.";

                    if (corrigirPermissoes)
                        TentarAplicarDonoEAcl(subpasta, ConfigurarRegrasAcesso());

                    if (LimparConteudoPastaSemSeguirReparsePoint(subpasta, corrigirPermissoes) is { } erroSub)
                        return erroSub;

                    if (EhPastaReparsePoint(subpasta.FullName))
                        return "Subpasta de redirecionamento inesperada encontrada na pasta de atualizações.";

                    if ((subpasta.Attributes & FileAttributes.ReadOnly) != 0)
                        subpasta.Attributes &= ~FileAttributes.ReadOnly;

                    subpasta.Delete(recursive: false);
                }
                else if (entrada is FileInfo arquivo)
                {
                    if (ApagarArquivoSeguro(arquivo, corrigirPermissoes) is { } erroArquivo)
                        return erroArquivo;
                }
            }

            return null;
        }
        catch
        {
            return "Não foi possível limpar o conteúdo anterior da pasta de atualizações com segurança.";
        }
    }

    internal static string? ApagarArquivoSeguro(FileInfo arquivo, bool corrigirPermissoes = false)
    {
        try
        {
            if (EhReparsePoint(arquivo))
                return "Arquivo de redirecionamento inesperado encontrado na pasta de atualizações.";

            var obteveInfo = TentarObterInfoArquivoSemSeguirLink(arquivo.FullName, out var info);
            if (obteveInfo && (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0)
                return "Arquivo de redirecionamento inesperado encontrado na pasta de atualizações.";

            var linkUnico = obteveInfo && info.NumberOfLinks == 1;

            // Se o arquivo tiver mais de 1 link (hardlink) ou contagem incerta, não altera dono, ACL nem atributos.
            if (corrigirPermissoes && linkUnico)
                TentarAplicarDonoEAclArquivo(arquivo);

            if (EhReparsePoint(arquivo)
                || (TentarObterInfoArquivoSemSeguirLink(arquivo.FullName, out var infoPosAcl)
                    && (infoPosAcl.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0))
            {
                return "Arquivo de redirecionamento inesperado encontrado na pasta de atualizações.";
            }

            // Apaga sem precisar remover ReadOnly (seguro inclusive para hardlinks somente leitura).
            if (TentarApagarViaFileDispositionEx(arquivo.FullName))
                return null;

            // Fallback: só altera ReadOnly se confirmado que o arquivo possui 1 único link.
            if (linkUnico && (arquivo.Attributes & FileAttributes.ReadOnly) != 0)
                arquivo.Attributes &= ~FileAttributes.ReadOnly;

            arquivo.Delete();
            return null;
        }
        catch
        {
            return "Não foi possível remover um arquivo da pasta de atualizações com segurança.";
        }
    }

    internal static SafeFileHandle AbrirMsiParaLeituraComTentativas(
        string caminho,
        int maxTentativas = MaxTentativasAberturaMsi,
        int intervaloMs = IntervaloTentativaAberturaMsiMs)
    {
        var tentativas = Math.Max(1, maxTentativas);
        SafeFileHandle? ultimoHandle = null;

        for (var tentativa = 1; tentativa <= tentativas; tentativa++)
        {
            var handle = CreateFile(
                caminho, GenericRead, ShareRead, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero);
            if (!handle.IsInvalid)
            {
                ultimoHandle?.Dispose();
                return handle;
            }

            var erroWin32 = Marshal.GetLastWin32Error();
            ultimoHandle?.Dispose();
            ultimoHandle = handle;

            if (tentativa == tentativas
                || erroWin32 is ErroArquivoNaoEncontrado or ErroCaminhoNaoEncontrado)
            {
                break;
            }

            if (intervaloMs > 0)
                Thread.Sleep(intervaloMs);
        }

        return ultimoHandle ?? new SafeFileHandle(IntPtr.Zero, ownsHandle: true);
    }

    private static string? PrepararCaminhoLogInstalacao(string caminhoLog)
    {
        if (EntradaExisteComoReparsePoint(caminhoLog) || EhReparsePoint(new FileInfo(caminhoLog)))
            return "O caminho do registro de instalação é um link não permitido.";

        if (Directory.Exists(caminhoLog))
            return "Não foi possível preparar o registro de instalação.";

        var infoLog = new FileInfo(caminhoLog);
        if (!infoLog.Exists)
            return null;

        if (ApagarArquivoSeguro(infoLog, corrigirPermissoes: false) is not null)
            return "Não foi possível remover o registro de instalação anterior.";

        infoLog.Refresh();
        if (infoLog.Exists || EntradaExisteComoReparsePoint(caminhoLog))
            return "Não foi possível remover o registro de instalação anterior.";

        return null;
    }

    private static bool TentarObterInfoArquivoSemSeguirLink(string caminho, out ByHandleFileInformation info)
    {
        using var handle = CreateFile(
            caminho, ReadAttributes, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            info = default;
            return false;
        }

        return GetFileInformationByHandle(handle, out info);
    }

    private static bool TentarApagarViaFileDispositionEx(string caminho)
    {
        var handle = CreateFile(
            caminho, AcessoDelete | ReadAttributes, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero);
        var validadoViaHandle = false;

        if (!handle.IsInvalid)
        {
            using (handle)
            {
                if (!GetFileInformationByHandle(handle, out var info))
                    return false;
                if ((info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0)
                    return false;

                validadoViaHandle = true;
                var disposicao = new FileDispositionInfoExStruct
                {
                    Flags = FlagDispositionDelete | FlagDispositionIgnoreReadOnly
                };
                if (SetFileInformationByHandle(
                    handle, FileDispositionInfoEx, ref disposicao, (uint)Marshal.SizeOf<FileDispositionInfoExStruct>()))
                {
                    return true;
                }
            }
        }
        else
        {
            handle.Dispose();
        }

        if (validadoViaHandle)
            return false;

        // Se a ACL do arquivo negar ReadAttributes, FILE_DELETE_CHILD da pasta ainda pode permitir abrir só com DELETE.
        if (EhReparsePoint(new FileInfo(caminho)))
            return false;

        using var handleDelete = CreateFile(
            caminho, AcessoDelete, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero);
        if (handleDelete.IsInvalid)
            return false;

        var disposicaoFallback = new FileDispositionInfoExStruct
        {
            Flags = FlagDispositionDelete | FlagDispositionIgnoreReadOnly
        };
        return SetFileInformationByHandle(
            handleDelete, FileDispositionInfoEx, ref disposicaoFallback, (uint)Marshal.SizeOf<FileDispositionInfoExStruct>());
    }

    private static bool TentarLerSeguranca(DirectoryInfo dirInfo, out DirectorySecurity seguranca)
    {
        try
        {
            seguranca = dirInfo.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            return true;
        }
        catch
        {
            seguranca = null!;
            return false;
        }
    }

    private static bool TentarAplicarDonoEAcl(DirectoryInfo dirInfo, DirectorySecurity seguranca)
    {
        try
        {
            var dono = new DirectorySecurity();
            dono.SetOwner(new SecurityIdentifier(SidAdministradores));
            dirInfo.SetAccessControl(dono);
            dirInfo.SetAccessControl(seguranca);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TentarAplicarDonoEAclArquivo(FileInfo arquivo)
    {
        try
        {
            if (!TentarObterInfoArquivoSemSeguirLink(arquivo.FullName, out var info)
                || (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0
                || info.NumberOfLinks != 1)
            {
                return;
            }

            var dono = new FileSecurity();
            dono.SetOwner(new SecurityIdentifier(SidAdministradores));
            arquivo.SetAccessControl(dono);

            var seg = new FileSecurity();
            seg.SetOwner(new SecurityIdentifier(SidAdministradores));
            seg.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            seg.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(SidAdministradores),
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            seg.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(SidSystem),
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            arquivo.SetAccessControl(seg);
        }
        catch { /* Se falhar, a exclusão abaixo também falhará e recusará a atualização. */ }
    }

    private static string? ValidarPastasExistentesSemReparsePoint(string pasta)
    {
        var pastaPai = Path.GetDirectoryName(pasta);
        if (pastaPai != null && (!Directory.Exists(pastaPai) || EhPastaReparsePoint(pastaPai)))
            return "Pasta de dados de atualização ausente ou insegura.";
        if (!Directory.Exists(pasta) || EhPastaReparsePoint(pasta))
            return "Pasta de atualizações ausente ou insegura.";
        return null;
    }

    private static bool EntradaExisteComoReparsePoint(string caminho)
    {
        using var handle = CreateFile(
            caminho, ReadAttributes, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, FlagBackupAndOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        return (File.GetAttributes(handle) & FileAttributes.ReparsePoint) != 0;
    }

    private static bool EhPastaReparsePoint(string caminho)
    {
        var info = new DirectoryInfo(caminho);
        if (EhReparsePoint(info)) return true;

        using var handle = CreateFile(
            caminho, ReadAttributes, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, FlagBackupAndOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return true;
        return (File.GetAttributes(handle) & FileAttributes.ReparsePoint) != 0;
    }

    private static void ApagarSeExistirSemSeguirLink(string? caminho)
    {
        if (string.IsNullOrWhiteSpace(caminho)) return;
        try
        {
            var info = new FileInfo(caminho);
            if (!info.Exists) return;
            if (EhReparsePoint(info)) return;
            _ = ApagarArquivoSeguro(info, corrigirPermissoes: false);
        }
        catch { /* Limpeza de arquivo parcial não deve interromper o aplicativo. */ }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimeWin32
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTimeWin32 CreationTime;
        public FileTimeWin32 LastAccessTime;
        public FileTimeWin32 LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoExStruct
    {
        public uint Flags;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string nome,
        uint acesso,
        uint compartilhamento,
        IntPtr seguranca,
        uint criacao,
        uint flags,
        IntPtr modelo);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle handle,
        out ByHandleFileInformation informacoes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle handle,
        int classeInformacao,
        ref FileDispositionInfoExStruct informacao,
        uint tamanhoBuffer);
}
