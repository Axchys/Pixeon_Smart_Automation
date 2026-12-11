// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
namespace App1.Services;

/// <summary>
/// SQL da linha do tempo, reescrito a partir do script original.
/// Mudanças principais (ver README):
///  - tudo parametrizado (sem montar SQL com o que o usuário digita);
///  - nada de cursor/laço de RTF no servidor: o RTF vem cru e é convertido no PC;
///  - REPLACE das fichas saiu do servidor (feito em C# com rótulos editáveis);
///  - o recorte é filtrado NO BANCO pelo número do atendimento (HSP), como o
///    próprio SMART faz (rcl_hsp = :NHsp). Registros gravados sem HSP entram só
///    se caírem na janela de horário do atendimento. Nada é baixado para ser
///    jogado fora no PC;
///  - histórico completo: lê do mais recente para o mais antigo, com teto de linhas;
///  - nome do CID sem depender de pdg_tip, preferindo CID-10;
///  - laudo RTF casado também por OS/item (não cai mais na linha errada);
///  - sem nomes de profissionais (minimização de dados - LGPD);
///  - exames sigilosos não têm o conteúdo enviado (a não ser que liberado).
/// As temporárias são criadas num lote SEM parâmetros (nível de sessão) para
/// continuarem existindo nos comandos seguintes da mesma conexão.
///
/// Parâmetros do recorte (todos os comandos):
///  @todos     1 = histórico completo (ignora o recorte)
///  @hsp1/@hsp2 números de HSP do atendimento (NULL = atendimento ambulatorial)
///  @ini/@fim  janela de horário para registros gravados sem HSP
///  @contexto  1 = traz também o contexto resumido (diagnósticos, internações, cirurgias, CIDs anteriores)
/// </summary>
internal static class ClinicalSql
{
    private static string Atend(string col) =>
        $"CASE {col} WHEN 'EME' THEN 'EMERGÊNCIA' WHEN 'INT' THEN 'INTERNAMENTO' WHEN 'TAM' THEN 'TRAT. AMBULAT.' " +
        $"WHEN 'ASS' THEN 'ASSISTENCIAL' WHEN 'CRG' THEN 'CIRURGIA' WHEN 'APC' THEN 'APAC' ELSE {col} END";

    // Pega o nome do CID preferindo CID-10 ('X'); no cadastro, 'D' = CID-9.
    private static string CidApply(string codeExpr, string alias) =>
        $"OUTER APPLY (SELECT TOP 1 x.cid_nome FROM cid x WHERE x.cid_cod = {codeExpr} " +
        $"ORDER BY CASE x.cid_tip WHEN 'X' THEN 0 WHEN 'D' THEN 2 ELSE 1 END) {alias}";

    /// <summary>
    /// 1 quando a linha pertence ao recorte; 0 quando não. Nunca devolve NULL
    /// (o CASE engole as comparações com NULL), então dá para usar com "= 0" também.
    /// </summary>
    internal static string ScopeFlag(string hspCol, string dthrCol) =>
        $"(CASE WHEN @todos = 1 THEN 1 " +
        $"WHEN ISNULL({hspCol}, 0) <> 0 AND {hspCol} IN (@hsp1, @hsp2) THEN 1 " +
        $"WHEN ISNULL({hspCol}, 0) = 0 AND {dthrCol} >= @ini AND {dthrCol} < @fim THEN 1 ELSE 0 END)";

    private static string InScope(string hspCol, string dthrCol) => ScopeFlag(hspCol, dthrCol) + " = 1";

