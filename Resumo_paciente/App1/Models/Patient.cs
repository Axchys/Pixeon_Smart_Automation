// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace App1.Models;

public sealed class PatientSummary
{
    public int PacReg { get; init; }
    public string Nome { get; init; } = "";
    public DateTime? Nascimento { get; init; }
    public string? Mae { get; init; }
    public string? Cpf { get; init; }
    public string Criterio { get; init; } = "";

    // o AutoSuggestBox usa isto como texto quando o item é escolhido
    public override string ToString() => Nome;

    public string Detalhe =>
        $"Reg. {PacReg}   |   Nasc. {Nascimento?.ToString("dd/MM/yyyy") ?? "?"}   |   Mãe: "
        + (string.IsNullOrWhiteSpace(Mae) ? "não informada" : Mae)
        + (string.IsNullOrWhiteSpace(Cpf) ? "" : "   |   CPF " + Fmt.Cpf(Cpf));
}

public sealed class PatientDetails
{
    // faixa de cima
    public int PacReg { get; set; }
    public string Nome { get; set; } = "";
    public string? Sexo { get; set; }
    public DateTime? Nascimento { get; set; }
    public DateTime? DataRegistro { get; set; }
    public string? Convenio { get; set; }
    public string? Telefone { get; set; }
    public bool Vip { get; set; }
    public bool ProdutorRural { get; set; }

    // corpo
    public string? Prontuario { get; set; }
    public string? StatusProntuario { get; set; }
    public DateTime? DataObito { get; set; }
    public string? Arquivo { get; set; }
    public string? Titular { get; set; }
    public string? Matricula { get; set; }
    public string? Dependente { get; set; }
    public string? Acomodacao { get; set; }
    public string? Mae { get; set; }
    public string? Plano { get; set; }
    public string? Lotacao { get; set; }
    public string? MatriculaEmpresa { get; set; }
    public string? Dnv { get; set; }
    public string? Validacao { get; set; }
    public DateTime? DataValidade { get; set; }
    public string? Profissao { get; set; }
    public string? TipoSanguineo { get; set; }
    public decimal? Altura { get; set; }
    public decimal? Peso { get; set; }
    public string? EstadoCivil { get; set; }
    public string? Ocupacao { get; set; }
    public string? VinculoPrevidencia { get; set; }
    public string? Cns { get; set; }
    public string? CnsProprio { get; set; }
    public string? Rg { get; set; }
    public string? RgOrgao { get; set; }
    public string? RgUf { get; set; }
    public DateTime? RgExpedicao { get; set; }
    public string? Cpf { get; set; }
    public string? CpfProprio { get; set; }
    public string? Nit { get; set; }
    public string? Medico { get; set; }
    public string? Email { get; set; }
    public string? CidTipo { get; set; }
    public string? CidCodigo { get; set; }
    public string? Celular { get; set; }
    public bool Whatsapp { get; set; }
    public string? Cep { get; set; }
    public string? Telefone2 { get; set; }
    public string? Ramal { get; set; }
    public string? Tratamento { get; set; }
    public string? TipoLogradouro { get; set; }
    public string? Endereco { get; set; }
    public string? Numero { get; set; }
    public string? Complemento { get; set; }
    public string? Bairro { get; set; }
    public string? Zona { get; set; }
    public string? Cidade { get; set; }
    public string? Uf { get; set; }
    public bool UsaNomeSocial { get; set; }
    public string? NomeSocial { get; set; }
    public string? Obs { get; set; }
    public string? ObsRecepcao { get; set; }
    public string? Naturalidade { get; set; }
    public bool NaturalidadeExisteNoCadastro { get; set; }

    /// <summary>Alerta do cadastro (pac_alerta), ex.: alergia grave. Vai para a IA.</summary>
    public string? Alerta { get; set; }
    public DateTime? AlertaData { get; set; }

    /// <summary>Data do registro clínico/atendimento mais recente (para quem não está internado).</summary>
    public DateTime? UltimoRegistro { get; set; }
}


/// <summary>Qual relatório o médico pediu.</summary>
public enum ReportMode
{
    /// <summary>Só o último atendimento (botão "Gerar relatório").</summary>
    LastAttendance,
    /// <summary>Todos os atendimentos (botão "Histórico completo").</summary>
    History,
}

/// <summary>
/// Um atendimento do paciente: um HSP (internação ou PS/tratamento) ou um dia de
/// atendimento ambulatorial (OS, registro ou receita sem HSP). Quando o paciente
/// passou pelo PS e foi internado em seguida, os dois HSPs viram um atendimento só.
/// </summary>
public sealed class Attendance
{
    /// <summary>true = dia de atendimento ambulatorial (sem HSP).</summary>
    public bool Ambulatorial { get; init; }
    /// <summary>Números de HSP do atendimento (1 ou 2, quando o PS foi encadeado com a internação).</summary>
    public List<int> Hsps { get; init; } = new();
    public DateTime Start { get; init; }
    public DateTime? End { get; init; }
    public bool IsOpen { get; init; }
    public bool IsAdmission { get; init; }
    /// <summary>Janela para os registros gravados SEM número de HSP.</summary>
    public DateTime WindowStart { get; init; }
    public DateTime WindowEnd { get; init; }
    public string Description { get; init; } = "";

