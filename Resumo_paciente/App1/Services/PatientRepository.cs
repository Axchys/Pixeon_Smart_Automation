// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using App1.Models;
using Microsoft.Data.SqlClient;

namespace App1.Services;

/// <summary>
/// Acesso SOMENTE LEITURA ao banco do SMART. Todos os comandos são parametrizados.
/// </summary>
public sealed class PatientRepository
{
    private readonly AppSettings _s;
    private static string[]? _naturalidadeCols;

    public PatientRepository(AppSettings settings) => _s = settings;

    public static void ResetCache()
    {
        _naturalidadeCols = null;
        _pdfCols = null;
    }

    public static string BuildConnectionString(AppSettings s)
    {
        var b = new SqlConnectionStringBuilder
        {
            DataSource = s.Server.Trim(),
            InitialCatalog = s.Database.Trim(),
            IntegratedSecurity = s.WindowsAuth,
            ApplicationName = "EvolucaoIA (somente leitura)",   // o DBA identifica o app no monitor
            ApplicationIntent = ApplicationIntent.ReadOnly,       // usa réplica de leitura se houver
            ConnectTimeout = 15,
            Encrypt = s.RequireEncryption ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = s.TrustServerCertificate,
        };
        if (!s.WindowsAuth)
        {
            b.UserID = s.User.Trim();
            b.Password = s.Password;
        }
        return b.ConnectionString;
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var cn = new SqlConnection(BuildConnectionString(_s));
        try
        {
            await cn.OpenAsync(ct);
            return cn;
        }
        catch
        {
            await cn.DisposeAsync();
            throw;
        }
    }

    private SqlCommand Cmd(SqlConnection cn, string sql) =>
        new(sql, cn) { CommandTimeout = Math.Max(15, _s.CommandTimeoutSeconds) };

    public async Task TestAsync(CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var c = Cmd(cn, "SELECT TOP 1 pac_reg FROM pac WHERE pac_reg = -1");
        await c.ExecuteScalarAsync(ct);
    }

    // ===================================================================
    // Busca: registro, prontuário, CPF, CNS ou nome
    // ===================================================================
    private const string SummaryCols = "pac_reg, pac_nome, pac_nasc, pac_nome_mae, pac_numcpf";

    public async Task<List<PatientSummary>> SearchAsync(string term, CancellationToken ct)
    {
        term = (term ?? "").Trim();
        if (term.Length == 0) return new List<PatientSummary>();

        await using var cn = await OpenAsync(ct);
        bool numeric = term.All(ch => char.IsDigit(ch) || ch is '.' or '-' or '/' or ' ');
        string digits = Fmt.Digits(term);

        if (numeric && digits.Length > 0)
        {
            // CPF fica gravado só com dígitos (máscara de 11 no cadastro)
            if (digits.Length == 11)
                return await QueryAsync(cn, $"SELECT TOP 50 {SummaryCols} FROM pac WHERE pac_numcpf = @v", "CPF",
                    p => p.Add("@v", SqlDbType.VarChar, 12).Value = digits, ct);

            if (digits.Length == 15)
                return await QueryAsync(cn, $"SELECT TOP 50 {SummaryCols} FROM pac WHERE pac_cartao_sus = @v", "CNS",
                    p => p.Add("@v", SqlDbType.VarChar, 20).Value = digits, ct);

            if (digits.Length <= 9 && int.TryParse(digits, out var n))
            {
                var r = await QueryAsync(cn, $"SELECT {SummaryCols} FROM pac WHERE pac_reg = @n", "REGISTRO",
                    p => p.Add("@n", SqlDbType.Int).Value = n, ct);
                if (r.Count > 0) return r;
                return await QueryAsync(cn, $"SELECT TOP 50 {SummaryCols} FROM pac WHERE pac_pront = @n", "PRONTUÁRIO",
                    p => p.Add("@n", SqlDbType.Int).Value = n, ct);
            }
            return new List<PatientSummary>();
        }

        string nome = Regex.Replace(term.ToUpperInvariant(), @"\s+", " ");
        if (nome.Count(char.IsLetter) < 3)
            throw new InvalidOperationException("Digite pelo menos 3 letras do nome.");
        string like = EscapeLike(nome);

        // 1ª: nome exato / nome social exato (usa índice; parâmetro varchar evita conversão implícita)
        var list = await QueryAsync(cn,
            $"SELECT TOP 50 {SummaryCols} FROM pac WHERE pac_nome = @v " +
            $"UNION SELECT TOP 50 {SummaryCols} FROM pac WHERE pac_nome_social = @v",
            "NOME EXATO", p => p.Add("@v", SqlDbType.VarChar, 100).Value = nome, ct);
        if (list.Count > 0) return list;

        // 2ª: começa com (ainda usa índice)
        list = await QueryAsync(cn,
            $"SELECT TOP 50 {SummaryCols} FROM pac WHERE pac_nome LIKE @v ORDER BY pac_nome, pac_nasc",
            "NOME INICIA COM", p => p.Add("@v", SqlDbType.VarChar, 120).Value = like + "%", ct);
        if (list.Count > 0) return list;

        // 3ª (último recurso, varre a tabela): ignora acentos, palavras na ordem, limitado a 30
        var contem = "%" + string.Join("%", like.Split(' ', StringSplitOptions.RemoveEmptyEntries)) + "%";
        return await QueryAsync(cn,
            $"SELECT TOP 30 {SummaryCols} FROM pac " +
            "WHERE pac_nome COLLATE Latin1_General_CI_AI LIKE @v COLLATE Latin1_General_CI_AI ORDER BY pac_nome, pac_nasc",
            "NOME APROXIMADO", p => p.Add("@v", SqlDbType.VarChar, 200).Value = contem, ct);
    }

    private static string EscapeLike(string s) =>
        s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

