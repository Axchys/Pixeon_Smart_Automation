// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using App1.Models;

namespace App1.Services;

/// <summary>
/// Monta as prescrições/receitas com dose, via e frequência (quando existirem
/// colunas com esses nomes na psc) e junta prescrições diárias repetidas numa
/// linha só ("mantida igual de X a Y"), o que economiza muito texto.
/// </summary>
public static class PrescriptionGrouper
{
    private static readonly System.Text.RegularExpressions.Regex Spaces = new(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Uma linha por item. Usa o texto que o SMART mostra na prescrição (psc_txt), que já traz
    /// medicamento, dose, via e frequência; sem ele, monta com nome + dose/unidade/via/uso.
    /// </summary>
    public static string DescribeItem(PrescriptionItem item)
    {
        string text;
        var obs = item.Detalhes.FirstOrDefault(kv => kv.Key == "OBS").Value?.Trim();
        if (!string.IsNullOrWhiteSpace(item.Texto))
        {
            text = Spaces.Replace(item.Texto, " ").Trim();
            if (!string.IsNullOrEmpty(obs) && !text.Contains(obs, StringComparison.OrdinalIgnoreCase)) text += " (OBS " + obs + ")";
        }
        else
        {
            var parts = new List<string>();
            foreach (var (label, rawVal) in item.Detalhes)
            {
                var val = rawVal.Trim();
                if (val.Length == 0 || val == "0" || val == "N" || val.Length > 80) continue;
                parts.Add($"{label} {val}");
            }
            text = item.Nome.Trim();
            if (parts.Count > 0) text += " (" + string.Join(", ", parts.Distinct()) + ")";
        }
        if (item.Suspenso) text += " [SUSPENSO]";
        return TextUtil.Truncate(text, 300);
    }

    private sealed class Run
    {
        public bool Receita;
        public string? Hsp;
        public DateTime? First, Last;
        public int Count = 1;
        public List<string> Items = new();
        public string Signature = "";

        public TimelineEntry ToEntry() => new()
        {
            DataHora = First,
            Ordem = 7,
            Secao = Receita ? "MCU / RECEITAS (USO DOMICILIAR)" : "PRESCRICOES HOSPITALARES",
            Tipo = Receita ? "RECEITA" : "PRESCRIÇÃO",
            Descricao = Count > 1
                ? $"MANTIDA IGUAL EM {Count} PRESCRIÇÕES, ATÉ {Last:dd/MM/yyyy HH:mm}"
                : $"{Items.Count} ITEM(NS)",
            Referencia = !string.IsNullOrEmpty(Hsp) && Hsp != "0" ? "INTERNAÇÃO " + Hsp : null,
            Conteudo = string.Join("\n", Items.Select(x => "- " + x)),
        };
    }

    public static List<TimelineEntry> Build(IEnumerable<PrescriptionItem> items)
    {
        var groups = items
            .GroupBy(i => (i.Tipo, i.Hsp, i.Num, i.DataHora))
            .Select(g => new
            {
                g.Key,
                Items = g.Select(DescribeItem).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList(),
            })
            .OrderBy(g => g.Key.DataHora ?? DateTime.MinValue)
            .ToList();

        var result = new List<TimelineEntry>();
        foreach (var byKind in groups.GroupBy(g => string.Equals(g.Key.Tipo?.Trim(), "A", StringComparison.OrdinalIgnoreCase)))
        {
            Run? cur = null;
            foreach (var g in byKind)
            {
                var sig = string.Join("\n", g.Items);
                if (cur != null && cur.Signature == sig && cur.Hsp == g.Key.Hsp)
                {
                    cur.Count++;
                    cur.Last = g.Key.DataHora;
                    continue;
                }
                if (cur != null) result.Add(cur.ToEntry());
                cur = new Run
                {
                    Receita = byKind.Key,
                    Hsp = g.Key.Hsp,
                    First = g.Key.DataHora,
                    Last = g.Key.DataHora,
                    Items = g.Items,
                    Signature = sig,
                };
            }
            if (cur != null) result.Add(cur.ToEntry());
        }
        return result;
    }
}
