using CoisasDaImagem.Services;
using Microsoft.UI.Xaml;

namespace CoisasDaImagem;

public partial class App : Application
{
    public static Window? Janela { get; private set; }

    public App()
    {
        InitializeComponent();

        // Um painel de TV não deve fechar por um erro inesperado: registra e segue.
        UnhandledException += (_, e) =>
        {
            ConfigStore.RegistrarErro(e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Janela = new MainWindow();
        Janela.Activate();
    }
}
