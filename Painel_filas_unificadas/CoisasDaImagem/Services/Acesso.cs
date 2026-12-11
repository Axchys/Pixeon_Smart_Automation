using System.Security.Cryptography;
using CoisasDaImagem.Models;

namespace CoisasDaImagem.Services;

/// <summary>
/// Usuário e senha das configurações. O painel em si fica aberto; só a engrenagem pede senha.
/// A senha não é guardada: fica só o hash PBKDF2-SHA256 com sal aleatório no config.json.
/// Depois de 5 tentativas erradas, bloqueia por 1 minuto.
/// </summary>
public static class Acesso
{
    private const int Iteracoes = 150_000;
    private const int TentativasAntesDoBloqueio = 5;
    private static readonly TimeSpan TempoDeBloqueio = TimeSpan.FromMinutes(1);

    private static int _erros;
    private static DateTime _bloqueadoAte = DateTime.MinValue;

    public static TimeSpan? TempoBloqueado =>
        DateTime.Now < _bloqueadoAte ? _bloqueadoAte - DateTime.Now : null;

    /// <summary>Confere usuário e senha. Demora um pouco de propósito quando erra.</summary>
    public static async Task<bool> ConferirAsync(AppConfig cfg, string usuario, string senha)
    {
        if (!cfg.TemAcessoConfigurado || TempoBloqueado is not null) return false;

        var usuarioOk = string.Equals(usuario.Trim(), cfg.AdminUsuario, StringComparison.OrdinalIgnoreCase);
        bool senhaOk;
        try
        {
            var sal = Convert.FromBase64String(cfg.AdminSal);
            var esperado = Convert.FromBase64String(cfg.AdminSenhaHash);
            var calculado = await Task.Run(() => Derivar(senha, sal));
            senhaOk = CryptographicOperations.FixedTimeEquals(esperado, calculado);
        }
        catch (FormatException)
        {
            senhaOk = false;   // config.json editado à mão com lixo
        }

        if (usuarioOk && senhaOk)
        {
            _erros = 0;
            return true;
        }

        if (++_erros >= TentativasAntesDoBloqueio)
        {
            _erros = 0;
            _bloqueadoAte = DateTime.Now + TempoDeBloqueio;
        }
        await Task.Delay(800);
        return false;
    }

    /// <summary>Grava usuário e o hash da senha nova no config (não salva o arquivo).</summary>
    public static void DefinirSenha(AppConfig cfg, string usuario, string senha)
    {
        var sal = RandomNumberGenerator.GetBytes(16);
        cfg.AdminUsuario = usuario.Trim();
        cfg.AdminSal = Convert.ToBase64String(sal);
        cfg.AdminSenhaHash = Convert.ToBase64String(Derivar(senha, sal));
    }

    /// <summary>Regras mínimas para criar ou trocar a senha. Null quando está tudo certo.</summary>
    public static string? ValidarNova(string usuario, string senha, string confirmacao)
    {
        if (usuario.Trim().Length < 3) return "O usuário precisa ter pelo menos 3 caracteres.";
        if (senha.Length < 6) return "A senha precisa ter pelo menos 6 caracteres.";
        if (senha != confirmacao) return "A confirmação não bate com a senha.";
        return null;
    }

    // ---- Usuário e senha do Smart ao iniciar/finalizar: mesma regra de bloqueio, contador próprio.
    private static int _errosSmart;
    private static DateTime _smartBloqueadoAte = DateTime.MinValue;

    public static TimeSpan? SmartBloqueado =>
        DateTime.Now < _smartBloqueadoAte ? _smartBloqueadoAte - DateTime.Now : null;

    public static void SmartAcertou() => _errosSmart = 0;

    public static async Task SmartErrouAsync()
    {
        if (++_errosSmart >= TentativasAntesDoBloqueio)
        {
            _errosSmart = 0;
            _smartBloqueadoAte = DateTime.Now + TempoDeBloqueio;
        }
        await Task.Delay(800);
    }

    private static byte[] Derivar(string senha, byte[] sal) =>
        Rfc2898DeriveBytes.Pbkdf2(senha, sal, Iteracoes, HashAlgorithmName.SHA256, 32);
}