    private async Task<List<PatientSummary>> QueryAsync(SqlConnection cn, string sql, string criterio,
        Action<SqlParameterCollection> addParams, CancellationToken ct)
    {
        await using var c = Cmd(cn, sql);
        addParams(c.Parameters);
        var list = new List<PatientSummary>();
        await using var r = await c.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new PatientSummary
            {
                PacReg = Db.Int(r, "pac_reg") ?? 0,
                Nome = Db.Str(r, "pac_nome") ?? "",
                Nascimento = Db.Date(r, "pac_nasc"),
                Mae = Db.Str(r, "pac_nome_mae"),
                Cpf = Db.Str(r, "pac_numcpf"),
                Criterio = criterio,
            });
        }
        return list.GroupBy(x => x.PacReg).Select(g => g.First()).ToList();
    }

    // ===================================================================
    // Ficha do paciente
    // ===================================================================
    // Todas as colunas existem na DataWindow d_pac do SMART que foi enviada.
    private const string DetailsSql = """
SELECT p.pac_reg, p.pac_nome, p.pac_sexo, p.pac_nasc, p.pac_dreg, p.pac_fone, p.pac_ind_vip, p.pac_prod_rural,
       p.pac_cnv, c.cnv_nome,
       p.pac_pront, p.pac_pront_status, p.pac_dt_obito, p.pac_pront_loc, p.pac_tit,
       p.pac_mcnv, p.pac_cod_depcnv, p.pac_cle_cod, p.pac_nome_mae,
       p.pac_pln_cod, p.pac_lta_cod, p.pac_lotacao, p.pac_matr_emp, p.pac_num_dnv,
       p.pac_valid, p.pac_dt_valid, p.pac_pro_cod,
       p.pac_aborh, p.pac_alt, p.pac_peso, p.pac_est_civil, p.pac_pro_cod_ocup, p.pac_ocup_vinc,
       p.pac_cartao_sus, p.pac_ind_cns_proprio, p.pac_numrg, p.pac_numrg_org, p.pac_numrg_uf, p.pac_numrg_dtexp,
       p.pac_numcpf, p.pac_ind_cpf_proprio, p.pac_nit, p.pac_medico,
       p.pac_email, p.pac_diag_tpcid, p.pac_diag_cid, p.pac_celular, p.pac_ind_whatsapp,
       p.pac_cep, p.pac_fone2, p.pac_ramal, p.pac_trat,
       p.pac_lgr_cod, p.pac_end, p.pac_end_num, p.pac_comp_extra,
       p.pac_comp, p.pac_zona, p.pac_cid, p.pac_cde_cod, p.pac_uf,
       p.pac_flag_social, p.pac_nome_social, p.pac_obs, p.pac_obs2
  FROM pac p
  LEFT JOIN cnv c ON c.cnv_cod = p.pac_cnv
 WHERE p.pac_reg = @pac
""";

    public async Task<(PatientDetails Patient, Admission? Admission)> GetPatientAsync(int pacReg, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        PatientDetails? p = null;
        var codes = new Dictionary<string, string?>();

        await using (var c = Cmd(cn, DetailsSql))
        {
            c.Parameters.Add("@pac", SqlDbType.Int).Value = pacReg;
            await using var r = await c.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                p = new PatientDetails
                {
                    PacReg = pacReg,
                    Nome = Db.Str(r, "pac_nome") ?? "",
                    Sexo = Db.Str(r, "pac_sexo"),
                    Nascimento = Db.Date(r, "pac_nasc"),
                    DataRegistro = Db.Date(r, "pac_dreg"),
                    Telefone = Db.Str(r, "pac_fone"),
                    Vip = Db.Str(r, "pac_ind_vip") == "S",
                    ProdutorRural = Db.Str(r, "pac_prod_rural") == "S",
                    Convenio = Db.Str(r, "cnv_nome") ?? Db.Str(r, "pac_cnv"),

                    Prontuario = Db.Str(r, "pac_pront"),
                    StatusProntuario = Map(Db.Str(r, "pac_pront_status"), StatusMap),
                    DataObito = Db.Date(r, "pac_dt_obito"),
                    Arquivo = Db.Str(r, "pac_pront_loc"),
                    Titular = Db.Str(r, "pac_tit"),
                    Matricula = Db.Str(r, "pac_mcnv"),
                    Dependente = Db.Str(r, "pac_cod_depcnv"),
                    Mae = Db.Str(r, "pac_nome_mae"),
                    MatriculaEmpresa = Db.Str(r, "pac_matr_emp"),
                    Dnv = Db.Str(r, "pac_num_dnv"),
                    Validacao = Db.Str(r, "pac_valid"),
                    DataValidade = Db.Date(r, "pac_dt_valid"),
                    TipoSanguineo = Db.Str(r, "pac_aborh"),
                    Altura = Db.Dec(r, "pac_alt"),
                    Peso = Db.Dec(r, "pac_peso"),
                    EstadoCivil = Map(Db.Str(r, "pac_est_civil"), EstadoCivilMap),
                    VinculoPrevidencia = Map(Db.Str(r, "pac_ocup_vinc"), VinculoMap),
                    Cns = Db.Str(r, "pac_cartao_sus"),
                    CnsProprio = Map(Db.Str(r, "pac_ind_cns_proprio"), ProprioMap),
                    Rg = Db.Str(r, "pac_numrg"),
                    RgOrgao = Db.Str(r, "pac_numrg_org"),
                    RgUf = Db.Str(r, "pac_numrg_uf"),
                    RgExpedicao = Db.Date(r, "pac_numrg_dtexp"),
                    Cpf = Db.Str(r, "pac_numcpf"),
                    CpfProprio = Map(Db.Str(r, "pac_ind_cpf_proprio"), ProprioMap),
                    Nit = Db.Str(r, "pac_nit"),
                    Email = Db.Str(r, "pac_email"),
                    CidTipo = Map(Db.Str(r, "pac_diag_tpcid"), CidTipoMap),
                    CidCodigo = Db.Str(r, "pac_diag_cid"),
                    Celular = Db.Str(r, "pac_celular"),
                    Whatsapp = Db.Str(r, "pac_ind_whatsapp") == "S",
                    Cep = Db.Str(r, "pac_cep"),
                    Telefone2 = Db.Str(r, "pac_fone2"),
                    Ramal = Db.Str(r, "pac_ramal"),
                    Tratamento = Db.Str(r, "pac_trat"),
                    Endereco = Db.Str(r, "pac_end"),
                    Numero = Db.Str(r, "pac_end_num"),
                    Complemento = Db.Str(r, "pac_comp_extra"),
                    Zona = Map(Db.Str(r, "pac_zona"), ZonaMap),
                    Uf = Db.Str(r, "pac_uf"),
                    UsaNomeSocial = Db.Str(r, "pac_flag_social") == "S",
                    NomeSocial = Db.Str(r, "pac_nome_social"),
                    Obs = Db.Str(r, "pac_obs"),
                    ObsRecepcao = Db.Str(r, "pac_obs2"),
                };
                foreach (var col in new[] { "pac_cle_cod", "pac_pln_cod", "pac_lta_cod", "pac_lotacao", "pac_pro_cod",
                                            "pac_pro_cod_ocup", "pac_medico", "pac_lgr_cod", "pac_comp", "pac_cid", "pac_cde_cod" })
                    codes[col] = Db.Str(r, col);
            }
        }

        if (p == null) throw new InvalidOperationException($"Paciente de registro {pacReg} não encontrado.");

        // Esses campos guardam CÓDIGOS (são listas na tela do SMART): troca pelo nome.
        // Antes era uma ida ao banco por campo (umas 10 em sequência); agora vai tudo num lote só.
        // Se a tabela auxiliar não existir com esse nome no seu banco, mostra o código.
        var reqs = new List<LookupRequest>();
        int Ask(string col, string table, string key, string[] names, string[]? extra = null)
        {
            var code = codes.GetValueOrDefault(col);
            if (code == null) return -1;
            reqs.Add(new LookupRequest(table, key, code, names, extra));
            return reqs.Count - 1;
        }

        int iAcomod = Ask("pac_cle_cod", "cle", "cle_cod", new[] { "cle_nome" });
        int iPlano = Ask("pac_pln_cod", "pln", "pln_cod", new[] { "pln_nome" });
        int iLot = Ask("pac_lta_cod", "lta", "lta_cod", new[] { "lta_desc", "lta_nome" });
        int iProf = Ask("pac_pro_cod", "pro", "pro_cod", ProNames);
        int iOcup = Ask("pac_pro_cod_ocup", "pro", "pro_cod", ProNames);
        int iMed = Ask("pac_medico", "psv", "psv_cod", new[] { "psv_apel", "psv_nome" });
        int iLgr = Ask("pac_lgr_cod", "lgr", "lgr_cod", new[] { "lgr_abrev", "lgr_tipo", "lgr_nome", "lgr_desc" });
        int iBai = Ask("pac_comp", "bai", "bai_cod", new[] { "bai_nome" });
        int iCde = Ask("pac_cde_cod", "cde", "cde_cod", CityNameCols, CityUfCols);
        int iCid = Ask("pac_cid", "cde", "cde_cod", CityNameCols, CityUfCols);

        var names = await LookupManyAsync(cn, reqs, ct);
        string? Got(int i, string col) => i < 0 ? null : names[i] ?? codes.GetValueOrDefault(col);

        p.Acomodacao = Got(iAcomod, "pac_cle_cod");
        p.Plano = Got(iPlano, "pac_pln_cod");
        p.Lotacao = Got(iLot, "pac_lta_cod") ?? codes.GetValueOrDefault("pac_lotacao");
        p.Profissao = Got(iProf, "pac_pro_cod");
        p.Ocupacao = Got(iOcup, "pac_pro_cod_ocup");
        p.Medico = Got(iMed, "pac_medico");
        p.TipoLogradouro = Got(iLgr, "pac_lgr_cod");
        p.Bairro = Got(iBai, "pac_comp");
        p.Cidade = (iCde >= 0 ? names[iCde] : null) ?? Got(iCid, "pac_cid");

        (p.Naturalidade, p.NaturalidadeExisteNoCadastro) = await GetNaturalidadeAsync(cn, pacReg, ct);
        (p.Alerta, p.AlertaData) = await GetAlertAsync(cn, pacReg, ct);

        p.UltimoRegistro = await GetLastActivityAsync(cn, pacReg, ct);
        var adm = await GetAdmissionAsync(cn, pacReg, ct);
        return (p, adm);
    }

    private static readonly string[] CityNameCols = { "cde_nome", "cde_cidade", "cde_desc", "cidade", "nome" };
    private static readonly string[] CityUfCols = { "cde_uf", "uf" };
    private static readonly string[] ProNames = { "pro_nome", "pro_desc", "pro_descricao", "descricao" };

    private static readonly Dictionary<string, string> EstadoCivilMap = new()
    {
        ["S"] = "Solteiro(a)", ["C"] = "Casado(a)", ["V"] = "Viúvo(a)", ["D"] = "Separado(a)", ["I"] = "Divorciado(a)", ["O"] = "Outro",
    };
    private static readonly Dictionary<string, string> StatusMap = new()
    {
        ["A"] = "Ativo", ["I"] = "Inativo", ["P"] = "Pendente", ["O"] = "Óbito", ["T"] = "Alta", ["V"] = "VIP",
        ["R"] = "Alerta", ["C"] = "Crônico", ["Z"] = "SUS-Anônimo",
    };
    private static readonly Dictionary<string, string> ZonaMap = new() { ["U"] = "Urbana", ["R"] = "Rural" };
    private static readonly Dictionary<string, string> ProprioMap = new() { ["P"] = "Próp.", ["T"] = "Terc." };
    private static readonly Dictionary<string, string> CidTipoMap = new() { ["D"] = "9", ["X"] = "10" };
    private static readonly Dictionary<string, string> VinculoMap = new()
    {
        ["1"] = "1 - Autônomo", ["2"] = "2 - Desempregado", ["3"] = "3 - Aposentado",
        ["4"] = "4 - Não segurado", ["5"] = "5 - Empregado", ["6"] = "6 - Empregador",
    };

    private static string? Map(string? code, Dictionary<string, string> map) =>
        code == null ? null : map.TryGetValue(code.Trim().ToUpperInvariant(), out var v) ? v : code;

    /// <summary>
    /// Busca o nome por código numa tabela auxiliar. Tolerante: se a tabela/coluna não
    /// existir no seu banco, ou o código for ambíguo, devolve null e o app mostra o código.
    /// </summary>
    private async Task<string?> LookupAsync(SqlConnection cn, string table, string keyCol, string key,
        string[] nameCols, string[]? extraCols, CancellationToken ct)
    {
        try
        {
            await using var c = Cmd(cn, $"SELECT TOP 2 * FROM [{table}] WHERE [{keyCol}] = @k");
            c.Parameters.Add("@k", SqlDbType.VarChar, 40).Value = key;
            await using var r = await c.ExecuteReaderAsync(ct);
            string? first = null;
            int rows = 0;
            while (await r.ReadAsync(ct))
            {
                rows++;
                var name = Pick(r, nameCols, "nome", "desc");
                var extra = extraCols == null ? null : Pick(r, extraCols);
                var full = name == null ? null : extra == null ? name : $"{name} / {extra}";
                if (rows == 1) first = full;
                else if (!string.Equals(first, full, StringComparison.OrdinalIgnoreCase)) return null;
            }
            return first;
        }
        catch (SqlException) { return null; }
        catch (InvalidCastException) { return null; }
    }

    private sealed record LookupRequest(string Table, string KeyCol, string Key, string[] NameCols, string[]? ExtraCols);

    private static readonly Regex SafeName = new("^[A-Za-z0-9_]+$", RegexOptions.Compiled);

    /// <summary>
    /// Vários LookupAsync numa ida só ao banco: um resultado por pedido, na ordem.
    /// "IF OBJECT_ID(...)" faz a tabela que não existe no seu banco virar um resultado vazio.
    /// Se o lote falhar (ex.: coluna-chave com outro nome), cai para o modo antigo, um por um.
    /// </summary>
    private async Task<List<string?>> LookupManyAsync(SqlConnection cn, IReadOnlyList<LookupRequest> reqs, CancellationToken ct)
    {
        var result = Enumerable.Repeat<string?>(null, reqs.Count).ToList();
        if (reqs.Count == 0) return result;
        if (reqs.Any(q => !SafeName.IsMatch(q.Table) || !SafeName.IsMatch(q.KeyCol)))
            throw new InvalidOperationException("Nome de tabela inválido na busca de códigos.");

        var sql = new StringBuilder("SET NOCOUNT ON;\n");
        for (int i = 0; i < reqs.Count; i++)
            sql.Append($"IF OBJECT_ID(N'{reqs[i].Table}') IS NOT NULL SELECT TOP 2 * FROM [{reqs[i].Table}] WHERE [{reqs[i].KeyCol}] = @k{i} ELSE SELECT TOP 0 1 AS vazio;\n");

        try
        {
            await using var c = Cmd(cn, sql.ToString());
            for (int i = 0; i < reqs.Count; i++) c.Parameters.Add("@k" + i, SqlDbType.VarChar, 40).Value = reqs[i].Key;
            await using var r = await c.ExecuteReaderAsync(ct);
            int idx = 0;
            do
            {
                if (idx >= reqs.Count) break;
                result[idx] = await ReadLookupAsync(r, reqs[idx], ct);
                idx++;
            } while (await r.NextResultAsync(ct));
            return result;
        }
        catch (SqlException ex)
        {
            AppLog.Write("Busca de códigos em lote (usando o modo um por um)", ex);
        }
        catch (InvalidCastException) { }

        for (int i = 0; i < reqs.Count; i++)
            result[i] = await LookupAsync(cn, reqs[i].Table, reqs[i].KeyCol, reqs[i].Key, reqs[i].NameCols, reqs[i].ExtraCols, ct);
        return result;
    }

    private static async Task<string?> ReadLookupAsync(SqlDataReader r, LookupRequest q, CancellationToken ct)
    {
        string? first = null;
        int rows = 0;
        while (await r.ReadAsync(ct))
        {
            rows++;
            var name = Pick(r, q.NameCols, "nome", "desc");
            var extra = q.ExtraCols == null ? null : Pick(r, q.ExtraCols);
            var full = name == null ? null : extra == null ? name : $"{name} / {extra}";
            if (rows == 1) first = full;
            else if (!string.Equals(first, full, StringComparison.OrdinalIgnoreCase)) first = null; // código ambíguo
        }
        return first;
    }

    /// <summary>Alerta do cadastro (pac_alerta). Tolerante: sem a coluna, o app segue sem alerta.</summary>
    private async Task<(string? Text, DateTime? When)> GetAlertAsync(SqlConnection cn, int pacReg, CancellationToken ct)
    {
        try
        {
            await using var c = Cmd(cn, "SELECT pac.pac_alerta, pac.pac_alerta_dthr FROM pac WHERE pac.pac_reg = @pac");
            c.Parameters.Add("@pac", SqlDbType.Int).Value = pacReg;
            await using var r = await c.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return (null, null);
            var text = Db.ToText(r.GetValue(0));
            return (text == null ? null : TextUtil.Normalize(text), r.IsDBNull(1) ? null : r.GetValue(1) as DateTime?);
        }
        catch (SqlException ex)
        {
            AppLog.Write("Alerta do paciente (pac_alerta)", ex);
            return (null, null);
        }
    }

    private static string? Pick(SqlDataReader r, string[] preferred, params string[] containsFallback)
    {
        var cols = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToList();
        foreach (var p in preferred)
        {
            int i = cols.FindIndex(c => c.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && Db.ToText(r.GetValue(i)) is string v) return v;
        }
        foreach (var part in containsFallback)
        {
            int j = cols.FindIndex(c => c.Contains(part, StringComparison.OrdinalIgnoreCase));
            if (j >= 0 && Db.ToText(r.GetValue(j)) is string v) return v;
        }
        return null;
    }

    /// <summary>
    /// "Cidade onde nasceu": o cadastro mostrado (DataWindow) não tem esse campo.
    /// Procura uma coluna de naturalidade na tabela pac; se não houver, avisa na tela.
    /// </summary>
    private async Task<(string? Value, bool Exists)> GetNaturalidadeAsync(SqlConnection cn, int pacReg, CancellationToken ct)
    {
        try
        {
            if (_naturalidadeCols == null)
            {
                var cols = new List<string>();
                await using (var c = Cmd(cn, """
SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS
 WHERE TABLE_NAME = 'pac'
   AND (COLUMN_NAME LIKE '%natural%' OR COLUMN_NAME LIKE '%cid[_]nasc%' OR COLUMN_NAME LIKE '%nasc[_]cid%'
        OR COLUMN_NAME LIKE '%cde[_]nasc%' OR COLUMN_NAME LIKE '%nasc[_]cde%')
 ORDER BY ORDINAL_POSITION
"""))
                {
                    await using var r = await c.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct)) cols.Add(r.GetString(0));
                }
                _naturalidadeCols = cols.Where(x => Regex.IsMatch(x, "^[A-Za-z0-9_]+$")).ToArray();
            }
            if (_naturalidadeCols.Length == 0) return (null, false);

            var values = new List<string>();
            await using (var c = Cmd(cn, "SELECT " + string.Join(", ", _naturalidadeCols.Select(x => "[" + x + "]")) +
                                         " FROM pac WHERE pac_reg = @pac"))
            {
                c.Parameters.Add("@pac", SqlDbType.Int).Value = pacReg;
                await using var r = await c.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                    for (int i = 0; i < r.FieldCount; i++)
                        if (Db.ToText(r.GetValue(i)) is string v) values.Add(v);
            }

            var resolved = new List<string>();
            foreach (var v in values)
            {
                if (v.All(char.IsDigit))
                    resolved.Add(await LookupAsync(cn, "cde", "cde_cod", v, CityNameCols, CityUfCols, ct) ?? v);
                else resolved.Add(v);
            }
            return (resolved.Count == 0 ? null : string.Join(" / ", resolved.Distinct()), true);
        }
        catch (SqlException) { return (null, false); }
    }

    /// <summary>Data do atendimento/registro clínico mais recente (para quem não está internado).</summary>
    private async Task<DateTime?> GetLastActivityAsync(SqlConnection cn, int pacReg, CancellationToken ct)
    {
        const string sql = """
SELECT MAX(d) FROM (
    SELECT MAX(o.osm_dthr) AS d FROM osm o WHERE o.osm_pac = @pac
    UNION ALL
    SELECT MAX(r.rcl_dthr) FROM rcl r
     WHERE r.rcl_pac = @pac AND r.rcl_del_dthr IS NULL AND ISNULL(r.rcl_stat, '') <> 'C'
) x
""";
        try
        {
            await using var c = Cmd(cn, sql);
            c.Parameters.Add("@pac", SqlDbType.Int).Value = pacReg;
            return await c.ExecuteScalarAsync(ct) is DateTime d ? d : null;
        }
        catch (SqlException ex)
        {
            AppLog.Write("Último registro", ex);
            return null;
        }
    }

    // ===================================================================
    // Atendimentos: último e penúltimo
    // ===================================================================
    internal sealed record AttendanceRow(char Tipo, int? Num, DateTime Ini, DateTime? Fim, string? Stat, string? TratInt);

    /// <summary>Margem para registros sem HSP gravados pouco antes/depois da abertura/alta.</summary>
    private static readonly TimeSpan WindowMargin = TimeSpan.FromHours(2);
    /// <summary>PS/tratamento que termina até esse tempo antes da internação vira um atendimento só com ela.</summary>
    private static readonly TimeSpan ChainGap = TimeSpan.FromHours(12);
    /// <summary>PS/tratamento aberto: registros sem HSP só até 2 dias depois da abertura.</summary>
    private static readonly TimeSpan OpenTreatmentWindow = TimeSpan.FromDays(2);

    /// <summary>
    /// Último atendimento (o mais recente pela data de início, aberto ou não) e o penúltimo.
    /// Atendimento = HSP (internação ou PS/tratamento) ou dia de atendimento ambulatorial (sem HSP).
    /// </summary>
    public async Task<AttendanceScope> GetLastAttendancesAsync(int pacReg, CancellationToken ct)
    {
        var rows = new List<AttendanceRow>();
        await using var cn = await OpenAsync(ct);
        await using var c = Cmd(cn, ClinicalSql.Attendances);
        c.Parameters.Add("@pac", SqlDbType.Int).Value = pacReg;
        await using var r = await c.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (Db.Date(r, "ini") is not DateTime ini) continue;
            rows.Add(new AttendanceRow(
                (Db.Str(r, "tipo") ?? "D")[0],
                Db.Int(r, "num"),
                ini,
                Db.Date(r, "fim"),
                Db.Str(r, "stat"),
                Db.Str(r, "trat_int")));
        }
        return BuildScope(rows, DateTime.Now);
    }

    /// <summary>Monta último + penúltimo a partir das linhas (mais recente primeiro). Separado para teste.</summary>
    internal static AttendanceScope BuildScope(IReadOnlyList<AttendanceRow> rows, DateTime now)
    {
        var parts = rows.Where(x => x.Tipo == 'D' || x.Num is > 0).Select(x => ToAttendance(x, now)).ToList();
        if (parts.Count == 0) return new AttendanceScope();

        var last = parts[0];
        int next = 1;
        // PS -> internação: o PS que terminou logo antes (ou ainda está aberto) faz parte do mesmo atendimento
        if (last.IsAdmission && parts.Count > 1)
        {
            var before = parts[1];
            var beforeEnd = before.Ambulatorial ? before.Start.AddDays(1) : before.End ?? before.WindowEnd;
            if (!before.IsAdmission && before.Start <= last.Start && beforeEnd >= last.Start - ChainGap)
            {
                last = Merge(before, last);
                next = 2;
            }
        }

        var scope = new AttendanceScope { Last = last, Previous = parts.ElementAtOrDefault(next) };

        if (rows[0].Tipo == 'H' && IsOpen(rows[0]) && !IsAdmission(rows[0]) && (now - rows[0].Ini).TotalDays > 7)
            scope.Warnings.Add($"O atendimento/tratamento nº {rows[0].Num} está aberto no SMART desde {rows[0].Ini:dd/MM/yyyy} " +
                               $"(há {(int)(now - rows[0].Ini).TotalDays} dias). Confira se ficou esquecido aberto. " +
                               "Registros sem número de atendimento só foram buscados até 2 dias depois da abertura.");
        return scope;
    }

    private static bool IsOpen(AttendanceRow x) => string.Equals(x.Stat?.Trim(), "A", StringComparison.OrdinalIgnoreCase);
    private static bool IsAdmission(AttendanceRow x) => string.Equals(x.TratInt?.Trim(), "I", StringComparison.OrdinalIgnoreCase);

    private static Attendance ToAttendance(AttendanceRow x, DateTime now)
    {
        if (x.Tipo == 'D')
        {
            var day = x.Ini.Date;
            return new Attendance
            {
                Ambulatorial = true,
                Start = day,
                End = day.AddDays(1),
                WindowStart = day,
                WindowEnd = day.AddDays(1),
                Description = $"atendimento ambulatorial em {day:dd/MM/yyyy} (sem número de atendimento/HSP)",
            };
        }

        bool open = IsOpen(x), adm = IsAdmission(x);
        var effEnd = x.Fim ?? (open && adm ? now : x.Ini + OpenTreatmentWindow);
        var kind = adm ? "internação" : "PS/tratamento (não é internação)";
        var period = x.Fim is DateTime f
            ? $"de {x.Ini:dd/MM/yyyy HH:mm} a {f:dd/MM/yyyy HH:mm}"
            : open ? $"desde {x.Ini:dd/MM/yyyy HH:mm}, em andamento" : $"em {x.Ini:dd/MM/yyyy HH:mm}";
        return new Attendance
        {
            Hsps = new List<int> { x.Num!.Value },
            Start = x.Ini,
            End = x.Fim,
            IsOpen = open,
            IsAdmission = adm,
            WindowStart = x.Ini - WindowMargin,
            WindowEnd = effEnd + WindowMargin,
            Description = $"{kind} nº {x.Num} {period}",
        };
    }

    private static Attendance Merge(Attendance ps, Attendance adm) => new()
    {
        Ambulatorial = false,
        Hsps = ps.Hsps.Concat(adm.Hsps).Distinct().ToList(),
        Start = ps.Start,
        End = adm.End,
        IsOpen = adm.IsOpen,
        IsAdmission = true,
        WindowStart = ps.WindowStart < adm.WindowStart ? ps.WindowStart : adm.WindowStart,
        WindowEnd = adm.WindowEnd,
        Description = (ps.Ambulatorial ? ps.Description : ps.Description.Replace(" (não é internação)", "")) + ", seguido de " + adm.Description,
    };

    private async Task<Admission?> GetAdmissionAsync(SqlConnection cn, int pacReg, CancellationToken ct)
    {
        const string sql = """
SELECT TOP 1 h.hsp_num, h.hsp_dthre, h.hsp_loc, s.str_nome, h.hsp_trat_int
  FROM hsp h
  LEFT JOIN str s ON s.str_cod = h.hsp_str_cod
 WHERE h.hsp_pac = @pac AND h.hsp_stat = 'A'
 ORDER BY CASE WHEN h.hsp_trat_int = 'I' THEN 0 ELSE 1 END, h.hsp_dthre DESC
""";
        try
        {
            await using var c = Cmd(cn, sql);
            c.Parameters.Add("@pac", SqlDbType.Int).Value = pacReg;
            await using var r = await c.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            return new Admission
            {
                Numero = Db.Str(r, "hsp_num"),
                Entrada = Db.Date(r, "hsp_dthre"),
                Leito = Db.Str(r, "hsp_loc"),
                Setor = Db.Str(r, "str_nome"),
                EhInternacao = Db.Str(r, "hsp_trat_int") == "I",
            };
        }
        catch (SqlException ex)
        {
            AppLog.Write("Leitura da internação ativa", ex);
            return null;
        }
    }

    // ===================================================================
    // Linha do tempo clínica
    // ===================================================================
    /// <summary>O que ler: o recorte de um atendimento ou o histórico completo.</summary>
    public sealed class ClinicalReadRequest
    {
        public ReportMode Mode { get; init; } = ReportMode.LastAttendance;
        /// <summary>Atendimento do recorte (obrigatório fora do histórico).</summary>
        public Attendance? Attendance { get; init; }
        public bool Prescriptions { get; init; } = true;
        /// <summary>
        /// Leitura "bruta" do penúltimo atendimento para os exames sugeridos: só as linhas
        /// daquele atendimento, sem contexto (CIDs, HPP), sem receitas antigas e sem baixar laudo RTF/PDF.
        /// </summary>
        public bool Lite { get; init; }
    }

    /// <summary>Quantos laudos RTF/PDF o histórico completo baixa (os mais recentes).</summary>
    public const int HistoryMaxLaudos = 80;

    /// <summary>Teto de registros clínicos/resultados no histórico completo (os mais recentes).</summary>
    public static int HistoryMaxRecords(AppSettings s) => Math.Clamp(s.MaxCharsToAi / 300, 200, 1500);

    private void AddScopeParameters(SqlCommand c, ClinicalReadRequest req)
    {
        bool all = req.Mode == ReportMode.History;
        var att = req.Attendance;
        if (!all && att == null) throw new InvalidOperationException("Nenhum atendimento selecionado.");

        c.Parameters.Add("@todos", SqlDbType.Bit).Value = all;
        c.Parameters.Add("@hsp1", SqlDbType.Int).Value = !all && att!.Hsps.Count > 0 ? att.Hsps[0] : DBNull.Value;
        c.Parameters.Add("@hsp2", SqlDbType.Int).Value = !all && att!.Hsps.Count > 1 ? att.Hsps[1] : DBNull.Value;
        c.Parameters.Add("@ini", SqlDbType.DateTime).Value = all ? DBNull.Value : att!.WindowStart;
        c.Parameters.Add("@fim", SqlDbType.DateTime).Value = all ? DBNull.Value : att!.WindowEnd;
    }

    public async Task<RawClinicalData> GetClinicalDataAsync(int pacReg, ClinicalReadRequest req, CancellationToken ct)
    {
        bool history = req.Mode == ReportMode.History;
        var data = new RawClinicalData();
        await using var cn = await OpenAsync(ct);
        try
        {
            // lote SEM parâmetros: as temporárias ficam na sessão para os próximos comandos
            await using (var a = Cmd(cn, ClinicalSql.Setup(_s.ReadWithoutLocks)))
                await a.ExecuteNonQueryAsync(ct);

            int maxRcl = history ? HistoryMaxRecords(_s) : 5000;
            await using (var b = Cmd(cn, ClinicalSql.Timeline))
            {
                b.Parameters.Add("@pac_reg", SqlDbType.Int).Value = pacReg;
                AddScopeParameters(b, req);
                b.Parameters.Add("@contexto", SqlDbType.Bit).Value = !req.Lite;
                b.Parameters.Add("@max_rcl", SqlDbType.Int).Value = maxRcl;
                b.Parameters.Add("@max_os", SqlDbType.Int).Value = history ? 400 : 2000;
                b.Parameters.Add("@max_chars", SqlDbType.Int).Value = Math.Max(500, _s.MaxCharsPerItem);
                // no histórico cada texto vem mais curto: são muitos registros e a IA recebe resumido de qualquer jeito
                b.Parameters.Add("@max_bruto", SqlDbType.Int).Value = history
                    ? Math.Max(6_000, _s.MaxCharsPerItem)
                    : Math.Max(20_000, _s.MaxCharsPerItem * 3);
                b.Parameters.Add("@sigilosos", SqlDbType.Bit).Value = _s.IncludeConfidentialExams;
                await using var r = await b.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    data.Rows.Add(new TimelineEntry
                    {
                        DataHora = Db.Date(r, "data_hora"),
                        Ordem = Db.Int(r, "ordem") ?? 9,
                        Secao = Db.Str(r, "secao"),
                        Tipo = Db.Str(r, "tipo_evento"),
                        Descricao = Db.Str(r, "descricao"),
                        TipoAtendimento = Db.Str(r, "tipo_atendimento"),
                        Setor = Db.Str(r, "setor"),
                        Cid = Db.Str(r, "cid"),
                        Status = Db.Str(r, "status"),
                        Referencia = Db.Str(r, "referencia"),
                        Conteudo = r["conteudo"] as string ?? "",
                        RclId = Db.Int(r, "rcl_id"),
                        Bruto = Db.Bool(r, "bruto"),
                    });
                }
            }

            int rclRows = data.Rows.Count(x => x.RclId != null);
            if (history && rclRows >= maxRcl)
                data.Warnings.Add($"O histórico tem mais de {maxRcl:N0} registros clínicos/resultados; vieram em detalhe os {maxRcl:N0} mais recentes. " +
                                  "Os mais antigos entram só como contexto resumido (CIDs, internações, cirurgias).");

            if (req.Prescriptions)
            {
                try { await ReadPrescriptionsAsync(cn, pacReg, req, data, ct); }
                catch (SqlException ex)
                {
                    data.Warnings.Add("Prescrições não foram lidas (" + ex.Message + ").");
                    AppLog.Write("Prescrições", ex);
                }
            }

            if (!req.Lite)
            {
                // No histórico, só os laudos dos exames mais recentes (antes baixava TODOS, até 3 MB cada).
                HashSet<int>? laudoIds = null;
                if (history)
                {
                    laudoIds = data.Rows.Where(x => x.RclId != null)
                        .OrderByDescending(x => x.DataHora ?? DateTime.MinValue)
                        .Select(x => x.RclId!.Value).Distinct().Take(HistoryMaxLaudos).ToHashSet();
                    if (rclRows > HistoryMaxLaudos)
                        data.Warnings.Add($"Histórico: laudos em texto (RTF/PDF) só dos {HistoryMaxLaudos} exames/registros mais recentes; os mais antigos vão com o resultado resumido.");
                }

                try { await ReadRtfAsync(cn, data, laudoIds, ct); }
                catch (SqlException ex)
                {
                    data.Warnings.Add("Laudos em RTF não foram lidos (" + ex.Message + ").");
                    AppLog.Write("RTF", ex);
                }

                try { await ReadPdfAsync(cn, pacReg, data, laudoIds, ct); }
                catch (SqlException ex)
                {
                    data.Warnings.Add("Laudos em PDF não foram lidos (" + ex.Message + ").");
                    AppLog.Write("PDF", ex);
                }
            }
        }
        finally
        {
            try
            {
                if (cn.State == ConnectionState.Open)
                {
                    await using var e = Cmd(cn, ClinicalSql.Cleanup);
                    await e.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
            catch { /* a conexão fechada já descarta as temporárias */ }
        }
        return data;
    }

    private async Task ReadPrescriptionsAsync(SqlConnection cn, int pacReg, ClinicalReadRequest req, RawClinicalData data, CancellationToken ct)
    {
        bool history = req.Mode == ReportMode.History;
        await using var c = Cmd(cn, ClinicalSql.Prescriptions);
        c.Parameters.Add("@pac_reg", SqlDbType.Int).Value = pacReg;
        AddScopeParameters(c, req);
        c.Parameters.Add("@max_apm", SqlDbType.Int).Value = history ? 60 : 2000;
        // receitas (uso domiciliar) são a base do MCU: 1 ano no relatório, 2 no histórico, nada no penúltimo
        c.Parameters.Add("@receitas", SqlDbType.Bit).Value = !req.Lite;
        c.Parameters.Add("@receitas_desde", SqlDbType.DateTime).Value = DateTime.Today.AddYears(history ? -2 : -1);

        await using var r = await c.ExecuteReaderAsync(ct);
        var detailCols = new (string Col, string Label)[]
        {
            ("psc_dose", "DOSE"), ("psc_unid", "UNID"), ("psc_via", "VIA"), ("psc_uso", "USO"), ("psc_qtd", "QTD"), ("psc_obs", "OBS"),
        };
        while (await r.ReadAsync(ct))
        {
            var item = new PrescriptionItem
            {
                DataHora = Db.Date(r, "x_dthr"),
                Tipo = Db.Str(r, "x_tipo") ?? "",
                Hsp = Db.Str(r, "x_hsp"),
                Num = Db.Str(r, "x_num"),
                Nome = Db.Str(r, "x_nome") ?? "ITEM SEM NOME",
                Texto = Db.Str(r, "x_txt"),
                Suspenso = string.Equals(Db.Str(r, "x_stat"), "S", StringComparison.OrdinalIgnoreCase),
            };
            foreach (var (col, label) in detailCols)
                if (Db.Str(r, col) is string v && v.Length <= 200)
                    item.Detalhes.Add(new KeyValuePair<string, string>(label, v));
            data.Prescriptions.Add(item);
        }
    }

    // ===================================================================
    // Laudos em PDF
    // ===================================================================
    private static string[]? _pdfCols;

    /// <summary>
    /// Para exames sem laudo em texto (ou com RTF que só diz "PDF"), procura o PDF:
    ///  1) embutido no próprio RTF;
    ///  2) em colunas da rcl com cara de PDF (descobertas automaticamente);
    ///  3) pela consulta configurada em Configurações > Relatório (avançado).
    /// O texto é extraído no PC (PdfPig).
    /// </summary>
    private async Task ReadPdfAsync(SqlConnection cn, int pacReg, RawClinicalData data, HashSet<int>? onlyIds, CancellationToken ct)
    {
        int max = Math.Max(100_000, _s.MaxRtfBytes);

        // exames de resultado sem texto próprio: RTF que só diz "PDF", ou exame de imagem sem laudo nenhum
        var candidates = data.Rows
            .Where(x => x.RclId != null && x.Ordem == 5 && x.Bruto && !HasOwnText(x))
            .Where(x => onlyIds == null || onlyIds.Contains(x.RclId!.Value))
            .Where(x => data.Rtf.TryGetValue(x.RclId!.Value, out var rtf)
                        ? PdfLocator.LooksLikePdfPlaceholder(RtfToText.Convert(rtf))
                        : (x.Secao ?? "").Contains("IMAGEM", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.RclId!.Value)
            .Distinct()
            .Take(40)
            .ToList();
        if (candidates.Count == 0) return;

        var pending = new HashSet<int>(candidates);

        // 1) PDF embutido no RTF
        foreach (var id in candidates)
            if (data.Rtf.TryGetValue(id, out var rtf) && PdfLocator.FromRtf(rtf, max) is byte[] pdf)
                Store(data, id, pdf, pending);

        // 2) colunas da rcl com cara de PDF. Primeiro só tamanho + começo do conteúdo
        //    (não puxa imagens grandes pela rede); depois baixa só o que parece PDF.
        if (pending.Count > 0)
        {
            _pdfCols ??= await DiscoverPdfColumnsAsync(cn, ct);
            if (_pdfCols.Length > 0)
            {
                var probe = "SET NOCOUNT ON; SELECT t.id, " +
                    string.Join(", ", _pdfCols.Select((c, i) =>
                        $"DATALENGTH(r.[{c}]) AS len{i}, CAST(SUBSTRING(r.[{c}], 1, 12) AS varbinary(12)) AS head{i}")) +
                    ClinicalSql.RclJoin + " WHERE t.id IN (" + string.Join(",", pending) + ")";

                var toFetch = new List<(int Id, string Col)>();
                await using (var c = Cmd(cn, probe))
                await using (var r = await c.ExecuteReaderAsync(ct))
                {
                    while (await r.ReadAsync(ct))
                    {
                        int id = r.GetInt32(0);
                        for (int i = 0; i < _pdfCols.Length; i++)
                        {
                            if (r.IsDBNull(1 + i * 2)) continue;
                            long len = Convert.ToInt64(r.GetValue(1 + i * 2));
                            var head = r.IsDBNull(2 + i * 2) ? Array.Empty<byte>() : (byte[])r.GetValue(2 + i * 2);
                            var h = Encoding.ASCII.GetString(head);
                            bool looks = h.StartsWith("%PDF") || h.StartsWith("JVBERi0") || h.StartsWith("{\\rtf") || len < 400;
                            if (looks && len > 0 && len <= max) toFetch.Add((id, _pdfCols[i]));
                        }
                    }
                }

                foreach (var (id, col) in toFetch)
                {
                    if (!pending.Contains(id)) continue;
                    await using var c = Cmd(cn, $"SET NOCOUNT ON; SELECT r.[{col}]" + ClinicalSql.RclJoin + " WHERE t.id = " + id);
                    if (PdfLocator.FromValue(await c.ExecuteScalarAsync(ct), max) is byte[] pdf) Store(data, id, pdf, pending);
                }
            }
        }

        // 3) consulta configurada pelo TI
        if (pending.Count > 0 && IsSafeSelect(_s.PdfQuery))
        {
            var keys = new List<(int Id, object Dthr, object Serie, object Osm, object Smm, object Cod)>();
            await using (var c = Cmd(cn, "SELECT id, rcl_dthr, rcl_osm_serie, rcl_osm, rcl_smm, rcl_cod FROM #rcl WHERE id IN (" + string.Join(",", pending) + ")"))
            await using (var r = await c.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    keys.Add((r.GetInt32(0), r.GetValue(1), r.GetValue(2), r.GetValue(3), r.GetValue(4), r.GetValue(5)));

            foreach (var k in keys)
            {
                try
                {
                    await using var c = Cmd(cn, _s.PdfQuery!);
                    c.Parameters.AddWithValue("@pac_reg", pacReg);
                    c.Parameters.AddWithValue("@dthr", k.Dthr);
                    c.Parameters.AddWithValue("@osm_serie", k.Serie);
                    c.Parameters.AddWithValue("@osm", k.Osm);
                    c.Parameters.AddWithValue("@smm", k.Smm);
                    c.Parameters.AddWithValue("@cod", k.Cod);
                    if (PdfLocator.FromValue(await c.ExecuteScalarAsync(ct), max) is byte[] pdf) Store(data, k.Id, pdf, pending);
                }
                catch (SqlException ex)
                {
                    data.Warnings.Add("A consulta de PDF configurada falhou (" + ex.Message + ").");
                    break;
                }
            }
        }
    }

    private static bool HasOwnText(TimelineEntry e)
    {
        // conteúdo = "RESULTADO: ..." e/ou texto da ficha; sem isso, o laudo está em outro lugar
        var c = (e.Conteudo ?? "").Trim();
        return c.Length > 40 && !c.StartsWith("EXAME SIGILOSO");
    }

    private static void Store(RawClinicalData data, int id, byte[] pdf, HashSet<int> pending)
    {
        var text = PdfText.Extract(pdf);
        if (text != null) data.PdfText[id] = text;
        else data.PdfUnreadable.Add(id);
        pending.Remove(id);
    }

    private async Task<string[]> DiscoverPdfColumnsAsync(SqlConnection cn, CancellationToken ct)
    {
        const string sql = """
SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS
 WHERE TABLE_NAME = 'rcl'
   AND COLUMN_NAME NOT IN ('rcl_laudo_rtf', 'rcl_txt')
   AND (COLUMN_NAME LIKE '%pdf%' OR COLUMN_NAME LIKE '%arq%' OR COLUMN_NAME LIKE '%anexo%'
        OR COLUMN_NAME LIKE '%caminho%' OR COLUMN_NAME LIKE '%path%'
        OR DATA_TYPE IN ('image', 'varbinary'))
 ORDER BY ORDINAL_POSITION
""";
        var cols = new List<string>();
        await using var c = Cmd(cn, sql);
        await using var r = await c.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) cols.Add(r.GetString(0));
        return cols.Where(x => Regex.IsMatch(x, "^[A-Za-z0-9_]+$")).Take(8).ToArray();
    }

    /// <summary>Só aceita um SELECT simples (sem ;, sem comandos que alteram dados).</summary>
    public static bool IsSafeSelect(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return false;
        var s = sql.Trim();
        if (!s.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || s.Contains(';')) return false;
        return !Regex.IsMatch(s, @"\b(INSERT|UPDATE|DELETE|MERGE|DROP|ALTER|CREATE|TRUNCATE|EXEC|EXECUTE|GRANT|REVOKE|INTO|SHUTDOWN|BACKUP|RESTORE|DBCC|OPENROWSET|OPENQUERY|OPENDATASOURCE|xp_\w+|sp_\w+)\b", RegexOptions.IgnoreCase);
    }

    private async Task ReadRtfAsync(SqlConnection cn, RawClinicalData data, HashSet<int>? onlyIds, CancellationToken ct)
    {
        // Só os laudos das linhas do recorte (o filtro por atendimento já é feito no SQL).
        // No histórico, só os dos exames mais recentes (onlyIds).
        var ids = data.Rows.Where(x => x.RclId != null).Select(x => x.RclId!.Value)
            .Where(id => onlyIds == null || onlyIds.Contains(id))
            .Distinct().OrderBy(x => x).ToList();
        if (ids.Count == 0) return;

        Encoding enc;
        try { enc = Encoding.GetEncoding(1252); } catch { enc = Encoding.Latin1; }

        foreach (var chunk in ids.Chunk(1000))
        {
            // ids são inteiros gerados pela própria temporária: seguro montar o IN
            await using var c = Cmd(cn, ClinicalSql.Rtf(string.Join(",", chunk)));
            c.Parameters.Add("@max_rtf", SqlDbType.Int).Value = Math.Max(100_000, _s.MaxRtfBytes);
            c.Parameters.Add("@sigilosos", SqlDbType.Bit).Value = _s.IncludeConfidentialExams;
            await using var r = await c.ExecuteReaderAsync(ct);

            while (await r.ReadAsync(ct))
            {
                int id = r.GetInt32(0);
                if (data.Rtf.ContainsKey(id) || r.IsDBNull(1)) continue;
                data.Rtf[id] = r.GetValue(1) switch
                {
                    string s => s,
                    byte[] bytes => enc.GetString(bytes),
                    var o => Convert.ToString(o) ?? "",
                };
            }

            if (await r.NextResultAsync(ct))
                while (await r.ReadAsync(ct))
                    data.OversizedRtf.Add(r.GetInt32(0));
        }
    }

    // ===================================================================
    // Exames sugeridos: lista fechada (roda a cada clique)
    // ===================================================================
    private static readonly string[] GroupColumnNames = { "grupo", "categoria", "group", "category" };

    /// <summary>
    /// Roda a consulta da lista de exames (Configurações > Exames sugeridos).
    /// Coluna 1 = código, coluna 2 = nome; coluna "grupo"/"categoria" opcional.
    /// Por rodar a cada clique, exame incluído/removido no SMART já aparece.
    /// </summary>
    public async Task<List<ExamOption>> GetExamCatalogAsync(string sql, CancellationToken ct)
    {
        if (!IsSafeSelect(sql))
            throw new InvalidOperationException("A consulta da lista de exames precisa ser um SELECT simples (sem ponto e vírgula e sem comandos que alteram dados). Ajuste em Configurações > Exames sugeridos.");

        await using var cn = await OpenAsync(ct);
        await using var c = Cmd(cn, sql.Trim());
        await using var r = await c.ExecuteReaderAsync(ct);
        if (r.FieldCount < 2)
            throw new InvalidOperationException("A consulta da lista de exames precisa devolver pelo menos 2 colunas: código e nome.");

        int groupCol = -1;
        for (int i = 2; i < r.FieldCount && groupCol < 0; i++)
            if (GroupColumnNames.Any(g => r.GetName(i).Equals(g, StringComparison.OrdinalIgnoreCase))) groupCol = i;

        var list = new List<ExamOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await r.ReadAsync(ct) && list.Count < 1000)
        {
            var code = Db.ToText(r.GetValue(0));
            var name = Db.ToText(r.GetValue(1));
            if (code == null || name == null || !seen.Add(code)) continue;
            var group = groupCol >= 0 ? Db.ToText(r.GetValue(groupCol))?.ToUpperInvariant() : null;
            list.Add(new ExamOption(code, Regex.Replace(name, @"\s+", " "), group));
        }
        return list;
    }
}
