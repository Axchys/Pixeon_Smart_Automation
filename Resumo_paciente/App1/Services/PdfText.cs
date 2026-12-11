// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Linq;
using System.Text;
using UglyToad.PdfPig;

namespace App1.Services;

/// <summary>Extrai o texto de um laudo em PDF (biblioteca PdfPig, 100% .NET, roda no PC).</summary>
public static class PdfText
{
    /// <summary>Devolve o texto, ou null se o PDF não tem texto (escaneado) ou não abriu.</summary>
    public static string? Extract(byte[] pdf, int maxPages = 20)
    {
        try
        {
            using var doc = PdfDocument.Open(pdf);
            var sb = new StringBuilder();
            foreach (var page in doc.GetPages().Take(maxPages))
            {
                double? lastBottom = null;
                foreach (var w in page.GetWords())
                {
                    var b = w.BoundingBox;
                    bool newLine = lastBottom is double lb && Math.Abs(b.Bottom - lb) > Math.Max(2, b.Height * 0.5);
                    if (sb.Length > 0) sb.Append(newLine ? '\n' : ' ');
                    sb.Append(w.Text);
                    lastBottom = b.Bottom;
                }
                sb.Append('\n');
            }
            var text = TextUtil.Normalize(sb.ToString());
            return text.Count(char.IsLetter) >= 20 ? text : null;
        }
        catch (Exception ex)
        {
            AppLog.Write("Leitura de PDF", ex);
            return null;
        }
    }
}
