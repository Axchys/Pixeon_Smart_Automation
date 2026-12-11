// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using App1.Models;
using App1.Services.Ai;

namespace App1.Services;

/// <summary>Um exame da lista fechada (vem da consulta configurável).</summary>
public sealed record ExamOption(string Codigo, string Nome, string? Grupo);

/// <summary>Exame que já está pedido no sistema e ainda sem resultado.</summary>
public sealed record PendingExam(string Nome, DateTime? Data, string Situacao);

public enum ExamCategory
{
    /// <summary>Ligado a um problema do atendimento atual.</summary>
    Necessario,
    /// <summary>Rastreamento de rotina (idade, sexo, doença crônica).</summary>
    Checkup,
}

public sealed class ExamSuggestion
{
    public required ExamOption Exame { get; init; }
    public ExamCategory Categoria { get; init; }
    public List<string> Problemas { get; init; } = new();
    public string Motivo { get; init; } = "";
    /// <summary>"acompanhamento" ou "investigação" (só nos necessários).</summary>
    public string Tipo { get; init; } = "";
    /// <summary>true quando a IA usou o atendimento anterior para escolher.</summary>
    public bool DoAnterior { get; init; }
}

public sealed class ExamSuggestionResult
{
    public string Resumo { get; init; } = "";
    /// <summary>"RELACIONADO", "SEM RELAÇÃO" ou "SEM ATENDIMENTO ANTERIOR".</summary>
    public string RelacaoAnterior { get; init; } = "";
    public string RelacaoMotivo { get; init; } = "";
    public bool AnteriorRelacionado => RelacaoAnterior.StartsWith("RELACION", StringComparison.OrdinalIgnoreCase);
    public List<ExamSuggestion> Necessarios { get; } = new();
    public List<ExamSuggestion> Checkup { get; } = new();
    /// <summary>Sugestões da IA que o app jogou fora por não seguirem as regras.</summary>
    public List<string> Descartes { get; } = new();
    /// <summary>P1 -> texto do problema, lido do relatório.</summary>
    public Dictionary<string, string> Problemas { get; init; } = new();
}

/// <summary>
/// "Exames sugeridos": monta a mensagem para a IA (lista fechada + observações +
/// relatório do último atendimento + penúltimo atendimento em forma bruta + pendentes)
/// e confere a resposta. Duas listas: mais necessários e check-up. Tudo o que a IA
/// devolver fora das regras (código fora da lista, necessário sem problema ligado,
/// pendente) é descartado aqui.
/// </summary>
public static class ExamSuggester
{
    /// <summary>Pedidos mais antigos que isso sem resultado não contam como "pendente".</summary>
    public static readonly TimeSpan PendingWindow = TimeSpan.FromDays(7);
    /// <summary>Check-up é complemento: não deixa a IA encher a tela.</summary>
    public const int MaxCheckup = 10;

