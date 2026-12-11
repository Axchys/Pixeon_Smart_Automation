// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using App1.Models;

namespace App1.Services;

/// <summary>Trata em C# o que o script fazia dentro do SQL Server.</summary>
public static class ClinicalProcessor
{
    // V01-Y98: causas externas (mecanismo do trauma), não são diagnóstico
    private static readonly Regex ExternalCause = new(@"^\s*[VWXY]\d{2}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // "Diagnóstico" sem CID que é só ruído (ex.: a alergia "NEGA" gravada como problema)
    private static readonly Regex TrivialText = new(
        @"^(NEGA\w*|NEGO|NADA|NAO|NÃO|NDN|N/?A|SEM|NENHUM\w*|X+|-+|\.+|0)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsExternalCause(string? cid) => !string.IsNullOrWhiteSpace(cid) && ExternalCause.IsMatch(cid);

    public static bool IsTrivialProblem(TimelineEntry e)
    {
        if (e.Ordem != 0 || !string.IsNullOrWhiteSpace(e.Cid)) return false;
        var d = (e.Descricao ?? "").Trim();
        if (d.StartsWith("SEM CID:", StringComparison.OrdinalIgnoreCase)) d = d[8..].Trim();
        d = d.Trim('.', ',', ';', ':', ' ');
        return d.Length < 3 || TrivialText.IsMatch(d);
    }

    public static List<TimelineEntry> Build(RawClinicalData raw, IReadOnlyDictionary<string, string> labels,
                                            AppSettings s, ISet<string> unknownFields)
    {
        var list = new List<TimelineEntry>(raw.Rows.Count + raw.Prescriptions.Count);

        foreach (var e in raw.Rows)
        {
            if (IsTrivialProblem(e)) continue;

            string content = e.Conteudo ?? "";
            if (e.Bruto) content = FormTextParser.Parse(content, labels, unknownFields);

            if (e.RclId is int id)
            {
                string? laudo = null;
                if (raw.PdfText.TryGetValue(id, out var pdf)) laudo = "LAUDO (PDF): " + pdf;
                else if (raw.Rtf.TryGetValue(id, out var rtf))
                {
                    var text = RtfToText.Convert(rtf);
                    if (!PdfLocator.LooksLikePdfPlaceholder(text) && !string.IsNullOrWhiteSpace(text)) laudo = "LAUDO: " + text;
                }

                if (laudo == null && raw.PdfUnreadable.Contains(id))
                    laudo = "LAUDO EM PDF SEM TEXTO LEGÍVEL (PROVAVELMENTE ESCANEADO): CONSULTAR NO SISTEMA.";
                else if (laudo == null && raw.OversizedRtf.Contains(id))
                    laudo = "LAUDO GRANDE DEMAIS (PROVAVELMENTE COM IMAGENS): NÃO ENVIADO, CONSULTAR NO SISTEMA.";
                else if (laudo == null && raw.Rtf.ContainsKey(id))
                    laudo = "LAUDO EXISTE MAS NÃO PÔDE SER LIDO (PDF NÃO ENCONTRADO): CONSULTAR NO SISTEMA.";

                if (laudo != null) content = TextUtil.JoinLines(content, laudo);
            }

            content = TextUtil.Normalize(content);

            // registro clínico sem nenhum texto não acrescenta nada
            if (e.Ordem == 4 && content.Length == 0) continue;

            var cid = e.Cid;
            if (IsExternalCause(cid)) cid = cid!.Trim() + " (CAUSA EXTERNA, NÃO É DIAGNÓSTICO)";

            list.Add(e with
            {
                Conteudo = TextUtil.Truncate(content, Math.Max(500, s.MaxCharsPerItem)),
                Cid = cid,
                // só a lista de problemas do PEP (ordem 0) é CID registrado pelo médico; o resto vem da OS
                CidDaOs = e.Ordem != 0 && !string.IsNullOrWhiteSpace(e.Cid),
            });
        }

        list.AddRange(PrescriptionGrouper.Build(raw.Prescriptions));

        return list
            .OrderBy(x => x.DataHora ?? DateTime.MinValue)
            .ThenBy(x => x.Ordem)
            .ToList();
    }
}
