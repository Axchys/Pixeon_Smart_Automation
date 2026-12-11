using System.Text.Json;

namespace CoisasDaImagem.Services;

public sealed record RegistroAcao(string Acao, int Psv, string Setor, int Pac, DateTime Chegada, string Usuario, DateTime Quando);

/// <summary>
/// Quem iniciou, finalizou ou voltou cada paciente pelo painel. O Smart guarda quem INICIOU
/// (fle_usr_atendimento), mas não quem deu a BAIXA; por isso o painel guarda isso aqui, em
/// %LOCALAPPDATA%\PainelFilas\historico.jsonl (uma linha por ação, só neste computador).
/// Guarda 30 dias.
/// </summary>
public static class HistoricoAcoes
{
    private static readonly string Arquivo = Path.Combine(ConfigStore.PastaDados, "historico.jsonl");
    private static readonly TimeSpan Guardar = TimeSpan.FromDays(30);
    private static List<RegistroAcao>? _registros;

    public static void Registrar(ChaveFila chave, AcaoFila acao, string usuario)
    {
        var registro = new RegistroAcao(acao.ToString(), chave.PsvCod, chave.Setor.Trim(), chave.PacReg,
                                        chave.Chegada, usuario, DateTime.Now);
        Carregar().Add(registro);
        try
        {
            Directory.CreateDirectory(ConfigStore.PastaDados);
            File.AppendAllText(Arquivo, JsonSerializer.Serialize(registro) + Environment.NewLine);
        }
        catch (IOException ex)
        {
            ConfigStore.RegistrarErro(ex);
        }
    }

    /// <summary>Quem deu a baixa pelo painel neste computador, ou null se foi pelo Smart / outro PC.</summary>
    public static RegistroAcao? Baixa(int psv, string setor, int pac, DateTime chegada) =>
        Carregar().LastOrDefault(r =>
            r.Acao == nameof(AcaoFila.Finalizar) && r.Psv == psv && r.Pac == pac &&
            r.Chegada == chegada && string.Equals(r.Setor, setor.Trim(), StringComparison.OrdinalIgnoreCase));

    private static List<RegistroAcao> Carregar()
    {
        if (_registros is not null) return _registros;

        _registros = new List<RegistroAcao>();
        if (!File.Exists(Arquivo)) return _registros;

        var limite = DateTime.Now - Guardar;
        var descartou = false;
        try
        {
            foreach (var linha in File.ReadAllLines(Arquivo))
            {
                if (string.IsNullOrWhiteSpace(linha)) continue;
                try
                {
                    var r = JsonSerializer.Deserialize<RegistroAcao>(linha);
                    if (r is null) continue;
                    if (r.Quando < limite) { descartou = true; continue; }
                    _registros.Add(r);
                }
                catch (JsonException) { descartou = true; }
            }

            // Reescreve sem o que passou de 30 dias, para o arquivo não crescer para sempre.
            if (descartou)
                File.WriteAllLines(Arquivo, _registros.Select(r => JsonSerializer.Serialize(r)));
        }
        catch (IOException ex)
        {
            ConfigStore.RegistrarErro(ex);
        }
        return _registros;
    }
}
