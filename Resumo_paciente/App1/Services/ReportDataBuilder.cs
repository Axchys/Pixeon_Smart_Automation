// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using App1.Models;

namespace App1.Services;

/// <summary>
/// Monta o texto que vai para a IA: cabeçalho mínimo + linha do tempo.
/// Respeita um limite total de caracteres (custo e contexto da IA): se passar,
/// resume primeiro os itens MAIS ANTIGOS e mantém os recentes inteiros.
/// </summary>
public static class ReportDataBuilder
{
    private static readonly HashSet<int> NeverDrop = new() { 0, 2, 3 }; // diagnósticos, internações, cirurgias

    public static Payload Build(PatientDetails p, Admission? adm, IList<TimelineEntry> entries,
                                AppSettings s, ReportMode mode, string periodo, DateTime now)
    {
        string header = Header(p, adm, s, mode, periodo, now);
        int budget = Math.Max(20_000, s.MaxCharsToAi);
        var (body, removed, shrunk) = Fit(entries, budget - header.Length);

        var warnings = new List<string>();
        if (shrunk)
            warnings.Add($"Os dados passaram do limite de {budget.ToString("N0", Fmt.PtBr)} caracteres; os itens mais antigos foram resumidos"
                         + (removed > 0 ? $" e {removed} item(ns) antigo(s) ficaram de fora" : "")
                         + ". Para mandar mais, aumente o limite nas configurações.");

        var text = (header + body).TrimEnd();
        if (s.Anonymize) text = Anonymizer.Apply(text, p);

        var payload = new Payload { Text = text, PeriodDescription = periodo, Mode = mode };
        payload.Warnings.AddRange(warnings);
        return payload;
    }

    /// <summary>
    /// Penúltimo atendimento para os exames sugeridos: as linhas do banco quase como vieram
    /// (só com as fichas traduzidas e os textos juntados), sem cabeçalho de paciente.
    /// </summary>
    public static string BuildRaw(PatientDetails p, IList<TimelineEntry> entries, AppSettings s, int budget)
    {
        var (body, removed, shrunk) = Fit(entries, budget);
        if (shrunk) body += $"[DADOS DO ATENDIMENTO ANTERIOR RESUMIDOS PELO LIMITE DE {budget:N0} CARACTERES"
                            + (removed > 0 ? $"; {removed} ITEM(NS) MAIS ANTIGO(S) DE FORA" : "") + "]\n";
        var text = body.TrimEnd();
        return s.Anonymize ? Anonymizer.Apply(text, p) : text;
    }

    /// <summary>
    /// Cabe as linhas no orçamento: resume (e, se preciso, tira) primeiro as mais antigas.
    /// As últimas 48h (relativas ao registro mais novo) só são mexidas no fim.
    /// </summary>
    private static (string Body, int Removed, bool Shrunk) Fit(IList<TimelineEntry> entries, int budget)
    {
        var list = entries.ToList();
        var sizes = list.Select(e => RenderEntry(e).Length + 1).ToArray();
        long total = sizes.Sum(x => (long)x);
        var removed = new HashSet<int>();
        bool shrunk = total > budget;

        if (shrunk)
        {
            var newest = list.Where(e => e.DataHora != null).Select(e => e.DataHora!.Value).DefaultIfEmpty(DateTime.Now).Max();
            bool IsRecent(int i) => list[i].DataHora is DateTime d && d >= newest.AddHours(-48);
            var byAge = Enumerable.Range(0, list.Count).OrderBy(i => list[i].DataHora ?? DateTime.MinValue).ToList();
            var old = byAge.Where(i => !IsRecent(i)).ToList();
            var recent = byAge.Where(IsRecent).ToList();

            void Shrink(IEnumerable<int> idx, int limit)
            {
                foreach (int i in idx)
                {
                    if (total <= budget) return;
                    if (removed.Contains(i) || list[i].Conteudo.Length <= limit) continue;
                    list[i] = list[i] with { Conteudo = TextUtil.Truncate(list[i].Conteudo, limit, " [...RESUMIDO PELO LIMITE]") };
                    int ns = RenderEntry(list[i]).Length + 1;
                    total += ns - sizes[i];
                    sizes[i] = ns;
                }
            }

            void Drop(IEnumerable<int> idx)
            {
                foreach (int i in idx)
                {
                    if (total <= budget) return;
                    if (removed.Contains(i) || NeverDrop.Contains(list[i].Ordem)) continue;
                    removed.Add(i);
                    total -= sizes[i];
                }
            }

            foreach (int limit in new[] { 1500, 600, 200 }) Shrink(old, limit);
            Drop(old);
            foreach (int limit in new[] { 3000, 1500, 600 }) Shrink(recent, limit);
            Drop(recent);
        }

        var sb = new StringBuilder();
        for (int i = 0; i < list.Count; i++)
            if (!removed.Contains(i)) sb.Append(RenderEntry(list[i])).Append('\n');
        return (sb.ToString(), removed.Count, shrunk);
    }

