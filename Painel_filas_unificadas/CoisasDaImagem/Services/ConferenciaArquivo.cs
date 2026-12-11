using System.Globalization;
using System.Text;

namespace CoisasDaImagem.Services;

/// <summary>
/// Confere a lista de anexos de um paciente procurando sinais de envio errado:
///  - o nome do arquivo cita outra pessoa ("COMPROVANTE RAYMUNDO.pdf" na Laurinda);
///  - o mesmo arquivo foi enviado mais de uma vez (mesmo tamanho exato).
/// É só um aviso para alguém conferir; não esconde nada.
/// </summary>
public static class ConferenciaArquivo
{
    // Palavras que aparecem em nome de arquivo mas não são nome de gente.
    private static readonly HashSet<string> PalavrasDeDocumento = new(StringComparer.Ordinal)
    {
        "PEDIDO", "PED", "AUT", "AUTORIZACAO", "AUTORIZ", "GUIA", "DOC", "DOCS", "DOCUMENTO", "DOCUMENTOS",
        "RELATORIO", "MEDICO", "MEDICA", "LAUDO", "EXAME", "EXAMES", "COMPROVANTE", "RECEITA",
        "SOLICITACAO", "ENCAMINHAMENTO", "TERMO", "CARTEIRINHA", "CARTAO",
        "RAIO", "USG", "ECG", "EEG", "ECO", "DOPPLER", "ECOCARDIOGRAMA", "MAMOGRAFIA", "DENSITOMETRIA",
        "ULTRASSOM", "ULTRASSONOGRAFIA", "TOMOGRAFIA", "RESSONANCIA", "TRANSVAGINAL", "OBSTETRICA",
        "MORFOLOGICA", "HOLTER", "MAPA", "ELETROCARDIOGRAMA",
        "CRANIO", "TORAX", "ABD", "ABDOMEN", "ABDOME", "TOTAL", "PELVE", "COLUNA", "CERVICAL", "TORACICA",
        "LOMBAR", "SACRAL", "JOELHO", "OMBRO", "PUNHO", "COTOVELO", "MAO", "TORNOZELO", "QUADRIL",
        "BACIA", "FACE", "SEIOS", "PESCOCO", "ARTICULACAO", "ARTICULAR", "ESQUERDO", "ESQUERDA",
        "DIREITO", "DIREITA", "BILATERAL", "CONTRASTE", "MAMAS", "PROSTATA", "RINS", "TIREOIDE",
        "CAROTIDAS", "MEMBROS", "INFERIORES", "SUPERIORES", "VENOSO", "ARTERIAL", "VIAS", "URINARIAS",
        "SUS", "UNIMED", "BRADESCO", "BRADESC", "SULAMERICA", "AMIL", "CASSI", "GEAP", "PARTICULAR",
        "CONVENIO", "PDF", "SCAN", "SCANNER", "IMG", "IMAGE", "IMAGEM", "DIGITALIZADO", "ARQUIVO",
        "NOVO", "COPIA", "FRENTE", "VERSO",
    };

    public static IReadOnlyList<Documento> Conferir(IReadOnlyList<Documento> documentos, string nomePaciente)
    {
        var nomes = Palavras(nomePaciente).Where(p => p.Length >= 3).ToList();
        var jaVistos = new HashSet<long>();
        var resultado = new List<Documento>(documentos.Count);

        // A lista vem do mais recente para o mais antigo: o primeiro de cada tamanho é o "original".
        foreach (var doc in documentos)
        {
            var avisos = new List<string>();

            if (doc.Bytes > 1024 && !jaVistos.Add(doc.Bytes))
                avisos.Add("Mesmo arquivo enviado mais de uma vez.");

            if (NomeNaoBate(doc.Nome, nomes))
                avisos.Add("O nome do arquivo não bate com o do paciente. Confira se é dele.");

            resultado.Add(avisos.Count == 0 ? doc : doc with { Alerta = string.Join(" ", avisos) });
        }

        return resultado;
    }

    private static bool NomeNaoBate(string nomeArquivo, List<string> nomesPaciente)
    {
        if (nomesPaciente.Count == 0) return false;

        var semExtensao = Path.GetFileNameWithoutExtension(nomeArquivo);
        var palavras = Palavras(semExtensao)
            .Where(p => p.Length >= 3 && !PalavrasDeDocumento.Contains(p))
            .ToList();

        // Arquivo sem nome de gente ("TRANSVAGINAL.pdf", "RX.pdf"): não dá para conferir.
        if (palavras.Count == 0) return false;

        // Bate se alguma palavra do arquivo for um dos nomes do paciente ou o começo dele
        // ("ELI" de Elisangela, "BEA" de Beatriz).
        return !palavras.Any(a => nomesPaciente.Any(n => n.StartsWith(a, StringComparison.Ordinal) ||
                                                         a.StartsWith(n, StringComparison.Ordinal)));
    }

    /// <summary>Maiúsculas, sem acento, só letras: "José(6)" vira ["JOSE"].</summary>
    private static IEnumerable<string> Palavras(string texto)
    {
        var decomposto = texto.Normalize(NormalizationForm.FormD);
        var limpo = new StringBuilder(decomposto.Length);
        foreach (var c in decomposto)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            limpo.Append(char.IsLetter(c) ? char.ToUpperInvariant(c) : ' ');
        }
        return limpo.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