    public static string Setup(bool readWithoutLocks) => $"""
SET NOCOUNT ON;
{(readWithoutLocks ? "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;" : "SET TRANSACTION ISOLATION LEVEL READ COMMITTED;")}
SET LOCK_TIMEOUT 20000;

IF OBJECT_ID('tempdb..#rcl')  IS NOT NULL DROP TABLE #rcl;
IF OBJECT_ID('tempdb..#hist') IS NOT NULL DROP TABLE #hist;

SELECT TOP 0 IDENTITY(int, 1, 1)        AS id,
       r.rcl_pac, r.rcl_tpcod, r.rcl_cod, r.rcl_dthr, r.rcl_stat, r.rcl_conclusao,
       r.rcl_osm_serie, r.rcl_osm, r.rcl_smm, r.rcl_hsp,
       CAST(NULL AS varchar(500))       AS vlr_result,
       k.smk_nome, k.smk_ind_sigiloso,
       CAST('N' AS varchar(5))          AS ind_dicom,
       c.ctf_nome, c.ctf_categ,
       o.osm_str, o.osm_atend, o.osm_cid_cod,
       m.smm_dthr_lanc,
       CAST(NULL AS varchar(max))       AS txt
  INTO #rcl
  FROM rcl r
  JOIN smk k      ON k.smk_tipo = r.rcl_tpcod AND k.smk_cod = r.rcl_cod
  LEFT JOIN ctf c ON c.ctf_tipo = k.smk_tipo  AND c.ctf_cod = k.smk_ctf
  LEFT JOIN osm o ON o.osm_serie = r.rcl_osm_serie AND o.osm_num = r.rcl_osm
  LEFT JOIN smm m ON m.smm_osm_serie = r.rcl_osm_serie AND m.smm_osm = r.rcl_osm AND m.smm_num = r.rcl_smm;

CREATE TABLE #hist (
    data_hora        datetime     NULL,
    ordem            tinyint      NOT NULL,
    secao            varchar(60)  NULL,
    tipo_evento      varchar(60)  NULL,
    descricao        varchar(300) NULL,
    tipo_atendimento varchar(40)  NULL,
    setor            varchar(100) NULL,
    cid              varchar(250) NULL,
    status           varchar(120) NULL,
    referencia       varchar(120) NULL,
    conteudo         varchar(max) NULL,
    rcl_id           int          NULL,
    bruto            bit          NOT NULL DEFAULT 0
);
""";

