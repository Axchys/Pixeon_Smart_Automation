using CoisasDaImagem.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace CoisasDaImagem.Services;

/// <summary>
/// Aplica a cor dos cabeçalhos em todo o app de uma vez: os cabeçalhos das filas e o do
/// popup usam os mesmos pincéis (MarcaBrush e MarcaTextoBrush) definidos no App.xaml.
/// </summary>
public static class Aparencia
{
    public static void Aplicar(AppConfig cfg)
    {
        var fundo = Cores.DeTexto(cfg.CorCabecalho) ?? Cores.CabecalhoPadrao;
        var recursos = Application.Current.Resources;

        if (recursos["MarcaBrush"] is SolidColorBrush marca)
            marca.Color = fundo;
        if (recursos["MarcaTextoBrush"] is SolidColorBrush texto)
            texto.Color = Cores.TextoSobre(fundo);
    }
}
