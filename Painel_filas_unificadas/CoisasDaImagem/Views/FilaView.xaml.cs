using CoisasDaImagem.Models;
using CoisasDaImagem.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace CoisasDaImagem.Views;

public sealed partial class FilaView : UserControl
{
    public FilaVm Fila { get; }

    /// <summary>Iniciar/finalizar só aparecem se estiver ligado nas configurações.</summary>
    public bool AcoesPermitidas { get; set; }

    public event EventHandler<PacienteVm>? PacienteSelecionado;
    public event EventHandler<PacienteVm>? AnexosSolicitados;
    public event EventHandler<(PacienteVm Paciente, AcaoFila Acao)>? AcaoSolicitada;

    public FilaView(FilaVm fila)
    {
        Fila = fila;
        InitializeComponent();
    }

    private void Linha_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (DentroDeBotao(e.OriginalSource, sender)) return;
        if ((sender as FrameworkElement)?.DataContext is PacienteVm paciente)
        {
            PacienteSelecionado?.Invoke(this, paciente);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Dois cliques: inicia o atendimento. Sempre avisa o painel, mesmo quando não dá para
    /// iniciar (opção desligada, paciente já em atendimento), para ele explicar o motivo
    /// em vez de não acontecer nada.
    /// </summary>
    private void Linha_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (DentroDeBotao(e.OriginalSource, sender)) return;
        if ((sender as FrameworkElement)?.DataContext is PacienteVm paciente)
        {
            AcaoSolicitada?.Invoke(this, (paciente, AcaoFila.Iniciar));
            e.Handled = true;
        }
    }

    /// <summary>Botão direito (ou segurar o dedo): menu só com as ações que fazem sentido agora.</summary>
    private void Linha_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement linha || linha.DataContext is not PacienteVm paciente) return;

        PacienteSelecionado?.Invoke(this, paciente);

        var menu = new MenuFlyout();
        if (AcoesPermitidas)
        {
            if (paciente.EmAtendimento)
            {
                Item(menu, "Finalizar atendimento", "\uE73E", () => AcaoSolicitada?.Invoke(this, (paciente, AcaoFila.Finalizar)));
                Item(menu, "Voltar para a espera", "\uE7A7", () => AcaoSolicitada?.Invoke(this, (paciente, AcaoFila.VoltarParaEspera)));
            }
            else
            {
                Item(menu, "Iniciar atendimento", "\uE768", () => AcaoSolicitada?.Invoke(this, (paciente, AcaoFila.Iniciar)));
            }
        }
        else
        {
            // Mostra que a opção existe, e onde ligar.
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = "Iniciar/finalizar: ligue em Configurações → Atender pelo painel",
                Icon = new FontIcon { Glyph = "\uE946" },
                IsEnabled = false,
            });
        }
        if (paciente.TemAnexos)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            Item(menu, "Ver pedidos e PDFs", "\uE8A5", () => AnexosSolicitados?.Invoke(this, paciente));
        }

        if (menu.Items.Count == 0) return;
        menu.ShowAt(linha, e.GetPosition(linha));
        e.Handled = true;
    }

    private static void Item(MenuFlyout menu, string texto, string glifo, Action acao)
    {
        var item = new MenuFlyoutItem { Text = texto, Icon = new FontIcon { Glyph = glifo } };
        item.Click += (_, _) => acao();
        menu.Items.Add(item);
    }

    private void Anexos_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PacienteVm paciente)
            AnexosSolicitados?.Invoke(this, paciente);
    }

    /// <summary>O clique foi no link de PDFs (ou outro botão) dentro da linha? Aí não seleciona.</summary>
    private static bool DentroDeBotao(object origem, object linha)
    {
        var atual = origem as DependencyObject;
        while (atual is not null && !ReferenceEquals(atual, linha))
        {
            if (atual is ButtonBase) return true;
            atual = VisualTreeHelper.GetParent(atual);
        }
        return false;
    }
}