    public static readonly string Timeline = $"""
SET NOCOUNT ON;

/* 1. Diagnósticos / problemas (contexto: sempre todos, são poucas linhas) */
IF @contexto = 1
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, cid, status, referencia, conteudo)
SELECT d.pdg_dthr_ini, 0, 'PROBLEMAS (CID)',
       CASE d.pdg_tip WHEN 'S' THEN 'ESTADIAMENTO' WHEN 'L' THEN 'REGISTRO DE PROBLEMA' ELSE 'DIAGNÓSTICO' END
         + CASE WHEN d.pdg_pri = 0 THEN ' PRINCIPAL' ELSE '' END,
       LEFT(CASE WHEN ISNULL(RTRIM(d.pdg_cid), '') IN ('', '999')
                 THEN 'SEM CID: ' + ISNULL(CONVERT(varchar(300), d.pdg_descr), '')
                 ELSE ISNULL(RTRIM(c.cid_nome), CONVERT(varchar(300), d.pdg_descr)) END, 300),
       CASE WHEN ISNULL(RTRIM(d.pdg_cid), '') IN ('', '999') THEN NULL ELSE RTRIM(d.pdg_cid) END,
       CASE WHEN d.pdg_stat = 'A' THEN 'ATIVO' ELSE 'STATUS ' + ISNULL(d.pdg_stat, '?') END,
       CASE WHEN d.pdg_hsp > 0 THEN 'INTERNAÇÃO ' + CONVERT(varchar(12), d.pdg_hsp) END,
       LEFT(CONVERT(varchar(max), d.pdg_descr), @max_chars)
  FROM pdg d
  {CidApply("d.pdg_cid", "c")}
 WHERE d.pdg_pac = @pac_reg;

/* 2. Atendimentos (OS) do recorte. No histórico, as @max_os mais recentes */
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, tipo_atendimento, setor, cid, status, referencia)
SELECT TOP (@max_os) o.osm_dthr, 1, 'HISTORICO DE ATENDIMENTOS', 'ATENDIMENTO',
       'OS ' + RTRIM(CONVERT(varchar(20), o.osm_serie)) + '/' + CONVERT(varchar(12), o.osm_num),
       LEFT({Atend("o.osm_atend")}, 40),
       LEFT(s.str_nome, 100),
       LEFT(NULLIF(RTRIM(o.osm_cid_cod), '') + ISNULL(' - ' + RTRIM(c.cid_nome), ''), 250),
       CASE WHEN EXISTS     (SELECT 1 FROM smm m WHERE m.smm_osm_serie = o.osm_serie AND m.smm_osm = o.osm_num)
             AND NOT EXISTS (SELECT 1 FROM smm m WHERE m.smm_osm_serie = o.osm_serie AND m.smm_osm = o.osm_num
                                                   AND ISNULL(m.smm_exec, '') <> 'C')
            THEN 'OS CANCELADA' END,
       CASE WHEN o.osm_hsp_num > 0 THEN 'INTERNAÇÃO ' + CONVERT(varchar(12), o.osm_hsp_num) END
  FROM osm o
  LEFT JOIN str s ON s.str_cod = o.osm_str
  {CidApply("o.osm_cid_cod", "c")}
 WHERE o.osm_pac = @pac_reg
   AND {InScope("o.osm_hsp_num", "o.osm_dthr")}
 ORDER BY o.osm_dthr DESC;

/* 2b. Fora do recorte: só os CIDs, agrupados (base para o HPP sem pesar) */
IF @contexto = 1
    INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, cid, status)
    SELECT g.ultimo, 1,
           CASE WHEN @todos = 1 THEN 'HPP (CIDS DE TODOS OS ATENDIMENTOS)' ELSE 'HPP (OUTROS ATENDIMENTOS)' END,
           'CID EM ATENDIMENTOS',
           LEFT(ISNULL(RTRIM(c.cid_nome), ''), 300), g.cod,
           CONVERT(varchar(12), g.qtd) + ' ATENDIMENTO(S) ENTRE ' + CONVERT(varchar(10), g.primeiro, 103)
             + ' E ' + CONVERT(varchar(10), g.ultimo, 103)
      FROM (SELECT RTRIM(o.osm_cid_cod) AS cod, COUNT(*) AS qtd,
                   MIN(o.osm_dthr) AS primeiro, MAX(o.osm_dthr) AS ultimo
              FROM osm o
             WHERE o.osm_pac = @pac_reg
               AND (@todos = 1 OR {ScopeFlag("o.osm_hsp_num", "o.osm_dthr")} = 0)
               AND ISNULL(RTRIM(o.osm_cid_cod), '') NOT IN ('', '999')
             GROUP BY RTRIM(o.osm_cid_cod)) g
      {CidApply("g.cod", "c")};

/* 3. HSP: o(s) do recorte, as internações (HPP) e os abertos. No histórico, todos */
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, setor, status, referencia, conteudo)
SELECT h.hsp_dthre, 2,
       CASE WHEN @todos = 0 AND h.hsp_num IN (@hsp1, @hsp2)
                 THEN CASE WHEN h.hsp_trat_int = 'I' THEN 'RECORTE DETALHADO: INTERNACAO'
                           ELSE 'RECORTE DETALHADO: PS/TRATAMENTO (NAO E INTERNACAO)' END
            WHEN h.hsp_stat = 'A' AND h.hsp_trat_int = 'I' THEN 'INTERNACAO ABERTA'
            WHEN h.hsp_stat = 'A'                          THEN 'ATENDIMENTO ABERTO (NAO E INTERNACAO)'
            WHEN h.hsp_trat_int = 'I'                      THEN 'HPP (INTERNACAO ANTERIOR)'
            ELSE 'HPP (ATENDIMENTO ANTERIOR)' END,
       CASE WHEN h.hsp_trat_int = 'I' THEN 'INTERNAÇÃO' ELSE 'ATENDIMENTO/TRATAMENTO (NÃO É INTERNAÇÃO)' END,
       LEFT(RTRIM(k.smk_nome), 300),
       LEFT(s.str_nome, 100),
       CASE WHEN h.hsp_stat = 'A' THEN 'EM ANDAMENTO (SEM ALTA)'
            ELSE 'ALTA EM ' + ISNULL(CONVERT(varchar(10), h.hsp_dthra, 103) + ' '
                                   + CONVERT(varchar(5), h.hsp_dthra, 108), '?') END,
       'REGISTRO ' + CONVERT(varchar(12), h.hsp_num),
       CASE WHEN h.hsp_stat = 'A' THEN 'LOCAL/LEITO: ' + ISNULL(RTRIM(CONVERT(varchar(30), h.hsp_loc)), '-') END
  FROM hsp h
  LEFT JOIN smk k ON k.smk_tipo = h.hsp_smk_tipo AND k.smk_cod = h.hsp_proc1
  LEFT JOIN str s ON s.str_cod  = h.hsp_str_cod
 WHERE h.hsp_pac = @pac_reg
   AND (   h.hsp_num IN (@hsp1, @hsp2)
        OR (@contexto = 1 AND (h.hsp_trat_int = 'I' OR h.hsp_stat = 'A' OR @todos = 1)));

/* 3b. Internações em outros hospitais (informadas no PEP) */
IF @contexto = 1
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, setor, status)
SELECT x.hie_dthr_ini, 2, 'HPP (INTERNACAO EXTERNA)', 'INTERNAÇÃO EXTERNA',
       LEFT(ISNULL(NULLIF(RTRIM(x.hie_proc), ''), 'INTERNAÇÃO EXTERNA'), 300),
       LEFT(e.emp_nome_fantasia, 100),
       CASE WHEN x.hie_dthr_fim IS NOT NULL THEN 'ATÉ ' + CONVERT(varchar(10), x.hie_dthr_fim, 103) END
  FROM hie x
  LEFT JOIN emp e ON e.emp_cod = x.hie_emp_cod
 WHERE x.hie_pac_reg = @pac_reg;

/* 4. Cirurgias (contexto: todas, uma linha cada) */
IF @contexto = 1
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, cid, referencia)
SELECT r.rci_dthr_ini, 3, 'HPP / CIRURGIAS', 'CIRURGIA',
       LEFT(RTRIM(k.smk_nome), 300),
       RTRIM(o.osm_cid_cod),
       CASE WHEN r.rci_hsp_num > 0 THEN 'INTERNAÇÃO ' + CONVERT(varchar(12), r.rci_hsp_num) END
  FROM rci r
  JOIN smk k      ON k.smk_tipo = r.rci_smk_tipo AND k.smk_cod = r.rci_smk_cod
  LEFT JOIN osm o ON o.osm_serie = r.rci_osm_serie AND o.osm_num = r.rci_osm_num
 WHERE r.rci_pac_reg = @pac_reg
   AND r.rci_serie = r.rci_rci_serie
   AND r.rci_num   = r.rci_rci_num;

/* 5. Registros clínicos e resultados de exames do recorte (lê a rcl UMA vez).
      Do mais recente para o mais antigo: no histórico, para nas @max_rcl linhas. */
INSERT #rcl (rcl_pac, rcl_tpcod, rcl_cod, rcl_dthr, rcl_stat, rcl_conclusao,
             rcl_osm_serie, rcl_osm, rcl_smm, rcl_hsp, vlr_result, smk_nome, smk_ind_sigiloso,
             ind_dicom, ctf_nome, ctf_categ, osm_str, osm_atend, osm_cid_cod, smm_dthr_lanc, txt)
SELECT TOP (@max_rcl)
       r.rcl_pac, r.rcl_tpcod, r.rcl_cod, r.rcl_dthr, r.rcl_stat, r.rcl_conclusao,
       r.rcl_osm_serie, r.rcl_osm, r.rcl_smm, r.rcl_hsp,
       LEFT(NULLIF(RTRIM(r.rcl_vlr_result), ''), 500),
       k.smk_nome, k.smk_ind_sigiloso,
       LEFT(RTRIM(ISNULL(k.smk_ind_dicom, 'N')), 5),
       c.ctf_nome, c.ctf_categ,
       o.osm_str, o.osm_atend, o.osm_cid_cod,
       m.smm_dthr_lanc,
       LEFT(CAST(r.rcl_txt AS varchar(max)), @max_bruto)
  FROM rcl r
  JOIN smk k      ON k.smk_tipo = r.rcl_tpcod AND k.smk_cod = r.rcl_cod
  LEFT JOIN ctf c ON c.ctf_tipo = k.smk_tipo  AND c.ctf_cod = k.smk_ctf
  LEFT JOIN osm o ON o.osm_serie = r.rcl_osm_serie AND o.osm_num = r.rcl_osm
  LEFT JOIN smm m ON m.smm_osm_serie = r.rcl_osm_serie AND m.smm_osm = r.rcl_osm AND m.smm_num = r.rcl_smm
 WHERE r.rcl_pac   = @pac_reg
   AND r.rcl_tpcod = 'S'
   AND r.rcl_cod  <> 'ANT'
   AND ISNULL(r.rcl_stat, '') <> 'C'
   AND r.rcl_del_dthr IS NULL
   AND {InScope("r.rcl_hsp", "r.rcl_dthr")}
 ORDER BY r.rcl_dthr DESC;

INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, tipo_atendimento, setor, cid,
              status, referencia, conteudo, rcl_id, bruto)
SELECT r.rcl_dthr,
       CASE WHEN r.ctf_categ = 'E' THEN 5 ELSE 4 END,
       CASE WHEN r.ctf_categ = 'E' AND r.ind_dicom <> 'N' THEN 'EXAMES COMPLEMENTARES (IMAGEM/LAUDO)'
            WHEN r.ctf_categ = 'E'                       THEN 'EXAMES LABORATORIAIS / OUTROS EXAMES'
            ELSE 'REGISTRO CLINICO / EVOLUCAO' END,
       CASE WHEN r.ctf_categ = 'E' THEN 'RESULTADO DE EXAME' ELSE 'REGISTRO CLÍNICO' END,
       LEFT(RTRIM(r.smk_nome) + ISNULL(' [' + RTRIM(r.ctf_nome) + ']', ''), 300),
       LEFT({Atend("r.osm_atend")}, 40),
       LEFT(s.str_nome, 100),
       RTRIM(r.osm_cid_cod),
       LEFT(CASE WHEN r.rcl_stat IN ('A', 'P') THEN 'PENDENTE (SEM LAUDO LIBERADO)'
                 WHEN r.rcl_stat = 'L' THEN 'LIBERADO'
                 WHEN r.rcl_stat = 'I' THEN 'IMPRESSO'
                 WHEN r.rcl_stat = 'E' THEN 'EXECUTADO'
                 ELSE ISNULL(r.rcl_stat, '') END
            + CASE r.rcl_conclusao WHEN 'N' THEN ' | NORMAL' WHEN 'A' THEN ' | ALTERADO' ELSE '' END
            + CASE WHEN r.smk_ind_sigiloso = 'S' THEN ' | SIGILOSO' ELSE '' END, 120),
       LEFT(CASE WHEN r.rcl_osm IS NOT NULL
                 THEN 'OS ' + RTRIM(CONVERT(varchar(20), r.rcl_osm_serie)) + '/' + CONVERT(varchar(12), r.rcl_osm)
                 ELSE '' END
          + CASE WHEN r.rcl_hsp > 0 THEN ' | INTERNAÇÃO ' + CONVERT(varchar(12), r.rcl_hsp) ELSE '' END
          + CASE WHEN r.smm_dthr_lanc IS NOT NULL AND r.ctf_categ = 'E'
                 THEN ' | SOLICITADO EM ' + CONVERT(varchar(10), r.smm_dthr_lanc, 103) ELSE '' END, 120),
       CASE WHEN r.smk_ind_sigiloso = 'S' AND @sigilosos = 0
            THEN 'EXAME SIGILOSO: CONTEÚDO NÃO ENVIADO (CONSULTAR NO SISTEMA).'
            ELSE CASE WHEN r.ctf_categ = 'E' THEN ISNULL('RESULTADO: ' + r.vlr_result + CHAR(10), '') ELSE '' END
                 + ISNULL(r.txt, '') END,
       r.id,
       CASE WHEN r.smk_ind_sigiloso = 'S' AND @sigilosos = 0 THEN 0 ELSE 1 END
  FROM #rcl r
  LEFT JOIN str s ON s.str_cod = r.osm_str;

/* 6. Exames solicitados que ainda não têm resultado.
      No recorte; no histórico, só os dos últimos 30 dias (pendência antiga é ruído). */
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, tipo_atendimento, setor, cid, status, referencia)
SELECT ISNULL(m.smm_dthr_lanc, o.osm_dthr), 6,
       CASE WHEN RTRIM(ISNULL(k.smk_ind_dicom, 'N')) <> 'N'
            THEN 'EXAMES COMPLEMENTARES (IMAGEM/LAUDO)'
            ELSE 'EXAMES LABORATORIAIS / OUTROS EXAMES' END,
       'EXAME SOLICITADO (SEM RESULTADO NO SISTEMA)',
       LEFT(RTRIM(k.smk_nome) + ISNULL(' [' + RTRIM(c.ctf_nome) + ']', ''), 300),
       LEFT({Atend("o.osm_atend")}, 40),
       LEFT(s.str_nome, 100),
       RTRIM(o.osm_cid_cod),
       'AGUARDANDO RESULTADO',
       'OS ' + RTRIM(CONVERT(varchar(20), o.osm_serie)) + '/' + CONVERT(varchar(12), o.osm_num)
         + CASE WHEN o.osm_hsp_num > 0 THEN ' | INTERNAÇÃO ' + CONVERT(varchar(12), o.osm_hsp_num) ELSE '' END
  FROM osm o
  JOIN smm m      ON m.smm_osm_serie = o.osm_serie AND m.smm_osm = o.osm_num
  JOIN smk k      ON k.smk_tipo = m.smm_tpcod AND k.smk_cod = m.smm_cod
  JOIN ctf c      ON c.ctf_tipo = k.smk_tipo  AND c.ctf_cod = k.smk_ctf
  LEFT JOIN str s ON s.str_cod  = o.osm_str
 WHERE o.osm_pac = @pac_reg
   AND m.smm_tpcod = 'S'
   AND ISNULL(m.smm_exec, '') <> 'C'
   AND c.ctf_categ = 'E'
   AND (   (@todos = 0 AND {ScopeFlag("o.osm_hsp_num", "o.osm_dthr")} = 1)
        OR (@todos = 1 AND o.osm_dthr >= DATEADD(day, -30, GETDATE())))
   AND NOT EXISTS (SELECT 1 FROM #rcl t
                    WHERE t.rcl_osm_serie = m.smm_osm_serie
                      AND t.rcl_osm       = m.smm_osm
                      AND t.rcl_smm       = m.smm_num);

/* 7. Pedidos de exame do PEP (inclui exames externos informados) */
INSERT #hist (data_hora, ordem, secao, tipo_evento, descricao, setor, cid, status, referencia, conteudo)
SELECT TOP (@max_os) p.pex_dthr, 6,
       CASE WHEN e.exm_nome LIKE 'CONS%' THEN 'ENCAMINHAMENTOS / CONSULTAS' ELSE 'EXAMES SOLICITADOS (PEP)' END,
       CASE WHEN p.pex_ind_ass = 'I'      THEN 'EXAME REALIZADO (INFORMADO/EXTERNO)'
            WHEN p.pex_ind_cirurgia = 'S' THEN 'SOLICITAÇÃO DE INTERNAÇÃO/CIRURGIA'
            ELSE 'PEDIDO DE EXAME' END,
       LEFT(RTRIM(e.exm_nome), 300),
       LEFT(CASE WHEN p.pex_ind_ass = 'I' THEN p.pex_empnome_exec END, 100),
       RTRIM(p.pex_cid),
       CASE WHEN x.exs_resultado_dthr_realiza IS NOT NULL
            THEN 'REALIZADO EM ' + CONVERT(varchar(10), x.exs_resultado_dthr_realiza, 103) END,
       CASE WHEN p.pex_hsp > 0 THEN 'INTERNAÇÃO ' + CONVERT(varchar(12), p.pex_hsp) END,
       LEFT(CONVERT(varchar(max), x.exs_resultado), @max_chars)
  FROM pex p
  JOIN exs x ON x.exs_pex_pac = p.pex_pac AND x.exs_pex_dthr = p.pex_dthr
  JOIN exm e ON e.exm_cod = x.exs_exm_cod
 WHERE p.pex_pac = @pac_reg
   AND p.pex_del_dthr IS NULL
   AND {InScope("p.pex_hsp", "p.pex_dthr")}
 ORDER BY p.pex_dthr DESC;

SELECT data_hora, ordem, secao, tipo_evento, descricao, tipo_atendimento, setor, cid,
       status, referencia, conteudo, rcl_id, bruto
  FROM #hist
 ORDER BY data_hora, ordem;
""";

