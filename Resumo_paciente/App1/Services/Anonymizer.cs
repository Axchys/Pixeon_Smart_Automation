// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using App1.Models;

namespace App1.Services;

/// <summary>
/// Tira identificadores antes de mandar para a IA (LGPD art. 11: dado de saúde
/// é sensível). Troca nome, nome da mãe, CPF, CNS, RG e telefones por marcadores.
/// </summary>
public static class Anonymizer
{
    private static readonly Regex CpfPattern = new(@"(?<!\d)\d{3}\.?\d{3}\.?\d{3}-?\d{2}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex CnsPattern = new(@"(?<!\d)\d{3}\s?\d{4}\s?\d{4}\s?\d{4}(?!\d)", RegexOptions.Compiled);

    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "DE", "DA", "DO", "DAS", "DOS", "E", "JUNIOR", "JÚNIOR", "FILHO", "NETO", "SANTA", "SAO", "SÃO",
    };

    public static string Apply(string text, PatientDetails p)
    {
        if (string.IsNullOrEmpty(text)) return text;

        foreach (var name in new[] { p.Nome, p.NomeSocial })
            text = ReplaceName(text, name, "[PACIENTE]");
        text = ReplaceName(text, p.Mae, "[MÃE]");

        // primeiro nome sozinho (ex.: "PACIENTE JOSÉ REFERE...")
        var first = FirstName(p.UsaNomeSocial && !string.IsNullOrWhiteSpace(p.NomeSocial) ? p.NomeSocial : p.Nome);
        if (first != null) text = ReplaceName(text, first, "[PACIENTE]");
        var firstSocial = FirstName(p.NomeSocial);
        if (firstSocial != null) text = ReplaceName(text, firstSocial, "[PACIENTE]");

        foreach (var lit in new[] { p.Rg, p.Telefone, p.Telefone2, p.Celular, p.Email, p.Matricula })
            if (!string.IsNullOrWhiteSpace(lit) && lit.Trim().Length >= 5)
                text = text.Replace(lit.Trim(), "[DADO PESSOAL]", StringComparison.OrdinalIgnoreCase);

        text = CpfPattern.Replace(text, "[CPF]");
        text = CnsPattern.Replace(text, "[CNS]");
        return text;
    }

    private static string? FirstName(string? full)
    {
        var w = (full ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return w != null && w.Length >= 3 && !NotNames.Contains(w) ? w : null;
    }

    private static string ReplaceName(string text, string? name, string marker)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length < 3) return text;
        var words = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pattern = @"(?<![\p{L}\d])" + string.Join(@"\s+", words.Select(Flex)) + @"(?![\p{L}\d])";
        return Regex.Replace(text, pattern, marker, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>Casa a palavra com ou sem acento (JOSE = JOSÉ).</summary>
    private static string Flex(string word)
    {
        var sb = new StringBuilder();
        foreach (var ch in RemoveAccents(word))
        {
            sb.Append(char.ToUpperInvariant(ch) switch
            {
                'A' => "[AÁÀÂÃÄaáàâãä]",
                'E' => "[EÉÈÊËeéèêë]",
                'I' => "[IÍÌÎÏiíìîï]",
                'O' => "[OÓÒÔÕÖoóòôõö]",
                'U' => "[UÚÙÛÜuúùûü]",
                'C' => "[CÇcç]",
                'N' => "[NÑnñ]",
                _ => Regex.Escape(ch.ToString()),
            });
        }
        return sb.ToString();
    }

    private static string RemoveAccents(string s)
    {
        var norm = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (var ch in norm)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
