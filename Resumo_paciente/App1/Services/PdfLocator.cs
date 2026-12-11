// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace App1.Services;

/// <summary>
/// Acha os bytes de um PDF de laudo onde quer que o SMART tenha guardado:
/// coluna binária, texto em base64, caminho de arquivo, ou embutido dentro do RTF.
/// (A leitura do texto do PDF fica em PdfText.cs.)
/// </summary>
public static class PdfLocator
{
    private const string PdfHexSignature = "255044462d"; // "%PDF-"

    /// <summary>O RTF não tem laudo de verdade, só um aviso tipo "PDF".</summary>
    public static bool LooksLikePdfPlaceholder(string? text)
    {
        var t = (text ?? "").Trim().Trim('.', ':', '-', ' ').ToUpperInvariant();
        return t.Length == 0 || t == "PDF" || t.Contains("ANEXO PDF") || t.Contains("LAUDO EM PDF") || (t.Length < 25 && t.Contains("PDF"));
    }

    public static bool IsPdf(byte[]? b) =>
        b is { Length: > 8 } && b[0] == (byte)'%' && b[1] == (byte)'P' && b[2] == (byte)'D' && b[3] == (byte)'F';

    /// <summary>Converte o valor de uma coluna em bytes de PDF, se for um.</summary>
    public static byte[]? FromValue(object? value, int maxBytes)
    {
        switch (value)
        {
            case byte[] b when IsPdf(b):
                return b.Length <= maxBytes ? b : null;

            case byte[] b:
                // às vezes o binário é o próprio base64 em ASCII, ou um RTF com o PDF dentro
                var ascii = Encoding.ASCII.GetString(b, 0, Math.Min(b.Length, 64));
                if (ascii.StartsWith("JVBERi0")) return FromBase64(Encoding.ASCII.GetString(b), maxBytes);
                if (ascii.StartsWith("{\\rtf")) return FromRtf(Encoding.Latin1.GetString(b), maxBytes);
                return null;

            case string s:
                s = s.Trim();
                if (s.StartsWith("JVBERi0")) return FromBase64(s, maxBytes);
                if (s.StartsWith("{\\rtf")) return FromRtf(s, maxBytes);
                if (s.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && s.Length < 400) return FromFile(s, maxBytes);
                return null;

            default:
                return null;
        }
    }

    private static byte[]? FromBase64(string s, int maxBytes)
    {
        try
        {
            var b = Convert.FromBase64String(new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray()));
            return IsPdf(b) && b.Length <= maxBytes ? b : null;
        }
        catch (FormatException) { return null; }
    }

    private static byte[]? FromFile(string path, int maxBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > maxBytes) return null;
            var b = File.ReadAllBytes(path);
            return IsPdf(b) ? b : null;
        }
        catch { return null; } // caminho de rede inacessível, sem permissão etc.
    }

    /// <summary>PDF embutido no RTF como objeto (\objdata em hexadecimal).</summary>
    public static byte[]? FromRtf(string? rtf, int maxBytes)
    {
        if (string.IsNullOrEmpty(rtf)) return null;
        int start = rtf.IndexOf(PdfHexSignature, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;

        var bytes = new MemoryStream();
        int hi = -1;
        for (int i = start; i < rtf.Length && bytes.Length <= maxBytes; i++)
        {
            char c = rtf[i];
            if (char.IsWhiteSpace(c)) continue;
            if (!char.IsAsciiHexDigit(c)) break;
            int v = int.Parse(c.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (hi < 0) hi = v;
            else { bytes.WriteByte((byte)((hi << 4) | v)); hi = -1; }
        }
        if (bytes.Length > maxBytes) return null;

        var all = bytes.ToArray();
        // corta no último %%EOF (o objeto OLE pode ter lixo depois)
        var eof = Encoding.ASCII.GetBytes("%%EOF");
        for (int i = all.Length - eof.Length; i >= 0; i--)
        {
            if (all.AsSpan(i, eof.Length).SequenceEqual(eof))
            {
                Array.Resize(ref all, i + eof.Length);
                break;
            }
        }
        return IsPdf(all) ? all : null;
    }
}