    private static readonly Regex BracketSuffix = new(@"\s*\[[^\]]*\]\s*$", RegexOptions.Compiled);
    // "P1." / "P2)" / "P3 -" no começo do problema. Não confunde com CID que começa com P
    // (ex.: "CID: P07.3"): exige não estar depois de "CID:" nem seguido de dígito após o ponto.
    private const string TagPattern = @"(?<![\p{L}\d])(?<!CID:\s?)(?<!\()P\s?(\d{1,2})\s*[\.\):\-–](?!\d)";
    private static readonly Regex ProblemLine = new(
        TagPattern + @"\s*(.*?)(?=" + TagPattern + @"|\n|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ProblemTag = new(@"P\s*(\d{1,2})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------
    // Pendentes (sai dos dados que já foram lidos para o relatório: nenhuma consulta nova)
    // ------------------------------------------------------------------
    public static List<PendingExam> ExtractPending(IEnumerable<TimelineEntry> entries, DateTime now)
    {
        var since = now - PendingWindow;
        var list = new List<PendingExam>();
        foreach (var e in entries)
        {
            if (e.DataHora is DateTime d && d < since) continue;
            string? situacao = null;

            if (e.Ordem == 6 && string.Equals(e.Status, "AGUARDANDO RESULTADO", StringComparison.OrdinalIgnoreCase))
                situacao = "SOLICITADO, AGUARDANDO RESULTADO";
            else if (e.Ordem == 5 && (e.Status ?? "").StartsWith("PENDENTE", StringComparison.OrdinalIgnoreCase))
                situacao = "SOLICITADO, AGUARDANDO LAUDO";
            else if (e.Ordem == 6 && string.Equals(e.Tipo, "PEDIDO DE EXAME", StringComparison.OrdinalIgnoreCase)
                     && string.IsNullOrWhiteSpace(e.Status) && string.IsNullOrWhiteSpace(e.Conteudo))
                situacao = "SOLICITADO NO PEP, AGUARDANDO";

            if (situacao == null || string.IsNullOrWhiteSpace(e.Descricao)) continue;
            list.Add(new PendingExam(BracketSuffix.Replace(e.Descricao.Trim(), ""), e.DataHora, situacao));
        }
        return list
            .GroupBy(x => x.Nome.ToUpperInvariant())
            .Select(g => g.OrderByDescending(x => x.Data ?? DateTime.MinValue).First())
            .OrderBy(x => x.Data ?? DateTime.MinValue)
            .ToList();
    }

    // ------------------------------------------------------------------
    // Mensagem para a IA
    // ------------------------------------------------------------------
    /// <param name="patientLine">"MASCULINO, 58 ANOS" (sexo e idade; base do check-up).</param>
    /// <param name="previousLabel">Descrição do penúltimo atendimento (null = não existe).</param>
    /// <param name="previousRaw">Linhas brutas do penúltimo atendimento (null/vazio = não existe ou sem registros).</param>
    public static string BuildUserMessage(IReadOnlyList<ExamOption> catalog, string? notes,
                                          IReadOnlyList<PendingExam> pending, string reportText,
                                          string patientLine, string? previousLabel, string? previousRaw)
    {
        var sb = new StringBuilder();
        sb.Append("LISTA DE EXAMES:\n");
        foreach (var x in catalog) sb.Append(x.Codigo).Append(" | ").Append(x.Nome).Append('\n');

        sb.Append("\nOBSERVAÇÕES SOBRE A LISTA:\n");
        sb.Append(string.IsNullOrWhiteSpace(notes) ? "NENHUMA." : notes.Trim()).Append('\n');

        sb.Append("\nPACIENTE: ").Append(patientLine).Append('\n');

        sb.Append("\nRELATÓRIO DO ATENDIMENTO ATUAL (ÚLTIMO ATENDIMENTO):\n");
        sb.Append(reportText.Trim()).Append('\n');

        sb.Append("\nATENDIMENTO ANTERIOR (PENÚLTIMO)");
        if (string.IsNullOrWhiteSpace(previousLabel))
            sb.Append(":\nNÃO HÁ ATENDIMENTO ANTERIOR NO SISTEMA.\n");
        else
        {
            sb.Append(": ").Append(previousLabel.Trim().ToUpperInvariant()).Append(". DADOS BRUTOS DO SISTEMA:\n");
            sb.Append(string.IsNullOrWhiteSpace(previousRaw) ? "NENHUM REGISTRO CLÍNICO NESSE ATENDIMENTO." : previousRaw.Trim()).Append('\n');
        }

        sb.Append("\nEXAMES JÁ PEDIDOS NO SISTEMA, AINDA SEM RESULTADO (ÚLTIMOS ")
          .Append((int)PendingWindow.TotalDays).Append(" DIAS):\n");
        if (pending.Count == 0) sb.Append("NENHUM.\n");
        foreach (var p in pending)
        {
            sb.Append("- ").Append(p.Nome).Append(": ").Append(p.Situacao);
            if (p.Data is DateTime d) sb.Append(" (").Append(d.ToString("dd/MM/yy HH:mm", CultureInfo.InvariantCulture)).Append(')');
            sb.Append('\n');
        }

        sb.Append("\nRESPONDA SOMENTE COM O JSON.");
        return sb.ToString();
    }

    // ------------------------------------------------------------------
    // Problemas do relatório (P1, P2...)
    // ------------------------------------------------------------------
    public static Dictionary<string, string> ReadProblems(string reportText)
    {
        var text = (reportText ?? "").Replace("\r\n", "\n");
        // só a seção #PROBLEMAS (até o próximo título "#...")
        int start = text.IndexOf("#PROBLEMAS", StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            int next = text.IndexOf("\n#", start + 1, StringComparison.Ordinal);
            text = next > 0 ? text[start..next] : text[start..];
            int colon = text.IndexOf(':');
            if (colon > 0 && colon < 20) text = text[(colon + 1)..];
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in ProblemLine.Matches(text))
        {
            var id = "P" + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!map.ContainsKey(id)) map[id] = m.Groups[2].Value.Trim();
        }
        return map;
    }

    // ------------------------------------------------------------------
    // Resposta da IA -> sugestões conferidas
    // ------------------------------------------------------------------
    public static ExamSuggestionResult Parse(string aiText, IReadOnlyList<ExamOption> catalog, string reportText,
                                             IReadOnlyList<PendingExam>? pending = null)
    {
        var json = ExtractJson(aiText);
        var problems = ReadProblems(reportText);
        var result = new ExamSuggestionResult
        {
            Resumo = Str(json["resumo"])?.Trim() ?? "",
            RelacaoAnterior = (Str(json["relacao_anterior"]) ?? Str(json["relação_anterior"]) ?? "").Trim().ToUpperInvariant(),
            RelacaoMotivo = (Str(json["relacao_motivo"]) ?? Str(json["relação_motivo"]) ?? "").Trim(),
            Problemas = problems,
        };

        var byCode = new Dictionary<string, ExamOption>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, ExamOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in catalog)
        {
            byCode.TryAdd(NormCode(x.Codigo), x);
            byName.TryAdd(NormName(x.Nome), x);
        }

