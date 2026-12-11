using System.Globalization;

namespace CoisasDaImagem.Services;

public static class Formatos
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly HashSet<string> Particulas =
        new(StringComparer.OrdinalIgnoreCase) { "da", "das", "de", "do", "dos", "e" };

    /// <summary>12 min, 1h 05min, 26h 40min...</summary>
    public static string Duracao(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        var minutos = (int)Math.Floor(t.TotalMinutes);
        return minutos < 60 ? $"{minutos} min" : $"{minutos / 60}h {minutos % 60:00}min";
    }

    public static string Lancado(DateTime lancado, DateTime agora)
    {
        if (lancado.Date == agora.Date) return $"lançado às {lancado:HH:mm}";
        if (lancado.Date == agora.Date.AddDays(-1)) return $"lançado ontem às {lancado:HH:mm}";
        return $"lançado em {lancado:dd/MM} às {lancado:HH:mm}";
    }

    /// <summary>
    /// "MARIA DA SILVA SANTOS" vira "Maria da Silva Santos",
    /// ou "Maria S." quando a opção de abreviar está ligada.
    /// </summary>
    public static string Nome(string bruto, bool abreviar)
    {
        var partes = bruto.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (partes.Length == 0) return "(sem nome)";

        string Capitalizar(string parte, bool primeira) =>
            !primeira && Particulas.Contains(parte)
                ? parte.ToLower(Br)
                : Br.TextInfo.ToTitleCase(parte.ToLower(Br));

        if (abreviar)
        {
            var primeiro = Capitalizar(partes[0], true);
            return partes.Length == 1 ? primeiro : $"{primeiro} {char.ToUpper(partes[^1][0], Br)}.";
        }

        return string.Join(' ', partes.Select((p, i) => Capitalizar(p, i == 0)));
    }

    public static string Lancados(IReadOnlyList<string> procedimentos) => string.Join(", ", procedimentos);
}
