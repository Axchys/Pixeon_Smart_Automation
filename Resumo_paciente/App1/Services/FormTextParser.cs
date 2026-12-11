// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace App1.Services;

/// <summary>
/// Traduz o texto das fichas do SMART ("@#7529@9O texto @#7529@1% 36,5 ...")
/// em "RÓTULO: valor". Era um REPLACE gigante no SQL; aqui fica no PC e
/// os rótulos vêm do arquivo campos_formulario.json (editável).
/// </summary>
public static class FormTextParser
{
    private static readonly Regex Token = new(@"@#(\d+)@(\d+)(\D)", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> VitalFields = new()
    {
        ["7529@1"] = "temp",
        ["7529@2"] = "pa1",
        ["7529@3"] = "pa2",
        ["7529@6"] = "fc",
        ["7529@7"] = "spo2",
    };

    public static string Parse(string? raw, IReadOnlyDictionary<string, string> labels, ISet<string>? unknownFields = null)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        if (!raw.Contains("@#")) return raw;

        var matches = Token.Matches(raw);
        if (matches.Count == 0) return raw.Replace("@#", " #");

        var head = raw[..matches[0].Index].Trim();
        var vitals = new Dictionary<string, string>();
        var lines = new List<string>();

        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            int start = m.Index + m.Length;
            int end = i + 1 < matches.Count ? matches[i + 1].Index : raw.Length;
            string value = raw[start..end].Replace("@#", " #").Trim();
            if (value.Length == 0) continue; // campo vazio não gasta token

            string key = m.Groups[1].Value + "@" + m.Groups[2].Value;
            if (VitalFields.TryGetValue(key, out var vital)) { vitals[vital] = value; continue; }

            if (!labels.TryGetValue(key, out var label))
            {
                label = $"CAMPO {m.Groups[1].Value}/{m.Groups[2].Value}";
                unknownFields?.Add(key);
            }
            // "%" = campo numérico; o SMART grava multiplicado por 1000 (64000 = 64)
            if (m.Groups[3].Value == "%" && Vitals.ParseNumber(value) is decimal num)
                value = num.ToString("0.###", CultureInfo.GetCultureInfo("pt-BR"));
            lines.Add(label + ": " + value);
        }

        var sb = new StringBuilder();
        if (head.Length > 0) sb.AppendLine(head);
        var vitalLine = Vitals.Format(vitals);
        if (vitalLine != null) sb.AppendLine(vitalLine);
        foreach (var l in lines) sb.AppendLine(l);
        return sb.ToString().Trim();
    }
}

/// <summary>Sinais vitais da ficha 7529 (aceita vírgula/ponto e o formato x1000).</summary>
public static class Vitals
{
    public static decimal? ParseNumber(string? raw)
    {
        raw = (raw ?? "").Replace("\r", "").Replace("\n", "").Replace("\t", "").Trim();
        if (raw.Length == 0 || raw.Length > 12) return null;
        if (!raw.Any(char.IsDigit) || raw.Any(ch => !char.IsDigit(ch) && ch != ',' && ch != '.')) return null;
        if (raw.Count(ch => ch == ',' || ch == '.') > 1) return null;
        if (!decimal.TryParse(raw.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v))
            return null;
        return v >= 1000 ? v / 1000 : v;
    }

    private static decimal? InRange(decimal? v, decimal min, decimal max) =>
        v is decimal d && d >= min && d <= max ? d : null;

    public static decimal? Temp(decimal? v)
    {
        if (v is not decimal d) return null;
        if (d >= 25 && d <= 45) return d;
        if (d >= 250 && d <= 450) return d / 10; // 365 digitado sem vírgula
        return null;
    }

    public static string? Format(IReadOnlyDictionary<string, string> raw)
    {
        if (raw.Count == 0) return null;
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var parts = new List<string>();
        var invalid = new List<string>();

        string? Get(string k) => raw.TryGetValue(k, out var v) ? v : null;

        void Add(string key, string label, decimal? value, string fmt, string suffix = "")
        {
            var r = Get(key);
            if (r == null) return;
            if (value is decimal d) parts.Add($"{label} {d.ToString(fmt, pt)}{suffix}");
            else invalid.Add($"{label} DIGITADO \"{r}\"");
        }

        Add("temp", "TEMP", Temp(ParseNumber(Get("temp"))), "0.0");

        var pa1 = InRange(ParseNumber(Get("pa1")), 30, 300);
        var pa2 = InRange(ParseNumber(Get("pa2")), 10, 200);
        if (pa1 is decimal s && pa2 is decimal d2) parts.Add($"PA {decimal.Round(s, 0)}x{decimal.Round(d2, 0)}");
        else
        {
            Add("pa1", "PA SIST", pa1, "0");
            Add("pa2", "PA DIAST", pa2, "0");
        }

        Add("fc", "FC", InRange(ParseNumber(Get("fc")), 10, 300), "0");
        Add("spo2", "SPO2", InRange(ParseNumber(Get("spo2")), 30, 100), "0", "%");

        if (parts.Count == 0 && invalid.Count == 0) return null;
        var line = "SINAIS VITAIS: " + string.Join(" | ", parts);
        if (invalid.Count > 0)
            line += (parts.Count > 0 ? " | " : "") + "VALORES FORA DA FAIXA (CONFERIR): " + string.Join("; ", invalid);
        return line;
    }
}
