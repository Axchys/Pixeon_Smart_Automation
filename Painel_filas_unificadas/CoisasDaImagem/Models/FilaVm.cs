using System.Collections.ObjectModel;
using CoisasDaImagem.Services;

namespace CoisasDaImagem.Models;

public sealed class FilaVm : Observavel
{
    private string _nome;
    private string _limiteTexto = "";
    private string _quantidade = "0";
    private string _emAtendimentoTexto = "";
    private bool _temEmAtendimento;
    private bool _vazia = true;

    public FilaVm(string nome) => _nome = nome;

    public string Nome { get => _nome; set => Definir(ref _nome, value); }
    public string LimiteTexto { get => _limiteTexto; private set => Definir(ref _limiteTexto, value); }

    /// <summary>Quantos estão esperando (o número grande do cabeçalho).</summary>
    public string Quantidade { get => _quantidade; private set => Definir(ref _quantidade, value); }
    public string EmAtendimentoTexto { get => _emAtendimentoTexto; private set => Definir(ref _emAtendimentoTexto, value); }
    public bool TemEmAtendimento { get => _temEmAtendimento; private set => Definir(ref _temEmAtendimento, value); }
    public bool Vazia { get => _vazia; private set => Definir(ref _vazia, value); }

    /// <summary>Tempo máximo de espera desta fila, já convertido para a unidade certa.</summary>
    public TimeSpan? Limite { get; private set; }

    /// <summary>Status 'E': aparecem em cima, separados de quem espera.</summary>
    public ObservableCollection<PacienteVm> EmAtendimento { get; } = new();

    /// <summary>Status 'A': a fila de espera propriamente dita.</summary>
    public ObservableCollection<PacienteVm> Pacientes { get; } = new();

    public IEnumerable<PacienteVm> Todos => EmAtendimento.Concat(Pacientes);

    public void DefinirLimite(TimeSpan? limite)
    {
        Limite = limite;
        LimiteTexto = limite is { } l ? $"Tempo máximo: {Formatos.Duracao(l)}" : "";
    }

    public void AtualizarContagem()
    {
        Quantidade = Pacientes.Count.ToString();
        TemEmAtendimento = EmAtendimento.Count > 0;
        EmAtendimentoTexto = EmAtendimento.Count == 1 ? "1 em atendimento" : $"{EmAtendimento.Count} em atendimento";
        Vazia = Pacientes.Count == 0 && EmAtendimento.Count == 0;
    }
}
