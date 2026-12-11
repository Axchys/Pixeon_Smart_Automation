using CoisasDaImagem.Services;

namespace CoisasDaImagem.Models;

public sealed class PacienteVm : Observavel
{
    private string _posicao = "";
    private string _nome = "";
    private string _lancadoExames = "";
    private bool _semPedido;
    private string _lancadoTexto = "";
    private string _aguardandoTexto = "";
    private string _legendaTempo = "aguardando";
    private string _anexosTexto = "";
    private bool _temAnexos;
    private bool _emAtraso;
    private bool _emAtendimento;
    private bool _selecionado;
    private DateTime _lancado;
    private DateTime? _inicioAtendimento;

    public PacienteVm(string chave) => Chave = chave;

    public string Chave { get; }
    public string Posicao { get => _posicao; private set => Definir(ref _posicao, value); }
    public string Nome { get => _nome; private set => Definir(ref _nome, value); }

    /// <summary>O que a recepção lançou (ex.: "RX TORAX PA E PERFIL"). Vazio se nada foi lançado.</summary>
    public string LancadoExames
    {
        get => _lancadoExames;
        private set { if (Definir(ref _lancadoExames, value)) Avisar(nameof(TemLancadoExames)); }
    }
    public bool TemLancadoExames => LancadoExames.Length > 0;

    /// <summary>Só é verdade quando não há nada: nem lançamento, nem PDF, nem pedido no sistema.</summary>
    public bool SemPedido { get => _semPedido; private set => Definir(ref _semPedido, value); }
    public string LancadoTexto { get => _lancadoTexto; private set => Definir(ref _lancadoTexto, value); }
    public string AguardandoTexto { get => _aguardandoTexto; private set => Definir(ref _aguardandoTexto, value); }
    public string LegendaTempo { get => _legendaTempo; private set => Definir(ref _legendaTempo, value); }

    public bool EmAtraso
    {
        get => _emAtraso;
        private set { if (Definir(ref _emAtraso, value)) Avisar(nameof(NoPrazo)); }
    }
    public bool NoPrazo => !EmAtraso;

    /// <summary>Status 'E' no Smart: já foi chamado e está sendo atendido.</summary>
    public bool EmAtendimento
    {
        get => _emAtendimento;
        private set { if (Definir(ref _emAtendimento, value)) Avisar(nameof(Esperando)); }
    }
    public bool Esperando => !EmAtendimento;

    /// <summary>Paciente clicado: a barra de ações de baixo mostra os botões para ele.</summary>
    public bool Selecionado { get => _selecionado; set => Definir(ref _selecionado, value); }

    public string AnexosTexto { get => _anexosTexto; private set => Definir(ref _anexosTexto, value); }
    public bool TemAnexos { get => _temAnexos; private set => Definir(ref _temAnexos, value); }

    /// <summary>Registro do paciente; é por ele que o popup busca pedidos e PDFs.</summary>
    public int PacReg { get; private set; }

    /// <summary>Nome como está no Smart, para conferir o nome dos arquivos (mesmo se a tela abrevia).</summary>
    public string NomeCompleto { get; private set; } = "";

    /// <summary>A linha exata da fila no Smart, usada para iniciar/finalizar.</summary>
    public ChaveFila? ChaveFila { get; private set; }

    public void Preencher(PacienteLido lido, string nome, string lancadoExames, DateTime agora,
                          TimeSpan? limite, int qtdPedidosExame, int qtdDocumentos)
    {
        PacReg = lido.PacReg;
        NomeCompleto = lido.Nome;
        ChaveFila = new ChaveFila(lido.Setor, lido.PsvCod, lido.PacReg, lido.Lancado);
        EmAtendimento = lido.Status == 'E';
        _inicioAtendimento = lido.InicioAtendimento;

        TemAnexos = qtdPedidosExame > 0 || qtdDocumentos > 0;
        AnexosTexto = TextoExames(qtdPedidosExame, qtdDocumentos);

        // Posição só conta para quem espera; quem está em atendimento não tem número.
        Posicao = EmAtendimento ? "" : lido.Posicao.ToString();
        Nome = nome;
        LancadoExames = lancadoExames;
        SemPedido = lancadoExames.Length == 0 && !TemAnexos;
        _lancado = lido.Lancado;
        LancadoTexto = Formatos.Lancado(lido.Lancado, agora);
        AtualizarTempo(agora, limite);
    }

    private static string TextoExames(int pedidos, int documentos)
    {
        var partes = new List<string>();
        if (documentos > 0) partes.Add(documentos == 1 ? "1 PDF anexado" : $"{documentos} PDFs anexados");
        if (pedidos > 0) partes.Add(pedidos == 1 ? "1 pedido no sistema" : $"{pedidos} pedidos no sistema");
        return string.Join(", ", partes);
    }

    /// <summary>
    /// Esperando: agora - horário lançado. Em atendimento: agora - início do atendimento.
    /// Com data e hora completas, então a virada da meia-noite conta certo.
    /// </summary>
    public void AtualizarTempo(DateTime agora, TimeSpan? limite)
    {
        if (EmAtendimento)
        {
            var duracao = _inicioAtendimento is { } inicio ? agora - inicio : TimeSpan.Zero;
            AguardandoTexto = Formatos.Duracao(duracao < TimeSpan.Zero ? TimeSpan.Zero : duracao);
            LegendaTempo = "em atendimento";
            EmAtraso = false;
            return;
        }

        var espera = agora - _lancado;
        if (espera < TimeSpan.Zero) espera = TimeSpan.Zero;

        AguardandoTexto = Formatos.Duracao(espera);

        var atrasado = limite is { } l && espera > l;
        EmAtraso = atrasado;
        LegendaTempo = atrasado ? $"acima de {Formatos.Duracao(limite!.Value)}" : "aguardando";
    }
}