    /// <summary>
    /// Prescrições do recorte (no histórico, as @max_apm mais recentes) e, se @receitas = 1,
    /// as receitas desde @receitas_desde (base para o MCU).
    /// Só as colunas usadas (antes era psc.*, com vários campos de 4099 caracteres).
    /// psc_txt é o texto do item como o SMART mostra na tela da prescrição.
    /// </summary>
    public static readonly string Prescriptions = $"""
SET NOCOUNT ON;
SELECT a.apm_dthr AS x_dthr, a.apm_tipo AS x_tipo, a.apm_hsp AS x_hsp, a.apm_num AS x_num,
       RTRIM(ad.adp_nome) AS x_nome,
       LEFT(RTRIM(CONVERT(varchar(max), i.psc_txt)), 400) AS x_txt,
       i.psc_stat AS x_stat,
       i.psc_dose, ISNULL(RTRIM(b.bun_abrev), i.psc_unid) AS psc_unid, i.psc_via, i.psc_uso, i.psc_qtd,
       RTRIM(i.psc_obs2) AS psc_obs
  FROM (SELECT t.apm_pac, t.apm_hsp, t.apm_num, t.apm_dthr, t.apm_tipo
          FROM (SELECT TOP (@max_apm) a.apm_pac, a.apm_hsp, a.apm_num, a.apm_dthr, a.apm_tipo
                  FROM apm a
                 WHERE a.apm_pac = @pac_reg
                   AND {InScope("a.apm_hsp", "a.apm_dthr")}
                 ORDER BY a.apm_dthr DESC) t
        UNION
        SELECT a.apm_pac, a.apm_hsp, a.apm_num, a.apm_dthr, a.apm_tipo
          FROM apm a
         WHERE a.apm_pac = @pac_reg
           AND @receitas = 1
           AND a.apm_tipo = 'A'
           AND a.apm_dthr >= @receitas_desde) a
  JOIN psc i  ON i.psc_pac = a.apm_pac AND i.psc_hsp = a.apm_hsp AND i.psc_apm = a.apm_num
  JOIN adp ad ON ad.adp_tipo = i.psc_tip AND ad.adp_cod = i.psc_adp
  LEFT JOIN bun b ON b.bun_cod = i.psc_unid
 ORDER BY a.apm_dthr, a.apm_num;
""";