    public string Key => Ambulatorial ? "D" + Start.ToString("yyyyMMdd") : "H" + string.Join("+", Hsps);
}

/// <summary>Último atendimento e o imediatamente anterior (penúltimo).</summary>
public sealed class AttendanceScope
{
    public Attendance? Last { get; init; }
    public Attendance? Previous { get; init; }
    public List<string> Warnings { get; } = new();
}

public sealed class Admission
{
    public string? Numero { get; set; }
    public DateTime? Entrada { get; set; }
    public string? Setor { get; set; }
    public string? Leito { get; set; }
    /// <summary>true = internação; false = atendimento/tratamento aberto (ex.: pronto-socorro).</summary>
    public bool EhInternacao { get; set; } = true;
}

/// <summary>Uma linha da linha do tempo clínica.</summary>
public sealed record TimelineEntry
{
    public DateTime? DataHora { get; init; }
    public int Ordem { get; init; }
    public string? Secao { get; init; }
    public string? Tipo { get; init; }
    public string? Descricao { get; init; }
    public string? TipoAtendimento { get; init; }
    public string? Setor { get; init; }
    public string? Cid { get; init; }
    /// <summary>CID que veio do cadastro da OS (administrativo), e não do problema registrado pelo médico.</summary>
    public bool CidDaOs { get; init; }
    public string? Status { get; init; }
    public string? Referencia { get; init; }
    public string Conteudo { get; init; } = "";
    public int? RclId { get; init; }
    public bool Bruto { get; init; }
}

public sealed class PrescriptionItem
{
    public DateTime? DataHora { get; init; }
    public string Tipo { get; init; } = "";
    public string? Hsp { get; init; }
    public string? Num { get; init; }
    public string Nome { get; init; } = "";
    /// <summary>Texto do item como o SMART mostra na tela (psc_txt).</summary>
    public string? Texto { get; init; }
    public bool Suspenso { get; init; }
    public List<KeyValuePair<string, string>> Detalhes { get; } = new();
}

/// <summary>O que vem do banco, antes de ser tratado em C#.</summary>
public sealed class RawClinicalData
{
    public List<TimelineEntry> Rows { get; } = new();
    public Dictionary<int, string> Rtf { get; } = new();
    public HashSet<int> OversizedRtf { get; } = new();
    /// <summary>Texto extraído de laudos guardados em PDF.</summary>
    public Dictionary<int, string> PdfText { get; } = new();
    /// <summary>Laudos em PDF sem texto (imagem escaneada) ou que não deu para ler.</summary>
    public HashSet<int> PdfUnreadable { get; } = new();
    public List<PrescriptionItem> Prescriptions { get; } = new();
    public List<string> Warnings { get; } = new();
}

public sealed class Payload
{
    public string Text { get; init; } = "";
    public string PeriodDescription { get; init; } = "";
    public ReportMode Mode { get; init; }
    public List<string> Warnings { get; } = new();
    /// <summary>Exames pedidos e ainda sem resultado (usado em "Exames sugeridos").</summary>
    public List<App1.Services.PendingExam> PendingExams { get; } = new();
    public int ApproxTokens => (int)Math.Ceiling(Text.Length / 3.5);
}

public static class Fmt
{
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Digits(string? s) =>
        s is null ? "" : new string(s.Where(char.IsDigit).ToArray());

    public static string Cpf(string? c)
    {
        var d = Digits(c);
        return d.Length == 11 ? $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}" : (c?.Trim() ?? "");
    }

    public static int? Age(DateTime? birth, DateTime today)
    {
        if (birth is not DateTime b) return null;
        int a = today.Year - b.Year;
        if (b.Date > today.Date.AddYears(-a)) a--;
        return a;
    }

    public static string AgeText(DateTime? birth, DateTime today)
    {
        if (birth is not DateTime b) return "idade não informada";
        int? a = Age(b, today);
        if (a >= 1) return a == 1 ? "1 ano" : $"{a} anos";
        int dias = (today.Date - b.Date).Days;
        if (dias < 31) return $"{dias} dia(s)";
        int meses = (today.Year - b.Year) * 12 + today.Month - b.Month - (today.Day < b.Day ? 1 : 0);
        return $"{meses} mes(es)";
    }

    public static string? Num(decimal? v, string format = "0.##") =>
        v is decimal d && d != 0 ? d.ToString(format, PtBr) : null;
}
