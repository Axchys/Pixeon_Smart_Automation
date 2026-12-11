using CoisasDaImagem.Models;
using CoisasDaImagem.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CoisasDaImagem.Views;

/// <summary>
/// Mostra os PDFs anexados às OS do paciente (pedido médico, autorização, relatório)
/// e os pedidos de exames feitos no sistema. Tudo é desenhado em memória; nada vai para o disco.
/// </summary>
public sealed partial class AnexosPopup : UserControl
{
    private static readonly TimeSpan TempoSemUso = TimeSpan.FromMinutes(5);

    private AppConfig _cfg = new();
    private CancellationTokenSource? _cancelarLista;
    private CancellationTokenSource? _cancelarArquivo;
    private readonly DispatcherQueueTimer _fechamento;

    public AnexosPopup()
    {
        InitializeComponent();

        // Um documento de paciente não fica esquecido aberto na tela.
        _fechamento = DispatcherQueue.CreateTimer();
        _fechamento.Interval = TempoSemUso;
        _fechamento.IsRepeating = false;
        _fechamento.Tick += (_, _) => Fechar();

        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => ReiniciarFechamento()), true);
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => ReiniciarFechamento()), true);
    }

    public bool EstaAberto => Visibility == Visibility.Visible;

    public Task AbrirAsync(AppConfig cfg, PacienteVm paciente) =>
        AbrirAsync(cfg, paciente.PacReg, paciente.Nome, paciente.NomeCompleto,
                   paciente.TemLancadoExames ? paciente.LancadoExames : "");

    /// <summary>Abre para qualquer paciente (da fila ou da lista de já atendidos).</summary>
    public async Task AbrirAsync(AppConfig cfg, int pacReg, string nome, string nomeCompleto, string lancado)
    {
        if (pacReg <= 0) return;

        _cfg = cfg;
        _cancelarLista?.Cancel();
        _cancelarArquivo?.Cancel();
        var cancelar = _cancelarLista = new CancellationTokenSource();

        Titulo.Text = $"Pedidos médicos de {nome}";
        Subtitulo.Text = lancado.Length > 0
            ? $"Lançado pela recepção: {lancado}"
            : "Nada lançado pela recepção ainda";
        Periodo.Text = $"Pedido, autorização e relatório anexados nos últimos {Math.Clamp(cfg.DiasDocumentos, 1, 365)} dias.";
        Lista.ItemsSource = null;
        ListaPedidos.ItemsSource = null;
        SemPedidos.Visibility = Visibility.Collapsed;
        SemDocumentos.Visibility = Visibility.Collapsed;
        LimparVisualizador();
        Carregando.IsActive = true;
        Visibility = Visibility.Visible;
        ReiniciarFechamento();

        try
        {
            var exames = await FilaRepository.ListarExamesAsync(cfg, pacReg, cancelar.Token);
            if (cancelar.IsCancellationRequested) return;

            ListaPedidos.ItemsSource = exames.Pedidos;
            SemPedidos.Visibility = exames.Pedidos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // Confere nome e repetição antes de mostrar: é aqui que aparece o pedido enviado errado.
            var documentos = ConferenciaArquivo.Conferir(exames.Documentos, nomeCompleto);
            Lista.ItemsSource = documentos;
            SemDocumentos.Visibility = documentos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (documentos.Count > 0)
            {
                Lista.SelectedIndex = 0;   // abre o PDF mais recente
            }
            else
            {
                Carregando.IsActive = false;
                MostrarMensagem("Nenhum PDF anexado",
                    exames.Pedidos.Count > 0
                        ? "A recepção não anexou pedido nas OS do período. Os pedidos feitos no sistema estão na lista ao lado."
                        : "Nada encontrado para este paciente no período.");
            }
        }
        catch (Exception ex)
        {
            if (cancelar.IsCancellationRequested) return;
            ConfigStore.RegistrarErro(ex);
            Carregando.IsActive = false;
            MostrarMensagem("Não consegui buscar os exames", Erros.Descrever(ex));
        }
    }

    public void Fechar()
    {
        _cancelarLista?.Cancel();
        _cancelarArquivo?.Cancel();
        _fechamento.Stop();
        Visibility = Visibility.Collapsed;
        Lista.ItemsSource = null;
        ListaPedidos.ItemsSource = null;
        LimparVisualizador();
    }

    private async void Lista_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Lista.SelectedItem is Documento documento)
            await MostrarDocumentoAsync(documento);
    }

    private async Task MostrarDocumentoAsync(Documento documento)
    {
        _cancelarArquivo?.Cancel();
        var cancelar = _cancelarArquivo = new CancellationTokenSource();

        LimparVisualizador();
        Carregando.IsActive = true;
        ReiniciarFechamento();

        try
        {
            if (documento.Bytes > FilaRepository.LimiteBytes)
            {
                MostrarMensagem("Arquivo grande demais",
                    $"Esse arquivo tem {documento.TamanhoTexto}. Abra pelo Smart.");
                return;
            }

            var dados = await FilaRepository.LerConteudoAsync(_cfg, documento, cancelar.Token);
            if (cancelar.IsCancellationRequested) return;

            if (dados is null || dados.Length == 0)
            {
                MostrarMensagem("Arquivo vazio",
                    "Esse anexo está vazio no banco ou foi excluído. Provavelmente foi enviado errado; peça para reenviar.");
                return;
            }

            // Confere o que o arquivo é de verdade antes de tentar abrir.
            var real = DetectorArquivo.Detectar(dados);
            if (real.Tipo == TipoArquivo.Desconhecido)
            {
                MostrarMensagem("Arquivo enviado errado",
                    $"Era para ser {NomeEsperado(documento.Extensao)}, mas o que está gravado é {real.Descricao}. " +
                    "Peça para reenviar o arquivo certo.");
                return;
            }

            // Junta o aviso da conferência (nome/repetido) com o de extensão trocada.
            var avisos = new List<string>();
            if (documento.Alerta is { } alerta) avisos.Add(alerta);
            if (DetectorArquivo.AvisoExtensao(documento.Extensao, real) is { } aviso) avisos.Add(aviso);
            if (avisos.Count > 0)
            {
                AvisoArquivo.Message = string.Join(" ", avisos);
                AvisoArquivo.IsOpen = true;
            }

            PaginasRenderizadas paginas;
            try
            {
                paginas = await Renderizador.RenderizarAsync(dados, real.Tipo);
            }
            catch (Exception ex) when (!cancelar.IsCancellationRequested)
            {
                ConfigStore.RegistrarErro(ex);
                MostrarMensagem(
                    real.Tipo == TipoArquivo.Pdf ? "O PDF não abriu" : "A imagem não abriu",
                    "O arquivo está corrompido, incompleto ou protegido por senha. Provavelmente foi enviado errado; peça para reenviar.");
                return;
            }
            if (cancelar.IsCancellationRequested) return;

            if (paginas.Paginas.Count == 0)
            {
                MostrarMensagem("PDF sem páginas", "O arquivo não tem nenhuma página. Peça para reenviar.");
                return;
            }

            Paginas.ItemsSource = paginas.Paginas;
            if (paginas.Total > paginas.Paginas.Count)
            {
                AvisoPaginas.Text = $"Mostrando as {paginas.Paginas.Count} primeiras de {paginas.Total} páginas. Para ver o resto, abra pelo Smart.";
                AvisoPaginas.Visibility = Visibility.Visible;
            }
            Visualizador.ChangeView(null, 0, null, true);
        }
        catch (ArquivoGrandeException)
        {
            if (!cancelar.IsCancellationRequested)
                MostrarMensagem("Arquivo grande demais", "Esse arquivo passa de 40 MB. Abra pelo Smart.");
        }
        catch (Exception ex)
        {
            if (cancelar.IsCancellationRequested) return;
            ConfigStore.RegistrarErro(ex);
            MostrarMensagem("Não consegui baixar o arquivo", Erros.Descrever(ex));
        }
        finally
        {
            if (!cancelar.IsCancellationRequested) Carregando.IsActive = false;
        }
    }

    private static string NomeEsperado(string extensao)
    {
        var ext = extensao.Trim().TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "" => "um PDF ou imagem",
            "pdf" => "um PDF",
            _ => $"um arquivo .{ext}",
        };
    }

    private void LimparVisualizador()
    {
        Paginas.ItemsSource = null;
        AvisoPaginas.Visibility = Visibility.Collapsed;
        AvisoArquivo.IsOpen = false;
        PainelMensagem.Visibility = Visibility.Collapsed;
    }

    private void MostrarMensagem(string titulo, string texto)
    {
        MensagemTitulo.Text = titulo;
        Mensagem.Text = texto;
        PainelMensagem.Visibility = Visibility.Visible;
    }

    private void ReiniciarFechamento()
    {
        _fechamento.Stop();
        if (EstaAberto) _fechamento.Start();
    }

    private void Fechar_Click(object sender, RoutedEventArgs e) => Fechar();

    // Girar só a página do botão clicado. É só na tela: não muda o arquivo nem o Smart.
    private void GirarEsquerda_Click(object sender, RoutedEventArgs e) => _ = GirarAsync(sender, -90);
    private void GirarDireita_Click(object sender, RoutedEventArgs e) => _ = GirarAsync(sender, +90);

    private async Task GirarAsync(object botao, int graus)
    {
        if ((botao as FrameworkElement)?.DataContext is not PaginaVm pagina) return;
        ReiniciarFechamento();
        try
        {
            await pagina.GirarAsync(graus);
        }
        catch (Exception ex)
        {
            ConfigStore.RegistrarErro(ex);
            MostrarMensagem("Não consegui girar a página", Erros.Descrever(ex));
        }
    }

    // Clique no fundo escuro fecha; clique dentro da janela não.
    private void Fundo_Tapped(object sender, TappedRoutedEventArgs e) => Fechar();
    private void Janela_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;
}