    /// <summary>
    /// Últimos atendimentos: HSPs e dias de atendimento ambulatorial (OS, registro
    /// clínico ou receita sem HSP, fora da janela de qualquer HSP). Mais recente primeiro.
    /// A janela de um PS/tratamento aberto vai só até 2 dias depois da abertura, para
    /// um tratamento esquecido aberto não "engolir" as consultas seguintes.
    /// </summary>
    public const string Attendances = """
SET NOCOUNT ON;
SELECT TOP 4 x.tipo, x.num, x.ini, x.fim, x.stat, x.trat_int
  FROM (
        SELECT 'H' AS tipo, h.hsp_num AS num, h.hsp_dthre AS ini, h.hsp_dthra AS fim,
               h.hsp_stat AS stat, h.hsp_trat_int AS trat_int
          FROM hsp h
         WHERE h.hsp_pac = @pac AND h.hsp_dthre IS NOT NULL
        UNION ALL
        SELECT 'D', NULL, d.dia, NULL, NULL, NULL
          FROM (SELECT DATEADD(day, DATEDIFF(day, 0, o.osm_dthr), 0) AS dia
                  FROM osm o
                 WHERE o.osm_pac = @pac AND ISNULL(o.osm_hsp_num, 0) = 0 AND o.osm_dthr IS NOT NULL
                   AND NOT (    EXISTS (SELECT 1 FROM smm m WHERE m.smm_osm_serie = o.osm_serie AND m.smm_osm = o.osm_num)
                            AND NOT EXISTS (SELECT 1 FROM smm m WHERE m.smm_osm_serie = o.osm_serie AND m.smm_osm = o.osm_num
                                                                   AND ISNULL(m.smm_exec, '') <> 'C'))
                UNION
                SELECT DATEADD(day, DATEDIFF(day, 0, r.rcl_dthr), 0)
                  FROM rcl r
                 WHERE r.rcl_pac = @pac AND ISNULL(r.rcl_hsp, 0) = 0 AND r.rcl_dthr IS NOT NULL
                   AND r.rcl_tpcod = 'S' AND r.rcl_cod <> 'ANT'
                   AND r.rcl_del_dthr IS NULL AND ISNULL(r.rcl_stat, '') <> 'C'
                UNION
                SELECT DATEADD(day, DATEDIFF(day, 0, a.apm_dthr), 0)
                  FROM apm a
                 WHERE a.apm_pac = @pac AND ISNULL(a.apm_hsp, 0) = 0 AND a.apm_dthr IS NOT NULL) d
         WHERE NOT EXISTS (SELECT 1 FROM hsp h
                            WHERE h.hsp_pac = @pac
                              AND h.hsp_dthre IS NOT NULL
                              AND d.dia >= DATEADD(day, DATEDIFF(day, 0, h.hsp_dthre), 0)
                              AND d.dia <= CASE WHEN h.hsp_dthra IS NOT NULL THEN h.hsp_dthra
                                                WHEN h.hsp_stat = 'A' AND h.hsp_trat_int = 'I' THEN GETDATE()
                                                ELSE DATEADD(day, 2, h.hsp_dthre) END)
       ) x
 ORDER BY x.ini DESC, x.num DESC;
""";

