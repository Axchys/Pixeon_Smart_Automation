namespace CoisasDaImagem.Models;

/// <summary>Uma linha de "Pacientes já atendidos hoje".</summary>
public sealed class AtendidoVm
{
    public int PacReg { get; init; }
    public string Nome { get; init; } = "";
    public string NomeCompleto { get; init; } = "";
    public string Lancado { get; init; } = "";
    public string Chegada { get; init; } = "";
    public string Inicio { get; init; } = "";
    public string Fim { get; init; } = "";
    /// <summary>fle_usr_atendimento: quem iniciou (gravado pelo Smart ou pelo painel).</summary>
    public string IniciadoPor { get; init; } = "";
    /// <summary>Quem deu a baixa (FLE_USR_FINAL do Smart; "—" se não foi registrado).</summary>
    public string BaixaPor { get; init; } = "";
    public bool TemBaixaPor { get; init; }
    public bool SemBaixaPor => !TemBaixaPor;
}

/// <summary>Os atendidos de uma fila (Raio X, Densitometria...), em ordem alfabética.</summary>
public sealed class GrupoAtendidosVm
{
    public string Nome { get; init; } = "";
    public string Titulo => $"{Nome} ({Itens.Count})";
    public IReadOnlyList<AtendidoVm> Itens { get; init; } = Array.Empty<AtendidoVm>();
}