    private static string Header(PatientDetails p, Admission? adm, AppSettings s, ReportMode mode, string periodo, DateTime now)
    {
        var sb = new StringBuilder();
        sb.Append("DATA DE HOJE: ").Append(now.ToString("dd/MM/yyyy HH:mm")).Append('\n');

        var dados = new List<string>();
        if (!s.Anonymize) dados.Add("NOME: " + (p.UsaNomeSocial && !string.IsNullOrWhiteSpace(p.NomeSocial) ? p.NomeSocial : p.Nome));
        dados.Add("SEXO: " + SexText(p));
        dados.Add("IDADE: " + Fmt.AgeText(p.Nascimento, now).ToUpperInvariant());
        if (Fmt.Num(p.Peso) is string peso) dados.Add($"PESO (CADASTRO): {peso} KG");
        if (Fmt.Num(p.Altura) is string alt) dados.Add($"ALTURA (CADASTRO): {alt} M");
        if (!string.IsNullOrWhiteSpace(p.TipoSanguineo)) dados.Add("TIPO SANGUÍNEO: " + p.TipoSanguineo);
        sb.Append("PACIENTE: ").Append(string.Join(", ", dados)).Append('\n');

        if (!string.IsNullOrWhiteSpace(p.Alerta))
            sb.Append("ALERTA DO CADASTRO DO PACIENTE")
              .Append(p.AlertaData is DateTime ad ? " (" + ad.ToString("dd/MM/yyyy") + ")" : "")
              .Append(": ").Append(p.Alerta.Trim().ToUpperInvariant()).Append('\n');

        if (adm?.Entrada is DateTime ent)
        {
            sb.Append(adm.EhInternacao
                ? "INTERNAÇÃO ATUAL: ADMISSÃO EM "
                : "ATENDIMENTO ABERTO (PRONTO-SOCORRO/TRATAMENTO, AINDA NÃO É INTERNAÇÃO) DESDE ")
              .Append(ent.ToString("dd/MM/yyyy HH:mm"));
            if (!string.IsNullOrWhiteSpace(adm.Setor)) sb.Append(", SETOR ").Append(adm.Setor);
            if (!string.IsNullOrWhiteSpace(adm.Leito)) sb.Append(", LEITO ").Append(adm.Leito);
            sb.Append(" (DIA ").Append(Math.Max(1, (now.Date - ent.Date).Days + 1)).Append(")\n");
        }
        else
        {
            sb.Append("INTERNAÇÃO ATUAL: NÃO HÁ INTERNAÇÃO NEM ATENDIMENTO ABERTO NO SISTEMA.");
            if (p.UltimoRegistro is DateTime ult)
                sb.Append(" ÚLTIMO REGISTRO EM ").Append(ult.ToString("dd/MM/yyyy"))
                  .Append(" (HÁ ").Append((now.Date - ult.Date).Days).Append(" DIAS)");
            sb.Append('\n');
        }

        if (mode == ReportMode.History)
        {
            sb.Append("RECORTE: HISTÓRICO COMPLETO DO PACIENTE (").Append(periodo.ToUpperInvariant())
              .Append("). OS REGISTROS MAIS RECENTES VÊM EM DETALHE; OS MAIS ANTIGOS PODEM VIR RESUMIDOS.\n");
            sb.Append("\"INTERNAÇÃO N\" / \"REGISTRO N\" NAS LINHAS É O NÚMERO DO ATENDIMENTO (HSP): USE PARA AGRUPAR POR ATENDIMENTO.\n");
        }
        else
        {
            sb.Append("RECORTE DETALHADO: ÚLTIMO ATENDIMENTO, ").Append(periodo.ToUpperInvariant())
              .Append(". FORA DESSE RECORTE SÓ VÊM CONTEXTOS CLÍNICOS RESUMIDOS (DIAGNÓSTICOS, CIDS ANTERIORES, INTERNAÇÕES, CIRURGIAS E RECEITAS DO ÚLTIMO ANO).\n");
        }
        sb.Append("A \"SEÇÃO\" DE CADA ITEM É UMA SUGESTÃO DE ONDE ELE SE ENCAIXA NO TEXTO.\n");
        sb.Append("\"CID DA OS\" É O CÓDIGO DO CADASTRO DO ATENDIMENTO (ADMINISTRATIVO); SÓ \"CID\" É PROBLEMA REGISTRADO PELO MÉDICO NO PEP.\n\n");
        sb.Append("LINHA DO TEMPO (ORDEM CRONOLÓGICA):\n");
        return sb.ToString();
    }

    public static string SexText(PatientDetails p) =>
        p.Sexo?.Trim().ToUpperInvariant() switch { "M" => "MASCULINO", "F" => "FEMININO", var x => x ?? "NÃO INFORMADO" };

    public static string RenderEntry(TimelineEntry e)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(e.DataHora?.ToString("dd/MM/yyyy HH:mm") ?? "SEM DATA").Append("] ");
        var parts = new[]
        {
            e.Secao, e.Tipo, e.Descricao, e.TipoAtendimento, e.Setor,
            string.IsNullOrWhiteSpace(e.Cid) ? null : (e.CidDaOs ? "CID DA OS " : "CID ") + e.Cid.Trim(),
            e.Status, e.Referencia,
        }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim());
        sb.Append(string.Join(" | ", parts));

        if (!string.IsNullOrWhiteSpace(e.Conteudo))
            foreach (var line in e.Conteudo.Split('\n'))
                if (line.Length > 0) sb.Append("\n    ").Append(line);
        return sb.ToString();
    }

    public static string UserMessage(string payloadText, ReportMode mode) => mode == ReportMode.History
        ? "SEGUEM OS DADOS DE TODO O HISTÓRICO DO PACIENTE NO SISTEMA. REDIJA O HISTÓRICO CLÍNICO SEGUINDO TODAS AS REGRAS.\n\n" + payloadText
        : "SEGUEM OS DADOS DO PRONTUÁRIO. REDIJA A EVOLUÇÃO SEGUINDO TODAS AS REGRAS.\n\n" + payloadText;
}