    /// <summary>Junta #rcl com a linha original da rcl (casando também OS e item).</summary>
    public const string RclJoin = """

  FROM #rcl t
  JOIN rcl r ON r.rcl_pac   = t.rcl_pac
            AND r.rcl_tpcod = t.rcl_tpcod
            AND r.rcl_cod   = t.rcl_cod
            AND r.rcl_dthr  = t.rcl_dthr
            AND (r.rcl_osm_serie = t.rcl_osm_serie OR (r.rcl_osm_serie IS NULL AND t.rcl_osm_serie IS NULL))
            AND (r.rcl_osm       = t.rcl_osm       OR (r.rcl_osm       IS NULL AND t.rcl_osm       IS NULL))
            AND (r.rcl_smm       = t.rcl_smm       OR (r.rcl_smm       IS NULL AND t.rcl_smm       IS NULL))
            AND r.rcl_del_dthr IS NULL
""";

    private const string RtfJoin = """
  FROM #rcl t
  JOIN rcl r ON r.rcl_pac   = t.rcl_pac
            AND r.rcl_tpcod = t.rcl_tpcod
            AND r.rcl_cod   = t.rcl_cod
            AND r.rcl_dthr  = t.rcl_dthr
            AND (r.rcl_osm_serie = t.rcl_osm_serie OR (r.rcl_osm_serie IS NULL AND t.rcl_osm_serie IS NULL))
            AND (r.rcl_osm       = t.rcl_osm       OR (r.rcl_osm       IS NULL AND t.rcl_osm       IS NULL))
            AND (r.rcl_smm       = t.rcl_smm       OR (r.rcl_smm       IS NULL AND t.rcl_smm       IS NULL))
            AND r.rcl_del_dthr IS NULL
            AND ISNULL(r.rcl_stat, '') <> 'C'
 WHERE ISNULL(DATALENGTH(t.txt), 0) = 0
   AND (ISNULL(t.smk_ind_sigiloso, '') <> 'S' OR @sigilosos = 1)
   AND r.rcl_laudo_rtf IS NOT NULL
""";

    /// <summary>
    /// Laudo RTF cru (sem CAST) só dos exames sem texto; convertido no PC.
    /// <paramref name="idList"/>: ids da #rcl (inteiros, separados por vírgula) que ficaram no recorte.
    /// </summary>
    public static string Rtf(string idList) => $"""
SET NOCOUNT ON;
SELECT t.id, r.rcl_laudo_rtf
{RtfJoin}
   AND t.id IN ({idList})
   AND DATALENGTH(r.rcl_laudo_rtf) <= @max_rtf;

SELECT t.id
{RtfJoin}
   AND t.id IN ({idList})
   AND DATALENGTH(r.rcl_laudo_rtf) > @max_rtf;
""";

    public const string Cleanup = """
IF OBJECT_ID('tempdb..#rcl')  IS NOT NULL DROP TABLE #rcl;
IF OBJECT_ID('tempdb..#hist') IS NOT NULL DROP TABLE #hist;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
SET LOCK_TIMEOUT -1;
""";
}
