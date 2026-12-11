// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace App1.Services;

public static class TextUtil
{
    private static readonly Regex Spaces = new(@"[ \t\u00A0]+", RegexOptions.Compiled);
    private static readonly Regex BlankLines = new(@"\n{3,}", RegexOptions.Compiled);

    /// <summary>Junta espaços, tira caracteres de controle e linhas vazias repetidas.</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r\n", "\n").Replace('\r', '\n');
        s = new string(s.Select(ch => ch != '\n' && char.IsControl(ch) ? ' ' : ch).ToArray());
        s = Spaces.Replace(s, " ");
        s = string.Join("\n", s.Split('\n').Select(l => l.Trim()));
        s = BlankLines.Replace(s, "\n\n");
        return s.Trim();
    }

    public static string Truncate(string? s, int max, string suffix = " [...]")
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Length <= max) return s;
        return s[..Math.Max(0, max)].TrimEnd() + suffix;
    }

    public static string JoinLines(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a)) return b ?? "";
        if (string.IsNullOrWhiteSpace(b)) return a;
        return a.TrimEnd() + "\n" + b;
    }

    /// <summary>Quebras de linha no padrão do Windows (para colar no SMART).</summary>
    public static string ToCrLf(string? s) =>
        (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
}