        var pendingNames = new HashSet<string>((pending ?? Array.Empty<PendingExam>()).Select(x => NormName(x.Nome)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ExamOption? Resolve(JsonObject o)
        {
            var code = Str(o["codigo"]) ?? Str(o["código"]) ?? "";
            if (!byCode.TryGetValue(NormCode(code), out var exam) && !byName.TryGetValue(NormName(code), out exam))
            {
                result.Descartes.Add($"código \"{code}\" não está na lista de exames");
                return null;
            }
            if (!seen.Add(exam.Codigo)) return null; // repetido (inclusive nas duas listas: fica no necessário)
            if (pendingNames.Contains(NormName(exam.Nome)))
            {
                result.Descartes.Add($"{exam.Nome}: já está pedido e aguardando resultado");
                return null;
            }
            return exam;
        }

        // 1) mais necessários ("exames" = formato antigo, de prompt personalizado)
        var necessarios = json["necessarios"] as JsonArray ?? json["necessários"] as JsonArray ?? json["exames"] as JsonArray ?? new JsonArray();
        foreach (var n in necessarios)
        {
            if (n is not JsonObject o || Resolve(o) is not ExamOption exam) continue;

            var tags = new List<string>();
            foreach (var p in AsList(o["problemas"]))
            {
                var m = ProblemTag.Match(p);
                if (!m.Success) continue;
                var id = "P" + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (problems.Count > 0 && !problems.ContainsKey(id)) continue;
                if (!tags.Contains(id)) tags.Add(id);
            }
            if (tags.Count == 0)
            {
                result.Descartes.Add($"{exam.Nome}: sem ligação com um problema do relatório");
                seen.Remove(exam.Codigo); // ainda pode aparecer no check-up
                continue;
            }

            var tipo = Str(o["tipo"]) ?? "";
            result.Necessarios.Add(new ExamSuggestion
            {
                Exame = exam,
                Categoria = ExamCategory.Necessario,
                Problemas = tags,
                Motivo = (Str(o["motivo"]) ?? "").Trim(),
                Tipo = tipo.Contains("acomp", StringComparison.OrdinalIgnoreCase) ? "acompanhamento" : "investigação",
                DoAnterior = (Str(o["origem"]) ?? "").Contains("anterior", StringComparison.OrdinalIgnoreCase),
            });
        }

        // 2) check-up: sem ligação obrigatória com problema, mas com motivo
        var checkup = json["checkup"] as JsonArray ?? json["check_up"] as JsonArray ?? json["check-up"] as JsonArray ?? new JsonArray();
        foreach (var n in checkup)
        {
            if (n is not JsonObject o) continue;
            if (result.Checkup.Count >= MaxCheckup)
            {
                result.Descartes.Add("check-up: passou do máximo de " + MaxCheckup + " exames");
                break;
            }
            if (Resolve(o) is not ExamOption exam) continue;
            result.Checkup.Add(new ExamSuggestion
            {
                Exame = exam,
                Categoria = ExamCategory.Checkup,
                Motivo = (Str(o["motivo"]) ?? "").Trim(),
                Tipo = "check-up",
            });
        }
        return result;
    }

    /// <summary>Aceita a resposta com ```json, texto em volta etc.: pega do primeiro { ao último }.</summary>
    private static JsonNode ExtractJson(string text)
    {
        text ??= "";
        int a = text.IndexOf('{');
        int b = text.LastIndexOf('}');
        if (a < 0 || b <= a) throw new AiException("A IA não devolveu a lista no formato esperado (JSON). Tente de novo.");
        try
        {
            return JsonNode.Parse(text[a..(b + 1)], documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            }) ?? throw new AiException("A IA devolveu uma lista vazia.");
        }
        catch (JsonException)
        {
            throw new AiException("A IA devolveu um JSON inválido. Tente de novo. Resposta: " + TextUtil.Truncate(text, 300));
        }
    }

    private static string? Str(JsonNode? n) => n switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString().Trim('"'),
        _ => null,
    };

    private static IEnumerable<string> AsList(JsonNode? n) => n switch
    {
        JsonArray arr => arr.Select(Str).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!),
        JsonValue => Str(n) is string s ? s.Split(',', ';', ' ') : Array.Empty<string>(),
        _ => Array.Empty<string>(),
    };

    /// <summary>"0012" = "12" = 12; texto: sem espaços, sem diferença de maiúsculas.</summary>
    private static string NormCode(string? c)
    {
        var s = (c ?? "").Trim();
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n.ToString(CultureInfo.InvariantCulture);
        if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d == Math.Truncate(d))
            return ((long)d).ToString(CultureInfo.InvariantCulture);
        return s.ToUpperInvariant();
    }

    private static string NormName(string? s)
    {
        var norm = Regex.Replace((s ?? "").Trim(), @"\s+", " ").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (var ch in norm)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToUpperInvariant(ch));
        return sb.ToString();
    }

    /// <summary>Texto que vai para a área de transferência (para colar no SMART).</summary>
    public static string ClipboardText(IEnumerable<ExamOption> selected)
    {
        var sb = new StringBuilder("EXAMES SOLICITADOS:");
        foreach (var x in selected) sb.Append("\n- ").Append(x.Nome.Trim().ToUpperInvariant());
        return sb.ToString();
    }
}
