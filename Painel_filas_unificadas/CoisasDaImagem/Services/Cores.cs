using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;

namespace CoisasDaImagem.Services;

/// <summary>Cores do painel: paletas prontas e conversão para texto (#AARRGGBB) para salvar.</summary>
public static class Cores
{
    /// <summary>Vinho do logo do hospital: cor original dos cabeçalhos das filas.</summary>
    public static readonly Color CabecalhoPadrao = ColorHelper.FromArgb(0xFF, 0x99, 0x33, 0x2E);

    /// <summary>Cores escuras o bastante para o cabeçalho, onde o texto fica por cima.</summary>
    public static readonly IReadOnlyList<(string Nome, Color Cor)> PaletaCabecalho = new List<(string, Color)>
    {
        ("Vinho (original)", CabecalhoPadrao),
        ("Azul-marinho",     ColorHelper.FromArgb(0xFF, 0x1F, 0x3A, 0x5F)),
        ("Azul",             ColorHelper.FromArgb(0xFF, 0x15, 0x65, 0xC0)),
        ("Verde-petróleo",   ColorHelper.FromArgb(0xFF, 0x00, 0x69, 0x5C)),
        ("Verde",            ColorHelper.FromArgb(0xFF, 0x2E, 0x7D, 0x32)),
        ("Roxo",             ColorHelper.FromArgb(0xFF, 0x5E, 0x35, 0xB1)),
        ("Laranja-escuro",   ColorHelper.FromArgb(0xFF, 0xBF, 0x36, 0x0C)),
        ("Grafite",          ColorHelper.FromArgb(0xFF, 0x37, 0x47, 0x4F)),
    };

    /// <summary>Preto ou branco, o que ler melhor em cima da cor (luminância relativa, WCAG).</summary>
    public static Color TextoSobre(Color fundo)
    {
        static double Canal(byte v)
        {
            var c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        var l = 0.2126 * Canal(fundo.R) + 0.7152 * Canal(fundo.G) + 0.0722 * Canal(fundo.B);
        // Contraste com branco = 1,05/(l+0,05); com preto = (l+0,05)/0,05. Fica com o maior.
        return 1.05 / (l + 0.05) >= (l + 0.05) / 0.05 ? Colors.White : Colors.Black;
    }

    public static string ParaTexto(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Lê "#RRGGBB" ou "#AARRGGBB". Texto inválido vira null.</summary>
    public static Color? DeTexto(string? texto)
    {
        var t = (texto ?? "").Trim().TrimStart('#');
        if (t.Length == 6) t = "FF" + t;
        if (t.Length != 8 || !uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return null;
        return ColorHelper.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string Nome(Color c)
    {
        foreach (var (nome, cor) in PaletaCabecalho)
            if (cor == c) return nome;
        return $"Personalizada ({ParaTexto(c)[3..]})";
    }

    /// <summary>Bolinha colorida para usar como ícone de menu.</summary>
    public static IconElement Bolinha(Color c) => new FontIcon
    {
        Glyph = "\u25CF",
        FontFamily = new FontFamily("Segoe UI"),
        Foreground = new SolidColorBrush(c),
    };
}
