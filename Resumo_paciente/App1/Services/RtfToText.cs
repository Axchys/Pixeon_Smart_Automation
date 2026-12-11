// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Text;

namespace App1.Services;

/// <summary>
/// Converte laudo RTF em texto puro. Substitui o cursor caractere-a-caractere
/// que rodava no SQL Server: aqui roda no PC do médico, em milissegundos.
/// </summary>
public static class RtfToText
{
    private static readonly HashSet<string> SkipDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "listtable", "listoverridetable", "rsidtbl", "info",
        "pict", "object", "objdata", "shppict", "nonshppict", "blipuid", "listpicture",
        "header", "headerl", "headerr", "headerf", "footer", "footerl", "footerr", "footerf",
        "xmlnstbl", "generator", "themedata", "colorschememapping", "latentstyles", "datastore",
        "pgdsctbl", "filetbl", "revtbl", "fldinst", "bkmkstart", "bkmkend", "mmathPr",
        "wgrffmtfilter", "defchp", "defpap", "pnseclvl", "userprops", "docvar", "template",
        "atnid", "atnauthor", "annotation", "private", "xe", "tc", "txe",
    };

    private static char[]? _cp1252;

    private static char[] Cp1252Table()
    {
        if (_cp1252 != null) return _cp1252;
        Encoding enc;
        try { enc = Encoding.GetEncoding(1252); }
        catch { enc = Encoding.Latin1; }
        var bytes = new byte[256];
        for (int b = 0; b < 256; b++) bytes[b] = (byte)b;
        var chars = enc.GetChars(bytes);
        return _cp1252 = chars.Length == 256 ? chars : Encoding.Latin1.GetChars(bytes);
    }

    public static string Convert(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "";
        int start = rtf.IndexOf("{\\rtf", StringComparison.Ordinal);
        if (start < 0) return TextUtil.Normalize(rtf); // não é RTF: devolve como texto

        var map = Cp1252Table();
        var sb = new StringBuilder(Math.Min(rtf.Length, 200_000) / 4);
        var stack = new Stack<(bool Skip, int Uc)>();
        bool skip = false;
        int uc = 1;        // quantos caracteres substitutos seguem um \uN
        int pending = 0;   // substitutos ainda a pular
        int i = start, n = rtf.Length;

        void Emit(char ch)
        {
            if (skip) return;
            if (pending > 0) { pending--; return; }
            sb.Append(ch);
        }

        void EmitText(string s)
        {
            if (skip) return;
            pending = 0;
            sb.Append(s);
        }

        while (i < n)
        {
            char c = rtf[i];

            if (c == '{')
            {
                stack.Push((skip, uc));
                i++;
                if (!skip && i < n && rtf[i] == '\\')
                {
                    if (i + 1 < n && rtf[i + 1] == '*') skip = true;
                    else
                    {
                        var w = ReadWord(rtf, i + 1);
                        if (w.Length > 0 && SkipDestinations.Contains(w)) skip = true;
                    }
                }
                continue;
            }

            if (c == '}')
            {
                if (stack.Count > 0) (skip, uc) = stack.Pop();
                i++;
                continue;
            }

            if (c == '\\')
            {
                if (i + 1 >= n) break;
                char c2 = rtf[i + 1];

                if (c2 == '\'')
                {
                    if (i + 3 < n && IsHex(rtf[i + 2]) && IsHex(rtf[i + 3]))
                    {
                        int b = (HexVal(rtf[i + 2]) << 4) | HexVal(rtf[i + 3]);
                        Emit(map[b]);
                        i += 4;
                    }
                    else i += 2;
                    continue;
                }

                if (c2 == '\\' || c2 == '{' || c2 == '}')
                {
                    Emit(c2);
                    i += 2;
                    continue;
                }

                if (IsAsciiLetter(c2))
                {
                    int j = i + 1;
                    while (j < n && IsAsciiLetter(rtf[j]) && j - i < 40) j++;
                    string word = rtf.Substring(i + 1, j - i - 1);

                    int? param = null;
                    if (j < n && (rtf[j] == '-' || char.IsAsciiDigit(rtf[j])))
                    {
                        int s = j;
                        j++;
                        while (j < n && char.IsAsciiDigit(rtf[j]) && j - s < 11) j++;
                        if (int.TryParse(rtf.AsSpan(s, j - s), out var p)) param = p;
                    }
                    if (j < n && rtf[j] == ' ') j++;
                    i = j;

                    if (word == "bin" && param > 0) { i = Math.Min(n, i + param.Value); continue; }
                    if (word == "uc") { uc = Math.Max(0, param ?? 1); continue; }
                    if (skip) continue;

                    switch (word)
                    {
                        case "par": case "line": case "row": case "sect": case "page":
                            EmitText("\n"); break;
                        case "tab":
                            EmitText(" "); break;
                        case "cell":
                            EmitText(" | "); break;
                        case "u":
                            if (param is int u)
                            {
                                if (u < 0) u += 65536;
                                pending = 0;
                                sb.Append((char)u);
                                pending = uc;
                            }
                            break;
                        case "emdash": EmitText("—"); break;
                        case "endash": EmitText("–"); break;
                        case "lquote": case "rquote": EmitText("'"); break;
                        case "ldblquote": case "rdblquote": EmitText("\""); break;
                        case "bullet": EmitText("•"); break;
                        case "emspace": case "enspace": case "qmspace": EmitText(" "); break;
                    }
                    continue;
                }

                // símbolos de controle: \~ \- \_ \: etc.
                if (c2 == '~') Emit(' ');
                else if (c2 == '_') Emit('-');
                i += 2;
                continue;
            }

            if (c == '\r' || c == '\n') { i++; continue; }

            Emit(c);
            i++;
        }

        return TextUtil.Normalize(sb.ToString());
    }

    private static string ReadWord(string s, int pos)
    {
        int j = pos;
        while (j < s.Length && IsAsciiLetter(s[j]) && j - pos < 40) j++;
        return s.Substring(pos, j - pos);
    }

    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);
    private static int HexVal(char c) => c <= '9' ? c - '0' : (char.ToLowerInvariant(c) - 'a' + 10);
}
