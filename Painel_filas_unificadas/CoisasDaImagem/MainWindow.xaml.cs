using CoisasDaImagem.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace CoisasDaImagem;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Ícone na barra de título e na barra de tarefas (o do .exe vale para o atalho).
        var icone = Path.Combine(AppContext.BaseDirectory, "Assets", "PainelFilas.ico");
        if (File.Exists(icone))
            AppWindow.SetIcon(icone);

        if (AppWindow.Presenter is OverlappedPresenter janela)
            janela.Maximize();

        Raiz.Navigate(typeof(PainelPage));
    }
}
