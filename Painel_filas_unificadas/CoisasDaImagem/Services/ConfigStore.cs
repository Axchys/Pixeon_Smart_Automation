using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoisasDaImagem.Models;

namespace CoisasDaImagem.Services;

/// <summary>Lê e grava a configuração em %LOCALAPPDATA%\PainelFilas\config.json.</summary>
public static class ConfigStore
{
    public static readonly string PastaDados = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PainelFilas");

    public static readonly string CaminhoArquivo = Path.Combine(PastaDados, "config.json");

    private static readonly byte[] Entropia = Encoding.UTF8.GetBytes("PainelFilas.v1");
    private static readonly JsonSerializerOptions Opcoes = new() { WriteIndented = true };

    public static AppConfig Carregar()
    {
        if (!File.Exists(CaminhoArquivo)) return new AppConfig();
        try
        {
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(CaminhoArquivo), Opcoes) ?? new AppConfig();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Arquivo corrompido: guarda uma cópia para análise e começa do zero.
            RegistrarErro(ex);
            try { File.Copy(CaminhoArquivo, CaminhoArquivo + ".corrompido", overwrite: true); } catch (IOException) { }
            return new AppConfig();
        }
    }

    public static void Salvar(AppConfig cfg)
    {
        Directory.CreateDirectory(PastaDados);
        // Grava num temporário e troca, para não deixar o arquivo pela metade se faltar luz.
        var temporario = CaminhoArquivo + ".tmp";
        File.WriteAllText(temporario, JsonSerializer.Serialize(cfg, Opcoes));
        File.Move(temporario, CaminhoArquivo, overwrite: true);
    }

    public static string ProtegerSenha(string senha)
    {
        if (string.IsNullOrEmpty(senha)) return "";
        var dados = ProtectedData.Protect(Encoding.UTF8.GetBytes(senha), Entropia, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(dados);
    }

    public static string AbrirSenha(string protegida)
    {
        if (string.IsNullOrEmpty(protegida)) return "";
        try
        {
            var dados = ProtectedData.Unprotect(Convert.FromBase64String(protegida), Entropia, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(dados);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Config copiada de outro PC ou outro usuário do Windows: a senha precisa ser digitada de novo.
            return "";
        }
    }

    /// <summary>Registro local de tudo que o painel gravou no Smart (acoes.log).</summary>
    public static void RegistrarAcao(string texto)
    {
        try
        {
            Directory.CreateDirectory(PastaDados);
            File.AppendAllText(Path.Combine(PastaDados, "acoes.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {texto}{Environment.NewLine}");
        }
        catch (IOException) { }
    }

    public static void RegistrarErro(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(PastaDados);
            File.AppendAllText(Path.Combine(PastaDados, "erros.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (IOException) { }
    }
}
