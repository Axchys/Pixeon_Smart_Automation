// SmartCpg - baixa as notas fiscais das compras do Mercado Livre, descobre quais ainda não estão no
// PIXEON SMART e lança essas (Tesouraria > Lançamentos de Compromissos a Pagar), no mesmo padrão do lançamento feito à mão na tela
// (vídeo de 16/11/2026) e sem pular as regras que a tela aplica. Junta o smart_cpg.py e o
// ml_notas_compras.py num programa só.
//
// SÓ RODA NO BANCO DE TESTE (smart_hml). A conexão vem do Smart.ini (o mesmo arquivo do Smart).
// Se o Smart.ini apontar para outro banco, o programa para antes de conectar; depois de
// conectar, confere de novo o nome do banco.
//
// FLUXO EM 3 PASSOS
//   1) Simulação + conferência (só LÊ o banco, não grava nem trava nada):
//          SmartCpg.exe --usuario SEU_LOGIN
//      Baixa as notas do Mercado Livre (usa o ml_tokens.json da pasta do .exe ou de Downloads),
//      separa as que já estão no Smart, monta cada compromisso, confere cada coluna
//      contra a estrutura das tabelas e gera conferencia_AAAAMMDD_HHMMSS.xlsx (+ um .json com o
//      mesmo nome, que o passo 3 usa; não apague).
//   2) Uma pessoa abre a planilha, confere e corrige CFO, setor, conta corrente, Obs.,
//      competência e 1º vencimento, e põe S na coluna CONFIRMA das notas que podem ser lançadas
//      (e S em ORÇAMENTO OK, quando o Smart controla orçamento).
//   3) Gravação, só das notas com S, com o MESMO --usuario da simulação:
//          SmartCpg.exe --gravar --conferencia conferencia_....xlsx --usuario SEU_LOGIN
//      Antes de gravar, confere de novo cada nota contra o XML e o PDF da simulação (se o arquivo
//      mudou, pula). Os compromissos ficam REGISTRADOS e NÃO AUTORIZADOS, em nome de quem rodou.
//      A autorização continua sendo feita no Smart por quem tem a função de autorizar.
//   3b) Alternativa pelo caminho oficial da Pixeon (quem grava é a própria PBL do Smart):
//          SmartCpg.exe --arquivo-importacao --conferencia conferencia_....xlsx --usuario SEU_LOGIN
//      Gera o .txt da tela Importar Lançamentos + a lista do que completar à mão depois.
//
// O QUE É GRAVADO EM CADA COMPROMISSO (o mesmo que a tela grava)
//   cpg      Duplicata - Nota Fiscal; credor pelo CNPJ da NF; doc; emissão; competência; Obs.;
//            Id / banco / tipo de pagamento do padrão; usuário = --usuario; sem autorizante.
//   ipg      parcela(s) com vencimento na fatura do cartão, status Registrado.
//   mcc      classificação 100% (CFO / setor / conta corrente), conta contábil da CFO.
//   img      PDF da nota anexado (o do Mercado Livre, um posto à mão ou um DANFE simplificado
//   img_cpg  gerado do XML), igual ao botão "Arq..." da tela.
//   aud      registro de auditoria da inclusão (função PAD 121), no formato da tela, com a marca
//            "[via smart_cpg usuário_windows@máquina]" quando cabe no texto.
//   Numeração pelo contador do Smart (tabela CNT), como a tela. As demais colunas seguem o que a
//   tela gravou nos últimos compromissos. Coluna que o programa não consegue explicar faz ele
//   PARAR até alguém dizer a regra em Config.ColunasRegra (ou no SmartCpg.config.json).
//
// USO
//   SmartCpg.exe --inspecionar --usuario SEU_LOGIN     confere tudo, não grava
//   SmartCpg.exe --usuario SEU_LOGIN                   simula + planilha (30 dias)
//   SmartCpg.exe --usuario SEU_LOGIN --dias 60
//   SmartCpg.exe --usuario SEU_LOGIN --compras notas_ml\20261117\compras.json
//   SmartCpg.exe --usuario SEU_LOGIN --xmls C:\pasta_xmls --xmls-cartao 1
//   SmartCpg.exe --so-baixar --dias 60               só baixa as notas (não mexe no Smart)
//   SmartCpg.exe --gravar --conferencia conferencia_20261117_183000.xlsx --usuario SEU_LOGIN
//   SmartCpg.exe --arquivo-importacao --conferencia conferencia_20261117_183000.xlsx --usuario SEU_LOGIN
//
// Compila de dois jeitos:
//   a) .NET Framework 4.8 (não precisa instalar nada): rode compilar_smartcpg.bat
//   b) Visual Studio com .NET 8/9/10: cole tudo no Program.cs de um projeto de Console novo e
//      instale os pacotes NuGet Microsoft.Data.SqlClient e System.Security.Cryptography.Xml
//      (botão direito no projeto > Gerenciar Pacotes do NuGet > Procurar).
// Os arquivos (conferência, relatórios, lancados_smart.json) ficam na pasta do .exe.
// Escrito em C# 5 para funcionar também no compilador antigo que vem no Windows.

#if NETCOREAPP
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8605, 8618, 8619, 8620, 8625, 8629, 8714, SYSLIB0014, SYSLIB0057
#endif
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
#if NETCOREAPP
using Microsoft.Data.SqlClient;
#else
using System.Data.SqlClient;
#endif
using Linha = System.Collections.Generic.Dictionary<string, object>;

namespace SmartCpg
{
    // ================================================================ CONFIGURAÇÃO
    // Tudo aqui pode ser mudado no código. O que tem nome entre aspas no comentário também pode
    // ser mudado sem recompilar, num arquivo SmartCpg.config.json na pasta do .exe, ex.:
    //   { "contadores": { "aud": "AUD" }, "colunas_regra": { "cpg.cpg_xxx": "nulo" }, "llm": { "ativo": false } }
    // O banco permitido (smart_hml) só muda no código.
    class RegraContador
    {
        public string Tipo;
        public bool SerieFixa;
        public object Serie;
        public RegraContador(string tipo) { Tipo = tipo; }
        public RegraContador(string tipo, object serie) { Tipo = tipo; SerieFixa = true; Serie = serie; }
        public override string ToString() { return SerieFixa ? "(" + Tipo + ", " + U.Repr(Serie) + ")" : Tipo; }
    }

    class Fixo
    {
        public string Campo, Descricao, Tabela, Cod, Descr;
        public object Codigo;
        public bool TemCodigo;
        public static Fixo PorDescricao(string campo, string descricao, string tabela, string cod, string descr)
        {
            return new Fixo { Campo = campo, Descricao = descricao, Tabela = tabela, Cod = cod, Descr = descr };
        }
        public static Fixo PorCodigo(string campo, object codigo)
        {
            return new Fixo { Campo = campo, Codigo = codigo, TemCodigo = true };
        }
    }

    static class Config
    {
        // Conexão: lida do Smart.ini ([SMART] ServerName, LogId, LogPass, DataBase), o mesmo arquivo
        // do Smart. null = procura na variável SMART_INI, na pasta do .exe, em C:\Smart e em
        // C:\Smart\Aplic12. A senha pode vir da variável SMART_SQL_SENHA.   "smart_ini"
        public static string SmartIni = null;
        // O programa SÓ roda neste banco (o de teste). Se o Smart.ini apontar para outro, para.
        // Banco onde o programa pode rodar. Só muda pelo código ou por --liberar-banco NOME
        // (o aplicativo de janela só passa isso depois de a pessoa digitar o nome do banco).
        public static string BancoPermitido = "smart_hml";

        // Conexão informada no aplicativo (se vazia, usa o Smart.ini).   "sql": {"servidor", "banco", "usuario", "senha"}
        public static string SqlServidor, SqlBanco, SqlUsuario, SqlSenha;
        // criptografia da conexão: "tentar" (usa se o servidor aceitar), "sim" ou "nao"   "criptografia"
        public static string Criptografia = "tentar";

        // compromisso que serve de padrão (lançado pela tela, só registrado, sem baixa)   "modelo"
        public static string Modelo = "";      // vazio = procura um modelo sozinho

        // CFO do compromisso que serve de modelo (compra no cartão).   "modelo_cfo"
        public static string ModeloCfo = "161";
        // Data de pagamento da parcela no fim de semana vai para a segunda (vencimento fica). "pagamento_dia_util"
        public static bool PgtoDiaUtil = true;

        // Troca um campo forçado: só dígitos = código; senão, descrição procurada na tabela.
        static void TrocarFixo(string campo, object v, string tabela, string cod, string descr)
        {
            Fixos.RemoveAll(f => f.Campo == campo);
            string t = (U.S(v) ?? "").Trim();
            if (t == "") return;                                          // vazio = não força (vem do modelo)
            if (tabela == null || Regex.IsMatch(t, @"^\d+$")) Fixos.Add(Fixo.PorCodigo(campo, Regex.IsMatch(t, @"^\d+$") && campo != "cpg_ccr_banco" ? (object)long.Parse(t) : t));
            else Fixos.Add(Fixo.PorDescricao(campo, t, tabela, cod, descr));
        }

        // Campos forçados em todo lançamento (código ou descrição buscada na tabela).
        // Para outro hospital: "cartao_id" (campo Id. da tela, tabela CPI), "forma_pagamento" (TPG),
        // "pagamento" (campo Pag.) e "conta_bancaria" (cpg_ccr_banco) no SmartCpg.config.json.
        public static readonly List<Fixo> Fixos = new List<Fixo> {
            Fixo.PorDescricao("cpg_cpi_cod", "COMPRAS CARTAO BB", "cpi", "cpi_cod", "cpi_descr"),
            Fixo.PorDescricao("cpg_tpg_cod", "TRANSFERENCIA", "tpg", "tpg_cod", "tpg_descr"),
            Fixo.PorCodigo("cpg_pagamento", 1),          // BANCO DO BRASIL
            Fixo.PorCodigo("cpg_ccr_banco", "107"),      // BANCO DO BRASIL XXXX
        };

        // CNPJ do hospital (destinatário das NFs). Notas para outro CNPJ são puladas.   "cnpj_hospital"
        public static string CnpjHospital = "";   // obrigatório: vem do SmartCpg.config.json

        // Obs. sem IA = prefixo + descrição resumida do 1º produto da NF   "obs_prefixo"
        public static string ObsPrefixo = "MAT/MED-COMPRA DE ";

        // Cartão: dia do vencimento da fatura e dia em que a fatura fecha. Compra até o
        // fechamento -> vence no mês seguinte; depois -> 2 meses. null = sempre no mês seguinte.
        // "cartao_dia_vencimento", "cartao_dia_fechamento"
        public static int CartaoDiaVencimento = 10;
        public static int? CartaoDiaFechamento = null;

        // Setor e conta corrente da classificação de toda compra do cartão (126.8968 do vídeo e
        // 126.1803: setor 999, conta 12 ESTOQUE). null = o mais usado com a CFO no histórico.
        // Dá para trocar nota a nota na planilha.   "setor_padrao", "conta_padrao"
        public static string SetorPadrao = "999";
        public static string ContaPadrao = "12";

        // Formas de pagamento do Mercado Livre lançadas como COMPRAS CARTAO BB (vencimento na fatura).
        // account_money = saldo Mercado Pago: lançado igual ao cartão (como a NF 7548 do vídeo).   "formas_como_cartao"
        public static readonly List<string> FormasComoCartao = new List<string> { "credit_card", "account_money" };

        // Competência: null = descobre pelo histórico; "E" = mês da emissão; "R" = mês do registro.
        // "competencia"
        public static string Competencia = null;

        // Contadores da tabela CNT (os mesmos que a tela usa).
        //   new RegraContador("TIPO")          -> cnt_tipo = TIPO e cnt_serie = série da linha
        //   new RegraContador("TIPO", serie)   -> série fixa
        // img/aud: null = a coluna tem que ser IDENTITY; se não for, o programa para e o
        // --inspecionar mostra qual contador a tela usa.   "contadores": {"aud": "AUD"} ou {"img.img_cod": ["IMG", 0]}
        public static readonly Dictionary<string, RegraContador> Contadores = new Dictionary<string, RegraContador> {
            { "cpg.cpg_num", new RegraContador("CPG") },
            { "mcc.mcc_lote", new RegraContador("MCC") },
            { "img.img_cod", new RegraContador("IMG", 0) },   // CNT IMG série 0 (inspeção de 18/11/2026)
            { "aud", new RegraContador("AUD") },              // CNT AUD por série (aud_serie = ano-1900 = 126), produção 19/11/2026
        };

        // origem da classificação (mcc_proced). null = a mais usada na Tesouraria.   "mcc_proced"
        public static string MccProced = null;

        // função de auditoria da tela de compromissos (tabela PAD)   "funcao_auditoria"
        public static int FuncaoAuditoria = 121;

        // Colunas de retenção no cadastro do fornecedor (EMP) que devem ser ignoradas.
        // "emp_colunas_imposto_ignorar"
        public static readonly List<string> EmpColunasImpostoIgnorar = new List<string>();

        // Tempo máximo esperando uma trava do banco (ms).   "lock_timeout_ms"
        public static int LockTimeoutMs = 5000;

        // Contador da CNT atrasado: false = para e avisa; true = pula para o maior + 1 e corrige.
        // "acertar_contador"
        public static bool AcertarContador = false;

        // Tabelas que a tela grava junto com o compromisso e que o programa NÃO grava.
        // {"tabela": "por que pode ignorar"}   "tabelas_ligadas_ignorar"
        public static readonly Dictionary<string, string> TabelasLigadasIgnorar = new Dictionary<string, string>();

        // Colunas que o programa não sabe preencher: "modelo" = copia do modelo; "nulo" = vazio.
        // Vale ANTES do padrão aprendido da tela.   Ex.: { "cpg.cpg_exp_contab", "modelo" }   "colunas_regra"
        public static readonly Dictionary<string, string> ColunasRegra = new Dictionary<string, string>();

        // Usadas SÓ quando o padrão aprendido da tela não explica a coluna. No smart_hml (126.1803)
        // estas ficaram vazias; na produção a tela grava cpg_adianta_perc_pg = 100 e então vale o
        // que ela grava (126.9071, 19/11/2026).
        public static readonly Dictionary<string, string> ColunasRegraSeNaoAprendida = new Dictionary<string, string> {
            { "cpg.cpg_adianta_perc_pg", "nulo" }, { "cpg.cpg_utc", "nulo" }, { "cpg.cpg_ind_verao", "nulo" },
            { "ipg.ipg_valor_cred_fne", "nulo" }, { "ipg.ipg_ordem_pag", "nulo" }, { "ipg.ipg_origem_ad", "nulo" },
            { "ipg.ipg_autoriza_baixa_login", "nulo" } };

        // Auditoria no formato da tela (AUD com aud_sqlsyntax/aud_dados): o que vai em aud_modulo.
        // A tela grava "tesour50"; o padrão marca a origem.   "aud_modulo"
        public static string AudModulo = "smart_cpg";

        // Função (PAD) da auditoria da tela de Empresas. null = descobre pelas auditorias recentes;
        // 0 = não auditar o cadastro.   "funcao_auditoria_emp"
        public static int? FuncaoAuditoriaEmp;

        // Valor fixo para colunas do anexo (IMG) que variam entre os anexos da tela.   "anexo_valores"
        public static readonly Dictionary<string, object> AnexoValores = new Dictionary<string, object>();

        // quantos compromissos lançados pela tela usar para aprender o padrão das colunas   "amostra_tela"
        public static int AmostraTela = 200;
        // o formato da auditoria aprendido fica guardado por estes dias   "dias_cache_auditoria"
        public static int DiasCacheAuditoria = 7;
        // quantos anos (séries) para trás olhar no histórico   "series_historico"
        public static int SeriesHistorico = 2;

        // MlNotasCompras.exe que baixa as notas (null = na pasta do SmartCpg.exe ou do --pasta-ml)   "ml_exe"
        public static string MlExe = null;

        // ---------------- IA local (LM Studio, API do tipo OpenAI) para sugerir CFO + Obs. (só na simulação)
        // "llm": {"ativo": ..., "url": ..., "nome_modelo": ..., "timeout": ...}
        public static bool LlmAtivo = true;
        public static string LlmUrl = "http://localhost:1234/v1";
        public static string LlmModelo = "google/gemma-4-e4b";
        public static int LlmTimeout = 60;                              // segundos por pergunta
        // Classes NÃO autorizadas (código ou nome, ex.: "COMPRAS NAO PADRONIZADOS"): somem da lista da IA,
        // das regras sem IA e não podem ser lançadas.   "cfos_proibidas"
        public static readonly List<string> CfosProibidas = new List<string>();
        // Classes que a IA pode sugerir (as que a tela não aceita são descartadas).
        public static readonly List<string> LlmCfos = new List<string> {
            "161", "135", "160", "162", "166", "178", "180", "182", "184", "186",
            "187", "189", "132", "141", "142", "133", "174", "211", "136", "143",
            "171", "176", "175", "193", "206", "230", "242", "269", "271", "109" };
        public static int ObsMax = 120;
        public static readonly Dictionary<string, string> LlmPrefixos = new Dictionary<string, string> { { "161", "MAT/MED" } };
        public static int MaxItensObs = 4;
        // Sem IA: grupo da descrição -> código da CFO (quando o nome da CFO no Smart não bate sozinho).
        // Ex.: "regras_cfo": {"INFORMATICA": "180", "LIMPEZA": "166"}
        public static readonly Dictionary<string, string> RegrasCfo = new Dictionary<string, string>();
        // IA: "lmstudio" (local), "gemini" (Google, online) ou "openai" (qualquer API compatível)
        public static string LlmProvedor = "lmstudio";
        public static string LlmChave = "";

        public static string ArquivoAjustes;

        // SmartCpg.config.json (opcional): muda a configuração sem recompilar.
        public static void CarregarAjustes(string pasta)
        {
            ArquivoAjustes = Path.Combine(pasta, "SmartCpg.config.json");
            if (!File.Exists(ArquivoAjustes)) { ArquivoAjustes = null; return; }
            Linha a;
            try { a = U.D(Json.LerArquivo(ArquivoAjustes)); }
            catch (Exception e) { throw new Erro(ArquivoAjustes + " inválido: " + e.Message); }
            foreach (var kv in a)
            {
                object v = kv.Value;
                switch (kv.Key)
                {
                    case "smart_ini": SmartIni = U.S(v); break;
                    case "criptografia": Criptografia = U.S(v) ?? "tentar"; break;
                    case "modelo": Modelo = U.S(v); break;
                    case "cnpj_hospital": CnpjHospital = U.Digitos(U.S(v)); break;
                    case "cartao_id": TrocarFixo("cpg_cpi_cod", v, "cpi", "cpi_cod", "cpi_descr"); break;
                    case "forma_pagamento": TrocarFixo("cpg_tpg_cod", v, "tpg", "tpg_cod", "tpg_descr"); break;
                    case "pagamento": TrocarFixo("cpg_pagamento", v, null, null, null); break;
                    case "conta_bancaria": TrocarFixo("cpg_ccr_banco", v, null, null, null); break;
                    case "pagamento_dia_util": PgtoDiaUtil = !(v is bool) || (bool)v; break;
                    case "cfos_proibidas":
                        CfosProibidas.Clear();
                        if (v != null) CfosProibidas.AddRange(U.L(v).Select(x => (U.S(x) ?? "").Trim()).Where(x => x != ""));
                        break;
                    case "modelo_cfo": ModeloCfo = string.IsNullOrWhiteSpace(U.S(v)) ? "161" : U.S(v).Trim(); break;
                    case "obs_prefixo": ObsPrefixo = U.S(v); break;
                    case "cartao_dia_vencimento": CartaoDiaVencimento = (int)U.Int(v); break;
                    case "cartao_dia_fechamento": CartaoDiaFechamento = v == null ? (int?)null : (int)U.Int(v); break;
                    case "competencia": Competencia = U.S(v); break;
                    case "mcc_proced": MccProced = U.S(v); break;
                    case "funcao_auditoria": FuncaoAuditoria = (int)U.Int(v); break;
                    case "aud_modulo": AudModulo = U.S(v); break;
                    case "regras_cfo": foreach (var rg in U.D(v)) RegrasCfo[rg.Key.ToUpperInvariant()] = U.S(rg.Value); break;
                    case "funcao_auditoria_emp": FuncaoAuditoriaEmp = v == null ? (int?)null : (int)U.Int(v); break;
                    case "lock_timeout_ms": LockTimeoutMs = (int)U.Int(v); break;
                    case "acertar_contador": AcertarContador = v is bool && (bool)v; break;
                    case "amostra_tela": AmostraTela = (int)U.Int(v); break;
                    case "dias_cache_auditoria": DiasCacheAuditoria = (int)U.Int(v); break;
                    case "series_historico": SeriesHistorico = (int)U.Int(v); break;
                    case "ml_exe": MlExe = U.S(v); break;
                    case "setor_padrao": SetorPadrao = U.S(v); break;
                    case "conta_padrao": ContaPadrao = U.S(v); break;
                    case "formas_como_cartao":
                        FormasComoCartao.Clear();
                        FormasComoCartao.AddRange(U.L(v).Select(x => U.S(x)));
                        break;
                    case "contadores":
                        foreach (var c in U.D(v))
                        {
                            var l = c.Value as List<object>;
                            if (c.Value == null) Contadores[c.Key] = null;
                            else if (l != null && l.Count == 2) Contadores[c.Key] = new RegraContador(U.S(l[0]), l[1]);
                            else Contadores[c.Key] = new RegraContador(U.S(c.Value));
                        }
                        break;
                    case "emp_colunas_imposto_ignorar":
                        EmpColunasImpostoIgnorar.Clear();
                        EmpColunasImpostoIgnorar.AddRange(U.L(v).Select(x => U.S(x)));
                        break;
                    case "tabelas_ligadas_ignorar":
                        foreach (var c in U.D(v)) TabelasLigadasIgnorar[c.Key] = U.S(c.Value);
                        break;
                    case "colunas_regra":
                        foreach (var c in U.D(v)) ColunasRegra[c.Key] = U.S(c.Value);
                        break;
                    case "anexo_valores":
                        foreach (var c in U.D(v)) AnexoValores[c.Key] = c.Value;
                        break;
                    case "llm":
                        foreach (var c in U.D(v))
                        {
                            if (c.Key == "ativo") LlmAtivo = c.Value is bool && (bool)c.Value;
                            else if (c.Key == "url") LlmUrl = U.S(c.Value);
                            else if (c.Key == "nome_modelo") LlmModelo = U.S(c.Value);
                            else if (c.Key == "timeout") LlmTimeout = (int)U.Int(c.Value);
                            else if (c.Key == "provedor") LlmProvedor = (U.S(c.Value) ?? "lmstudio").ToLowerInvariant();
                            else if (c.Key == "chave") LlmChave = U.S(c.Value) ?? "";
                            else if (c.Key == "obs_max") ObsMax = (int)U.Int(c.Value);
                            else if (c.Key == "max_itens_obs") MaxItensObs = (int)U.Int(c.Value);
                            else if (c.Key == "cfos") { LlmCfos.Clear(); LlmCfos.AddRange(U.L(c.Value).Select(x => U.S(x))); }
                            else if (c.Key == "prefixos") foreach (var p in U.D(c.Value)) LlmPrefixos[p.Key] = U.S(p.Value);
                        }
                        break;
                    case "sql":
                        foreach (var c in U.D(v))
                        {
                            if (c.Key == "servidor") SqlServidor = U.S(c.Value);
                            else if (c.Key == "banco") SqlBanco = U.S(c.Value);
                            else if (c.Key == "usuario") SqlUsuario = U.S(c.Value);
                            else if (c.Key == "senha") SqlSenha = U.S(c.Value);
                        }
                        break;
                    case "usuario_padrao": case "ml": case "periodo": case "app":
                        break;                                         // usados só pelo aplicativo de janela
                    case "banco_permitido":
                        throw new Erro("O banco permitido não pode ser mudado no " + ArquivoAjustes + " (só no código).");
                    default:
                        Console.WriteLine("   aviso: " + ArquivoAjustes + ": chave '" + kv.Key + "' desconhecida (ignorada)");
                        break;
                }
            }
        }
    }

    // ================================================================ erros
    // Erro: para tudo (ou a nota, se acontecer nela). Pular: a nota não deve ser lançada.
    class Erro : Exception { public Erro(string m) : base(m) { } }
    class ModeloInexistente : Erro { public ModeloInexistente(string m) : base(m) { } }
    class Pular : Exception { public Pular(string m) : base(m) { } }
    class Sair : Exception
    {
        public int Codigo;
        public Sair(string m, int codigo = 1) : base(m) { Codigo = codigo; }
    }
}
namespace SmartCpg
{
    // ================================================================ JSON
    // Leitor e escritor próprios: funcionam igual no .NET Framework e no .NET 8/9/10.
    // Objeto -> Dictionary<string, object>; lista -> List<object>; número -> long ou double.
    static class Json
    {
        static readonly UTF8Encoding Utf8SemBom = new UTF8Encoding(false);

        public static object Ler(string texto)
        {
            string s = (texto ?? "").TrimStart('\uFEFF');
            int i = 0;
            Espaco(s, ref i);
            object v = Valor(s, ref i);
            Espaco(s, ref i);
            if (i != s.Length) throw new FormatException("JSON inválido (sobrou texto na posição " + i + ")");
            return v;
        }

        static void Espaco(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static bool Palavra(string s, int i, string p) { return string.CompareOrdinal(s, i, p, 0, p.Length) == 0; }

        static object Valor(string s, ref int i)
        {
            if (i >= s.Length) throw new FormatException("JSON inválido (terminou antes da hora)");
            char c = s[i];
            if (c == '{') return Objeto(s, ref i);
            if (c == '[') return Lista(s, ref i);
            if (c == '"') return LerTexto(s, ref i);
            if (c == 't' && Palavra(s, i, "true")) { i += 4; return true; }
            if (c == 'f' && Palavra(s, i, "false")) { i += 5; return false; }
            if (c == 'n' && Palavra(s, i, "null")) { i += 4; return null; }
            return Numero(s, ref i);
        }

        static Dictionary<string, object> Objeto(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++;
            Espaco(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Espaco(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("JSON inválido na posição " + i + " (esperava nome entre aspas)");
                string k = LerTexto(s, ref i);
                Espaco(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("JSON inválido na posição " + i + " (esperava :)");
                i++;
                Espaco(s, ref i);
                d[k] = Valor(s, ref i);
                Espaco(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new FormatException("JSON inválido na posição " + i + " (esperava , ou })");
            }
        }

        static List<object> Lista(string s, ref int i)
        {
            var l = new List<object>();
            i++;
            Espaco(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l; }
            while (true)
            {
                Espaco(s, ref i);
                l.Add(Valor(s, ref i));
                Espaco(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return l; }
                throw new FormatException("JSON inválido na posição " + i + " (esperava , ou ])");
            }
        }

        static string LerTexto(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("JSON inválido (\\u incompleto)");
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("JSON inválido (texto sem aspas no fim)");
        }

        static object Numero(string s, ref int i)
        {
            int ini = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            string t = s.Substring(ini, i - ini);
            if (t.Length == 0) throw new FormatException("JSON inválido na posição " + ini);
            long l;
            if (t.IndexOfAny(new[] { '.', 'e', 'E' }) < 0 && long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                return l;
            return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        public static object LerArquivo(string caminho) { return Ler(File.ReadAllText(caminho, Encoding.UTF8)); }

        public static void Gravar(string caminho, object o)
        {
            File.WriteAllText(caminho, Escrever(o), Utf8SemBom);   // sem BOM: o Python lê
        }

        public static string Escrever(object o)
        {
            var sb = new StringBuilder();
            Escrever(sb, o, 0);
            return sb.ToString();
        }

        static void Escrever(StringBuilder sb, object o, int nivel)
        {
            if (o == null) { sb.Append("null"); return; }
            if (o is string) { Texto(sb, (string)o); return; }
            if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
            if (o is int || o is long || o is short || o is byte || o is uint || o is ulong)
            {
                sb.Append(Convert.ToInt64(o).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (o is decimal) { sb.Append(((decimal)o).ToString(CultureInfo.InvariantCulture)); return; }
            if (o is DateTime) { Texto(sb, U.Iso((DateTime)o)); return; }
            if (o is byte[]) { Texto(sb, "<arquivo de " + ((byte[])o).Length + " bytes>"); return; }
            if (o is double || o is float)
            {
                double d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            string recuo = new string(' ', (nivel + 1) * 2), fim = new string(' ', nivel * 2);
            var dic = o as IDictionary;
            if (dic != null)
            {
                if (dic.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                bool primeiro = true;
                foreach (DictionaryEntry e in dic)
                {
                    if (!primeiro) sb.Append(",\n");
                    primeiro = false;
                    sb.Append(recuo);
                    Texto(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(": ");
                    Escrever(sb, e.Value, nivel + 1);
                }
                sb.Append("\n").Append(fim).Append("}");
                return;
            }
            var lista = o as IEnumerable;
            if (lista != null)
            {
                var itens = lista.Cast<object>().ToList();
                if (itens.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < itens.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    sb.Append(recuo);
                    Escrever(sb, itens[i], nivel + 1);
                }
                sb.Append("\n").Append(fim).Append("]");
                return;
            }
            Texto(sb, Convert.ToString(o, CultureInfo.InvariantCulture));
        }

        static void Texto(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }


    // ================================================================ utilidades
    static class U
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static readonly CultureInfo Br = new CultureInfo("pt-BR");

        public static object G(object o, string k)
        {
            var d = o as IDictionary<string, object>;
            object v;
            if (d != null && d.TryGetValue(k, out v)) return v;
            return null;
        }

        public static string S(object o)
        {
            if (o == null) return null;
            if (o is decimal) return ((decimal)o).ToString(Inv);
            if (o is DateTime) return Iso((DateTime)o);
            return Convert.ToString(o, Inv);
        }

        public static string Sv(object o) { return S(o) ?? ""; }

        // str(v).strip() do Python (None -> "")
        public static string T(object o) { return Sv(o).Trim(); }

        public static List<object> L(object o)
        {
            var r = new List<object>();
            if (o == null || o is string || o is IDictionary) return r;
            var e = o as IEnumerable;
            if (e != null) foreach (var x in e) r.Add(x);
            return r;
        }

        public static Linha D(object o)
        {
            var d = o as Linha;
            if (d != null) return d;
            var id = o as IDictionary<string, object>;
            return id != null ? new Linha(id) : new Linha();
        }

        public static bool EhNumero(object o)
        {
            return o is int || o is long || o is short || o is byte || o is decimal || o is double || o is float
                || o is uint || o is ulong || o is ushort || o is sbyte;
        }

        public static decimal Dec(object o)
        {
            if (o == null) throw new InvalidCastException("valor vazio onde precisava de número");
            if (o is decimal) return (decimal)o;
            if (o is double) return Convert.ToDecimal((double)o);
            if (o is float) return Convert.ToDecimal((float)o);
            if (o is bool) return (bool)o ? 1 : 0;
            var s = o as string;
            if (s != null) return decimal.Parse(s.Trim(), NumberStyles.Float, Inv);
            return Convert.ToDecimal(o, Inv);
        }

        public static decimal Dec0(object o) { return o == null ? 0m : Dec(o); }

        public static long Int(object o)
        {
            if (o == null) throw new InvalidCastException("valor vazio onde precisava de número");
            if (o is string) return long.Parse(((string)o).Trim(), Inv);
            if (o is double || o is float || o is decimal) return (long)Math.Truncate(Dec(o));
            return Convert.ToInt64(o, Inv);
        }

        public static decimal Arred2(decimal d) { return Math.Round(d, 2, MidpointRounding.AwayFromZero); }

        public static string Digitos(object s) { return Regex.Replace(Sv(s), @"\D", ""); }

        public static string NomeSeguro(object texto)
        {
            var sb = new StringBuilder();
            foreach (char c in Sv(texto)) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            return sb.ToString();
        }

        public static string Moeda(decimal v) { return v.ToString("N2", Br); }

        public static string Sha256(byte[] b)
        {
            using (var h = SHA256.Create())
                return string.Concat(h.ComputeHash(b).Select(x => x.ToString("x2")));
        }

        public static string Sha256Texto(string s) { return Sha256(Encoding.UTF8.GetBytes(s)); }

        public static string Html(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static string MaiusculoSemAcento(object s)
        {
            string n = Sv(s).Normalize(NormalizationForm.FormKD);
            var sb = new StringBuilder();
            foreach (char c in n) if (c < 128) sb.Append(c);
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim().ToUpperInvariant();
        }

        public static DateTime DiaNoMes(int ano, int mes, int dia)
        {
            return new DateTime(ano, mes, Math.Min(dia, DateTime.DaysInMonth(ano, mes)));
        }

        public static DateTime SomarMeses(DateTime d, int n, int? dia = null)
        {
            int total = d.Year * 12 + (d.Month - 1) + n;
            return DiaNoMes(total / 12, total % 12 + 1, dia ?? d.Day);
        }

        static readonly string[] FormatosData = { "yyyy-MM-dd", "dd/MM/yyyy", "dd/MM/yy", "yyyy/MM/dd" };

        // para_data do Python: data (sem hora) ou null.
        public static DateTime? ParaData(object v)
        {
            if (v == null) return null;
            if (v is DateTime) return ((DateTime)v).Date;
            string s = Sv(v).Trim();
            if (s == "") return null;
            foreach (var f in FormatosData)
            {
                string pedaco = f == "dd/MM/yy" ? (s.Length >= 8 ? s.Substring(0, 8) : s) : (s.Length >= 10 ? s.Substring(0, 10) : s);
                DateTime d;
                if (DateTime.TryParseExact(pedaco, f, Inv, DateTimeStyles.None, out d)) return d.Date;
            }
            DateTime x;
            if (DateTime.TryParse(s.Length > 19 ? s.Substring(0, 19) : s, Inv, DateTimeStyles.None, out x)) return x.Date;
            throw new FormatException("data inválida: '" + s + "'");
        }

        public static string Iso(DateTime d)
        {
            string s = d.ToString("yyyy-MM-dd'T'HH:mm:ss", Inv);
            long frac = d.Ticks % TimeSpan.TicksPerSecond;
            if (frac != 0) s += "." + (frac / 10).ToString("000000", Inv);
            return s;
        }

        public static string IsoData(DateTime d) { return d.ToString("yyyy-MM-dd", Inv); }

        public static string Dma(DateTime d) { return d.ToString("dd/MM/yyyy", Inv); }

        // _txt do Python: valor normalizado para comparar (126.00 == 126 == '126 ').
        public static string Txt(object v)
        {
            if (v == null) return null;
            if (v is bool) return (bool)v ? "True" : "False";
            if (EhNumero(v))
            {
                decimal d;
                try { d = Dec(v); }
                catch { return Convert.ToString(v, Inv); }
                return d.ToString("0.############################", Inv);
            }
            if (v is DateTime) return Iso((DateTime)v);
            var b = v as byte[];
            if (b != null) return "b:" + Convert.ToBase64String(b);
            return Sv(v).Trim();
        }

        // str(_txt(v)) do Python (None -> "None")
        public static string TxtS(object v) { return Txt(v) ?? "None"; }

        // == do Python entre valores do banco
        public static bool Igual(object a, object b)
        {
            if (a == null || b == null) return a == null && b == null;
            if (EhNumero(a) && EhNumero(b))
            {
                try { return Dec(a) == Dec(b); } catch { return Convert.ToDouble(a, Inv) == Convert.ToDouble(b, Inv); }
            }
            if (a is string && b is string) return string.Equals((string)a, (string)b, StringComparison.Ordinal);
            if (a is DateTime && b is DateTime) return (DateTime)a == (DateTime)b;
            var ba = a as byte[]; var bb = b as byte[];
            if (ba != null && bb != null) return ba.SequenceEqual(bb);
            if (a is bool && b is bool) return (bool)a == (bool)b;
            return false;
        }

        // repr do Python, para mensagens
        public static string Repr(object v)
        {
            if (v == null) return "None";
            if (v is string) return "'" + ((string)v).Replace("\\", "\\\\").Replace("'", "\\'") + "'";
            if (v is bool) return (bool)v ? "True" : "False";
            if (v is decimal) return ((decimal)v).ToString(Inv);
            if (v is DateTime)
            {
                var d = (DateTime)v;
                return d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", Inv) : d.ToString("yyyy-MM-dd HH:mm:ss", Inv);
            }
            var b = v as byte[];
            if (b != null) return "<arquivo de " + b.Length + " bytes>";
            return Convert.ToString(v, Inv);
        }

        // str() do Python, para mensagens
        public static string Py(object v)
        {
            if (v == null) return "None";
            if (v is string) return (string)v;
            return Repr(v);
        }

        public static bool CnpjValido(object c0)
        {
            string c = Digitos(c0);
            if (c.Length != 14 || c.Distinct().Count() == 1) return false;
            int[] p1 = { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
            int[] p2 = { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
            Func<string, int[], char> dv = (b, pesos) =>
            {
                int r = 0;
                for (int i = 0; i < pesos.Length; i++) r += (b[i] - '0') * pesos[i];
                r %= 11;
                return r < 2 ? '0' : (char)('0' + (11 - r));
            };
            return c[12] == dv(c.Substring(0, 12), p1) && c[13] == dv(c.Substring(0, 13), p2);
        }

        public static string CnpjFormatado(object c0)
        {
            string c = Digitos(c0);
            return c.Length == 14 ? c.Substring(0, 2) + "." + c.Substring(2, 3) + "." + c.Substring(5, 3) + "/" + c.Substring(8, 4) + "-" + c.Substring(12) : c;
        }

        // '000007548', '7548 ', 'NF 7548' -> '7548'
        public static string DocNormal(object v)
        {
            string d = Digitos(v);
            if (d != "") { string t = d.TrimStart('0'); return t != "" ? t : d; }
            return T(v).ToUpperInvariant();
        }

        // Counter.most_common(1) do Python (empate: o que apareceu primeiro)
        public static KeyValuePair<T, int> MaisComum<T>(IEnumerable<T> valores, IEqualityComparer<T> cmp = null)
        {
            var cont = new Dictionary<T, int>(cmp ?? EqualityComparer<T>.Default);
            var ordem = new List<T>();
            foreach (var v in valores)
            {
                int q;
                if (cont.TryGetValue(v, out q)) cont[v] = q + 1;
                else { cont[v] = 1; ordem.Add(v); }
            }
            if (ordem.Count == 0) throw new InvalidOperationException("lista vazia");
            T melhor = ordem[0];
            foreach (var v in ordem) if (cont[v] > cont[melhor]) melhor = v;
            return new KeyValuePair<T, int>(melhor, cont[melhor]);
        }

        public static string Maquina()
        {
            try { return Dns.GetHostName(); } catch { return Environment.MachineName; }
        }

        public static string UsuarioWindows()
        {
            string u = Environment.GetEnvironmentVariable("USERNAME");
            if (string.IsNullOrEmpty(u)) u = Environment.GetEnvironmentVariable("USER");
            if (string.IsNullOrEmpty(u)) { try { u = Environment.UserName; } catch { u = "?"; } }
            return u + "@" + Maquina();
        }

        public static string Ip()
        {
            try
            {
                var ip = Dns.GetHostAddresses(Maquina()).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                return ip == null ? null : ip.ToString();
            }
            catch { return null; }
        }

        public static string Sql(string nome) { return "[" + nome + "]"; }

        public static string Juntar<T>(string sep, IEnumerable<T> itens, Func<T, string> f) { return string.Join(sep, itens.Select(f).ToArray()); }

        public static Encoding Cp1252()
        {
            try { return Encoding.GetEncoding(1252); } catch { return Encoding.GetEncoding(28591); }
        }

        public static string Cortar(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }
    }

    // ================================================================ NF-e
    class Assinatura
    {
        public bool? Ok;
        public string Motivo;
        public Assinatura(bool? ok, string motivo) { Ok = ok; Motivo = motivo; }
    }

    static class NFe
    {
        public const string NsNfe = "http://www.portalfiscal.inf.br/nfe";
        public const string NsDs = "http://www.w3.org/2000/09/xmldsig#";
        static readonly string[] CstatAutorizada = { "100", "150" };

        public static XmlDocument Carregar(byte[] conteudo)
        {
            var cfg = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var ms = new MemoryStream(conteudo))
            using (var rd = XmlReader.Create(ms, cfg))
                doc.Load(rd);
            return doc;
        }

        static XmlNamespaceManager Ns(XmlDocument doc)
        {
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("n", NsNfe);
            ns.AddNamespace("ds", NsDs);
            return ns;
        }

        static string T(XmlNode e, string xp, XmlNamespaceManager ns)
        {
            if (e == null) return "";
            var x = e.SelectSingleNode(xp, ns);
            return x == null ? "" : x.InnerText.Trim();
        }

        static double Num(string s)
        {
            double d;
            return double.TryParse(s, NumberStyles.Any, U.Inv, out d) ? d : 0;
        }

        // Extrai cabeçalho, itens, protocolo da SEFAZ e digest. null = não é NF-e.
        public static Dictionary<string, object> Ler(byte[] conteudo)
        {
            var doc = Carregar(conteudo);
            var ns = Ns(doc);
            var inf = doc.SelectSingleNode("//n:infNFe", ns) as XmlElement;
            if (inf == null) return null;
            var ide = inf.SelectSingleNode("n:ide", ns);
            var emit = inf.SelectSingleNode("n:emit", ns);
            var dest = inf.SelectSingleNode("n:dest", ns);
            var tot = inf.SelectSingleNode("n:total/n:ICMSTot", ns);
            var prot = doc.SelectSingleNode("//n:protNFe/n:infProt", ns);
            string idInf = (inf.GetAttribute("Id") ?? "").Trim();
            string chaveId = idInf.ToUpperInvariant().StartsWith("NFE") ? idInf.Substring(3) : idInf;
            string chaveProt = T(prot, "n:chNFe", ns);
            var dig = doc.SelectSingleNode("//ds:Signature/ds:SignedInfo/ds:Reference/ds:DigestValue", ns);

            var itens = new List<object>();
            foreach (XmlElement det in inf.SelectNodes("n:det", ns))
            {
                var p = det.SelectSingleNode("n:prod", ns);
                itens.Add(new Dictionary<string, object> {
                    { "item", det.GetAttribute("nItem") }, { "codigo", T(p, "n:cProd", ns) }, { "ean", T(p, "n:cEAN", ns) },
                    { "descricao", T(p, "n:xProd", ns) }, { "ncm", T(p, "n:NCM", ns) }, { "cfop", T(p, "n:CFOP", ns) },
                    { "unidade", T(p, "n:uCom", ns) }, { "quantidade", Num(T(p, "n:qCom", ns)) },
                    { "valor_unitario", Num(T(p, "n:vUnCom", ns)) }, { "desconto", Num(T(p, "n:vDesc", ns)) },
                    { "frete", Num(T(p, "n:vFrete", ns)) }, { "valor_total", Num(T(p, "n:vProd", ns)) } });
            }
            string emissao = T(ide, "n:dhEmi", ns);
            if (emissao == "") emissao = T(ide, "n:dEmi", ns);
            if (emissao.Length > 19) emissao = emissao.Substring(0, 19);
            emissao = emissao.Replace("T", " ");
            string cnpjEmit = T(emit, "n:CNPJ", ns);
            if (cnpjEmit == "") cnpjEmit = T(emit, "n:CPF", ns);
            string cnpjDest = T(dest, "n:CNPJ", ns);
            if (cnpjDest == "") cnpjDest = T(dest, "n:CPF", ns);

            return new Dictionary<string, object> {
                { "chave", chaveProt != "" ? chaveProt : chaveId }, { "chave_id", chaveId },
                { "numero", T(ide, "n:nNF", ns) }, { "serie", T(ide, "n:serie", ns) }, { "modelo", T(ide, "n:mod", ns) },
                { "tipo", T(ide, "n:tpNF", ns) }, { "finalidade", T(ide, "n:finNFe", ns) },
                { "emissao", emissao }, { "natureza_operacao", T(ide, "n:natOp", ns) },
                { "emitente", new Dictionary<string, object> { { "cnpj", cnpjEmit }, { "nome", T(emit, "n:xNome", ns) },
                    { "ie", T(emit, "n:IE", ns) }, { "uf", T(emit, "n:enderEmit/n:UF", ns) } } },
                { "destinatario", new Dictionary<string, object> { { "cnpj", cnpjDest }, { "nome", T(dest, "n:xNome", ns) } } },
                { "totais", new Dictionary<string, object> {
                    { "produtos", Num(T(tot, "n:vProd", ns)) }, { "frete", Num(T(tot, "n:vFrete", ns)) },
                    { "desconto", Num(T(tot, "n:vDesc", ns)) }, { "outras", Num(T(tot, "n:vOutro", ns)) },
                    { "ipi", Num(T(tot, "n:vIPI", ns)) }, { "nota", Num(T(tot, "n:vNF", ns)) } } },
                { "protocolo", prot == null ? null : new Dictionary<string, object> {
                    { "cstat", T(prot, "n:cStat", ns) }, { "motivo", T(prot, "n:xMotivo", ns) },
                    { "numero", T(prot, "n:nProt", ns) }, { "chave", chaveProt }, { "dig_val", T(prot, "n:digVal", ns) } } },
                { "digest", dig == null ? "" : dig.InnerText.Trim() },
                { "itens", itens } };
        }

        public static bool CfopDeVenda(string cfop)
        {
            string c = U.Digitos(cfop);
            return c.Length == 4 && (c[0] == '5' || c[0] == '6') && (c[1] == '1' || c[1] == '4');
        }

        // Motivos para a nota NÃO ser lançada como compra. Vazio = ok.
        public static List<string> Problemas(Dictionary<string, object> nfe)
        {
            var p = new List<string>();
            string mod = U.Sv(U.G(nfe, "modelo"));
            if (mod != "" && mod != "55") p.Add("modelo " + mod + " (não é NF-e modelo 55)");
            string tipo = U.Sv(U.G(nfe, "tipo"));
            if (tipo == "") p.Add("XML sem o campo tpNF (não dá para saber se é venda)");
            else if (tipo != "1") p.Add("nota de ENTRADA emitida pelo vendedor (tpNF=0: devolução/retorno), não é compra");
            string fin = U.Sv(U.G(nfe, "finalidade"));
            var nomes = new Dictionary<string, string> { { "2", "complementar" }, { "3", "de ajuste" }, { "4", "de devolução" } };
            if (fin == "") p.Add("XML sem o campo finNFe");
            else if (fin != "1") p.Add("NF-e " + (nomes.ContainsKey(fin) ? nomes[fin] : "finalidade " + fin) + ", não é nota normal de venda");
            var prot = U.G(nfe, "protocolo");
            if (prot == null) p.Add("XML sem o protocolo de autorização da SEFAZ (protNFe)");
            else
            {
                string cstat = U.Sv(U.G(prot, "cstat"));
                if (!CstatAutorizada.Contains(cstat))
                    p.Add(("SEFAZ não autorizou: cStat " + (cstat == "" ? "?" : cstat) + " " + U.Sv(U.G(prot, "motivo"))).Trim());
                string chId = U.Sv(U.G(nfe, "chave_id")), chProt = U.Sv(U.G(prot, "chave"));
                if (chId != "" && chProt != "" && chId != chProt) p.Add("protocolo da SEFAZ é de outra chave");
                string dv = U.Sv(U.G(prot, "dig_val")), dg = U.Sv(U.G(nfe, "digest"));
                if (dv != "" && dg != "" && dv != dg) p.Add("XML alterado depois de autorizado (digest diferente do protocolo da SEFAZ)");
            }
            var itens = U.L(U.G(nfe, "itens"));
            var fora = itens.Select(i => U.Sv(U.G(i, "cfop"))).Where(c => !CfopDeVenda(c))
                            .Select(c => c == "" ? "?" : c).Distinct().OrderBy(c => c).ToList();
            if (fora.Count > 0) p.Add("CFOP que não é de venda (remessa, bonificação, devolução...): " + string.Join(", ", fora));
            if (itens.Count == 0) p.Add("NF-e sem itens");
            return p;
        }

        // CNPJs do certificado: subject e o campo ICP-Brasil 2.16.76.1.3.3 (CNPJ do titular).
        static List<string> CnpjsDoCertificado(X509Certificate2 cert)
        {
            var achados = new HashSet<string>();
            foreach (Match m in Regex.Matches(cert.Subject ?? "", @"(?<!\d)\d{14}(?!\d)")) achados.Add(m.Value);
            byte[] oid = { 0x06, 0x05, 0x60, 0x4C, 0x01, 0x03, 0x03 };
            foreach (X509Extension ext in cert.Extensions)
            {
                if (ext.Oid == null || ext.Oid.Value != "2.5.29.17") continue;
                byte[] raw = ext.RawData;
                for (int i = 0; i + oid.Length <= raw.Length; i++)
                {
                    bool igual = true;
                    for (int k = 0; k < oid.Length && igual; k++) igual = raw[i + k] == oid[k];
                    if (!igual) continue;
                    int ini = i + oid.Length, tam = Math.Min(32, raw.Length - ini);
                    string trecho = Encoding.GetEncoding(28591).GetString(raw, ini, tam);
                    var m = Regex.Match(trecho, @"(?<!\d)\d{14}(?!\d)");
                    if (m.Success) achados.Add(m.Value);
                }
            }
            return achados.ToList();
        }

        // Confere que o XML não foi alterado depois de assinado e que o certificado é do
        // CNPJ (raiz) do emitente. NÃO confere cadeia ICP-Brasil nem cancelamento na SEFAZ.
        public static Assinatura VerificarAssinatura(byte[] conteudo, string cnpjEmitente)
        {
            XmlDocument doc;
            try { doc = Carregar(conteudo); }
            catch (Exception e) { return new Assinatura(false, "XML inválido: " + e.Message); }
            var ns = Ns(doc);
            var inf = doc.SelectSingleNode("//n:infNFe", ns) as XmlElement;
            if (inf == null || string.IsNullOrEmpty(inf.GetAttribute("Id"))) return new Assinatura(false, "XML sem infNFe/Id");
            string alvo = "#" + inf.GetAttribute("Id");
            XmlElement sig = null;
            foreach (XmlElement s in doc.GetElementsByTagName("Signature", NsDs))
            {
                var r = s.SelectSingleNode("ds:SignedInfo/ds:Reference", ns) as XmlElement;
                if (r != null && r.GetAttribute("URI") == alvo) { sig = s; break; }
            }
            if (sig == null) return new Assinatura(null, "XML sem assinatura digital da nota");
            var noCert = sig.SelectSingleNode(".//ds:X509Certificate", ns);
            if (noCert == null) return new Assinatura(false, "assinatura sem certificado");
            try
            {
                var cert = new X509Certificate2(Convert.FromBase64String(Regex.Replace(noCert.InnerText, @"\s+", "")));
                var sx = new SignedXml(doc);
                sx.LoadXml(sig);
                if (!sx.CheckSignature(cert, true))
                    return new Assinatura(false, "assinatura digital não confere (nota alterada depois de assinada ou assinatura inválida)");
                if (!string.IsNullOrEmpty(cnpjEmitente))
                {
                    string raiz = U.Digitos(cnpjEmitente);
                    raiz = raiz.Length >= 8 ? raiz.Substring(0, 8) : raiz;
                    var cnpjs = CnpjsDoCertificado(cert);
                    if (cnpjs.Count > 0 && !cnpjs.Any(c => c.StartsWith(raiz)))
                        return new Assinatura(false, "certificado é de outro CNPJ (" + string.Join(", ", cnpjs) + ")");
                    if (cnpjs.Count == 0) return new Assinatura(true, "assinatura confere (CNPJ não encontrado no certificado)");
                }
                return new Assinatura(true, "assinatura confere");
            }
            catch (Exception e)
            {
                return new Assinatura(false, "assinatura ilegível (" + e.GetType().Name + ": " + e.Message + ")");
            }
        }

        // Confere a nota e guarda o resultado nela. manual=true: assinatura tem que conferir.
        public static void Conferir(byte[] conteudo, Dictionary<string, object> nfe, bool manual)
        {
            var probs = Problemas(nfe);
            var a = VerificarAssinatura(conteudo, U.S(U.G(U.G(nfe, "emitente"), "cnpj")));
            nfe["assinatura"] = new Dictionary<string, object> { { "ok", a.Ok }, { "motivo", a.Motivo } };
            nfe["sha256_xml"] = U.Sha256(conteudo);
            if (a.Ok == false || (manual && a.Ok != true)) probs.Add(a.Motivo);
            nfe["problemas"] = probs;
        }

        // Qualquer XML em dicionário (para o json\ de cada nota). Sem a assinatura.
        public static object ParaDicionario(XmlElement e)
        {
            var d = new Dictionary<string, object>();
            foreach (XmlAttribute a in e.Attributes)
                if (!a.Name.StartsWith("xmlns")) d["@" + a.LocalName] = a.Value;
            var filhos = e.ChildNodes.OfType<XmlElement>().Where(f => f.LocalName != "Signature").ToList();
            if (filhos.Count == 0)
            {
                string texto = e.InnerText.Trim();
                if (d.Count == 0) return texto;
                if (texto != "") d["#text"] = texto;
                return d;
            }
            foreach (var f in filhos)
            {
                object v = ParaDicionario(f);
                object atual;
                if (d.TryGetValue(f.LocalName, out atual))
                {
                    var lista = atual as List<object>;
                    if (lista == null) { lista = new List<object> { atual }; d[f.LocalName] = lista; }
                    lista.Add(v);
                }
                else d[f.LocalName] = v;
            }
            return d;
        }
    }
}
﻿namespace SmartCpg
{
    // ================================================================ banco de dados
    class Col
    {
        public string Nome, Tipo;
        public int Tam, Prec, Escala;
        public bool Identidade, Calculada, Nulo, TemDefault;

        // tamanho em caracteres (n... = 2 bytes por caractere); 0 = sem limite (max, text, ntext)
        public int Limite
        {
            get
            {
                if (Tam <= 0 || Tipo == "text" || Tipo == "ntext") return 0;
                return Tipo.StartsWith("n") ? Tam / 2 : Tam;
            }
        }
        public bool Pular { get { return Identidade || Calculada || Tipo == "timestamp" || Tipo == "rowversion"; } }
    }

    static class Tipos
    {
        public static readonly HashSet<string> Numericos = new HashSet<string> { "int", "bigint", "smallint", "tinyint", "decimal", "numeric", "money", "smallmoney", "float", "real" };
        public static readonly HashSet<string> Textos = new HashSet<string> { "char", "varchar", "nchar", "nvarchar", "text", "ntext" };
        public static readonly HashSet<string> Datas = new HashSet<string> { "datetime", "datetime2", "smalldatetime", "date", "datetimeoffset" };
        public static readonly HashSet<string> Binarios = new HashSet<string> { "image", "varbinary", "binary" };
        public const string MarcaChave = "«CHAVE»", MarcaUsr = "«USUARIO»";
    }

    class Smart
    {
        protected SqlConnection con;
        protected SqlTransaction tx;
        readonly Dictionary<string, List<Col>> cols = new Dictionary<string, List<Col>>();
        readonly Dictionary<string, List<string>> pks = new Dictionary<string, List<string>>();
        readonly Dictionary<string, List<List<string>>> idx = new Dictionary<string, List<List<string>>>();

        protected Smart() { }
        public Smart(SqlConnection c) { con = c; }

        // ---------- consultas
        SqlCommand Comando(string sql, object[] p, List<Col> tiposDosValores = null)
        {
            if (tx == null) tx = con.BeginTransaction();
            var sb = new StringBuilder();
            int k = 0;
            foreach (char c in sql)
            {
                if (c == '?') { sb.Append("@p").Append(k.ToString(U.Inv)); k++; }
                else sb.Append(c);
            }
            if (k != p.Length) throw new Erro("SQL com " + k + " marcas e " + p.Length + " valores: " + U.Cortar(sql, 120));
            var cmd = new SqlCommand(sb.ToString(), con, tx);
            cmd.CommandTimeout = 300;
            for (int i = 0; i < p.Length; i++)
                cmd.Parameters.Add(Parametro("@p" + i.ToString(U.Inv), p[i], tiposDosValores == null ? null : tiposDosValores[i]));
            return cmd;
        }

        static SqlParameter Parametro(string nome, object v, Col col)
        {
            var p = new SqlParameter { ParameterName = nome };
            if (col != null)
            {
                switch (col.Tipo)
                {
                    case "int": p.SqlDbType = SqlDbType.Int; break;
                    case "bigint": p.SqlDbType = SqlDbType.BigInt; break;
                    case "smallint": p.SqlDbType = SqlDbType.SmallInt; break;
                    case "tinyint": p.SqlDbType = SqlDbType.TinyInt; break;
                    case "bit": p.SqlDbType = SqlDbType.Bit; break;
                    case "decimal":
                    case "numeric":
                        p.SqlDbType = SqlDbType.Decimal;
                        if (col.Prec > 0) { p.Precision = (byte)col.Prec; p.Scale = (byte)col.Escala; }
                        break;
                    case "money": p.SqlDbType = SqlDbType.Money; break;
                    case "smallmoney": p.SqlDbType = SqlDbType.SmallMoney; break;
                    case "float": p.SqlDbType = SqlDbType.Float; break;
                    case "real": p.SqlDbType = SqlDbType.Real; break;
                    case "char": case "varchar": p.SqlDbType = SqlDbType.VarChar; p.Size = -1; break;
                    case "text": p.SqlDbType = SqlDbType.Text; break;
                    case "nchar": case "nvarchar": p.SqlDbType = SqlDbType.NVarChar; p.Size = -1; break;
                    case "ntext": p.SqlDbType = SqlDbType.NText; break;
                    case "datetime": p.SqlDbType = SqlDbType.DateTime; break;
                    case "smalldatetime": p.SqlDbType = SqlDbType.SmallDateTime; break;
                    case "date": p.SqlDbType = SqlDbType.Date; break;
                    case "datetime2": p.SqlDbType = SqlDbType.DateTime2; break;
                    case "image": p.SqlDbType = SqlDbType.Image; break;
                    case "varbinary": case "binary": p.SqlDbType = SqlDbType.VarBinary; p.Size = -1; break;
                    default: break;
                }
                p.Value = ValorNaColuna(v, col.Tipo);
                return p;
            }
            if (v == null) { p.SqlDbType = SqlDbType.NVarChar; p.Value = DBNull.Value; return p; }
            var s = v as string;
            if (s != null)
            {
                bool ansi = s.All(c => c < 256);
                p.SqlDbType = ansi ? SqlDbType.VarChar : SqlDbType.NVarChar;
                p.Size = Math.Max(s.Length, 1) <= 4000 ? Math.Max(s.Length, 1) : -1;
                p.Value = s;
                return p;
            }
            if (v is DateTime) { p.SqlDbType = SqlDbType.DateTime; p.Value = v; return p; }
            if (v is decimal) { p.SqlDbType = SqlDbType.Decimal; p.Value = v; return p; }
            if (v is int || v is short || v is byte) { p.SqlDbType = SqlDbType.Int; p.Value = Convert.ToInt32(v); return p; }
            if (v is long) { p.SqlDbType = SqlDbType.BigInt; p.Value = v; return p; }
            if (v is double || v is float) { p.SqlDbType = SqlDbType.Float; p.Value = Convert.ToDouble(v); return p; }
            if (v is bool) { p.SqlDbType = SqlDbType.Bit; p.Value = v; return p; }
            if (v is byte[]) { p.SqlDbType = SqlDbType.VarBinary; p.Size = -1; p.Value = v; return p; }
            p.Value = v;
            return p;
        }

        // Valor convertido para o tipo .NET da coluna (o SqlClient não converte sozinho em todos os casos).
        static object ValorNaColuna(object v, string tipo)
        {
            if (v == null) return DBNull.Value;
            if (v is bool && tipo != "bit") v = (bool)v ? 1 : 0;
            switch (tipo)
            {
                case "int": return Convert.ToInt32(U.Int(v));
                case "bigint": return U.Int(v);
                case "smallint": return Convert.ToInt16(U.Int(v));
                case "tinyint": return Convert.ToByte(U.Int(v));
                case "bit": return v is bool ? v : (object)(U.Dec(v) != 0);
                case "decimal": case "numeric": case "money": case "smallmoney": return U.Dec(v);
                case "float": return Convert.ToDouble(U.Dec(v));
                case "real": return Convert.ToSingle(U.Dec(v));
                case "char": case "varchar": case "nchar": case "nvarchar": case "text": case "ntext":
                    return v is string ? v : (object)(v is DateTime ? U.Iso((DateTime)v) : U.Txt(v));
                default: return v;
            }
        }

        public virtual List<Linha> Linhas(string sql, params object[] p)
        {
            using (var cmd = Comando(sql, p))
                return LerResultado(cmd);
        }

        static List<Linha> LerResultado(SqlCommand cmd)
        {
            using (var rd = cmd.ExecuteReader())
            {
                do
                {
                    if (rd.FieldCount == 0) continue;
                    var nomes = new string[rd.FieldCount];
                    for (int i = 0; i < nomes.Length; i++) nomes[i] = rd.GetName(i).ToLowerInvariant();
                    var saida = new List<Linha>();
                    while (rd.Read())
                    {
                        var l = new Linha();
                        for (int i = 0; i < nomes.Length; i++)
                        {
                            object v = rd.GetValue(i);
                            l[nomes[i]] = v is DBNull ? null : v;
                        }
                        saida.Add(l);
                    }
                    return saida;
                } while (rd.NextResult());
                return new List<Linha>();
            }
        }

        public virtual void Executar(string sql, params object[] p)
        {
            using (var cmd = Comando(sql, p))
                cmd.ExecuteNonQuery();
        }

        public object Valor(string sql, params object[] p)
        {
            var r = Linhas(sql, p);
            return r.Count > 0 && r[0].Count > 0 ? r[0].Values.First() : null;
        }

        public virtual List<Col> Colunas(string tabela)
        {
            List<Col> c;
            if (cols.TryGetValue(tabela, out c)) return c;
            c = Linhas(@"
                SELECT LOWER(c.name) AS nome, LOWER(t.name) AS tipo, c.max_length AS tam,
                       c.precision AS prec, c.scale AS escala,
                       c.is_identity AS identidade, c.is_computed AS calculada, c.is_nullable AS nulo,
                       CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END AS tem_default
                  FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                 WHERE c.object_id = OBJECT_ID(?) ORDER BY c.column_id", tabela)
                .Select(x => new Col {
                    Nome = U.Sv(x["nome"]), Tipo = U.Sv(x["tipo"]), Tam = (int)U.Int(x["tam"]),
                    Prec = (int)U.Int(x["prec"] ?? 0), Escala = (int)U.Int(x["escala"] ?? 0),
                    Identidade = Bool(x["identidade"]), Calculada = Bool(x["calculada"]),
                    Nulo = Bool(x["nulo"]), TemDefault = Bool(x["tem_default"]) }).ToList();
            if (c.Count == 0) throw new Erro("Tabela " + tabela + " não encontrada no banco.");
            cols[tabela] = c;
            return c;
        }

        protected static bool Bool(object v)
        {
            if (v == null) return false;
            if (v is bool) return (bool)v;
            return U.Dec(v) != 0;
        }

        public List<string> Nomes(string tabela) { return Colunas(tabela).Select(c => c.Nome).ToList(); }

        public bool TemColuna(string tabela, string coluna) { return Colunas(tabela).Any(c => c.Nome == coluna); }

        public Col Coluna(string tabela, string coluna) { return Colunas(tabela).FirstOrDefault(c => c.Nome == coluna); }

        public virtual List<string> Pk(string tabela)
        {
            List<string> r;
            if (!pks.TryGetValue(tabela, out r))
            {
                r = Linhas(@"
                SELECT LOWER(c.name) AS nome
                  FROM sys.indexes i
                  JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                  JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                 WHERE i.object_id = OBJECT_ID(?) AND i.is_primary_key = 1
                 ORDER BY ic.key_ordinal", tabela).Select(x => U.Sv(x["nome"])).ToList();
                pks[tabela] = r;
            }
            return r;
        }

        public virtual bool ExisteTabela(string tabela)
        {
            return Valor("SELECT OBJECT_ID(?) AS id", tabela) != null;
        }

        // Colunas-chave (em ordem) de cada índice da tabela.
        public virtual List<List<string>> Indices(string tabela)
        {
            List<List<string>> r;
            if (!idx.TryGetValue(tabela, out r))
            {
                var g = new List<KeyValuePair<object, List<string>>>();
                foreach (var x in Linhas(@"
                SELECT i.index_id AS idx, LOWER(c.name) AS coluna
                  FROM sys.indexes i
                  JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                  JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                 WHERE i.object_id = OBJECT_ID(?) AND ic.key_ordinal > 0
                 ORDER BY i.index_id, ic.key_ordinal", tabela))
                {
                    var grupo = g.FirstOrDefault(k => U.Igual(k.Key, x["idx"]));
                    if (grupo.Value == null) { grupo = new KeyValuePair<object, List<string>>(x["idx"], new List<string>()); g.Add(grupo); }
                    grupo.Value.Add(U.Sv(x["coluna"]));
                }
                r = g.Select(k => k.Value).ToList();
                idx[tabela] = r;
            }
            return r;
        }

        // Existe índice para achar `coluna` (com os filtros) sem varrer a tabela?
        public bool BuscaBarata(string tabela, IEnumerable<string> filtros, string coluna)
        {
            var alvo = new HashSet<string>(filtros) { coluna };
            return Indices(tabela).Any(ix => ix.Count > 0 && (ix[0] == coluna || new HashSet<string>(ix.Take(alvo.Count)).SetEquals(alvo)));
        }

        // Tabelas com par de colunas <prefixo>cpg_serie / <prefixo>cpg_num (fora a cpg).
        public virtual List<string[]> TabelasLigadas()
        {
            var achadas = new List<string[]>();
            foreach (var r in Linhas(@"
                SELECT LOWER(t.name) AS tabela, LOWER(c.name) AS coluna
                  FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id
                 WHERE c.name LIKE '%cpg[_]serie' AND t.name <> 'cpg'"))
            {
                string col = U.Sv(r["coluna"]);
                string prefixo = col.Substring(0, col.Length - "cpg_serie".Length);
                string colNum = prefixo + "cpg_num";
                if (Nomes(U.Sv(r["tabela"])).Contains(colNum)) achadas.Add(new[] { U.Sv(r["tabela"]), col, colNum });
            }
            return achadas;
        }

        // ---------- gravação
        public virtual long? Inserir(string tabela, Linha linha, string retornar = null)
        {
            var problemas = Banco.ValidarLinha(this, tabela, linha);
            if (problemas.Count > 0) throw new Erro(tabela + ": " + string.Join("; ", problemas));
            var cs = Colunas(tabela).Where(c => linha.ContainsKey(c.Nome) && !c.Identidade && !c.Calculada
                                              && c.Tipo != "timestamp" && c.Tipo != "rowversion").ToList();
            var valores = new List<object>();
            foreach (var c in cs)
            {
                object v = linha[c.Nome];
                var s = v as string;
                if (s != null && Tipos.Textos.Contains(c.Tipo) && c.Limite > 0 && s.Length > c.Limite)
                    v = s.TrimEnd();          // só sobra espaço no fim (ValidarLinha garantiu)
                valores.Add(v);
            }
            string nomes = string.Join(", ", cs.Select(c => "[" + c.Nome + "]"));
            string marcas = string.Join(", ", cs.Select(c => "?"));
            if (retornar == null)
            {
                using (var cmd = Comando("INSERT INTO [" + tabela + "] (" + nomes + ") VALUES (" + marcas + ")", valores.ToArray(), cs))
                    cmd.ExecuteNonQuery();
                return null;
            }
            // OUTPUT ... INTO funciona mesmo se a tabela tiver trigger
            using (var cmd = Comando("DECLARE @r TABLE (v BIGINT); INSERT INTO [" + tabela + "] (" + nomes + ") OUTPUT inserted.[" + retornar +
                                     "] INTO @r VALUES (" + marcas + "); SELECT v FROM @r;", valores.ToArray(), cs))
            {
                var r = LerResultado(cmd);
                return U.Int(r[0]["v"]);
            }
        }

        static string FiltroSerie(object serie) { return serie == null ? "cnt_serie IS NULL" : "cnt_serie = ?"; }

        static object[] Params(params object[] p) { return p.Where(x => x != null).ToArray(); }

        // Próximo número do contador SEM reservar (simulação: só lê).
        public virtual long EspiarContador(string tipo, object serie)
        {
            var r = Linhas("SELECT cnt_num AS v FROM cnt WHERE cnt_tipo = CAST(? AS VARCHAR(20)) AND " + FiltroSerie(serie),
                           Params(tipo, serie));
            if (r.Count != 1)
                throw new Erro("Contador CNT " + tipo + "/" + U.Py(serie) + ": " + r.Count + " registro(s) encontrados " +
                               "(esperado 1). Série nova? Lance um compromisso pela tela nesta série.");
            return U.Int(r[0]["v"] ?? 0) + 1;
        }

        // Próximo número do contador do Smart (tabela CNT), igual à tela.
        public virtual long Contador(string tipo, object serie)
        {
            var r = Linhas("DECLARE @r TABLE (v BIGINT); " +
                           "UPDATE cnt SET cnt_num = cnt_num + 1 OUTPUT inserted.cnt_num INTO @r " +
                           "WHERE cnt_tipo = CAST(? AS VARCHAR(20)) AND " + FiltroSerie(serie) + "; SELECT v FROM @r;",
                           Params(tipo, serie));
            if (r.Count != 1)
                throw new Erro("Contador CNT " + tipo + "/" + U.Py(serie) + ": " + r.Count + " registro(s) encontrados " +
                               "(esperado 1). Série nova? Lance um compromisso pela tela nesta série.");
            return U.Int(r[0]["v"]);
        }

        public virtual void AcertarContador(string tipo, object serie, long valor)
        {
            Executar("UPDATE cnt SET cnt_num = ? WHERE cnt_tipo = CAST(? AS VARCHAR(20)) AND " + FiltroSerie(serie),
                     Params(valor, tipo, serie));
        }

        public virtual void Commit()
        {
            if (tx != null) { tx.Commit(); tx.Dispose(); tx = null; }
        }

        public virtual void Rollback()
        {
            if (tx != null)
            {
                try { tx.Rollback(); } catch { }
                tx.Dispose();
                tx = null;
            }
        }

        public virtual void Fechar()
        {
            try { Rollback(); } catch { }
            if (con != null) con.Dispose();
        }
    }

    static class Banco
    {
        // (arquivo, {CHAVE: valor}) da seção [SMART] do Smart.ini. Como o Windows, vale a
        // 1ª ocorrência de cada chave; linhas com ; são comentário.
        public static KeyValuePair<string, Dictionary<string, string>> LerSmartIni()
        {
            var candidatos = new List<string>();
            string env = Environment.GetEnvironmentVariable("SMART_INI");
            if (!string.IsNullOrEmpty(env)) candidatos.Add(env);
            if (!string.IsNullOrEmpty(Config.SmartIni)) candidatos.Add(Config.SmartIni);
            candidatos.Add(Path.Combine(Programa.Pasta, "Smart.ini"));
            candidatos.Add(@"C:\Smart\Smart.ini");
            candidatos.Add(@"C:\Smart\Aplic12\Smart.ini");
            string arq = candidatos.FirstOrDefault(File.Exists);
            if (arq == null)
                throw new Sair("Não achei o Smart.ini (procurei em: " + string.Join("; ", candidatos) + ").\n" +
                               "Ponha o caminho em Config.SmartIni (ou \"smart_ini\" no SmartCpg.config.json) ou na variável SMART_INI.");
            byte[] bruto = File.ReadAllBytes(arq);
            string texto;
            try { texto = new UTF8Encoding(false, true).GetString(bruto).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { texto = U.Cp1252().GetString(bruto); }
            string secao = null;
            var dados = new Dictionary<string, string>();
            foreach (string linha in texto.Split('\n'))
            {
                string l = linha.Trim();
                if (l == "" || l.StartsWith(";")) continue;
                if (l.StartsWith("[") && l.Contains("]")) { secao = l.Substring(1, l.IndexOf(']') - 1).Trim().ToUpperInvariant(); continue; }
                int eq = l.IndexOf('=');
                if (secao == "SMART" && eq >= 0)
                {
                    string k = l.Substring(0, eq).Trim().ToUpperInvariant();
                    if (!dados.ContainsKey(k)) dados[k] = l.Substring(eq + 1).Trim();
                }
            }
            return new KeyValuePair<string, Dictionary<string, string>>(arq, dados);
        }

        static string Ini(Dictionary<string, string> ini, string k) { string v; return ini.TryGetValue(k, out v) ? v : ""; }

        static string LerSenha(string pergunta)
        {
            Console.Write(pergunta);
            var sb = new StringBuilder();
            try
            {
                while (true)
                {
                    var k = Console.ReadKey(true);
                    if (k.Key == ConsoleKey.Enter) break;
                    if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
                    if (k.KeyChar != '\0') sb.Append(k.KeyChar);
                }
            }
            catch (InvalidOperationException) { return Console.ReadLine() ?? ""; }   // entrada redirecionada
            Console.WriteLine();
            return sb.ToString();
        }

        public static Smart Conectar()
        {
#if TESTE
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMARTCPG_PONTE"))) return SmartPonte.Conectar();
#endif
            KeyValuePair<string, Dictionary<string, string>> lido;
            if (!string.IsNullOrWhiteSpace(Config.SqlServidor))
                lido = new KeyValuePair<string, Dictionary<string, string>>("SmartCpg.config.json (\"sql\")", new Dictionary<string, string> {
                    { "SERVERNAME", Config.SqlServidor ?? "" }, { "DATABASE", Config.SqlBanco ?? "" },
                    { "LOGID", Config.SqlUsuario ?? "" }, { "LOGPASS", Config.SqlSenha ?? "" } });
            else lido = LerSmartIni();
            string arq = lido.Key;
            var ini = lido.Value;
            string permitido = Config.BancoPermitido.Trim();
            string banco = Ini(ini, "DATABASE").Trim();
            string servidor = Ini(ini, "SERVERNAME").Trim();
            string usuario = (Ini(ini, "LOGID") != "" ? Ini(ini, "LOGID") : Ini(ini, "USERID")).Trim();
            string senha = Environment.GetEnvironmentVariable("SMART_SQL_SENHA");
            if (string.IsNullOrEmpty(senha)) senha = Ini(ini, "LOGPASS");
            if (!string.Equals(banco, permitido, StringComparison.OrdinalIgnoreCase))
                throw new Sair("O " + arq + " aponta para o banco '" + (banco == "" ? "(vazio)" : banco) + "'. Este programa só roda no banco de " +
                               "teste '" + permitido + "'. Nada foi feito.");
            if (servidor == "" || usuario == "") throw new Sair(arq + ": faltam ServerName e/ou LogId na seção [SMART].");
            if (string.IsNullOrEmpty(senha)) senha = LerSenha("Senha do SQL para " + usuario + "@" + servidor + " (não aparece ao digitar): ");
            string modo = (Config.Criptografia ?? "tentar").ToLowerInvariant();
            var opcoes = new List<KeyValuePair<string, bool>>();
            if (modo == "sim" || modo == "tentar") opcoes.Add(new KeyValuePair<string, bool>("criptografada", true));
            if (modo == "nao" || modo == "não" || modo == "tentar") opcoes.Add(new KeyValuePair<string, bool>("SEM criptografia", false));
            SqlConnection con = null;
            Exception erro = null;
            string como = null;
            foreach (var op in opcoes)
            {
                var csb = new SqlConnectionStringBuilder();
                csb.DataSource = servidor;
                csb.InitialCatalog = banco;
                csb.UserID = usuario;
                csb.Password = senha;
                csb.ConnectTimeout = 15;
                csb.ApplicationName = "smart_cpg";
                csb["Encrypt"] = op.Value ? "True" : "False";
                csb["TrustServerCertificate"] = "True";
                var c = new SqlConnection(csb.ConnectionString);
                try { c.Open(); con = c; como = op.Key; break; }
                catch (Exception e) { erro = e; c.Dispose(); }
            }
            if (con == null)
                throw new Sair("Não conectei em " + servidor + "/" + banco + ": " + (erro == null ? "?" : erro.Message) +
                               (erro != null && erro.Message.ToLowerInvariant().Contains("handshake")
                                   ? "\n(erro no handshake: servidor SQL antigo? Tente o .exe compilado pelo compilar_smartcpg.bat, do .NET Framework)" : ""));
            using (var cmd = new SqlCommand("SET NOCOUNT ON; SET LOCK_TIMEOUT " + Config.LockTimeoutMs.ToString(U.Inv) + ";", con))
                cmd.ExecuteNonQuery();
            string real;
            using (var cmd = new SqlCommand("SELECT DB_NAME()", con))
                real = (Convert.ToString(cmd.ExecuteScalar(), U.Inv) ?? "").Trim();
            if (!string.Equals(real, permitido, StringComparison.OrdinalIgnoreCase))
            {
                con.Dispose();
                throw new Sair("Conectei no banco '" + real + "', não no '" + permitido + "'. Parei sem fazer nada.");
            }
            Console.WriteLine("Conectado em " + servidor + "/" + real + " (SqlClient, conexão " + como + ") - configuração de " + arq);
            if (como == "SEM criptografia" && modo == "tentar")
                Console.WriteLine("   aviso: o servidor não aceitou conexão criptografada; a senha e os dados vão abertos na rede.");
            return new Smart(con);
        }

        static readonly Dictionary<string, KeyValuePair<decimal, decimal>> LimitesInt = new Dictionary<string, KeyValuePair<decimal, decimal>> {
            { "tinyint", new KeyValuePair<decimal, decimal>(0, 255) },
            { "smallint", new KeyValuePair<decimal, decimal>(short.MinValue, short.MaxValue) },
            { "int", new KeyValuePair<decimal, decimal>(int.MinValue, int.MaxValue) },
            { "bigint", new KeyValuePair<decimal, decimal>(long.MinValue, long.MaxValue) } };

        // O que o banco recusaria (ou cortaria calado) nesta linha: vazio em coluna obrigatória,
        // texto maior que a coluna, número que não cabe.
        public static List<string> ValidarLinha(Smart smart, string tabela, Linha linha)
        {
            var problemas = new List<string>();
            foreach (var c in smart.Colunas(tabela))
            {
                string n = c.Nome;
                if (c.Pular) continue;
                if (!linha.ContainsKey(n))
                {
                    if (!c.Nulo && !c.TemDefault) problemas.Add(n + " é obrigatória e ficou sem valor");
                    continue;
                }
                object v = linha[n];
                if (v == null)
                {
                    if (!c.Nulo) problemas.Add(n + " não aceita vazio");
                    continue;
                }
                var s = v as string;
                if (s != null && Tipos.Textos.Contains(c.Tipo) && c.Limite > 0)
                {
                    int tam = s.TrimEnd().Length;
                    if (tam > c.Limite) problemas.Add(n + " tem " + tam + " caracteres, a coluna aceita " + c.Limite + " (" + U.Repr(U.Cortar(s, 30)) + "...)");
                }
                else if (LimitesInt.ContainsKey(c.Tipo) && (v is int || v is long || v is short || v is byte || v is decimal))
                {
                    var lim = LimitesInt[c.Tipo];
                    decimal d = U.Dec(v);
                    if (d < lim.Key || d > lim.Value) problemas.Add(n + " = " + U.Py(v) + " não cabe em " + c.Tipo);
                }
                else if ((c.Tipo == "decimal" || c.Tipo == "numeric") && U.EhNumero(v) && c.Prec > 0)
                {
                    int inteiros = c.Prec - c.Escala;
                    decimal d = Math.Abs(U.Dec(v));
                    if (inteiros < 28 && d >= Pot10(inteiros))
                        problemas.Add(n + " = " + U.Py(v) + " não cabe em " + c.Tipo + "(" + c.Prec + "," + c.Escala + ")");
                }
            }
            return problemas;
        }

        static decimal Pot10(int n) { decimal r = 1; for (int i = 0; i < n; i++) r *= 10; return r; }

        // Próximo número pelo contador CNT (como a tela). gravar=false só espia o contador
        // (simulação, sem travar a CNT). Se o número já estiver usado (contador atrasado), para -
        // a não ser que Config.AcertarContador seja true.
        public static long ProximoNumero(Smart smart, RegraContador regra, string tabela, string coluna,
                                         List<KeyValuePair<string, object>> filtros, bool gravar)
        {
            if (regra == null)
                throw new Erro(tabela + "." + coluna + ": sem regra de numeração em Config.Contadores.");
            string tipo;
            object serie;
            if (!regra.SerieFixa)
            {
                tipo = regra.Tipo;
                var comSerie = filtros.Where(f => f.Key.Contains("serie")).ToList();
                serie = comSerie.Count > 0 ? comSerie[0].Value : (filtros.Count > 0 ? filtros[0].Value : null);
            }
            else { tipo = regra.Tipo; serie = regra.Serie; }
            long novo = gravar ? smart.Contador(tipo, serie) : smart.EspiarContador(tipo, serie);
            if (smart.BuscaBarata(tabela, filtros.Select(f => f.Key), coluna))
            {
                var cs = filtros.Select(f => f.Key).Concat(new[] { coluna }).ToList();
                string where = string.Join(" AND ", cs.Select(c => "[" + c + "] = ?"));
                var ps = filtros.Select(f => f.Value).Concat(new object[] { novo }).ToArray();
                object qt = smart.Valor("SELECT COUNT(*) AS qt FROM [" + tabela + "] WHERE " + where, ps);
                if (qt != null && U.Dec(qt) != 0)
                {
                    if (!Config.AcertarContador)
                        throw new Erro("Contador CNT " + tipo + "/" + U.Py(serie) + " atrasado: o número " + novo + " já existe em " +
                                       tabela + ". A tela vai bater no mesmo número. Peça ao suporte do Smart " +
                                       "para acertar a CNT (ou ligue Config.AcertarContador).");
                    string fw = string.Join(" AND ", filtros.Select(f => "[" + f.Key + "] = ?"));
                    object mx = smart.Valor("SELECT MAX([" + coluna + "]) AS mx FROM [" + tabela + "]" + (filtros.Count > 0 ? " WHERE " + fw : ""),
                                            filtros.Select(f => f.Value).ToArray());
                    novo = (mx == null ? 0 : U.Int(mx)) + 1;
                    if (gravar)
                    {
                        smart.AcertarContador(tipo, serie, novo);
                        Console.WriteLine("      contador " + tipo + "/" + U.Py(serie) + " estava atrasado; acertado para " + novo);
                    }
                }
            }
            return novo;
        }

        public static List<KeyValuePair<string, object>> Filtros(params object[] pares)
        {
            var r = new List<KeyValuePair<string, object>>();
            for (int i = 0; i + 1 < pares.Length; i += 2) r.Add(new KeyValuePair<string, object>((string)pares[i], pares[i + 1]));
            return r;
        }

        // Para o --inspecionar: contadores CNT perto do maior número usado.
        public static KeyValuePair<object, List<Linha>> SugerirContador(Smart smart, string tabela, string coluna)
        {
            object mx = smart.Valor("SELECT MAX([" + coluna + "]) AS mx FROM [" + tabela + "]");
            if (mx == null || !smart.ExisteTabela("cnt")) return new KeyValuePair<object, List<Linha>>(mx, new List<Linha>());
            return new KeyValuePair<object, List<Linha>>(mx, smart.Linhas("SELECT * FROM cnt WHERE cnt_num BETWEEN ? AND ?", U.Int(mx) - 5, U.Int(mx) + 50));
        }

        // Mesmo critério do DataWindow de classificação do compromisso.
        public static string FiltroClassificacao(Smart smart, string a = "m")
        {
            string f = a + ".mcc_tipo = 'P'";
            if (smart.TemColuna("mcc", "mcc_ind_cpg_geracao"))
                f += " AND (" + a + ".mcc_ind_cpg_geracao = 'S' OR (ISNULL(" + a + ".mcc_ind_cpg_geracao, 'N') = 'N' AND " + a + ".mcc_cre = 0))";
            return f;
        }

        public static bool EhClassificacao(Linha l)
        {
            if (U.T(U.G(l, "mcc_tipo")) != "P") return false;
            string ger = U.T(U.G(l, "mcc_ind_cpg_geracao"));
            return ger == "S" || ((ger == "" || ger == "N") && U.Dec0(U.G(l, "mcc_cre")) == 0);
        }
    }
}
﻿namespace SmartCpg
{
    // ================================================================ regras do Smart
    class IniSmart
    {
        public readonly Dictionary<string, string> V = new Dictionary<string, string>();
        public string Get(string g, string c, string padrao = "")
        {
            string v;
            return V.TryGetValue(g + "|" + c, out v) ? v : padrao;
        }
        public bool Tem(string g, string c) { return V.ContainsKey(g + "|" + c); }
    }

    class CfoInfo
    {
        public string Nome, Tipo;
        public object Cct;
    }

    class Cred
    {
        public object Cod, Cct;
        public List<object> Cods;
        public string Razao;
        public List<string> Fnes;
        public Linha Linha;
    }

    static class Regras
    {
        public static IniSmart LerIni(Smart smart)
        {
            var r = new IniSmart();
            foreach (var x in smart.Linhas("SELECT ini_ing_cod AS g, ini_cod AS c, ini_valor AS v FROM ini"))
                r.V[U.T(x["g"]).ToUpperInvariant() + "|" + U.T(x["c"]).ToUpperInvariant()] = U.T(x["v"]);
            return r;
        }

        public static readonly string[][] IniRelevantes = {
            new[] { "TESOUR", "CPG_CMP_TP" }, new[] { "TESOUR", "CPG_CMP_PC" }, new[] { "TESOUR", "GERAR_IMP" },
            new[] { "TESOUR", "T_LIM_ORC" }, new[] { "TESOUR", "CPG_LMT_AT" }, new[] { "TESOUR", "BX_CP_NAUT" },
            new[] { "TESOUR", "CPGDOC_DUP" }, new[] { "TESOUR", "MCC_OBS_DF" }, new[] { "TESOUR", "IMP_CPGAUT" },
            new[] { "TESOUR", "CPG_EMP_NE" }, new[] { "TESOUR", "PCC_FX_I" }, new[] { "CADGF", "SEPARA_CAL" },
            new[] { "SMART", "BD_IMG_CAX" } };

        // Parâmetros que mudam o comportamento da tela de um jeito que o programa não reproduz.
        public static List<string> ChecarIni(IniSmart ini)
        {
            var erros = new List<string>();
            if (ini.Get("CADGF", "SEPARA_CAL").ToUpperInvariant() == "S")
                erros.Add("CADGF/SEPARA_CAL=S: a tela prorroga vencimento em feriado bancário e o programa " +
                          "não tem o calendário. Lance à mão ou peça para ajustar o programa.");
            if (ini.Get("TESOUR", "CPG_CMP_PC").ToUpperInvariant() == "S")
                erros.Add("TESOUR/CPG_CMP_PC=S: competência por parcela, que o programa não trata.");
            return erros;
        }

        public static string ValidarUsuario(Smart smart, string login)
        {
            login = (login ?? "").Trim().ToUpperInvariant();
            if (login == "") throw new Erro("Informe --usuario com o login do Smart de quem está lançando.");
            if (smart.ExisteTabela("usr"))
            {
                var r = smart.Linhas("SELECT usr_login AS login FROM usr WHERE UPPER(usr_login) = ?", login);
                if (r.Count == 0) throw new Erro("Usuário " + login + " não existe na tabela USR do Smart.");
                return U.T(r[0]["login"]);
            }
            return login;
        }

        // Troca as descrições de Config.Fixos pelos códigos do banco.
        public static Linha ResolverFixos(Smart smart)
        {
            var res = new Linha();
            foreach (var f in Config.Fixos)
            {
                if (f.TemCodigo) { res[f.Campo] = f.Codigo; continue; }
                // sem acento e sem diferença de maiúscula ("CARTÃO DE CRÉDITO XYZ" = "CARTAO DE CREDITO XYZ")
                var todos = smart.Linhas("SELECT [" + f.Cod + "] AS cod, [" + f.Descr + "] AS descr FROM [" + f.Tabela + "]");
                string procura = U.MaiusculoSemAcento(f.Descricao).Trim();
                var achados = todos.Where(a => U.MaiusculoSemAcento(a["descr"]).Trim() == procura).ToList();
                if (achados.Count == 0) achados = todos.Where(a => U.MaiusculoSemAcento(a["descr"]).Contains(procura)).ToList();
                if (achados.Count != 1)
                {
                    string lista = achados.Count == 0 ? "nenhum" : string.Join("; ", achados.Select(a => U.Py(a["cod"]) + "=" + U.T(a["descr"])));
                    throw new Erro(f.Campo + ": '" + f.Descricao + "' em " + f.Tabela + " -> " + lista + ". " +
                                   "Ponha o código ou a descrição exata na configuração (aba Configuração > Hospital).");
                }
                res[f.Campo] = achados[0]["cod"];
            }
            return res;
        }

        // CFOs que a tela oferece no compromisso: tipo D/I/O, ativas, que não são superiores de
        // outras e que não são CFO de consumo de grupo de material.
        public static Dictionary<string, CfoInfo> CfosPermitidas(Smart smart)
        {
            var cols = new HashSet<string>(smart.Nomes("cfo"));
            var filtros = new List<string> { "c.cfo_tipo IN ('D', 'I', 'O')" };
            if (cols.Contains("cfo_status")) filtros.Add("ISNULL(c.cfo_status, 'A') <> 'I'");
            if (cols.Contains("cfo_cfo_cod")) filtros.Add("NOT EXISTS (SELECT 1 FROM cfo f WHERE f.cfo_cfo_cod = c.cfo_cod AND f.cfo_cod <> c.cfo_cod)");
            if (smart.ExisteTabela("gmm") && smart.TemColuna("gmm", "gmm_cfo_cod"))
                filtros.Add("NOT EXISTS (SELECT 1 FROM gmm g WHERE g.gmm_cfo_cod = c.cfo_cod)");
            string cct = cols.Contains("cfo_cct_cod") ? "c.cfo_cct_cod" : "NULL";
            var r = smart.Linhas("SELECT LTRIM(RTRIM(c.cfo_cod)) AS cod, LTRIM(RTRIM(c.cfo_nome)) AS nome, " +
                                 "c.cfo_tipo AS tipo, " + cct + " AS cct FROM cfo c WHERE " + string.Join(" AND ", filtros));
            var saida = new Dictionary<string, CfoInfo>();
            foreach (var x in r)
                saida[U.Sv(x["cod"])] = new CfoInfo { Nome = U.MaiusculoSemAcento(x["nome"]), Tipo = U.T(x["tipo"]), Cct = x["cct"] };
            return saida;
        }

        // Tira da lista as classes não autorizadas (Config.CfosProibidas): por código, pelo nome igual
        // (sem acento/maiúscula) ou, se nada for igual, pelo nome que contém o texto.
        public static Dictionary<string, string> TirarProibidas(Dictionary<string, CfoInfo> cfos, Action<string> log)
        {
            var tiradas = new Dictionary<string, string>();
            foreach (var item in Config.CfosProibidas)
            {
                string t = item.Trim();
                var mc = Regex.Match(t, @"^(\d+)\s*-");          // "180 - COMPRAS DE INFORMATICA" (lista do programa)
                if (mc.Success) t = mc.Groups[1].Value;
                var achou = cfos.Where(kv => kv.Key == t).Select(kv => kv.Key).ToList();
                if (achou.Count == 0 && Regex.IsMatch(t, @"^\d+$"))
                {
                    tiradas[t] = "(código " + t + ")";      // mesmo que nem esteja na lista, fica proibida
                    continue;
                }
                string n = U.MaiusculoSemAcento(t).Trim();
                if (achou.Count == 0) achou = cfos.Where(kv => kv.Value.Nome.Trim() == n).Select(kv => kv.Key).ToList();
                if (achou.Count == 0 && n.Length >= 4) achou = cfos.Where(kv => kv.Value.Nome.Contains(n)).Select(kv => kv.Key).ToList();
                if (achou.Count == 0) { if (log != null) log("   Classe não autorizada '" + t + "': não achei CFO com esse código/nome (ignorada)"); continue; }
                foreach (var k in achou) { tiradas[k] = cfos[k].Nome; cfos.Remove(k); }
            }
            if (tiradas.Count > 0 && log != null)
                log("   Classes não autorizadas (fora da IA e das regras): " + string.Join("; ", tiradas.Select(kv => kv.Key + " " + kv.Value)));
            return tiradas;
        }

        public static int CompetenciaDe(DateTime d, object formato = null)
        {
            if (formato != null)
            {
                long f = U.Int(formato);
                if (f > 0 && f <= 9999) return (d.Year % 100) * 100 + d.Month;
            }
            return d.Year * 100 + d.Month;
        }

        public static string CompetenciaTexto(object v)
        {
            long x = U.Int(v);
            long ano = x > 9999 ? x / 100 : 2000 + x / 100, mes = x % 100;
            return ano.ToString(U.Inv) + "/" + mes.ToString("00", U.Inv);
        }

        public static int? ParseCompetencia(object v, object formato = null)
        {
            if (v == null || U.T(v) == "") return null;
            if (v is DateTime) return CompetenciaDe(((DateTime)v).Date, formato);
            string s = U.T(v);
            if (U.EhNumero(v)) s = U.Txt(v);
            int ano, mes;
            var m = Regex.Match(s, @"^(\d{4})\s*[/\-.]?\s*(\d{1,2})$");
            if (m.Success) { ano = int.Parse(m.Groups[1].Value); mes = int.Parse(m.Groups[2].Value); }
            else
            {
                m = Regex.Match(s, @"^(\d{1,2})\s*[/\-.]\s*(\d{4})$");
                if (!m.Success) throw new FormatException("competência '" + s + "' inválida (use AAAA/MM)");
                mes = int.Parse(m.Groups[1].Value); ano = int.Parse(m.Groups[2].Value);
            }
            if (!(mes >= 1 && mes <= 12 && ano >= 2000 && ano <= 2100)) throw new FormatException("competência '" + s + "' inválida (use AAAA/MM)");
            return CompetenciaDe(new DateTime(ano, mes, 1), formato);
        }

        // Como a tela grava a competência: mês da emissão (E) ou do registro (R).
        // Devolve (regra, origem, confirmada). confirmada=false quando é palpite.
        public static Tuple<string, string, bool> RegraCompetencia(Smart smart, IniSmart ini, int serieMin)
        {
            string cfg = Config.Competencia;
            if (cfg == "E" || cfg == "R") return Tuple.Create(cfg, "definida em Config", true);
            var r = smart.Linhas(@"
        SELECT TOP 1000 cpg_dt_reg AS reg, cpg_dt_doc_emiss AS emi, cpg_yymm_competencia AS comp
          FROM cpg
         WHERE cpg_serie >= ? AND cpg_tipo_compromisso = 'N' AND cpg_nfe_num IS NULL
           AND cpg_dt_doc_emiss IS NOT NULL AND cpg_yymm_competencia IS NOT NULL
         ORDER BY cpg_serie DESC, cpg_num DESC", serieMin);
            int e = 0, rr = 0;
            foreach (var x in r)
            {
                DateTime? reg = U.ParaData(x["reg"]), emi = U.ParaData(x["emi"]);
                if (reg == null || emi == null) continue;
                long comp = U.Int(x["comp"]);
                if (reg.Value.Year == emi.Value.Year && reg.Value.Month == emi.Value.Month) continue;
                if (comp == CompetenciaDe(emi.Value, comp)) e++;
                else if (comp == CompetenciaDe(reg.Value, comp)) rr++;
            }
            int total = e + rr;
            string tp = ini.Get("TESOUR", "CPG_CMP_TP").ToUpperInvariant();
            if (total >= 5 && (double)e / total >= 0.8)
                return Tuple.Create("E", "histórico: " + e + " de " + total + " compromissos com competência = mês da emissão", true);
            if (total >= 5 && (double)rr / total >= 0.8)
                return Tuple.Create("R", "histórico: " + rr + " de " + total + " compromissos com competência = mês do registro", true);
            if (tp == "E")
                return Tuple.Create("E", "INI CPG_CMP_TP=E (histórico inconclusivo: " + e + " emissão x " + rr + " registro)", true);
            if (tp != "")
                return Tuple.Create("E", "PALPITE: INI CPG_CMP_TP=" + tp + ", valor que a documentação não explica, e histórico " +
                                         "inconclusivo (" + e + " emissão x " + rr + " registro)", false);
            return Tuple.Create("R", "padrão da tela (sem CPG_CMP_TP; histórico: " + e + " emissão x " + rr + " registro)", rr > 0 && e == 0);
        }
    }

    // Cadastro de fornecedores (EMP) lido UMA vez por execução, indexado pelo CNPJ.
    class Credores
    {
        static readonly HashSet<string> TokensImposto = new HashSet<string> { "pis", "cofins", "csl", "csll", "irrf", "inss", "iss", "pcc", "ir", "irpj", "crf" };
        static readonly HashSet<string> TokensFora = new HashSet<string> { "cfo", "cct", "ccr", "cod", "venc", "dia" };

        readonly Smart smart;
        readonly int serieMin;
        public readonly string ColFne, ColCct;
        public readonly List<string> ColsImposto = new List<string>();
        public readonly Dictionary<string, List<Linha>> PorCnpj = new Dictionary<string, List<Linha>>();

        public Credores(Smart smart, int serieMin)
        {
            this.smart = smart;
            this.serieMin = serieMin;
            var cols = smart.Colunas("emp").ToDictionary(c => c.Nome);
            foreach (var obrig in new[] { "emp_cod", "emp_cgc", "emp_raz_soc" })
                if (!cols.ContainsKey(obrig)) throw new Erro("EMP sem a coluna " + obrig + ".");
            ColFne = cols.ContainsKey("emp_fne_cod") ? "emp_fne_cod" : null;
            ColCct = cols.ContainsKey("emp_cct_cod") ? "emp_cct_cod" : null;
            var ignorar = new HashSet<string>(Config.EmpColunasImpostoIgnorar.Select(c => c.ToLowerInvariant()));
            foreach (var c in smart.Colunas("emp"))
            {
                var partes = new HashSet<string>(c.Nome.Split('_'));
                if (ignorar.Contains(c.Nome) || !partes.Overlaps(TokensImposto) || partes.Overlaps(TokensFora)) continue;
                if (Tipos.Numericos.Contains(c.Tipo) || ((c.Tipo == "char" || c.Tipo == "varchar") && c.Tam == 1)) ColsImposto.Add(c.Nome);
            }
            var extras = new[] { "emp_nome_fantasia", "emp_status", ColFne, ColCct }.Where(x => x != null && cols.ContainsKey(x));
            string sel = string.Join(", ", new[] { "emp_cod", "emp_cgc", "emp_raz_soc" }.Concat(extras).Concat(ColsImposto).Select(n => "[" + n + "]"));
            foreach (var x in smart.Linhas("SELECT " + sel + " FROM emp WHERE emp_cgc IS NOT NULL"))
            {
                string d = U.Digitos(x["emp_cgc"]);
                if (d.Length < 11) continue;
                List<Linha> l;
                if (!PorCnpj.TryGetValue(d, out l)) PorCnpj[d] = l = new List<Linha>();
                l.Add(x);
            }
        }

        public Cred Buscar(object cnpj)
        {
            List<Linha> achados;
            if (!PorCnpj.TryGetValue(U.Digitos(cnpj), out achados) || achados.Count == 0) return null;
            var ativos = achados.Where(a => { string s = U.T(U.G(a, "emp_status") ?? "A"); return s == "A" || s == ""; }).ToList();
            if (ativos.Count == 0)
                throw new Pular("fornecedor " + U.Py(cnpj) + " está inativo/suspenso no Smart (emp_cod " + string.Join(", ", achados.Select(a => U.Py(a["emp_cod"]))) + ")");
            if (ativos.Count > 1)      // mais de um cadastro ativo: o mais usado em compromissos
            {
                var usos = ativos.Select(a => U.Dec0(smart.Valor("SELECT COUNT(*) AS qt FROM cpg WHERE cpg_serie >= ? AND cpg_emp_cod = ?", serieMin, a["emp_cod"]))).ToList();
                ativos = ativos.Select((a, i) => new { a, u = usos[i], i }).OrderByDescending(x => x.u).ThenBy(x => x.i).Select(x => x.a).ToList();
            }
            var e = ativos[0];
            return new Cred {
                Cod = e["emp_cod"], Cods = achados.Select(x => x["emp_cod"]).ToList(),
                Razao = U.MaiusculoSemAcento(U.G(e, "emp_raz_soc") ?? U.G(e, "emp_nome_fantasia")),
                Fnes = ColFne == null ? new List<string>() : achados.Where(x => U.G(x, ColFne) != null && U.Sv(x[ColFne]) != "").Select(x => U.T(x[ColFne])).ToList(),
                Cct = ColCct != null ? U.G(e, ColCct) : null, Linha = e };
        }

        // Retenção no cadastro do fornecedor: (percentuais preenchidos, indicadores S/N marcados).
        public Tuple<List<string>, List<string>> Retencoes(Cred cred)
        {
            var perc = new List<string>();
            var ind = new List<string>();
            foreach (var n in ColsImposto)
            {
                object v = U.G(cred.Linha, n);
                if (v == null) continue;
                var s = v as string;
                if (s != null) { if (s.Trim().ToUpperInvariant() == "S") ind.Add(n + "=S"); }
                else if (U.EhNumero(v) && U.Dec(v) > 0) perc.Add(n + "=" + U.Py(v));
            }
            return Tuple.Create(perc, ind);
        }

        static readonly string[] ColsRetidoIpg = { "ipg_iss", "ipg_irrf", "ipg_inss", "ipg_imp_pis", "ipg_imp_cofins", "ipg_imp_cssl" };
        readonly Dictionary<string, Tuple<long, long>> historico = new Dictionary<string, Tuple<long, long>>();

        // Nos compromissos já lançados para este fornecedor: (quantos, quantos com imposto retido).
        public Tuple<long, long> HistoricoRetencao(List<object> cods)
        {
            string k = string.Join(",", cods.Select(U.TxtS));
            Tuple<long, long> r;
            if (historico.TryGetValue(k, out r)) return r;
            var cols = ColsRetidoIpg.Where(c => smart.TemColuna("ipg", c)).ToList();
            string marcas = string.Join(",", cods.Select(x => "?"));
            var ps = new List<object>(cods) { serieMin };
            long total = U.Int(smart.Valor("SELECT COUNT(*) AS qt FROM cpg c WHERE c.cpg_emp_cod IN (" + marcas + ") AND c.cpg_serie >= ?", ps.ToArray()) ?? 0);
            long retido = 0;
            if (cols.Count > 0 && total > 0)
                retido = U.Int(smart.Valor("SELECT COUNT(*) AS qt FROM ipg p JOIN cpg c ON c.cpg_serie = p.ipg_cpg_serie AND c.cpg_num = p.ipg_cpg_num " +
                                           "WHERE c.cpg_emp_cod IN (" + marcas + ") AND c.cpg_serie >= ? AND (" +
                                           string.Join(" OR ", cols.Select(c => "ISNULL(p." + c + ", 0) > 0")) + ")", ps.ToArray()) ?? 0);
            r = Tuple.Create(total, retido);
            historico[k] = r;
            return r;
        }
    }

    // Bloqueio de vencimento de compromissos (função TES TE_BVC). A estrutura não está
    // documentada: só é usada se existir a tabela BVC com 1 ou 2 colunas de data.
    class BloqueioVencimento
    {
        readonly Smart smart;
        public bool Ativo;
        public string Descricao = "não há tabela BVC";
        List<string> datas;
        string gcc;

        public BloqueioVencimento(Smart smart)
        {
            this.smart = smart;
            if (!smart.ExisteTabela("bvc")) return;
            var cols = smart.Colunas("bvc");
            datas = cols.Where(c => Tipos.Datas.Contains(c.Tipo)).Select(c => c.Nome).ToList();
            gcc = cols.Select(c => c.Nome).FirstOrDefault(n => n.EndsWith("gcc_cod"));
            object qt = smart.Valor("SELECT COUNT(*) AS qt FROM bvc");
            if (qt == null || U.Dec(qt) == 0) { Descricao = "tabela BVC vazia"; return; }
            if (datas.Count != 1 && datas.Count != 2)
                throw new Erro("Existe bloqueio de vencimento cadastrado (tabela BVC, " + U.Py(qt) + " linhas) com estrutura que o " +
                               "programa não conhece (" + string.Join(", ", cols.Select(c => c.Nome)) + ").");
            Ativo = true;
            Descricao = "tabela BVC: " + U.Py(qt) + " bloqueio(s), colunas " + string.Join(", ", datas) + (gcc != null ? ", empresa " + gcc : "");
        }

        public bool Bloqueado(DateTime d, object gccValor)
        {
            if (!Ativo) return false;
            string where;
            var p = new List<object> { d.Date };
            if (datas.Count == 1) where = "CAST([" + datas[0] + "] AS DATE) = CAST(? AS DATE)";
            else where = "CAST(? AS DATE) BETWEEN CAST([" + datas[0] + "] AS DATE) AND CAST([" + datas[1] + "] AS DATE)";
            if (gcc != null) { where += " AND ([" + gcc + "] IS NULL OR [" + gcc + "] = ?)"; p.Add(gccValor); }
            object qt = smart.Valor("SELECT COUNT(*) AS qt FROM bvc WHERE " + where, p.ToArray());
            return qt != null && U.Dec(qt) != 0;
        }
    }

    // ================================================================ políticas de coluna (anexo e auditoria)
    class Pol
    {
        public string K;
        public object V;
        public bool TemV;
        public Pol(string k) { K = k; }
        public Pol(string k, object v) { K = k; V = v; TemV = true; }
        public string Descrever() { return K + (TemV ? "(" + U.Repr(V) + ")" : ""); }
    }

    static class Politicas
    {
        static readonly Regex ReUsr = new Regex("usr|login|usuario");
        static readonly Regex ReMaq = new Regex("maq|host|estac|comput|micro|terminal|wks");

        // Para cada coluna: valor explícito, data/hora atual, usuário, máquina, valor constante
        // (igual em todas as amostras) ou nulo. Coluna que muda de linha para linha, não aceita
        // nulo e não tem regra -> erro (não chuta).
        public static Dictionary<string, Pol> Montar(List<Col> cols, List<Linha> amostra, Dictionary<string, Pol> explicitas,
                                                     string nomeTabela, List<string> avisos)
        {
            var pol = new Dictionary<string, Pol>();
            foreach (var c in cols)
            {
                string n = c.Nome;
                if (c.Pular) continue;
                if (explicitas.ContainsKey(n)) { pol[n] = explicitas[n]; continue; }
                var vals = amostra.Select(a => U.G(a, n)).ToList();
                if (Tipos.Datas.Contains(c.Tipo))
                    pol[n] = vals.Any(v => v != null) ? new Pol("agora") : new Pol("fixo", null);
                else if (Tipos.Textos.Contains(c.Tipo) && ReUsr.IsMatch(n))
                    pol[n] = vals.Any(v => v != null) ? new Pol("usuario") : new Pol("fixo", null);
                else if (Tipos.Textos.Contains(c.Tipo) && ReMaq.IsMatch(n))
                    pol[n] = vals.Any(v => v != null) ? new Pol("maquina") : new Pol("fixo", null);
                else if (vals.All(v => U.Igual(v, vals[0])))
                    pol[n] = new Pol("fixo", vals[0]);
                else if (c.Nulo)
                {
                    pol[n] = new Pol("fixo", null);
                    avisos.Add(nomeTabela + "." + n + " muda entre os registros da tela e vai VAZIO; se a tela preenche, diga o valor" +
                               (nomeTabela == "img" ? " em Config.AnexoValores[\"" + n + "\"]" : ""));
                }
                else
                    throw new Erro(nomeTabela + "." + n + " muda entre os registros feitos pela tela e não aceita nulo; o programa não " +
                                   "sabe que valor pôr. Rode --inspecionar e mande o resultado.");
            }
            return pol;
        }

        public static Linha Aplicar(Dictionary<string, Pol> pol, Dictionary<string, object> valores, string usuario)
        {
            var linha = new Linha();
            foreach (var kv in pol)
            {
                string n = kv.Key, k = kv.Value.K;
                if (k == "fixo") linha[n] = kv.Value.V;
                else if (k == "agora") { var a = DateTime.Now; linha[n] = new DateTime(a.Year, a.Month, a.Day, a.Hour, a.Minute, a.Second); }
                else if (k == "usuario") linha[n] = usuario;
                else if (k == "maquina") linha[n] = U.Maquina();
                else if (k == "ip") linha[n] = U.Ip();
                else if (valores.ContainsKey(k)) linha[n] = valores[k];
                else throw new Erro("política desconhecida " + kv.Value.Descrever() + " para " + n);
            }
            return linha;
        }

        // Valor -> JSON (com o tipo, para voltar igual). Mesmo formato do smart_cpg.py.
        public static object Ser(object v)
        {
            if (v is decimal) return new Linha { { "$dec", ((decimal)v).ToString(U.Inv) } };
            if (v is DateTime) return new Linha { { "$dt", U.Iso((DateTime)v) } };
            var b = v as byte[];
            if (b != null) return new Linha { { "$b", Convert.ToBase64String(b) } };
            if (v is double || v is float) return new Linha { { "$dec", Convert.ToDecimal(v).ToString(U.Inv) } };
            return v;
        }

        public static object Des(object v)
        {
            var d = v as Linha;
            if (d != null && d.Count == 1)
            {
                var kv = d.First();
                string x = U.Sv(kv.Value);
                if (kv.Key == "$dec") return decimal.Parse(x, NumberStyles.Float, U.Inv);
                if (kv.Key == "$dt") return DateTime.Parse(x, U.Inv, DateTimeStyles.None);
                if (kv.Key == "$d") return DateTime.ParseExact(x, "yyyy-MM-dd", U.Inv);
                if (kv.Key == "$b") return Convert.FromBase64String(x);
            }
            return v;
        }
    }
}
﻿namespace SmartCpg
{
    class Variante
    {
        public string Col;
        public object Val;
        public Dictionary<string, Pol> Pol;
    }

    // Reproduz o registro de auditoria (tabela AUD) que a tela grava ao incluir um compromisso
    // (função PAD 121). O formato é aprendido dos registros de inclusão que a própria tela gravou.
    // A AUD é lida em janelas pequenas (só os registros mais recentes) e o formato aprendido
    // fica guardado em aud_formato.json por Config.DiasCacheAuditoria dias. No texto do registro
    // entra a marca "[via smart_cpg usuário@máquina]" quando cabe, para a auditoria mostrar a origem.
    class Auditoria
    {
        const int AMOSTRA = 400;
        static readonly Regex PadraoChave = new Regex(@"^\d+\.\d+(\.\d+)?$");
        static readonly Regex ReUsr = new Regex("usr|login|usuario");
        static readonly Regex ReIp = new Regex(@"(^|_)ip($|_)");

        readonly Smart smart;
        readonly int padNum;
        public bool Ativo;
        public Dictionary<int, List<Variante>> Niveis = new Dictionary<int, List<Variante>>();
        public List<string> Avisos = new List<string>();
        public string Contador, ColMarca, ColSeriePk, ColChave, ColTipo, CodIncl, ColPad, ColData, Ordem, Descricao;
        public List<Linha> Amostra = new List<Linha>();
        bool ordemNumerica;
        readonly Dictionary<string, int> tam = new Dictionary<string, int>();
        string assinaturaCache;

        static string ArqCache { get { return Path.Combine(Programa.Pasta, "aud_formato.json"); } }

        public Auditoria(Smart smart, int padNum, string banco, string chaveModelo = null)
        {
            this.smart = smart;
            this.padNum = padNum;
            var r = smart.ExisteTabela("pad") ? smart.Linhas("SELECT * FROM pad WHERE pad_num = ?", padNum) : new List<Linha>();
            if (r.Count == 0) { Descricao = "função " + padNum + " não está na PAD: a tela não audita, nada a gravar"; return; }
            if (U.T(U.G(r[0], "pad_audit_incl")).ToUpperInvariant() != "S")
            {
                Descricao = "PAD " + padNum + " com PAD_AUDIT_INCL <> S: a tela não audita inclusão";
                return;
            }
            Ativo = true;
            if (!smart.ExisteTabela("aud")) throw new Erro("A PAD " + padNum + " manda auditar a inclusão, mas a tabela AUD não existe.");
            var cols = smart.Colunas("aud");
            var tipos = cols.ToDictionary(c => c.Nome);
            foreach (var c in cols.Where(c => Tipos.Textos.Contains(c.Tipo))) tam[c.Nome] = c.Limite == 0 ? int.MaxValue : c.Limite;
            ColPad = cols.Select(c => c.Nome).FirstOrDefault(n => n.EndsWith("pad_num"));
            if (ColPad == null) throw new Erro("AUD sem coluna *_pad_num: " + string.Join(", ", cols.Select(c => c.Nome)));
            ColData = cols.Where(c => Tipos.Datas.Contains(c.Tipo)).Select(c => c.Nome).FirstOrDefault();
            this.chaveModelo = chaveModelo;
            if (PrepararPixeon(cols, tipos)) return;
            var pk = smart.Pk("aud");
            if (pk.Count == 1 && Tipos.Numericos.Contains(tipos[pk[0]].Tipo))
            {
                Ordem = pk[0]; ordemNumerica = true;
                if (!tipos[pk[0]].Identidade) Contador = pk[0];
            }
            else if (pk.Count == 2 && pk.All(c => Tipos.Numericos.Contains(tipos[c].Tipo)))
            {
                // chave (série, número), ex.: aud_serie + aud_num: o número vem de um contador por série
                string s = pk.FirstOrDefault(c => c.Contains("serie")) ?? pk[0];
                string n = pk.First(c => c != s);
                ColSeriePk = s; Ordem = n; ordemNumerica = true;
                if (!tipos[n].Identidade) Contador = n;
            }
            else { Ordem = ColData; ordemNumerica = false; }
            if (Ordem == null) throw new Erro("AUD sem chave numérica nem data para achar os registros mais recentes.");
            assinaturaCache = "v2|" + banco + "|" + padNum + "|" +
                U.Sha256Texto(string.Join("|", cols.Select(c => c.Nome + ":" + c.Tipo + ":" + c.Tam))).Substring(0, 16);
            if (LerCache()) { ConferirModelo(); return; }
            Aprender(cols);
            if (Ativo) GravarCache();
        }

        readonly string chaveModelo;
        public List<Linha> LinhasDoModelo = new List<Linha>();

        // A tela gravou auditoria no compromisso-modelo (lançado por ela)? Se não gravou, o
        // programa também não grava: a AUD fica igual à de um lançamento feito pela tela.
        bool ConferirModelo()
        {
            if (chaveModelo == null || ColChave == null) return true;
            LinhasDoModelo = smart.Linhas("SELECT TOP 200 * FROM [aud] WHERE [" + ColPad + "] = ? AND ([" + ColChave + "] = ? OR [" + ColChave + "] LIKE ?)",
                                          padNum, chaveModelo, chaveModelo + ".%");
            if (LinhasDoModelo.Count > 0) return true;
            Ativo = false;
            Niveis.Clear();
            Descricao = "a tela NÃO gravou auditoria (função " + padNum + ") no compromisso-modelo " + chaveModelo +
                        ", lançado por ela: o programa também não grava na AUD";
            return false;
        }

        // ================= AUD no formato da tela Pixeon (tesour50) =================
        // Produção (126.9071, 19/11/2026): para cada INSERT a tela grava uma linha com
        //   aud_serie = ano-1900, aud_num = CNT AUD/série, aud_pad_num = 121, aud_tipo = 'I',
        //   aud_chave = "126.9071" (cpg) ou "126.9071.1" (ipg),
        //   aud_sqlsyntax = "INSERT INTO cpg ( colunas não nulas ) VALUES ( valores )",
        //   aud_dados = "Inclusão: Compromisso a Pagar" + uma linha "Rótulo = valor" por coluna,
        //   aud_modulo/aud_versao/aud_maquina/aud_user_so/aud_gr_ses_id da sessão da tela.
        // A classificação (mcc) e o anexo (img) não são auditados pela tela.
        public bool FormatoPixeon;
        List<Col> colsAud;
        readonly Dictionary<string, string> rotulos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "cpg.cpg_serie", "Série do compromisso" }, { "cpg.cpg_num", "Número do compromisso" },
            { "cpg.cpg_tipo_compromisso", "Tipo de Compromisso" }, { "cpg.cpg_dt_reg", "Data de registro" },
            { "cpg.cpg_emp_cod", "Pessoa Jurídica" }, { "cpg.cpg_fis_jur", "Tipo de credor" }, { "cpg.cpg_doc", "Documento" },
            { "cpg.cpg_credor", "Nome do credor" }, { "cpg.cpg_tot_parc", "Quantidade de parcelas" },
            { "ipg.ipg_parc", "Número da Parcela" }, { "ipg.ipg_dt_vcto", "Data de Vencimento" }, { "ipg.ipg_valor", "Valor da Parcela" },
            { "ipg.ipg_dt_pgto", "Data do Pagamento" }, { "ipg.ipg_imp_pis", "PIS" }, { "ipg.ipg_imp_cofins", "COFINS" },
            { "ipg.ipg_imp_cssl", "CSLL" } };
        readonly Dictionary<string, string> cabecalhos = new Dictionary<string, string> {
            { "cpg", "Inclusão: Compromisso a Pagar" }, { "ipg", "Inclusão: Parcela do Compromisso a Pagar" } };
        readonly Dictionary<string, List<string>> ordens = new Dictionary<string, List<string>> {
            { "ipg", new List<string> { "ipg_cpg_serie", "ipg_cpg_num", "ipg_parc", "ipg_dt_vcto", "ipg_valor", "ipg_dt_pgto", "ipg_status",
                                        "ipg_valor_multa", "ipg_valor_complemento", "ipg_iss", "ipg_irrf", "ipg_inss", "ipg_valor_ad",
                                        "ipg_desp_ac", "ipg_imp_pis", "ipg_imp_cofins", "ipg_imp_cssl", "ipg_usr_login" } } };
        string quebra = "\r\n";
        Linha exemploTela;      // uma inclusão recente gravada pela tela (para as colunas da sessão)
        static readonly string[] ColsPixeon = { "aud_serie", "aud_num", "aud_pad_num", "aud_tipo", "aud_chave", "aud_sqlsyntax", "aud_dados" };
        static readonly Regex ReIns = new Regex(@"^\s*INSERT\s+INTO\s+(\w+)\s*\(\s*(.*?)(\s*\)\s*VALUES|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        static readonly Regex ReUpd = new Regex(@"^\s*UPDATE\s+(\w+)\s+SET\s+(.*?)(\s+WHERE\s|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        bool PrepararPixeon(List<Col> cols, Dictionary<string, Col> tipos)
        {
            var nomes = new HashSet<string>(cols.Select(c => c.Nome), StringComparer.OrdinalIgnoreCase);
            if (!ColsPixeon.All(nomes.Contains)) return false;
            FormatoPixeon = true;
            colsAud = cols;
            ColSeriePk = "aud_serie"; Ordem = "aud_num"; ordemNumerica = true;
            Contador = tipos["aud_num"].Identidade ? null : "aud_num";
            ColChave = "aud_chave"; ColTipo = "aud_tipo"; CodIncl = "I"; ColPad = "aud_pad_num";
            if (nomes.Contains("aud_dthr")) ColData = "aud_dthr";
            // aprende rótulos, ordem das colunas e cabeçalhos com as auditorias recentes da tela
            try
            {
                Amostra = LerAudN(60, "[aud_tipo] IN ('I', 'A')");
                foreach (var a in Amostra) AprenderPixeon(a);
                exemploTela = Amostra.FirstOrDefault(a => U.T(U.G(a, "aud_tipo")) == "I" &&
                                                          !U.T(U.G(a, "aud_modulo")).Equals(Config.AudModulo, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception e) { Avisos.Add("AUD: não consegui ler as auditorias recentes da tela (" + e.Message + "); uso o formato de 19/11/2026"); }
            if (chaveModelo != null)
                try
                {
                    LinhasDoModelo = Amostra.Where(a => { string ch = U.T(U.G(a, "aud_chave")); return ch == chaveModelo || ch.StartsWith(chaveModelo + "."); }).ToList();
                }
                catch { }
            Descricao = "AUD no formato da tela (aud_sqlsyntax/aud_dados): 1 linha 'I' do compromisso e 1 por parcela, série " +
                        (DateTime.Now.Year - 1900) + ", número pelo contador CNT AUD, aud_modulo='" + Config.AudModulo + "'" +
                        (Amostra.Count > 0 ? "; formato conferido com " + Amostra.Count + " auditorias recentes da tela" : "; SEM auditorias da tela para conferir");
            if (Amostra.Count == 0) Avisos.Add("AUD: não achei auditorias recentes da função " + padNum + " (a tela não está auditando neste banco?)");
            return true;
        }

        // Tira de uma linha da tela: cabeçalho, ordem das colunas e rótulos (pareando a lista de
        // colunas do SQL com as linhas "Rótulo = valor" do aud_dados).
        int AprenderPixeon(Linha a)
        {
            string sql = U.Sv(U.G(a, "aud_sqlsyntax")) ?? "", dados = U.Sv(U.G(a, "aud_dados")) ?? "";
            if (dados.Contains("\r\n")) quebra = "\r\n"; else if (dados.Contains("\n")) quebra = "\n";
            var linhas = dados.Replace("\r\n", "\n").Split('\n').ToList();
            string tabela; List<string> colunas;
            var mi = ReIns.Match(sql);
            var mu = ReUpd.Match(sql);
            if (mi.Success)
            {
                tabela = mi.Groups[1].Value.ToLowerInvariant();
                colunas = mi.Groups[2].Value.Split(',').Select(x => x.Trim().ToLowerInvariant()).Where(x => x != "").ToList();
                if (mi.Groups[3].Value == "" && colunas.Count > 0) colunas.RemoveAt(colunas.Count - 1);    // cortada no fim
                if (linhas.Count > 0 && !linhas[0].Contains(" = "))
                {
                    cabecalhos[tabela] = linhas[0].Trim();
                    linhas.RemoveAt(0);
                }
                {
                    List<string> o;
                    if (!ordens.TryGetValue(tabela, out o) || colunas.Count > o.Count) ordens[tabela] = colunas.ToList();
                }
            }
            else if (mu.Success)
            {
                tabela = mu.Groups[1].Value.ToLowerInvariant();
                colunas = Regex.Split(mu.Groups[2].Value, @",\s*(?=\w+\s*=)").Select(x => x.Split('=')[0].Trim().ToLowerInvariant()).ToList();
                if (mu.Groups[3].Value == "" && colunas.Count > 0) colunas.RemoveAt(colunas.Count - 1);
            }
            else return 0;
            int n = 0;
            for (int i = 0; i < colunas.Count && i < linhas.Count; i++)
            {
                int k = linhas[i].IndexOf(" = ", StringComparison.Ordinal);
                if (k <= 0) break;
                string rot = linhas[i].Substring(0, k);
                if (rot.Contains(".") && !rot.Equals(tabela + "." + colunas[i], StringComparison.OrdinalIgnoreCase)) break;   // desalinhou
                rotulos[tabela + "." + colunas[i]] = rot;
                n++;
            }
            return n;
        }

        static string SqlValor(object v, Col c)
        {
            if (v == null) return "NULL";
            if (v is DateTime) return "'" + ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss.fff", U.Inv) + "'";
            if (v is string) return "'" + ((string)v).Replace("'", "''") + "'";
            if (v is bool) return (bool)v ? "1" : "0";
            if (v is decimal || v is double || v is float)
            {
                decimal d = Convert.ToDecimal(v, U.Inv);
                int esc = c != null && c.Escala > 0 ? c.Escala : 2;
                if (c != null && (c.Tipo == "int" || c.Tipo == "smallint" || c.Tipo == "bigint" || c.Tipo == "tinyint")) esc = 0;
                return d.ToString("F" + esc, U.Inv);
            }
            return Convert.ToString(v, U.Inv);
        }

        static string DadosValor(object v)
        {
            if (v == null) return "NULL";
            if (v is DateTime) return "'" + ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", U.Inv) + "'";
            if (v is string) return "'" + (string)v + "'";
            if (v is bool) return (bool)v ? "1" : "0";
            if (v is decimal || v is double || v is float)
                return Convert.ToDecimal(v, U.Inv).ToString("0.##########", U.Inv).Replace('.', ',');
            return Convert.ToString(v, U.Inv);
        }

        string Cortar(string col, string texto)
        {
            int lim;
            if (texto != null && tam.TryGetValue(col, out lim) && lim > 0 && texto.Length > lim) return texto.Substring(0, lim);
            return texto;
        }

        // Linhas de AUD (formato da tela) para as linhas cpg/ipg que o programa grava.
        public List<Linha> LinhasPixeon(IEnumerable<KeyValuePair<string, Linha>> gravadas, string usuario)
        {
            var saida = new List<Linha>();
            if (!Ativo || !FormatoPixeon) return saida;
            var colsTab = new Dictionary<string, List<Col>>();
            var agora = DateTime.Now;
            foreach (var kv in gravadas)
            {
                string t = kv.Key;
                if (t != "cpg" && t != "ipg" && t != "emp") continue;
                List<Col> ct;
                if (!colsTab.TryGetValue(t, out ct)) colsTab[t] = ct = smart.Colunas(t);
                var linha = kv.Value;
                var naoNulas = ct.Where(c => linha.ContainsKey(c.Nome) && linha[c.Nome] != null).Select(c => c.Nome).ToList();
                List<string> ordem;
                ordens.TryGetValue(t, out ordem);
                var cols = new List<string>();
                if (ordem != null) cols.AddRange(ordem.Where(naoNulas.Contains));
                cols.AddRange(naoNulas.Where(c => !cols.Contains(c)));
                var porNome = ct.ToDictionary(c => c.Nome, StringComparer.OrdinalIgnoreCase);
                string sql = "INSERT INTO " + t + " ( " + string.Join(", ", cols) + " ) VALUES ( " +
                             string.Join(", ", cols.Select(c => SqlValor(linha[c], porNome[c]))) + " )";
                var dl = new List<string> { cabecalhos.ContainsKey(t) ? cabecalhos[t] : "Inclusão: " + t };
                foreach (var c in cols)
                {
                    string rot;
                    if (!rotulos.TryGetValue(t + "." + c, out rot)) rot = t + "." + c;
                    dl.Add(rot + " = " + DadosValor(linha[c]));
                }
                string chave = t == "cpg" ? U.Py(linha["cpg_serie"]) + "." + U.Py(linha["cpg_num"])
                             : t == "emp" ? U.Py(linha["emp_cod"])
                             : U.Py(linha["ipg_cpg_serie"]) + "." + U.Py(linha["ipg_cpg_num"]) + "." + U.Py(linha["ipg_parc"]);
                saida.Add(MontarAud("I", chave, sql, string.Join(quebra, dl), usuario, agora));
            }
            return saida;
        }

        // Linha de AUD de alteração ('A'), como a tela grava: "UPDATE cpg SET col = val WHERE ..." e
        // "Rótulo = valor" das colunas alteradas (sem cabeçalho).
        public Linha LinhaAlteracao(string tabela, string chave, Linha novos, string where, string usuario)
        {
            if (!Ativo || !FormatoPixeon) return null;
            var porNome = smart.Colunas(tabela).ToDictionary(c => c.Nome, StringComparer.OrdinalIgnoreCase);
            var cols = novos.Keys.ToList();
            string sql = "UPDATE " + tabela + " SET " + string.Join(", ", cols.Select(c => c + " = " + SqlValor(novos[c], porNome.ContainsKey(c) ? porNome[c] : null))) +
                         " WHERE " + where;
            var dl = new List<string>();
            foreach (var c in cols)
            {
                string rot;
                if (!rotulos.TryGetValue(tabela + "." + c, out rot)) rot = tabela + "." + c;
                dl.Add(rot + " = " + DadosValor(novos[c]));
            }
            return MontarAud("A", chave, sql, string.Join(quebra, dl), usuario, DateTime.Now);
        }

        Linha MontarAud(string tipo, string chave, string sql, string dados, string usuario, DateTime agora)
        {
                var aud = new Linha();
                foreach (var c in colsAud)
                {
                    if (c.Pular) continue;
                    object v;
                    switch (c.Nome.ToLowerInvariant())
                    {
                        case "aud_serie": v = agora.Year - 1900; break;
                        case "aud_num": v = null; break;                     // contador, no Lancar
                        case "aud_pad_num": v = padNum; break;
                        case "aud_usr_login": v = usuario; break;
                        case "aud_dthr": v = agora; break;
                        case "aud_tipo": v = tipo; break;
                        case "aud_chave": v = chave; break;
                        case "aud_sqlsyntax": v = sql; break;
                        case "aud_dados": v = dados; break;
                        case "aud_modulo": v = Config.AudModulo; break;
                        case "aud_versao": v = VersaoPrograma; break;
                        case "aud_maquina": v = Environment.MachineName; break;
                        case "aud_user_so": v = Environment.UserName; break;
                        default:
                            // resto (aud_dwsyntax, aud_gr_ses_id, aud_mot_*, aud_dados_new/old): vazio como na tela
                            object ex = exemploTela == null ? null : U.G(exemploTela, c.Nome);
                            v = ex is string && (string)ex == "" ? "" : null;
                            if (v == null && !c.Nulo && Tipos.Textos.Contains(c.Tipo)) v = "";
                            break;
                    }
                    if (v is string) v = Cortar(c.Nome, (string)v);
                    aud[c.Nome] = v;
                }
                return aud;
        }

        public List<string> DescreverPixeon()
        {
            var r = new List<string>();
            foreach (var kv in cabecalhos) r.Add(kv.Key + ": cabeçalho '" + kv.Value + "'");
            foreach (var kv in ordens) r.Add(kv.Key + ": ordem das colunas " + string.Join(", ", kv.Value));
            r.Add("rótulos: " + string.Join("; ", rotulos.Select(kv => kv.Key + "=" + kv.Value)));
            r.Add("origem: aud_modulo='" + Config.AudModulo + "', aud_versao='" + VersaoPrograma + "', aud_maquina/aud_user_so desta máquina");
            return r;
        }

        public const string VersaoPrograma = "2026.11.19";

        // ---------- leitura limitada da AUD (a AUD é enorme; não varre a tabela)
        List<Linha> LerAud(string extra = "", params object[] ps)
        {
            return LerAudN(AMOSTRA, extra, ps);
        }

        // Série mais nova da AUD. A tela usa ano-1900 (126); MAX() não serve porque há linhas
        // antigas com série 2025 (função 39) que ficariam por cima.
        public static object SerieRecente(Smart smart, string colSerie, string colNum)
        {
            foreach (long sr in new long[] { DateTime.Now.Year - 1900, DateTime.Now.Year })
                if (smart.Valor("SELECT TOP 1 [" + colNum + "] AS n FROM [aud] WHERE [" + colSerie + "] = ?", sr) != null) return sr;
            return smart.Valor("SELECT MAX([" + colSerie + "]) AS mx FROM [aud]");
        }

        List<Linha> LerAudN(int AMOSTRA, string extra = "", params object[] ps)
        {
            string bas = "[" + ColPad + "] = ?" + (extra != "" ? " AND " + extra : "");
            string topo = "SELECT TOP " + AMOSTRA + " * FROM [aud] WHERE ";
            string fim = " ORDER BY [" + Ordem + "] DESC";
            Func<object[], object[]> junta = antes => antes.Concat(ps).ToArray();
            if (smart.Indices("aud").Any(ix => ix.Count > 0 && ix[0] == ColPad))       // índice pela função: direto
                return smart.Linhas(topo + bas + fim, junta(new object[] { padNum }));
            if (ColSeriePk != null)                  // chave (série, número): as séries mais novas, em janelas
            {
                string s = ColSeriePk;
                object mxs = SerieRecente(smart, s, Ordem);
                var saida = new List<Linha>();
                if (mxs == null) return saida;
                for (int k = 0; k < 3; k++)
                {
                    long serie = U.Int(mxs) - k;
                    object mxn = smart.Valor("SELECT MAX([" + Ordem + "]) AS mx FROM [aud] WHERE [" + s + "] = ?", serie);
                    if (mxn == null) continue;
                    int falta = AMOSTRA - saida.Count;
                    long janela = 20000;
                    List<Linha> r;
                    while (true)
                    {
                        r = smart.Linhas("SELECT TOP " + falta + " * FROM [aud] WHERE [" + s + "] = ? AND [" + Ordem + "] > ? AND " + bas + fim,
                                         junta(new object[] { serie, U.Int(mxn) - janela, padNum }));
                        if (r.Count >= falta || janela >= U.Int(mxn) || janela >= 5000000) break;
                        janela *= 5;
                    }
                    saida.AddRange(r);
                    if (saida.Count >= AMOSTRA) break;
                }
                return saida;
            }
            if (ordemNumerica)
            {
                object mx = smart.Valor("SELECT MAX([" + Ordem + "]) AS mx FROM [aud]");
                if (mx == null) return new List<Linha>();
                long janela = 20000;
                while (true)
                {
                    var r = smart.Linhas(topo + "[" + Ordem + "] > ? AND " + bas + fim, junta(new object[] { U.Int(mx) - janela, padNum }));
                    if (r.Count >= AMOSTRA || janela >= U.Int(mx) || janela >= 5000000) return r;
                    janela *= 5;
                }
            }
            int dias = 15;
            while (true)
            {
                var desde = DateTime.Now.AddDays(-dias);
                var r = smart.Linhas(topo + "[" + Ordem + "] >= ? AND " + bas + fim, junta(new object[] { desde, padNum }));
                if (r.Count >= AMOSTRA || dias >= 3000) return r;
                dias *= 4;
            }
        }

        void Aprender(List<Col> cols)
        {
            var textos = cols.Where(c => Tipos.Textos.Contains(c.Tipo)).Select(c => c.Nome).ToList();
            var amostra = LerAud();
            if (amostra.Count == 0)
                throw new Erro("Não há nenhum registro de auditoria da função " + padNum + " na AUD. Lance pelo menos 3 " +
                               "compromissos pela tela neste banco e rode de novo.");
            // coluna que guarda a chave "serie.numero[.parcela]" (o chave_audit do DataWindow)
            Func<string, double> taxa = col => (double)amostra.Count(a => PadraoChave.IsMatch(U.T(U.G(a, col)))) / amostra.Count;
            var cands = textos.Select(c => new { t = taxa(c), c }).OrderByDescending(x => x.t)
                              .ThenByDescending(x => x.c, StringComparer.Ordinal).ToList();
            if (cands.Count == 0 || cands[0].t < 0.5) throw new Erro("Não achei na AUD a coluna com a chave 'serie.numero' do compromisso.");
            ColChave = cands[0].c;
            // coluna do tipo de operação (inclusão/alteração/exclusão)
            ColTipo = null; CodIncl = null;
            foreach (var c in textos)
            {
                if (c == ColChave) continue;
                var vals = new HashSet<string>(amostra.Select(a => U.T(U.G(a, c))));
                vals.Remove("");
                if (vals.Count >= 1 && vals.Count <= 6)
                {
                    var inc = vals.Where(v =>
                    {
                        string x = v.ToUpperInvariant();
                        return x == "I" || x == "INC" || x == "INS" || x.StartsWith("INCL") || x.StartsWith("INSER");
                    }).ToList();
                    if (inc.Count == 1) { ColTipo = c; CodIncl = inc[0]; break; }
                }
            }
            if (ColTipo == null) throw new Erro("Não identifiquei na AUD a coluna que diz se é inclusão/alteração/exclusão.");
            if (!ConferirModelo()) return;
            var incl = amostra.Where(a => U.T(U.G(a, ColTipo)) == CodIncl).ToList();
            if (incl.Count < 30)      // poucas inclusões na janela: busca só as inclusões
                incl = LerAud("[" + ColTipo + "] = ?", CodIncl);
            Amostra = incl;
            var grupos = new Dictionary<string, List<Linha>>();
            var ordemGrupos = new List<string>();
            foreach (var a in incl)
            {
                string ch = U.T(U.G(a, ColChave));
                if (!PadraoChave.IsMatch(ch)) continue;
                List<Linha> g;
                if (!grupos.TryGetValue(ch, out g)) { grupos[ch] = g = new List<Linha>(); ordemGrupos.Add(ch); }
                g.Add(a);
            }
            string colUsr = textos.FirstOrDefault(c => ReUsr.IsMatch(c));
            foreach (int nivel in new[] { 2, 3 })
            {
                var chaves = ordemGrupos.Where(k => k.Count(ch => ch == '.') + 1 == nivel).ToList();
                if (chaves.Count == 0) continue;
                if (chaves.Count < 3)
                    throw new Erro("Só " + chaves.Count + " inclusão(ões) de nível " + nivel + " na AUD para aprender o formato; " +
                                   "lance mais compromissos pela tela neste banco.");
                int uma = chaves.Count(k => grupos[k].Count == 1);
                if (uma >= 0.8 * chaves.Count)
                {
                    // uma linha por inclusão (as chaves repetidas são regravações da tela: vale a 1ª)
                    var rs = chaves.Select(k => Primeira(grupos[k])).ToList();
                    Niveis[nivel] = new List<Variante> { new Variante { Col = null, Val = null, Pol = PoliticasNivel(cols, rs, colUsr) } };
                }
                else Niveis[nivel] = Variantes(cols, grupos, chaves, colUsr, nivel);
            }
            if (!Niveis.ContainsKey(2)) throw new Erro("A AUD não tem inclusão de compromisso (chave serie.numero).");
            ColMarca = Niveis[2][0].Pol.Where(kv => kv.Value.K == "modelo").Select(kv => kv.Key).FirstOrDefault();
            Descricao = "AUD: chave em " + ColChave + ", tipo em " + ColTipo + "='" + CodIncl + "', níveis [" +
                        string.Join(", ", Niveis.Keys.OrderBy(x => x)) + "] (2=compromisso, 3=parcela)";
        }

        // Para achar a 1ª linha gravada de uma chave (série/número ou data).
        Linha Primeira(List<Linha> linhas)
        {
            Linha melhor = null;
            foreach (var a in linhas)
                if (melhor == null || Comparar(a, melhor) < 0) melhor = a;
            return melhor;
        }

        int Comparar(Linha a, Linha b)
        {
            if (ordemNumerica)
            {
                long sa = ColSeriePk != null ? U.Int(U.G(a, ColSeriePk) ?? 0) : 0, sb = ColSeriePk != null ? U.Int(U.G(b, ColSeriePk) ?? 0) : 0;
                if (sa != sb) return sa.CompareTo(sb);
                return U.Int(U.G(a, Ordem) ?? 0).CompareTo(U.Int(U.G(b, Ordem) ?? 0));
            }
            var da = U.G(a, Ordem) as DateTime? ?? DateTime.MinValue;
            var db = U.G(b, Ordem) as DateTime? ?? DateTime.MinValue;
            return da.CompareTo(db);
        }

        // A tela grava várias linhas por chave (ex.: uma da parcela e outra da classificação).
        // Acha a coluna que separa essas linhas e aprende cada tipo.
        List<Variante> Variantes(List<Col> cols, Dictionary<string, List<Linha>> grupos, List<string> chaves, string colUsr, int nivel)
        {
            var fora = new HashSet<string> { ColChave, ColTipo, ColPad };
            if (Contador != null) fora.Add(Contador);
            if (ColSeriePk != null) fora.Add(ColSeriePk);
            var reFora = new Regex("usr|login|usuario|maq|host|estac|comput");
            var cands = cols.Where(c => !fora.Contains(c.Nome) && !Tipos.Datas.Contains(c.Tipo) && !Tipos.Binarios.Contains(c.Tipo)
                                        && !reFora.IsMatch(c.Nome)).Select(c => c.Nome).ToList();
            foreach (var c in cands)
            {
                var assin = new Dictionary<string, List<string>>();
                foreach (var k in chaves)
                    assin[k] = grupos[k].Select(a => U.TxtS(U.G(a, c))).OrderBy(x => x, StringComparer.Ordinal).ToList();
                var mc = U.MaisComum(chaves.Select(k => string.Join("\u0001", assin[k])));
                var padrao = assin[chaves.First(k => string.Join("\u0001", assin[k]) == mc.Key)];
                if (padrao.Count > 1 && padrao.Distinct().Count() == padrao.Count && mc.Value >= 0.8 * chaves.Count)
                {
                    var boas = chaves.Where(k => string.Join("\u0001", assin[k]) == mc.Key).ToList();
                    var variantes = new List<Variante>();
                    foreach (var v in padrao)
                    {
                        var rs = boas.Select(k => grupos[k].First(a => U.TxtS(U.G(a, c)) == v)).ToList();
                        variantes.Add(new Variante { Col = c, Val = v, Pol = PoliticasNivel(cols, rs, colUsr) });
                    }
                    Avisos.Add("AUD nível " + nivel + ": a tela grava " + padrao.Count + " linhas por inclusão, separadas por " + c +
                               " (" + string.Join(", ", padrao) + ")");
                    return variantes;
                }
            }
            int mx = chaves.Max(k => grupos[k].Count);
            throw new Erro("A tela grava até " + mx + " linhas de auditoria por inclusão (nível " + nivel + ") e não achei a coluna " +
                           "que separa uma da outra. Rode --inspecionar e mande o resultado (ele mostra as linhas da AUD).");
        }

        // ---------- formato guardado
        bool LerCache()
        {
            Linha dados;
            try { dados = U.D(Json.LerArquivo(ArqCache)); }
            catch { return false; }
            if (U.Sv(U.G(dados, "assinatura")) != assinaturaCache) return false;
            double idade = Programa.Epoch() - (U.G(dados, "gerado_em") == null ? 0 : Convert.ToDouble(U.G(dados, "gerado_em"), U.Inv));
            if (idade > Config.DiasCacheAuditoria * 86400.0) return false;
            try
            {
                ColChave = U.S(dados["col_chave"]); ColTipo = U.S(dados["col_tipo"]);
                CodIncl = U.S(dados["cod_incl"]); ColMarca = U.S(U.G(dados, "col_marca"));
                var niveis = new Dictionary<int, List<Variante>>();
                foreach (var nv in U.D(dados["niveis"]))
                {
                    var lista = new List<Variante>();
                    foreach (var item in U.L(nv.Value))
                    {
                        var t = U.L(item);
                        var pol = new Dictionary<string, Pol>();
                        foreach (var kv in U.D(t[2]))
                        {
                            var regra = U.L(kv.Value);
                            pol[kv.Key] = regra.Count > 1 ? new Pol(U.S(regra[0]), Politicas.Des(regra[1])) : new Pol(U.S(regra[0]));
                        }
                        lista.Add(new Variante { Col = U.S(t[0]), Val = Politicas.Des(t[1]), Pol = pol });
                    }
                    niveis[int.Parse(nv.Key, U.Inv)] = lista;
                }
                Niveis = niveis;
                Avisos = U.L(U.G(dados, "avisos")).Select(x => U.S(x)).ToList();
                Amostra = U.L(U.G(dados, "exemplos")).Select(a => U.D(a).ToDictionary(kv => kv.Key, kv => Politicas.Des(kv.Value))).ToList();
            }
            catch { return false; }
            Descricao = "AUD: chave em " + ColChave + ", tipo em " + ColTipo + "='" + CodIncl + "', níveis [" +
                        string.Join(", ", Niveis.Keys.OrderBy(x => x)) + "] (formato guardado em aud_formato.json, " +
                        Math.Round(idade / 3600).ToString("0", U.Inv) + " h)";
            return true;
        }

        void GravarCache()
        {
            var niveis = new Linha();
            foreach (var nv in Niveis)
                niveis[nv.Key.ToString(U.Inv)] = nv.Value.Select(v => (object)new List<object> {
                    v.Col, Politicas.Ser(v.Val),
                    v.Pol.ToDictionary(kv => kv.Key, kv => (object)(kv.Value.TemV ? new List<object> { kv.Value.K, Politicas.Ser(kv.Value.V) } : new List<object> { kv.Value.K })) }).ToList();
            var dados = new Linha {
                { "assinatura", assinaturaCache }, { "gerado_em", Programa.Epoch() },
                { "col_chave", ColChave }, { "col_tipo", ColTipo }, { "cod_incl", CodIncl }, { "col_marca", ColMarca },
                { "niveis", niveis }, { "avisos", Avisos.Cast<object>().ToList() },
                { "exemplos", Amostra.Take(4).Select(a => (object)a.ToDictionary(kv => kv.Key, kv => Politicas.Ser(kv.Value))).ToList() } };
            try { Json.Gravar(ArqCache, dados); } catch { }
        }

        Dictionary<string, Pol> PoliticasNivel(List<Col> cols, List<Linha> rs, string colUsr)
        {
            var explicitas = new Dictionary<string, Pol> {
                { ColPad, new Pol("fixo", padNum) }, { ColChave, new Pol("chave") }, { ColTipo, new Pol("fixo", CodIncl) } };
            if (Contador != null) explicitas[Contador] = new Pol("contador");
            if (ColSeriePk != null && ColData != null)
            {
                bool ok = rs.All(r =>
                {
                    object v = U.G(r, ColSeriePk);
                    DateTime? d = U.ParaData(U.G(r, ColData));
                    return v != null && d != null && U.Int(v) == d.Value.Year - 1900;
                });
                if (ok) explicitas[ColSeriePk] = new Pol("ano_1900");
                else if (rs.All(r => { object v = U.G(r, ColSeriePk); DateTime? d = U.ParaData(U.G(r, ColData)); return v != null && d != null && U.Int(v) == d.Value.Year; }))
                    explicitas[ColSeriePk] = new Pol("ano");
            }
            foreach (var c in cols)
            {
                string n = c.Nome;
                if (explicitas.ContainsKey(n) || c.Identidade || c.Calculada) continue;
                var vals = rs.Select(r => U.G(r, n)).ToList();
                var chaves = rs.Select(r => U.Py(U.G(r, ColChave)).Trim()).ToList();
                if (Tipos.Textos.Contains(c.Tipo) && !vals.All(v => U.Igual(v, vals[0])) && vals.All(v => v != null))
                {
                    // texto com a chave e/ou o usuário dentro (ex.: "Inclusão do compromisso 126.8968")
                    var usrs = rs.Select(r => colUsr != null ? U.T(U.G(r, colUsr)) : "").ToList();
                    var normal = new List<string>();
                    for (int i = 0; i < vals.Count; i++)
                    {
                        string s = U.Sv(vals[i]).TrimEnd().Replace(chaves[i], Tipos.MarcaChave);      // CHAR vem completado com espaços
                        if (usrs[i] != "") s = s.Replace(usrs[i], Tipos.MarcaUsr);
                        normal.Add(s);
                    }
                    if (normal.All(s => s == normal[0]) && (normal[0].Contains(Tipos.MarcaChave) || normal[0].Contains(Tipos.MarcaUsr)))
                    {
                        explicitas[n] = new Pol("modelo", normal[0]);
                        continue;
                    }
                }
                if (Tipos.Numericos.Contains(c.Tipo) && vals.All(v => v != null))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        bool todas = true;
                        for (int j = 0; j < vals.Count && todas; j++)
                        {
                            var partes = chaves[j].Split('.');
                            decimal p;
                            todas = partes.Length > i && decimal.TryParse(partes[i], NumberStyles.Integer, U.Inv, out p) && U.Dec(vals[j]) == p;
                        }
                        if (todas) { explicitas[n] = new Pol("parte", i); break; }
                    }
                    if (explicitas.ContainsKey(n)) continue;
                }
                if (ReIp.IsMatch(n)) explicitas[n] = new Pol("ip");
            }
            return Politicas.Montar(cols, rs, explicitas, "aud", Avisos);
        }

        // Acrescenta a origem no texto da auditoria, se couber na coluna.
        Tuple<string, bool> Marcar(string texto, string col, string origem)
        {
            int limite;
            if (!tam.TryGetValue(col, out limite)) limite = 0;
            foreach (var marca in new[] { " [via smart_cpg " + origem + "]", " [via smart_cpg]", " [SCRIPT]" })
                if ((long)texto.TrimEnd().Length + marca.Length <= limite) return Tuple.Create(texto.TrimEnd() + marca, true);
            return Tuple.Create(texto, false);
        }

        // Linhas de auditoria da inclusão. Devolve (linhas, marcou_origem).
        public Tuple<List<Linha>, bool> Linhas(object serie, object num, List<int> parcelas, string usuario, string origem = null)
        {
            var saida = new List<Linha>();
            bool marcou = false;
            if (!Ativo) return Tuple.Create(saida, false);
            string ch2 = U.Py(serie) + "." + U.Py(num);
            var porNivel = new[] {
                Tuple.Create(2, new List<string> { ch2 }),
                Tuple.Create(3, parcelas.Select(p => ch2 + "." + p.ToString(U.Inv)).ToList()) };
            foreach (var t in porNivel)
            {
                int nivel = t.Item1;
                List<Variante> variantes;
                if (!Niveis.TryGetValue(nivel, out variantes)) continue;
                foreach (var ch in t.Item2)
                {
                    var partes = ch.Split('.');
                    for (int idx = 0; idx < variantes.Count; idx++)
                    {
                        var pol = variantes[idx].Pol;
                        var valores = new Dictionary<string, object> { { "chave", ch }, { "contador", null }, { "ano_1900", DateTime.Now.Year - 1900 }, { "ano", DateTime.Now.Year } };
                        var linha = new Linha();
                        foreach (var kv in pol)
                        {
                            if (kv.Value.K == "modelo")
                            {
                                string s = U.Sv(kv.Value.V).Replace(Tipos.MarcaChave, ch).Replace(Tipos.MarcaUsr, usuario);
                                if (origem != null && nivel == 2 && idx == 0 && kv.Key == ColMarca)
                                {
                                    var m = Marcar(s, kv.Key, origem);
                                    s = m.Item1;
                                    marcou = marcou || m.Item2;
                                }
                                linha[kv.Key] = s;
                            }
                            else if (kv.Value.K == "parte") linha[kv.Key] = int.Parse(partes[(int)U.Int(kv.Value.V)], U.Inv);
                        }
                        var resto = pol.Where(kv => kv.Value.K != "modelo" && kv.Value.K != "parte").ToDictionary(kv => kv.Key, kv => kv.Value);
                        foreach (var kv in Politicas.Aplicar(resto, valores, usuario)) linha[kv.Key] = kv.Value;
                        saida.Add(linha);
                    }
                }
            }
            return Tuple.Create(saida, marcou);
        }
    }

    class Pendente
    {
        public string Destino;
        public byte[] Conteudo;
    }

    // Anexa o PDF da nota no compromisso do mesmo jeito que o botão "Arq..." da tela (tabelas
    // IMG e IMG_CPG). O formato é aprendido dos anexos que já existem em compromissos.
    class Anexo
    {
        static readonly Regex ReUsr = new Regex("usr|login|usuario");
        static readonly Regex ReMaq = new Regex("maq|host|estac|comput|micro|terminal|wks");

        readonly Smart smart;
        public List<string> Avisos = new List<string>();
        public string IcImg, IcSerie, IcNum, Blob, PathCol, NomeCol, ExtCol, Dele, Guarda, Pasta, Descricao;
        public bool CodIdentity, NomeComExt, ExtMaiuscula, Md5Maiusculo;
        public string Md5Col;
        public Tuple<string, string> Padrao;
        public List<Linha> Amostra;
        public Dictionary<string, Pol> PolImg, PolIc;

        public Anexo(Smart smart, IniSmart ini, bool gravar = false)
        {
            this.smart = smart;
            if (ini.Get("SMART", "BD_IMG_CAX").Trim() != "")
                throw new Erro("Os arquivos do Smart ficam em outro banco (INI SMART/BD_IMG_CAX); o programa não grava anexo lá.");
            foreach (var t in new[] { "img", "img_cpg" })
                if (!smart.ExisteTabela(t)) throw new Erro("Tabela " + t.ToUpperInvariant() + " não existe: não dá para anexar o PDF.");
            var ci = smart.Colunas("img");
            var cc = smart.Colunas("img_cpg");
            Func<List<Col>, string, string> fim = (l, f) => l.Select(c => c.Nome).FirstOrDefault(n => n.EndsWith(f));
            IcImg = fim(cc, "img_cod"); IcSerie = fim(cc, "cpg_serie"); IcNum = fim(cc, "cpg_num");
            if (IcImg == null || IcSerie == null || IcNum == null || !ci.Any(c => c.Nome == "img_cod"))
                throw new Erro("IMG/IMG_CPG com colunas inesperadas.");
            Blob = ci.Where(c => Tipos.Binarios.Contains(c.Tipo) && c.Nome.Contains("imag")).Select(c => c.Nome).FirstOrDefault()
                   ?? ci.Where(c => Tipos.Binarios.Contains(c.Tipo)).Select(c => c.Nome).FirstOrDefault();
            PathCol = ci.Any(c => c.Nome == "img_path") ? "img_path" : fim(ci, "path");
            if (PathCol != null) { var pc = ci.First(c => c.Nome == PathCol); if (pc.Limite > 0) limitePath = pc.Limite; }
            NomeCol = ci.Any(c => c.Nome == "img_nome") ? "img_nome" : null;
            ExtCol = ci.Any(c => c.Nome == "img_extensao") ? "img_extensao" : null;
            Dele = ci.Any(c => c.Nome == "img_del_logica") ? "img_del_logica" : null;
            CodIdentity = ci.First(c => c.Nome == "img_cod").Identidade;

            var amostraIc = smart.Linhas("SELECT TOP 30 * FROM [img_cpg] ORDER BY [" + IcImg + "] DESC");
            if (amostraIc.Count == 0)
                throw new Erro("Nenhum compromisso tem anexo neste banco para servir de padrão. Anexe um PDF em um compromisso " +
                               "pela tela (botão Arq...) e rode de novo.");
            var cods = amostraIc.Select(a => a[IcImg]).ToArray();
            string sel = string.Join(", ", ci.Where(c => !Tipos.Binarios.Contains(c.Tipo)).Select(c => "[" + c.Nome + "]"));
            if (Blob != null) sel += ", DATALENGTH([" + Blob + "]) AS _tamanho";
            var amostra = smart.Linhas("SELECT " + sel + " FROM [img] WHERE [img_cod] IN (" + string.Join(",", cods.Select(x => "?")) + ")", cods);
            if (Dele != null) amostra = amostra.Where(a => U.T(U.G(a, Dele) ?? "N").ToUpperInvariant() != "S").ToList();
            if (amostra.Count == 0)
                throw new Erro("Os anexos dos compromissos não estão na tabela IMG deste banco (talvez num banco auxiliar); " +
                               "o programa não grava anexo.");
            amostra = amostra.OrderByDescending(a => U.Dec(a["img_cod"])).ToList();
            Amostra = amostra;
            // IMG_CAX_ID preenchido: o arquivo fica numa "caixa" (CAX = outro banco), não na IMG deste banco
            string caxCol = ci.Select(c => c.Nome).FirstOrDefault(n => n.EndsWith("_cax_id"));
            if (caxCol != null && amostra.Count(a => U.G(a, caxCol) != null) >= 0.5 * amostra.Count)
            {
                object cax = U.MaisComum(amostra.Where(a => U.G(a, caxCol) != null).Select(a => U.TxtS(a[caxCol]))).Key;
                throw new Erro("Os anexos de compromisso feitos pela tela ficam na caixa de arquivos CAX " + cax +
                               " (outro banco, tabela CAX); o programa ainda não grava anexo lá.");
            }
            // IMG_MD5: a tela grava o MD5 do arquivo (32 caracteres hexadecimais)
            Md5Col = ci.Select(c => c.Nome).FirstOrDefault(n => n.EndsWith("_md5"));
            if (Md5Col != null)
            {
                var md5s = amostra.Select(a => U.T(U.G(a, Md5Col))).Where(v => v != "").ToList();
                if (md5s.Count >= 0.5 * amostra.Count && md5s.All(v => Regex.IsMatch(v, "^[0-9A-Fa-f]{32}$")))
                    Md5Maiusculo = md5s.Count(v => v.Any(char.IsLetter) && v == v.ToUpperInvariant()) > md5s.Count / 2.0;
                else Md5Col = null;
            }
            var noBanco = amostra.Select(a => { object t = U.G(a, "_tamanho"); return t != null && U.Dec(t) != 0; }).ToList();
            var emPasta = amostra.Select(a => PathCol != null && U.T(U.G(a, PathCol)) != "").ToList();
            if (noBanco[0] && noBanco.Count(x => x) >= 0.8 * amostra.Count) { Guarda = "banco"; Pasta = null; }
            else if (emPasta[0] && emPasta.Count(x => x) >= 0.8 * amostra.Count) { Guarda = "pasta"; AprenderPasta(amostra, gravar); }
            else throw new Erro("Não consegui saber se o Smart guarda o arquivo dos anexos no banco ou numa pasta.");
            var nomes = NomeCol != null ? amostra.Select(a => U.Sv(U.G(a, NomeCol))).ToList() : new List<string>();
            var exts = ExtCol != null ? amostra.Select(a => U.Sv(U.G(a, ExtCol))).ToList() : new List<string>();
            int comExt = 0;
            for (int i = 0; i < nomes.Count; i++)
            {
                string e = i < exts.Count ? exts[i] : "";
                if (e != "" && nomes[i].ToLowerInvariant().EndsWith("." + e.ToLowerInvariant())) comExt++;
            }
            NomeComExt = nomes.Count > 0 && comExt > nomes.Count / 2.0;
            ExtMaiuscula = exts.Count > 0 && exts.Count(e => e.Any(char.IsLetter) && e == e.ToUpperInvariant()) > exts.Count / 2.0;

            var expImg = new Dictionary<string, Pol> { { "img_cod", !CodIdentity ? new Pol("codigo") : new Pol("fixo", null) } };
            if (NomeCol != null) expImg[NomeCol] = new Pol("nome");
            if (ExtCol != null) expImg[ExtCol] = new Pol("ext");
            if (Blob != null) expImg[Blob] = Guarda == "banco" ? new Pol("conteudo") : new Pol("fixo", null);
            // Arquivo guardado no banco: a tela põe em img_path o caminho de onde o arquivo foi escolhido
            // (C:\Users\...\NF 13599 X.pdf). O programa põe o caminho do PDF nesta máquina.
            if (PathCol != null)
                expImg[PathCol] = Guarda == "pasta" ? new Pol("caminho")
                                : emPasta.Count(x => x) >= 0.5 * amostra.Count ? new Pol("origem") : new Pol("fixo", null);
            if (Dele != null) expImg[Dele] = new Pol("fixo", "N");
            if (Md5Col != null) expImg[Md5Col] = new Pol("md5");
            var colsImg = ci.Where(c => !c.Identidade).ToList();
            RegrasQueVariam(colsImg, amostra, expImg);
            PolImg = Politicas.Montar(colsImg, amostra, expImg, "img", Avisos);
            var expIc = new Dictionary<string, Pol> { { IcImg, new Pol("codigo") }, { IcSerie, new Pol("serie") }, { IcNum, new Pol("num") } };
            PolIc = Politicas.Montar(cc, amostraIc, expIc, "img_cpg", Avisos);
            Descricao = "anexos guardados no " + (Guarda == "banco" ? "banco (" + Blob + ")" : "disco: " + Pasta) + "; img_cod " +
                        (CodIdentity ? "IDENTITY" : "por contador");
        }

        // Colunas da IMG que mudam de um anexo para outro (tipo de documento, descrição...):
        // Config.AnexoValores > igual ao nome do arquivo > o valor mais comum (>= 60%, com aviso).
        // O que sobrar vai vazio, com aviso.
        void RegrasQueVariam(List<Col> cols, List<Linha> amostra, Dictionary<string, Pol> exp)
        {
            foreach (var c in cols)
            {
                string n = c.Nome;
                if (exp.ContainsKey(n) || c.Calculada || Tipos.Binarios.Contains(c.Tipo) || Tipos.Datas.Contains(c.Tipo)
                    || c.Tipo == "timestamp" || c.Tipo == "rowversion") continue;
                if (Config.AnexoValores.ContainsKey(n)) { exp[n] = new Pol("fixo", Config.AnexoValores[n]); continue; }
                if (n.EndsWith("_gr_ses_id")) { exp[n] = new Pol("fixo", null); continue; }    // sessão da tela: vazio, como em cpg/mcc
                var vals = amostra.Select(a => U.G(a, n)).ToList();
                if (vals.All(v => U.Igual(v, vals[0]))) continue;                              // constante: Politicas resolve
                if (Tipos.Numericos.Contains(c.Tipo) && Blob != null)                          // tamanho do arquivo (DATALENGTH do blob)
                {
                    int iguais = 0;
                    for (int i = 0; i < amostra.Count; i++)
                    {
                        object t = U.G(amostra[i], "_tamanho");
                        if (vals[i] != null && t != null && U.Int(vals[i]) == U.Int(t)) iguais++;
                    }
                    if (iguais >= 0.8 * vals.Count) { exp[n] = new Pol("tamanho"); continue; }
                }
                if (Tipos.Textos.Contains(c.Tipo) && NomeCol != null)
                {
                    int iguais = 0;
                    for (int i = 0; i < amostra.Count; i++)
                        if (vals[i] != null && U.T(vals[i]) != "" && U.T(vals[i]) == U.T(U.G(amostra[i], NomeCol))) iguais++;
                    if (iguais >= 0.8 * vals.Count) { exp[n] = new Pol("nome"); continue; }
                }
                if (ReUsr.IsMatch(n) || ReMaq.IsMatch(n)) continue;                          // Politicas põe usuário / máquina
                var naoNulos = vals.Where(v => v != null).ToList();
                if (naoNulos.Count > 0)
                {
                    var mc = U.MaisComum(naoNulos.Select(v => U.TxtS(v)));
                    if (mc.Value >= 0.6 * vals.Count)
                    {
                        object moda = naoNulos.First(v => U.TxtS(v) == mc.Key);
                        exp[n] = new Pol("fixo", moda);
                        Avisos.Add("img." + n + " varia entre os anexos da tela; usado o mais comum (" + U.Repr(moda) + ", " + mc.Value + " de " +
                                   vals.Count + "). Para fixar outro: Config.AnexoValores[\"" + n + "\"]");
                        continue;
                    }
                }
                // o que sobrar e aceitar nulo vai vazio (com aviso do Politicas)
            }
        }

        int limitePath = 255;
        string CortarPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            return p.Length <= limitePath ? p : p.Substring(p.Length - limitePath);
        }

        string Md5(byte[] conteudo)
        {
            using (var h = System.Security.Cryptography.MD5.Create())
            {
                string x = BitConverter.ToString(h.ComputeHash(conteudo ?? new byte[0])).Replace("-", "");
                return Md5Maiusculo ? x : x.ToLowerInvariant();
            }
        }

        static string SemExtensao(string nome) { return Path.GetFileNameWithoutExtension(nome ?? ""); }

        // Como a tela monta o nome do arquivo na pasta, a partir do código do anexo.
        static Tuple<string, string> PadraoNome(string bas, object cod0)
        {
            string stem = SemExtensao(bas), cod = U.Py(cod0);
            if (stem == cod) return Tuple.Create("codigo", (string)null);
            if (stem.StartsWith(cod) && stem.Length > cod.Length && !char.IsLetterOrDigit(stem[cod.Length]))
                return Tuple.Create("codigo+nome", stem[cod.Length].ToString());
            if (stem.EndsWith(cod) && stem.Length > cod.Length && !char.IsLetterOrDigit(stem[stem.Length - cod.Length - 1]))
                return Tuple.Create("nome+codigo", stem[stem.Length - cod.Length - 1].ToString());
            return null;
        }

        static string Dir(string caminho)
        {
            int i = Math.Max(caminho.LastIndexOf('\\'), caminho.LastIndexOf('/'));
            return i < 0 ? "" : caminho.Substring(0, i);
        }

        static string Base(string caminho)
        {
            int i = Math.Max(caminho.LastIndexOf('\\'), caminho.LastIndexOf('/'));
            return caminho.Substring(i + 1);
        }

        void AprenderPasta(List<Linha> amostra, bool gravar)
        {
            var exemplos = amostra.Where(a => U.T(U.G(a, PathCol)) != "").Select(a => Tuple.Create(U.T(a[PathCol]), a["img_cod"])).ToList();
            var mc = U.MaisComum(exemplos.Select(e => Dir(e.Item1)));
            if (mc.Value < 0.8 * exemplos.Count)
                throw new Erro("Os anexos da tela estão em pastas diferentes (" + string.Join(", ", exemplos.Select(e => Dir(e.Item1)).Distinct()) +
                               "); não sei em qual gravar.");
            var padroes = exemplos.Select(e => PadraoNome(Base(e.Item1), e.Item2)).ToList();
            var mp = U.MaisComum(padroes.Select(p => p == null ? "\u0000" : p.Item1 + "\u0001" + p.Item2));
            var padrao = padroes.FirstOrDefault(p => (p == null ? "\u0000" : p.Item1 + "\u0001" + p.Item2) == mp.Key);
            if (padrao == null || mp.Value < 0.8 * exemplos.Count)
                throw new Erro("Não deu para saber como a tela dá nome aos arquivos de anexo na pasta (ex.: " + Base(exemplos[0].Item1) +
                               "). Lance pela tela.");
            Pasta = mc.Key;
            Padrao = padrao;
            if (!Directory.Exists(Pasta)) throw new Erro("Os anexos ficam na pasta " + Pasta + ", que não está acessível desta máquina.");
            if (gravar && !PodeEscrever()) throw new Erro("Sem permissão de escrita na pasta de anexos " + Pasta + ".");
        }

        public bool PodeEscrever()
        {
            try { return (new DirectoryInfo(Pasta).Attributes & FileAttributes.ReadOnly) == 0; }
            catch { return false; }
        }

        // Mesmo padrão de nome dos arquivos que a tela grava na pasta.
        string ArquivoDisco(object codigo, string nomeArquivo, string ext)
        {
            string stem = U.NomeSeguro(SemExtensao(nomeArquivo)), nome;
            if (Padrao.Item1 == "codigo") nome = U.Py(codigo) + "." + ext;
            else if (Padrao.Item1 == "codigo+nome") nome = U.Py(codigo) + Padrao.Item2 + stem + "." + ext;
            else nome = stem + Padrao.Item2 + U.Py(codigo) + "." + ext;
            string destino = Path.Combine(Pasta, nome);
            if (File.Exists(destino)) throw new Erro("Já existe o arquivo " + destino + ".");
            return destino;
        }

        // Monta (e, com gravar=true, insere) IMG + IMG_CPG. Devolve (linhas, arquivo a escrever no
        // disco ou null). O arquivo só é escrito por quem chamou, depois de todos os INSERTs darem certo.
        public Tuple<List<KeyValuePair<string, Linha>>, Pendente> Gravar(object serie, object num, string nomeArquivo, byte[] conteudo,
                                                                        string usuario, RegraContador regraContador, bool gravar,
                                                                        string origem = null)
        {
            string stem = SemExtensao(nomeArquivo);
            string ext = Path.GetExtension(nomeArquivo ?? "").TrimStart('.');
            if (ext == "") ext = "pdf";
            ext = ExtMaiuscula ? ext.ToUpperInvariant() : ext.ToLowerInvariant();
            object codigo = null;
            if (!CodIdentity) codigo = Banco.ProximoNumero(smart, regraContador, "img", "img_cod", Banco.Filtros(), gravar);
            string destino = Guarda == "pasta" && codigo != null ? ArquivoDisco(codigo, nomeArquivo, ext) : null;
            string provisorio = null;
            if (Guarda == "pasta" && codigo == null)       // IDENTITY: o nome depende do código gerado
                provisorio = Path.Combine(Pasta, "_" + DateTime.Now.ToString("yyyyMMddHHmmssffffff", U.Inv) + "_" + U.NomeSeguro(nomeArquivo));
            var valores = new Dictionary<string, object> {
                { "codigo", codigo }, { "nome", NomeComExt ? nomeArquivo : stem }, { "ext", ext }, { "conteudo", conteudo },
                { "caminho", destino ?? provisorio }, { "tamanho", conteudo.Length }, { "md5", Md5(conteudo) }, { "origem", CortarPath(origem) } };
            var img = Politicas.Aplicar(PolImg, valores, usuario);
            var saida = new List<KeyValuePair<string, Linha>>();
            if (!gravar)                                   // simulação: só confere as linhas
            {
                var imgRel = new Linha(img);
                imgRel["img_cod"] = codigo ?? 0;
                var icSim = Politicas.Aplicar(PolIc, new Dictionary<string, object> { { "codigo", imgRel["img_cod"] }, { "serie", serie }, { "num", num } }, usuario);
                saida.Add(new KeyValuePair<string, Linha>("img", imgRel));
                saida.Add(new KeyValuePair<string, Linha>("img_cpg", icSim));
                return Tuple.Create(saida, (Pendente)null);
            }
            if (CodIdentity)
            {
                img.Remove("img_cod");
                codigo = smart.Inserir("img", img, "img_cod");
                if (Guarda == "pasta")
                {
                    destino = ArquivoDisco(codigo, nomeArquivo, ext);
                    smart.Executar("UPDATE [img] SET [" + PathCol + "] = ? WHERE [img_cod] = ?", destino, codigo);
                    img[PathCol] = destino;
                }
            }
            else smart.Inserir("img", img);
            var ic = Politicas.Aplicar(PolIc, new Dictionary<string, object> { { "codigo", codigo }, { "serie", serie }, { "num", num } }, usuario);
            smart.Inserir("img_cpg", ic);
            var rel = new Linha(img);
            rel["img_cod"] = codigo;
            saida.Add(new KeyValuePair<string, Linha>("img", rel));
            saida.Add(new KeyValuePair<string, Linha>("img_cpg", ic));
            return Tuple.Create(saida, destino != null ? new Pendente { Destino = destino, Conteudo = conteudo } : null);
        }
    }
}
﻿namespace SmartCpg
{
    class Filhos
    {
        public string Cs, Cn;
        public List<Linha> Linhas;
        public Filhos(string cs, string cn, List<Linha> l) { Cs = cs; Cn = cn; Linhas = l; }
    }

    // ================================================================ modelo
    class Modelo
    {
        public Linha Cpg;
        public long Serie, Num;
        public string Chave;
        public Dictionary<string, Filhos> FilhosT = new Dictionary<string, Filhos>();
        public Dictionary<string, object> Outras = new Dictionary<string, object>();
        public Linha IpgMolde, MccMolde;
        public decimal Valor, MccPercentual;
        public DateTime? Venc, Reg, Emissao;
        public bool SeriePorAno, MccSerieESerie, LotePorParcela;
        public string Cfo, RegraDtContab, RegraDtPgto, RegraMccDt, RegraMccDoc, Assinatura;
        public Pol RegraCct, RegraPassivo;
        public List<string> Avisos = new List<string>();

        // Como uma data do modelo se relaciona com o compromisso: nula, registro, emissão, vencimento ou outra.
        string RelacaoData(object v)
        {
            DateTime? d = U.ParaData(v);
            if (d == null) return "nulo";
            if (d == Reg) return "registro";
            if (Emissao != null && d == Emissao) return "emissao";
            if (d == Venc) return "vencimento";
            return "outro";
        }

        // str(v or "") do Python
        public static string StrOr(object v)
        {
            if (v == null || (v is string && (string)v == "") || (v is bool && !(bool)v)) return "";
            if (U.EhNumero(v) && U.Dec(v) == 0) return "";
            return U.Py(v);
        }

        public Modelo(Smart smart, string serieNum)
        {
            var p = (serieNum ?? "").Split('.');
            long serie, num;
            if (p.Length != 2 || !long.TryParse(p[0].Trim(), out serie) || !long.TryParse(p[1].Trim(), out num))
                throw new Erro("Modelo '" + serieNum + "' inválido (use SERIE.NUMERO, ex.: 126.1234).");
            var r = smart.Linhas("SELECT * FROM cpg WHERE cpg_serie = ? AND cpg_num = ?", serie, num);
            if (r.Count == 0) throw new ModeloInexistente("Compromisso modelo " + serieNum + " não existe no banco " + Config.BancoPermitido + ".");
            Cpg = r[0];
            Serie = serie; Num = num;
            Chave = serie + "." + num;
            if (U.T(U.G(Cpg, "cpg_tipo_compromisso")) != "N") throw new Erro("o modelo não é do tipo Duplicata - Nota Fiscal.");
            if (U.G(Cpg, "cpg_nfe_num") != null || U.T(U.G(Cpg, "cpg_nfe_fne_cod")) != "")
                throw new Erro("o modelo " + Chave + " veio do Estoque (nota fiscal de entrada " + U.Py(U.G(Cpg, "cpg_nfe_num")) + "), não da tela " +
                               "de Tesouraria: o padrão é outro (classificação sem %, origem de compras etc.).");
            foreach (var t in smart.TabelasLigadas())
            {
                string tabela = t[0], cs = t[1], cn = t[2];
                if (tabela == "img_cpg") continue;          // anexo: gravado pela classe Anexo
                if (tabela == "ipg" || tabela == "mcc")
                {
                    var linhas = smart.Linhas("SELECT * FROM [" + tabela + "] WHERE [" + cs + "] = ? AND [" + cn + "] = ?", serie, num);
                    if (linhas.Count > 0) FilhosT[tabela] = new Filhos(cs, cn, linhas);
                }
                else if (smart.BuscaBarata(tabela, new[] { cs }, cn) || smart.BuscaBarata(tabela, new string[0], cs))
                {
                    object qt = smart.Valor("SELECT COUNT(*) AS qt FROM [" + tabela + "] WHERE [" + cs + "] = ? AND [" + cn + "] = ?", serie, num);
                    if (qt != null && U.Dec(qt) != 0) Outras[tabela] = qt;
                }
                else if (!Config.TabelasLigadasIgnorar.ContainsKey(tabela))
                {
                    // sem índice: confere uma vez (para no 1º achado) - não dá para pular essa checagem
                    if (smart.Valor("SELECT TOP 1 1 AS achou FROM [" + tabela + "] WHERE [" + cs + "] = ? AND [" + cn + "] = ?", serie, num) != null)
                        Outras[tabela] = "1 ou mais";
                }
            }
            if (!FilhosT.ContainsKey("ipg")) throw new Erro("O modelo não tem parcela (ipg).");
            if (FilhosT["ipg"].Linhas.Any(l => U.T(U.G(l, "ipg_status")) == "P" || U.G(l, "ipg_bcp_num") != null))
                throw new Erro("o modelo já foi pago/baixado; use um compromisso só registrado, sem baixa.");
            if (FilhosT.ContainsKey("mcc"))
            {
                var f = FilhosT["mcc"];
                var linhas = f.Linhas.Where(Banco.EhClassificacao).ToList();
                if (linhas.Count > 0) FilhosT["mcc"] = new Filhos(f.Cs, f.Cn, linhas);
                else FilhosT.Remove("mcc");
            }
            if (!FilhosT.ContainsKey("mcc")) throw new Erro("O modelo não tem classificação (mcc). Grave a classificação no modelo.");
            UnificarMcc();
            IpgMolde = FilhosT["ipg"].Linhas.OrderBy(x => U.Dec(x["ipg_parc"])).First();
            Valor = U.Dec(IpgMolde["ipg_valor"]);
            Venc = U.ParaData(IpgMolde["ipg_dt_vcto"]);
            Reg = U.ParaData(Cpg["cpg_dt_reg"]);
            Emissao = U.ParaData(U.G(Cpg, "cpg_dt_doc_emiss"));
            var datas = new[] { Reg, Emissao, Venc }.Where(d => d != null).ToList();
            if (datas.Distinct().Count() != datas.Count)
                throw new Erro("No modelo, registro/emissão/vencimento caem no mesmo dia; use outro compromisso como modelo.");
            SeriePorAno = Serie == Reg.Value.Year - 1900;
            MccMolde = FilhosT["mcc"].Linhas[0];
            Cfo = U.T(U.G(MccMolde, "mcc_cfo_cod"));

            // ---- regras aprendidas do modelo (o que é fixo e o que acompanha a nota)
            RegraDtContab = RelacaoData(U.G(Cpg, "cpg_dt_contab"));
            if (RegraDtContab == "outro")
            {
                Avisos.Add("cpg_dt_contab do modelo não bate com registro/emissão; usando a emissão (como no vídeo)");
                RegraDtContab = "emissao";
            }
            RegraDtPgto = RelacaoData(U.G(IpgMolde, "ipg_dt_pgto"));
            if (RegraDtPgto == "outro")
            {
                Avisos.Add("ipg_dt_pgto do modelo não bate com o vencimento; usando o vencimento (como no vídeo)");
                RegraDtPgto = "vencimento";
            }
            RegraMccDt = RelacaoData(U.G(MccMolde, "mcc_dt"));
            if (RegraMccDt == "outro")
            {
                Avisos.Add("mcc_dt do modelo não bate com registro/emissão/vencimento; usando o registro");
                RegraMccDt = "registro";
            }

            object cctM = U.G(MccMolde, "mcc_cct_cod");
            object cfoCct = smart.TemColuna("cfo", "cfo_cct_cod") ? smart.Valor("SELECT cfo_cct_cod AS c FROM cfo WHERE cfo_cod = ?", Cfo) : null;
            if (cctM == null) RegraCct = new Pol("nulo");
            else if (cfoCct != null && U.Dec(cctM) == U.Dec(cfoCct)) RegraCct = new Pol("cfo");
            else
            {
                RegraCct = new Pol("fixo", cctM);
                Avisos.Add("mcc_cct_cod do modelo (" + U.Py(cctM) + ") não é a conta da CFO " + Cfo + " (" + U.Py(cfoCct) + "); mantida só " +
                           "quando a CFO for " + Cfo);
            }

            object pas = U.G(Cpg, "cpg_cct_cod_passivo");
            object empCct = null;
            object empCod = U.G(Cpg, "cpg_emp_cod");
            if (smart.TemColuna("emp", "emp_cct_cod") && StrOr(empCod) != "")
                empCct = smart.Valor("SELECT emp_cct_cod AS c FROM emp WHERE emp_cod = ?", empCod);
            if (pas == null) RegraPassivo = new Pol("nulo");
            else if (empCct != null && U.Dec(pas) == U.Dec(empCct)) RegraPassivo = new Pol("fornecedor");
            else
            {
                RegraPassivo = new Pol("fixo", pas);
                Avisos.Add("cpg_cct_cod_passivo (C. Contábil) do modelo = " + U.Py(pas) + ", fixo e diferente da conta do fornecedor; " +
                           "será usado em todos. No vídeo esse campo fica em branco.");
            }

            string docM = U.DocNormal(U.G(Cpg, "cpg_doc"));
            object mdoc = U.G(MccMolde, "mcc_doc");
            if (mdoc == null) RegraMccDoc = "nulo";
            else if (U.DocNormal(mdoc) == docM) RegraMccDoc = "doc";
            else if (U.Py(mdoc).Contains(serie + "." + num)) RegraMccDoc = "chave";
            else RegraMccDoc = "trocador";
            MccSerieESerie = U.G(MccMolde, "mcc_serie") != null && U.Int(MccMolde["mcc_serie"]) == serie;
            var conteudo = new StringBuilder();
            foreach (var l in new[] { Cpg }.Concat(FilhosT["ipg"].Linhas).Concat(FilhosT["mcc"].Linhas))
                foreach (var kv in l.OrderBy(k => k.Key, StringComparer.Ordinal))
                    conteudo.Append(kv.Key).Append('=').Append(U.TxtS(kv.Value)).Append('|');
            Assinatura = U.Sha256Texto(conteudo.ToString()).Substring(0, 20);
        }

        // Uma linha de classificação por parcela, com 100% do valor (como no vídeo). Também
        // aprende se a tela usa um lote para o compromisso ou um por parcela.
        void UnificarMcc()
        {
            var f = FilhosT["mcc"];
            Func<Linha, decimal> parc = l => U.G(l, "mcc_ipg_parc") == null || U.Dec(l["mcc_ipg_parc"]) == 0 ? 1 : U.Dec(l["mcc_ipg_parc"]);
            var parcelas = f.Linhas.Select(parc).Distinct().OrderBy(x => x).ToList();
            LotePorParcela = false;
            if (parcelas.Count >= 2 && f.Linhas.All(l => l.ContainsKey("mcc_lote")))
                LotePorParcela = f.Linhas.Select(l => U.TxtS(U.G(l, "mcc_lote"))).Distinct().Count() > 1;
            decimal p1 = parcelas[0];
            var daP1 = f.Linhas.Where(l => parc(l) == p1).ToList();
            Func<Linha, string> chave = l => string.Join("\u0001", new[] { "mcc_cfo_cod", "mcc_str_cod", "mcc_ccr", "mcc_cct_cod", "mcc_gcc_cod_ger" }
                                                                .Select(c => StrOr(U.G(l, c)).Trim()));
            if (daP1.Select(chave).Distinct().Count() > 1)
                throw new Erro("o modelo tem rateio em classificações diferentes (CFO/setor/conta); escolha um com classificação única.");
            MccPercentual = daP1.Sum(l => U.Dec0(U.G(l, "mcc_cre")));
            FilhosT["mcc"] = new Filhos(f.Cs, f.Cn, new List<Linha> { daP1[0] });
        }

        // Compromissos do mesmo jeito do vídeo: Duplicata-NF, Id 'CARTAO BB', CFO 161.
        public static List<Linha> CandidatosModelo(Smart smart, int serieMin, int limite = 60)
        {
            string bas = @"
        SELECT TOP ({lim}) c.cpg_serie, c.cpg_num, c.cpg_dt_reg, c.cpg_doc, c.cpg_credor,
               c.cpg_cpi_cod, {descr} AS cpi_descr, m.mcc_cfo_cod, m.mcc_str_cod, m.mcc_ccr
          FROM cpg c
          {join}
          JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num AND m.mcc_ipg_parc = 1
         WHERE c.cpg_serie >= ? AND c.cpg_tipo_compromisso = 'N' AND c.cpg_emp_cod > 0
           AND c.cpg_nfe_num IS NULL
           AND NOT EXISTS (SELECT 1 FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num
                              AND (p.ipg_status = 'P' OR p.ipg_bcp_num IS NOT NULL))
         ORDER BY CASE WHEN c.cpg_cpi_cod = {cpi} THEN 0 ELSE 1 END,
                  CASE WHEN LTRIM(RTRIM(m.mcc_cfo_cod)) = {cfo} THEN 0 ELSE 1 END,
                  c.cpg_serie DESC, c.cpg_num DESC";
            object cpi = null;
            try { cpi = U.G(Regras.ResolverFixos(smart), "cpg_cpi_cod"); } catch (Exception) { smart.Rollback(); }
            string sqlCpi = cpi == null ? "NULL" : (cpi is string ? "'" + ((string)cpi).Replace("'", "''") + "'" : Convert.ToString(cpi, U.Inv));
            bas = bas.Replace("{cpi}", sqlCpi).Replace("{cfo}", "'" + Config.ModeloCfo.Replace("'", "''") + "'");
            try
            {
                return smart.Linhas(bas.Replace("{lim}", limite.ToString(U.Inv)).Replace("{descr}", "i.cpi_descr")
                                       .Replace("{join}", "LEFT JOIN cpi i ON i.cpi_cod = c.cpg_cpi_cod"), serieMin);
            }
            catch (Exception)
            {
                smart.Rollback();
                return smart.Linhas(bas.Replace("{lim}", limite.ToString(U.Inv)).Replace("{descr}", "c.cpg_cpi_cod").Replace("{join}", ""), serieMin);
            }
        }

        // Usa o modelo da Config; se não servir e permitirTrocar, acha um equivalente. Na gravação
        // não troca: tem que ser o mesmo modelo da simulação.
        public static Modelo Carregar(Smart smart, int serieMin, bool permitirTrocar = true, Action<string> log = null)
        {
            log = log ?? Console.WriteLine;
            object cpiCartao = null;
            try { cpiCartao = U.G(Regras.ResolverFixos(smart), "cpg_cpi_cod"); } catch (Exception) { smart.Rollback(); }
            try
            {
                var m0 = new Modelo(smart, Config.Modelo);
                // outro hospital: o modelo padrão pode existir mas ser de outro cartão
                if (permitirTrocar && cpiCartao != null && U.TxtS(U.G(m0.Cpg, "cpg_cpi_cod")) != U.TxtS(cpiCartao))
                    throw new Erro("O modelo " + Config.Modelo + " usa outro Id de cartão (" + U.Py(U.G(m0.Cpg, "cpg_cpi_cod")) +
                                   ") e não o configurado (" + U.Py(cpiCartao) + ").");
                return m0;
            }
            catch (Erro e)
            {
                if (!permitirTrocar)
                    throw new Erro("O modelo " + Config.Modelo + " da conferência não serve mais (" + e.Message + "). Rode a simulação de " +
                                   "novo e confira a planilha nova.");
                log(e.Message + "\nProcurando um compromisso equivalente para servir de modelo...");
            }
            var vistos = new HashSet<string>();
            var cands = new List<Linha>();
            foreach (var c in CandidatosModelo(smart, serieMin))
                if (vistos.Add(U.TxtS(c["cpg_serie"]) + "." + U.TxtS(c["cpg_num"]))) cands.Add(c);
            // 1ª volta: mesmo Id de cartão e mesma CFO; 2ª volta (hospital sem nenhum lançado com esse cartão):
            // qualquer um com a CFO do modelo - o Id do cartão, a forma e o Pag. vêm da configuração de qualquer jeito.
            for (int volta = 1; volta <= 2; volta++)
            foreach (var c in cands)
            {
                bool mesmoId = volta == 2 || (cpiCartao != null ? U.TxtS(U.G(c, "cpg_cpi_cod")) == U.TxtS(cpiCartao)
                                                                : U.MaiusculoSemAcento(U.G(c, "cpi_descr")).Contains("CARTAO"));
                if (!(mesmoId && U.T(U.G(c, "mcc_cfo_cod")) == Config.ModeloCfo)) continue;
                string ch = U.TxtS(c["cpg_serie"]) + "." + U.TxtS(c["cpg_num"]);
                Modelo m;
                try { m = new Modelo(smart, ch); }
                catch (Erro e) { log("   " + ch + " não serve: " + e.Message); continue; }
                Config.Modelo = m.Chave;
                log("   Modelo escolhido: " + m.Chave + " - " + U.T(c["cpg_credor"]) + " doc " + U.Py(c["cpg_doc"]) +
                    (volta == 2 ? " (de outro Id; o Id do cartão configurado é que vai nos lançamentos)" : ""));
                return m;
            }
            log("\nNão achei um modelo igual ao do vídeo. Compromissos tipo Duplicata-NF mais parecidos:");
            foreach (var c in cands.Take(15))
                log("   " + U.TxtS(c["cpg_serie"]) + "." + U.TxtS(c["cpg_num"]) + "  doc " + U.T(c["cpg_doc"]).PadRight(10) + " " +
                    U.Cortar(U.T(c["cpg_credor"]), 35).PadRight(35) + " Id=" + U.T(c["cpi_descr"]) + " CFO=" + U.Py(c["mcc_cfo_cod"]) +
                    " setor=" + U.Py(c["mcc_str_cod"]) + " conta=" + U.Py(c["mcc_ccr"]));
            throw new Sair("\nLance UM compromisso pela tela igual ao do vídeo (ou escolha um da lista) e rode de novo com --modelo SERIE.NUMERO");
        }
    }

    // ================================================================ contexto
    // Tudo o que é lido do banco uma vez por execução, antes de lançar. gravar=true: modo
    // gravação (modelo não pode ser trocado; pasta de anexo tem que aceitar escrita).
    class Contexto
    {
        public Smart Smart;
        public bool Gravando;
        public string Usuario, Origem, Competencia, CompetenciaOrigem;
        public bool CompetenciaConfirmada, TemNfe, NfeValor, MccObsFornecedor, LimiteOrcamento;
        public IniSmart Ini;
        public int SerieMin;
        public Modelo Modelo;
        public Linha Fixos;
        public Dictionary<string, CfoInfo> Cfos;
        public Dictionary<string, string> CfosProibidas = new Dictionary<string, string>();
        public Credores Credores;
        public object Proced;
        public List<KeyValuePair<object, object>> ProcedLista;
        public Padrao Padrao;
        public Auditoria Auditoria;
        public Anexo Anexo;
        public BloqueioVencimento Bloqueio;
        public HashSet<string> Criados = new HashSet<string>();     // "série.número" gravados nesta execução
        public Duplicados Duplicados;
        public Dictionary<string, List<string>> Adiantamentos;
        readonly Dictionary<string, Tuple<object, object, string>> destino = new Dictionary<string, Tuple<object, object, string>>();
        readonly Dictionary<string, Linha> cctCache = new Dictionary<string, Linha>();
        readonly Dictionary<string, Tuple<string, string>> strCache = new Dictionary<string, Tuple<string, string>>();
        readonly Dictionary<string, Tuple<string, string>> ccrCache = new Dictionary<string, Tuple<string, string>>();

        public Contexto(Smart smart, string usuario, bool gravar = false, Linha registro = null)
        {
            Smart = smart;
            Gravando = gravar;
            Usuario = Regras.ValidarUsuario(smart, usuario);
            Origem = U.UsuarioWindows();
            Ini = Regras.LerIni(smart);
            var erros = Regras.ChecarIni(Ini);
            if (erros.Count > 0) throw new Erro(string.Join("\n", erros));
            int serieHoje = DateTime.Today.Year - 1900;
            SerieMin = serieHoje - Config.SeriesHistorico;
            Modelo = Modelo.Carregar(smart, SerieMin, !gravar);
            if (!Modelo.SeriePorAno) SerieMin = (int)Modelo.Serie - Config.SeriesHistorico;
            // o compromisso feito pela tela grava em outras tabelas? o programa não grava -> para
            var ligadas = Modelo.Outras.Where(kv => !Config.TabelasLigadasIgnorar.ContainsKey(kv.Key)).ToList();
            if (ligadas.Count > 0)
                throw new Erro("O compromisso-modelo " + Modelo.Chave + ", lançado pela tela, também tem linhas em: " +
                               string.Join(", ", ligadas.Select(kv => kv.Key + " (" + U.Py(kv.Value) + ")")) +
                               ". O programa NÃO grava essas tabelas (pode ser o lote contábil da provisão, por exemplo), então o " +
                               "lançamento ficaria diferente do da tela. Lance pela tela, use --arquivo-importacao, ou, se tiver certeza " +
                               "de que pode ignorar, ponha a tabela em Config.TabelasLigadasIgnorar com o motivo.");
            Fixos = Regras.ResolverFixos(smart);
            Cfos = Regras.CfosPermitidas(smart);
            if (!Cfos.ContainsKey(Modelo.Cfo))
            {
                var info = smart.Linhas("SELECT LTRIM(RTRIM(cfo_nome)) AS nome, cfo_tipo AS tipo FROM cfo WHERE cfo_cod = ?", Modelo.Cfo);
                if (info.Count > 0)      // a tela aceitou essa CFO no modelo/vídeo: mantém
                {
                    Modelo.Avisos.Add("CFO " + Modelo.Cfo + " do modelo não passou nas regras da tela; mantida porque o modelo usa");
                    object cct = smart.TemColuna("cfo", "cfo_cct_cod") ? smart.Valor("SELECT cfo_cct_cod AS c FROM cfo WHERE cfo_cod = ?", Modelo.Cfo) : null;
                    Cfos[Modelo.Cfo] = new CfoInfo { Nome = U.MaiusculoSemAcento(info[0]["nome"]), Tipo = U.T(info[0]["tipo"]), Cct = cct };
                }
            }
            CfosProibidas = Regras.TirarProibidas(Cfos, Console.WriteLine);
            var comp = Regras.RegraCompetencia(smart, Ini, SerieMin);
            Competencia = comp.Item1; CompetenciaOrigem = comp.Item2; CompetenciaConfirmada = comp.Item3;
            Credores = new Credores(smart, SerieMin);
            CalcularProced();
            var feitos = Programa.FeitosPeloScript(registro);
            Padrao = new Padrao(smart, Modelo, SerieMin, feitos);
            var faltando = new List<KeyValuePair<string, string>>();
            foreach (var tabela in new[] { "cpg", "ipg", "mcc" })
                faltando.AddRange(Padrao.Faltando(tabela, Montagem.ChavesExplicitas(this, tabela)));
            if (faltando.Count > 0)
                throw new Erro("Colunas que a tela preenche de um jeito que o programa não consegue explicar " +
                               "(olhando " + Padrao.Tamanho + " compromissos lançados pela tela):\n" +
                               string.Join("\n", faltando.Select(kv => "   " + kv.Key + ": " + kv.Value)) +
                               "\nO programa não chuta. Diga a regra em Config.ColunasRegra (ou no SmartCpg.config.json), ex.:\n" +
                               "   \"colunas_regra\": {" + string.Join(", ", faltando.Select(kv => "\"" + kv.Key + "\": \"modelo\"")) + "}\n" +
                               "(\"modelo\" = copia do compromisso-modelo; \"nulo\" = vazio).");
            Auditoria = new Auditoria(smart, Config.FuncaoAuditoria, Config.BancoPermitido, Modelo.Chave);
            if (Auditoria.Contador != null && RegraContador("aud") == null)
                throw new Erro("AUD." + Auditoria.Contador + " não é IDENTITY: defina Config.Contadores[\"aud\"] (ou \"contadores\": {\"aud\": ...} " +
                               "no SmartCpg.config.json; o --inspecionar mostra qual contador a tela usa).");
            Anexo = new Anexo(smart, Ini, gravar);
            if (!Anexo.CodIdentity && RegraContador("img.img_cod") == null)
                throw new Erro("IMG.img_cod não é IDENTITY: defina Config.Contadores[\"img.img_cod\"] (o --inspecionar mostra qual contador a tela usa).");
            Bloqueio = new BloqueioVencimento(smart);
            TemNfe = smart.ExisteTabela("nfe") && smart.TemColuna("nfe", "nfe_fne_cod") && smart.TemColuna("nfe", "nfe_num");
            NfeValor = TemNfe && smart.TemColuna("nfe", "nfe_vlr_total");
            MccObsFornecedor = Ini.Get("TESOUR", "MCC_OBS_DF").ToUpperInvariant() != "N";
            LimiteOrcamento = Ini.Get("TESOUR", "T_LIM_ORC").ToUpperInvariant() == "S";
            Duplicados = new Duplicados(smart, Modelo, SerieMin);
            Adiantamentos = CarregarAdiantamentos();
            smart.Rollback();
        }

        public RegraContador RegraContador(string chave)
        {
            RegraContador r;
            return Config.Contadores.TryGetValue(chave, out r) ? r : null;
        }

        // Fornecedores com compromisso de Adiantamento que nenhum compromisso usou ainda. A tela
        // (TESOUR/CP_AD_AUTO, padrão S) abre a seleção para abater; o programa não abate, então avisa.
        Dictionary<string, List<string>> CarregarAdiantamentos()
        {
            var saida = new Dictionary<string, List<string>>();
            if (Ini.Get("TESOUR", "CP_AD_AUTO", "S").ToUpperInvariant() == "N") return saida;
            if (!(Smart.TemColuna("cpg", "cpg_serie_adianta") && Smart.TemColuna("cpg", "cpg_num_adianta"))) return saida;
            var r = Smart.Linhas(@"
            SELECT a.cpg_emp_cod AS emp, a.cpg_serie AS serie, a.cpg_num AS num
              FROM cpg a
              LEFT JOIN (SELECT DISTINCT cpg_serie_adianta AS s, cpg_num_adianta AS n FROM cpg
                          WHERE cpg_serie >= ? AND cpg_serie_adianta IS NOT NULL) u
                ON u.s = a.cpg_serie AND u.n = a.cpg_num
             WHERE a.cpg_tipo_compromisso = 'A' AND a.cpg_serie >= ? AND u.s IS NULL
               AND EXISTS (SELECT 1 FROM ipg p WHERE p.ipg_cpg_serie = a.cpg_serie AND p.ipg_cpg_num = a.cpg_num
                             AND ISNULL(p.ipg_status, '') <> 'C')", SerieMin, SerieMin);
            foreach (var x in r)
            {
                string k = U.T(x["emp"]);
                List<string> l;
                if (!saida.TryGetValue(k, out l)) saida[k] = l = new List<string>();
                l.Add(U.TxtS(x["serie"]) + "." + U.TxtS(x["num"]));
            }
            return saida;
        }

        void CalcularProced()
        {
            ProcedLista = new List<KeyValuePair<object, object>>();
            if (Config.MccProced != null) { Proced = Config.MccProced; return; }
            if (!Smart.TemColuna("mcc", "mcc_proced")) { Proced = null; return; }
            string sql = @"
            SELECT TOP 3 m.mcc_proced AS proced, COUNT(*) AS qt
              FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
             WHERE c.cpg_serie >= ? AND c.cpg_nfe_num IS NULL AND " + Banco.FiltroClassificacao(Smart) + @"
               AND m.mcc_proced IS NOT NULL {extra}
             GROUP BY m.mcc_proced ORDER BY COUNT(*) DESC";
            foreach (var extra in new[] { "AND c.cpg_tipo_compromisso = 'N'", "" })
            {
                var r = Smart.Linhas(sql.Replace("{extra}", extra), SerieMin);
                if (r.Count > 0)
                {
                    Proced = r[0]["proced"];
                    ProcedLista = r.Select(x => new KeyValuePair<object, object>(x["proced"], x["qt"])).ToList();
                    return;
                }
            }
            Proced = U.G(Modelo.MccMolde, "mcc_proced");
        }

        public Linha Cct(object cod)
        {
            if (cod == null) return null;
            string k = U.TxtS(cod);
            Linha r;
            if (!cctCache.TryGetValue(k, out r))
            {
                var l = Smart.ExisteTabela("cct") ? Smart.Linhas("SELECT * FROM cct WHERE cct_cod = ?", cod) : new List<Linha>();
                r = l.Count > 0 ? l[0] : null;
                cctCache[k] = r;
            }
            return r;
        }

        static IEnumerable<string> Tentativas(string cod, int tam)
        {
            var t = new List<string> { cod };
            string z = cod.Length < tam ? cod.PadLeft(tam, '0') : cod;
            if (z != cod) t.Add(z);
            return t;
        }

        // (código como está no banco, nome) ou null.
        public Tuple<string, string> Setor(object cod0)
        {
            string cod = U.T(cod0).ToUpperInvariant();
            if (cod == "") return null;
            Tuple<string, string> achado;
            if (!strCache.TryGetValue(cod, out achado))
            {
                string colNome = Smart.Nomes("str").FirstOrDefault(c => Regex.IsMatch(c, "nome|descr"));
                var colCod = Smart.Coluna("str", "str_cod");
                int tam = colCod != null ? colCod.Tam : 3;
                achado = null;
                foreach (var t in Tentativas(cod, tam))
                {
                    var r = Smart.Linhas("SELECT * FROM [str] WHERE str_cod = ?", t);
                    if (r.Count > 0 && U.T(U.G(r[0], "str_status") ?? "A").ToUpperInvariant() != "I")
                    {
                        achado = Tuple.Create(U.T(r[0]["str_cod"]), colNome != null ? U.T(U.G(r[0], colNome)) : "");
                        break;
                    }
                }
                strCache[cod] = achado;
            }
            return achado;
        }

        public Tuple<string, string> Conta(object cod0)
        {
            string cod = U.T(cod0).ToUpperInvariant();
            if (cod == "") return null;
            Tuple<string, string> achado;
            if (!ccrCache.TryGetValue(cod, out achado))
            {
                var colCod = Smart.Coluna("ccr", "ccr_cod");
                int tam = colCod != null ? colCod.Tam : 5;
                achado = null;
                foreach (var t in Tentativas(cod, tam))
                {
                    var r = Smart.Linhas("SELECT * FROM ccr WHERE ccr_cod = ?", t);
                    if (r.Count > 0 && U.T(U.G(r[0], "ccr_status") ?? "A").ToUpperInvariant() != "I")
                    {
                        achado = Tuple.Create(U.T(r[0]["ccr_cod"]), U.T(U.G(r[0], "ccr_tit")));
                        break;
                    }
                }
                ccrCache[cod] = achado;
            }
            return achado;
        }

        // Setor e conta corrente mais usados com essa CFO nos compromissos da Tesouraria.
        public Tuple<object, object, string> Destino(string cfo)
        {
            Tuple<object, object, string> res;
            if (destino.TryGetValue(cfo, out res)) return res;
            if (!string.IsNullOrEmpty(Config.SetorPadrao) && !string.IsNullOrEmpty(Config.ContaPadrao))
            {
                res = Tuple.Create((object)Config.SetorPadrao, (object)Config.ContaPadrao, "padrão das compras do cartão (Config.SetorPadrao/ContaPadrao)");
                destino[cfo] = res;
                return res;
            }
            string sql = @"
                SELECT TOP 1 m.mcc_str_cod AS setor, m.mcc_ccr AS conta, COUNT(*) AS qt
                  FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
                 WHERE c.cpg_serie >= ? AND " + Banco.FiltroClassificacao(Smart) + @" AND m.mcc_cfo_cod = ? {extra}
                 GROUP BY m.mcc_str_cod, m.mcc_ccr ORDER BY COUNT(*) DESC";
            res = null;
            foreach (var t in new[] { Tuple.Create("AND c.cpg_nfe_num IS NULL", "lançados na Tesouraria"), Tuple.Create("", "todos") })
            {
                var r = Smart.Linhas(sql.Replace("{extra}", t.Item1), SerieMin, cfo);
                if (r.Count > 0)
                {
                    res = Tuple.Create(r[0]["setor"], r[0]["conta"], "histórico " + t.Item2 + " (" + U.Py(r[0]["qt"]) + " lanç.)");
                    break;
                }
            }
            if (res == null)
                res = Tuple.Create(U.G(Modelo.MccMolde, "mcc_str_cod"), U.G(Modelo.MccMolde, "mcc_ccr"),
                                   cfo == Modelo.Cfo ? "do modelo" : "do modelo (CFO sem histórico: confira)");
            destino[cfo] = res;
            return res;
        }
    }
}
﻿namespace SmartCpg
{
    // ================================================================ IA local: CFO + Obs.
    // Modelo de IA local (LM Studio, API do tipo OpenAI) que SUGERE a CFO e a Obs. A decisão é de
    // quem confere a planilha; na gravação a IA não é usada.
    class Classificador
    {
        const string DicasCfo = @"Regras:
- material de uso no paciente (luva, seringa, sonda, cateter, gaze, bocal, equipo, agulha, mascara cirurgica) -> COMPRA DE MATERIAIS MEDICOS
- remedio/farmaco -> COMPRA DE MEDICAMENTOS
- alcool, clorexidina, saneante, desinfetante hospitalar -> ANTISSEPTICOS E SANEANTES
- pano, detergente, rodo, vassoura, saco de lixo, papel toalha -> MATERIAL DE LIMPEZA
- papel A4, caneta, toner, etiqueta, impressos -> MAT DE ESCRITORIO / EXPEDIENTE
- computador, monitor, teclado, mouse, cabo de rede, HD, SSD, roteador -> COMPUTADORES/PERIFERICOS
- aparelho/equipamento medico (monitor multiparametrico, oximetro, ECG, autoclave) -> EQUIPAMENTOS MEDICOS E HOSPITALARES
- peca para consertar equipamento medico -> MANUTENCAO EQUIP. MEDICOS
- material de obra, eletrica, hidraulica, tinta, ferramenta -> MANUTENCAO/INSTALACAO PREDIAL
- cadeira, mesa, armario -> MOVEIS E UTENSILIOS
- copo, cafe, acucar, utensilio de cozinha -> COPA E COZINHA
- lencol, toalha, roupa de cama -> ENXOVAIS E ROUPARIAS
- brinde, presente -> BRINDES E PRESENTES
- se nao souber -> COMPRAS NAO PADRONIZADOS";

        readonly Contexto ctx;
        public readonly Dictionary<string, string> Cfos = new Dictionary<string, string>();
        readonly string cacheArq;
        readonly Linha cache;
        readonly HttpClient http;

        public Classificador(Contexto ctx)
        {
            this.ctx = ctx;
            if (Config.LlmCfos.Count > 0)
            {
                foreach (var c in Config.LlmCfos) if (ctx.Cfos.ContainsKey(c)) Cfos[c] = ctx.Cfos[c].Nome;
                var fora = Config.LlmCfos.Where(c => !Cfos.ContainsKey(c)).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
                if (fora.Count > 0) Console.WriteLine("   CFOs da lista da IA que a tela não aceita (descartadas): " + string.Join(", ", fora));
            }
            else foreach (var kv in ctx.Cfos) Cfos[kv.Key] = kv.Value.Nome;
            if (Cfos.Count == 0) throw new Erro("Nenhuma CFO válida para a IA sugerir.");
            cacheArq = Path.Combine(Programa.Pasta, "llm_cache.json");
            cache = File.Exists(cacheArq) ? U.D(Json.LerArquivo(cacheArq)) : new Linha();
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(Config.LlmTimeout) };
            if (!string.IsNullOrWhiteSpace(Config.LlmChave))
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Config.LlmChave.Trim());
        }

        // Gemini (Google) pela API compatível com OpenAI: https://generativelanguage.googleapis.com/v1beta/openai
        static bool Gemini { get { return Config.LlmProvedor == "gemini"; } }

        public static string Url
        {
            get
            {
                string u = (Config.LlmUrl ?? "").Trim();
                if (Gemini && (u == "" || !u.Contains("googleapis.com"))) u = "https://generativelanguage.googleapis.com/v1beta/openai";
                return u.TrimEnd('/');
            }
        }

        static string Modelo
        {
            get
            {
                string m = (Config.LlmModelo ?? "").Trim();
                if (m.StartsWith("models/")) m = m.Substring(7);
                if (Gemini && (m == "" || !m.StartsWith("gemini"))) m = "gemini-flash-latest";
                return m;
            }
        }

        // O Gemini não aceita alguns campos do JSON Schema (maxLength, strict).
        static object LimparSchema(object o)
        {
            var d = o as Linha;
            if (d != null)
            {
                var n = new Linha();
                foreach (var kv in d) if (kv.Key != "maxLength" && kv.Key != "strict") n[kv.Key] = LimparSchema(kv.Value);
                return n;
            }
            var l = o as List<object>;
            if (l != null) return l.Select(LimparSchema).ToList();
            return o;
        }

        public void Testar()
        {
            try
            {
                if (Gemini && string.IsNullOrWhiteSpace(Config.LlmChave)) throw new Erro("IA Gemini sem chave de API: preencha na configuração (aistudio.google.com > Get API key).");
                using (var r = http.GetAsync(Url + "/models").Result)
                    r.EnsureSuccessStatusCode();
            }
            catch (Erro) { throw; }
            catch (Exception e)
            {
                var b = e.GetBaseException();
                throw new Erro("IA fora do ar em " + Url + " (" + b.GetType().Name + ": " + b.Message + "). Rode sem IA, " +
                               (Gemini ? "confira a chave do Gemini" : "ou ligue o LM Studio") + ".");
            }
        }

        Linha Perguntar(string sistema, string usuario, Linha schema)
        {
            var corpo = new Linha {
                { "model", Modelo },
                { "messages", new List<object> { new Linha { { "role", "system" }, { "content", sistema } },
                                                 new Linha { { "role", "user" }, { "content", usuario } } } },
                { "temperature", 0 },
                { "response_format", new Linha { { "type", "json_schema" },
                    { "json_schema", Gemini
                        ? new Linha { { "name", "resposta" }, { "schema", LimparSchema(schema) } }
                        : new Linha { { "name", "resposta" }, { "strict", true }, { "schema", schema } } } } } };
            string json = Json.Escrever(corpo);
            string texto = null;
            for (int tentativa = 1; ; tentativa++)
            {
                using (var r = http.PostAsync(Url + "/chat/completions", new StringContent(json, Encoding.UTF8, "application/json")).Result)
                {
                    // limite de pedidos por minuto (plano grátis do Gemini): espera e tenta de novo
                    if (((int)r.StatusCode == 429 || (int)r.StatusCode == 503) && tentativa < 5)
                    {
                        int espera = 10 * tentativa;
                        Console.WriteLine("      IA pediu para esperar (HTTP " + (int)r.StatusCode + "); aguardando " + espera + "s...");
                        System.Threading.Thread.Sleep(TimeSpan.FromSeconds(espera));
                        continue;
                    }
                    if (!r.IsSuccessStatusCode)
                        throw new HttpRequestException("HTTP " + (int)r.StatusCode + ": " + U.Cortar(r.Content.ReadAsStringAsync().Result, 300));
                    var resp = U.D(Json.Ler(r.Content.ReadAsStringAsync().Result));
                    texto = U.Sv(U.G(U.G(U.L(U.G(resp, "choices"))[0], "message"), "content"));
                    break;
                }
            }
            int a = texto.IndexOf('{'), b = texto.LastIndexOf('}');
            if (a < 0 || b < a) throw new FormatException("resposta da IA sem JSON");
            return U.D(Json.Ler(texto.Substring(a, b - a + 1)));
        }

        // Abreviação da classe (161 COMPRA DE MATERIAIS MEDICOS -> MAT/MED).
        // Ordem: Config > o mais usado no Smart para essa CFO > IA > nome cortado.
        public string Prefixo(string cfo)
        {
            if (Config.LlmPrefixos.ContainsKey(cfo)) return U.MaiusculoSemAcento(Config.LlmPrefixos[cfo]);
            var guardados = U.D(U.G(cache, "_prefixos"));
            cache["_prefixos"] = guardados;
            if (guardados.ContainsKey(cfo)) return U.Sv(guardados[cfo]);
            var s = ctx.Smart;
            List<Linha> r;
            try { r = s.Linhas(@"
            SELECT TOP 200 c.cpg_obs AS obs
              FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
             WHERE c.cpg_serie >= ? AND " + Banco.FiltroClassificacao(s) + @" AND m.mcc_cfo_cod = ?
               AND c.cpg_obs LIKE '%-%COMPRA%'
             ORDER BY c.cpg_serie DESC, c.cpg_num DESC", ctx.SerieMin, cfo); }
            catch (Exception) { r = new List<Linha>(); }
            var contagem = new List<string>();
            foreach (var x in r)
            {
                string pre = Regex.Split(U.MaiusculoSemAcento(x["obs"]), @"\s*-\s*COMPRA")[0].Trim();
                if (pre.Length >= 2 && pre.Length <= 25) contagem.Add(pre);
            }
            string escolhido;
            if (contagem.Count > 0) escolhido = U.MaisComum(contagem).Key;
            else
            {
                string nome = Cfos.ContainsKey(cfo) ? Cfos[cfo] : (ctx.Cfos.ContainsKey(cfo) ? ctx.Cfos[cfo].Nome : "");
                try
                {
                    var resp = Perguntar(
                        "Voce cria abreviacoes curtas de categorias contabeis. Responda apenas JSON.",
                        "Abrevie a categoria para usar como prefixo da observacao do contas a pagar.\n" +
                        "Regras: so abrevie palavras que tem abreviacao usual (MATERIAIS->MAT, MEDICOS->MED, " +
                        "MEDICAMENTOS->MEDIC, EQUIPAMENTOS->EQUIP, MANUTENCAO->MANUT, ESCRITORIO->ESCRIT); " +
                        "palavras curtas ou sem abreviacao usual ficam inteiras; tire 'COMPRA DE' e 'COMPRAS'; " +
                        "junte as partes com '/'; maximo 20 caracteres.\n" +
                        "Exemplos: COMPRA DE MATERIAIS MEDICOS -> MAT/MED; MATERIAL DE LIMPEZA -> MAT LIMPEZA; " +
                        "COMPRA DE MEDICAMENTOS -> MEDIC; COPA E COZINHA -> COPA/COZINHA\n\n" +
                        "Categoria: " + nome + "\nResponda {\"prefixo\": \"...\"}",
                        new Linha { { "type", "object" },
                                    { "properties", new Linha { { "prefixo", new Linha { { "type", "string" }, { "maxLength", 20 } } } } },
                                    { "required", new List<object> { "prefixo" } } });
                    escolhido = U.Cortar(U.MaiusculoSemAcento(U.G(resp, "prefixo") ?? ""), 20);
                }
                catch (Exception) { escolhido = ""; }
                if (escolhido.Length < 2) escolhido = U.Cortar(Regex.Replace(nome, "^COMPRAS? (DE )?", ""), 20);
            }
            guardados[cfo] = escolhido;
            return escolhido;
        }

        // Uma pergunta por nota: CFO + nome útil dos produtos.
        public Linha Classificar(Linha nota)
        {
            string chave = U.Sv(U.G(nota, "chave"));
            if (chave == "") chave = U.Sv(U.G(U.G(nota, "emitente"), "cnpj")) + "-" + U.Sv(U.G(nota, "numero"));
            if (cache.ContainsKey(chave) && cache[chave] is Linha && Cfos.ContainsKey(U.Sv(U.G(cache[chave], "cfo"))))
                return (Linha)cache[chave];      // resposta guardada só vale se a CFO ainda é permitida
            var itens = U.L(U.G(nota, "itens"));
            var comDescr = itens.Where(i => U.Sv(U.G(i, "descricao")) != "").ToList();
            var descs = comDescr.Select(i => U.MaiusculoSemAcento(U.G(i, "descricao"))).ToList();
            var produtos = new List<string>();
            for (int k = 0; k < Math.Min(15, descs.Count); k++)
            {
                var it = itens[k];
                string ncm = U.Sv(U.G(it, "ncm")); string qtd = U.Py(U.G(it, "quantidade"));
                produtos.Add("- " + descs[k] + " (NCM " + (ncm == "" ? "?" : ncm) + ", qtd " + (qtd == "None" || qtd == "" ? "?" : qtd) + ")");
            }
            string lista = string.Join("\n", Cfos.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + " = " + kv.Value));
            int maximo = Config.MaxItensObs;
            try
            {
                var r = Perguntar(
                    "Voce classifica compras de um hospital no plano financeiro e resume produtos de notas fiscais para o contas a " +
                    "pagar. Responda apenas JSON.",
                    "Classes possiveis (codigo = nome):\n" + lista + "\n\n" + DicasCfo + "\n\n" +
                    "Fornecedor: " + U.MaiusculoSemAcento(U.G(U.G(nota, "emitente"), "nome")) + "\nProdutos da nota fiscal:\n" + string.Join("\n", produtos) + "\n\n" +
                    "1) cfo: a classe do produto principal (maior valor).\n" +
                    "2) itens: para cada produto, so o NOME UTIL (o que e e para que serve). Tire marca, fabricante, modelo, codigo, " +
                    "lote (LT...), validade (VL...), tamanho, medida, cor, quantidade, embalagem e propaganda. Use so palavras que " +
                    "aparecem na descricao, maiusculas, sem acento, sem repetir. Ex.: 'BOCAL P/ ENDOSCOPIA ADULTA - JHY-KD-B1. " +
                    "JIUHONG - LT2025' -> 'BOCAL P/ ENDOSCOPIA'; 'LUVA PROCEDIMENTO NITRILO AZUL TAM M CX C/100' -> 'LUVA DE PROCEDIMENTO'.\n" +
                    "Responda {\"cfo\": \"<codigo>\", \"itens\": [\"...\"]} com no maximo " + maximo + " itens, o principal primeiro.",
                    new Linha { { "type", "object" },
                                { "properties", new Linha {
                                    { "cfo", new Linha { { "type", "string" }, { "enum", Cfos.Keys.OrderBy(x => x, StringComparer.Ordinal).Cast<object>().ToList() } } },
                                    { "itens", new Linha { { "type", "array" }, { "maxItems", maximo },
                                                           { "items", new Linha { { "type", "string" }, { "maxLength", 40 } } } } } } },
                                { "required", new List<object> { "cfo", "itens" } } });
                string cfo = U.T(U.G(r, "cfo"));
                if (!Cfos.ContainsKey(cfo)) throw new FormatException("CFO inválida: " + U.Repr(cfo));
                var palavras = new HashSet<string>(Regex.Matches(string.Join(" ", descs), "[A-Z0-9/]+").Cast<Match>().Select(m => m.Value));
                var ok = new HashSet<string> { "DE", "DA", "DO", "E", "P/", "C/" };
                var nomes = new List<string>();
                foreach (var it0 in U.L(U.G(r, "itens")))
                {
                    string it = U.MaiusculoSemAcento(it0).Trim(' ', '.', ',', '-');
                    if (it != "" && !nomes.Contains(it) &&
                        Regex.Matches(it, "[A-Z0-9/]+").Cast<Match>().All(w => palavras.Contains(w.Value) || ok.Contains(w.Value)))
                        nomes.Add(it);
                }
                if (nomes.Count == 0 && descs.Count > 0) nomes.Add(Regex.Split(descs[0], @"\s+-\s+|,")[0].Trim());
                string pre = Prefixo(cfo);
                var usar = nomes.Take(maximo).ToList();
                string obs = pre + "-COMPRA DE " + string.Join(", ", usar);
                while (obs.Length > Config.ObsMax && usar.Count > 1)
                {
                    usar.RemoveAt(usar.Count - 1);
                    obs = pre + "-COMPRA DE " + string.Join(", ", usar);
                }
                var res = new Linha { { "cfo", cfo }, { "obs", U.Cortar(obs, 255) }, { "fonte", "IA" } };
                cache[chave] = res;
                try { Json.Gravar(cacheArq, cache); } catch { }
                return res;
            }
            catch (Exception e)
            {
                var b = e.GetBaseException();
                Console.WriteLine("      IA falhou (" + b.GetType().Name + ": " + b.Message + ") -> CFO pela descrição dos produtos");
                var r = RegrasCfo.Classificar(ctx, nota);
                r["fonte"] = U.Sv(r["fonte"]) + " (IA falhou)";
                return r;
            }
        }
    }
}
﻿namespace SmartCpg
{
    // ================================================================ estruturas da nota
    class Item
    {
        public Linha Nota;
        public bool Manual, PagamentoInformado;
        public DateTime DataCompra;
        public int Parcelas = 1, NotasNoPack = 1;
        public string Pagamento, PagamentoMotivo, AvisoPagamento, ValorCartao, ValorNotasPack, Pedido, Origem, Xml, Pdf;

        public Linha ParaJson()
        {
            return new Linha {
                { "nota", Nota }, { "manual", Manual }, { "data_compra", U.IsoData(DataCompra) }, { "parcelas", Parcelas },
                { "pagamento", Pagamento }, { "pagamento_motivo", PagamentoMotivo }, { "aviso_pagamento", AvisoPagamento }, { "pagamento_informado", PagamentoInformado },
                { "valor_cartao", ValorCartao }, { "valor_notas_pack", ValorNotasPack }, { "notas_no_pack", NotasNoPack },
                { "pedido", Pedido }, { "origem", Origem }, { "xml", Xml }, { "pdf", Pdf } };
        }

        public static Item DeJson(Linha d)
        {
            return new Item {
                Nota = U.D(U.G(d, "nota")), Manual = U.G(d, "manual") is bool && (bool)d["manual"],
                DataCompra = U.ParaData(U.G(d, "data_compra")) ?? DateTime.Today, Parcelas = (int)U.Int(U.G(d, "parcelas") ?? 1),
                Pagamento = U.S(U.G(d, "pagamento")), PagamentoMotivo = U.S(U.G(d, "pagamento_motivo")), AvisoPagamento = U.S(U.G(d, "aviso_pagamento")),
                PagamentoInformado = U.G(d, "pagamento_informado") is bool && (bool)d["pagamento_informado"],
                ValorCartao = U.S(U.G(d, "valor_cartao")), ValorNotasPack = U.S(U.G(d, "valor_notas_pack")),
                NotasNoPack = (int)U.Int(U.G(d, "notas_no_pack") ?? 1), Pedido = U.S(U.G(d, "pedido")), Origem = U.S(U.G(d, "origem")),
                Xml = U.S(U.G(d, "xml")), Pdf = U.S(U.G(d, "pdf")) };
        }
    }

    class Base
    {
        public string Chave, Cnpj, Doc, ShaXml, Assinatura;
        public Item Item;
        public Linha Nota;
        public decimal Total;
        public Cred Cred;
        public DateTime Emissao;
        public List<string> Avisos;
        public bool ExigeOrcamento;
    }

    class Escolha
    {
        public string Cfo, Setor, Conta, Obs, Fonte, ConferirCfo;
        public DateTime? Venc1;
        public int? Competencia;
    }

    class Classe
    {
        public string Cfo, Nome, Tipo, Setor, SetorNome, Conta, ContaNome;
        public object Cct;
    }

    class Parcela
    {
        public int Parc;
        public DateTime Venc;
        public decimal Valor;
    }

    class PdfNota
    {
        public string Nome, Origem, Caminho;    // Caminho: arquivo de onde veio (vai em img_path, como a tela)
        public byte[] Bytes;
    }

    class Novo
    {
        public long Serie;
        public long? Num;
        public DateTime Agora, Emissao;
        public object EmpCod, EmpCct;
        public string Cnpj, Credor, Razao, Doc, Obs, Chave, ShaPdf;
        public int Competencia;
        public List<Parcela> Parcelas;
        public decimal Total;
        public Classe Classe;
        public PdfNota Pdf;
        public List<string> Avisos;
    }

    // ================================================================ checagens da nota
    // Compromissos dos últimos anos, lidos UMA vez por execução (uma passada na CPG em vez de
    // uma por nota), para achar NF já lançada.
    class Duplicados
    {
        const string SQL = @"
        SELECT c.cpg_serie AS serie, c.cpg_num AS num, c.cpg_emp_cod AS emp, c.cpg_cic_rg AS cic,
               c.cpg_doc AS doc, c.cpg_nfe_num AS nfe, c.cpg_dt_doc_emiss AS emissao,
               COUNT(p.ipg_parc) AS qt,
               SUM(CASE WHEN p.ipg_status = 'C' THEN 1 ELSE 0 END) AS qt_canc,
               SUM(CASE WHEN p.ipg_status = 'P' OR p.ipg_bcp_num IS NOT NULL THEN 1 ELSE 0 END) AS qt_pago,
               SUM(CASE WHEN p.ipg_status <> 'C' THEN p.ipg_valor ELSE 0 END) AS valor
          FROM cpg c LEFT JOIN ipg p ON p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num
         WHERE {filtro}
         GROUP BY c.cpg_serie, c.cpg_num, c.cpg_emp_cod, c.cpg_cic_rg, c.cpg_doc, c.cpg_nfe_num,
                  c.cpg_dt_doc_emiss";

        readonly Smart smart;
        readonly string filtro;
        readonly object param;
        readonly Dictionary<string, List<Linha>> porEmp = new Dictionary<string, List<Linha>>();
        readonly Dictionary<string, List<Linha>> porCnpj = new Dictionary<string, List<Linha>>();

        public Duplicados(Smart smart, Modelo modelo, int serieMin)
        {
            this.smart = smart;
            if (modelo.SeriePorAno) { filtro = "c.cpg_serie >= ?"; param = serieMin - 1; }
            else { filtro = "c.cpg_dt_reg >= ?"; param = DateTime.Today.AddDays(-1200); }
            foreach (var l in smart.Linhas(SQL.Replace("{filtro}", filtro), param)) Guardar(l);
        }

        static string Chave(Linha l) { return U.TxtS(l["serie"]) + "." + U.TxtS(l["num"]); }

        static void Add(Dictionary<string, List<Linha>> d, string k, Linha l)
        {
            List<Linha> x;
            if (!d.TryGetValue(k, out x)) d[k] = x = new List<Linha>();
            x.Add(l);
        }

        void Guardar(Linha l)
        {
            Add(porEmp, U.T(l["emp"]), l);
            string d = U.Digitos(l["cic"]);
            if (d != "") Add(porCnpj, d, l);
        }

        // Na gravação: relê só os compromissos destes cadastros (pega lançamento manual feito
        // depois que o programa começou).
        public void RecarregarFornecedor(List<object> empCods)
        {
            string marcas = string.Join(",", empCods.Select(x => "?"));
            var ps = new List<object> { param };
            ps.AddRange(empCods);
            var novos = smart.Linhas(SQL.Replace("{filtro}", filtro + " AND c.cpg_emp_cod IN (" + marcas + ")"), ps.ToArray());
            var vistos = new HashSet<string>(empCods.SelectMany(k => porEmp.ContainsKey(U.T(k)) ? porEmp[U.T(k)] : new List<Linha>()).Select(Chave));
            foreach (var l in novos) if (!vistos.Contains(Chave(l))) Guardar(l);
        }

        public List<Linha> Candidatos(List<object> empCods, string cnpj)
        {
            var vistos = new HashSet<string>();
            var saida = new List<Linha>();
            var todos = empCods.SelectMany(k => porEmp.ContainsKey(U.T(k)) ? porEmp[U.T(k)] : new List<Linha>()).ToList();
            string d = U.Digitos(cnpj);
            if (porCnpj.ContainsKey(d)) todos.AddRange(porCnpj[d]);
            foreach (var l in todos) if (vistos.Add(Chave(l))) saida.Add(l);
            return saida;
        }
    }

    static class Checagens
    {
        // Não deixa lançar a mesma NF duas vezes, mesmo que alguém já tenha lançado à mão (com
        // zeros na frente, por outro cadastro do mesmo CNPJ ou vindo do Estoque). Compromissos todo
        // cancelados não contam. reler=true (gravação) relê do banco os compromissos do fornecedor.
        public static void VerificarDuplicado(Contexto ctx, List<object> empCods, string cnpj, string doc, decimal total, DateTime emissao, bool reler)
        {
            if (reler) ctx.Duplicados.RecarregarFornecedor(empCods);
            string alvo = U.DocNormal(doc);
            var mesmoDoc = new List<string>();
            var parecidos = new List<string>();
            foreach (var l in ctx.Duplicados.Candidatos(empCods, cnpj))
            {
                decimal qt = U.Dec0(l["qt"]), canc = U.Dec0(l["qt_canc"]);
                if (qt != 0 && qt == canc) continue;
                string ch = U.TxtS(l["serie"]) + "." + U.TxtS(l["num"]);
                string rotulo = ch + " (" + (U.Dec0(l["qt_pago"]) != 0 ? "PAGO" : "registrado") + ")";
                if (U.DocNormal(l["doc"]) == alvo || (l["nfe"] != null && U.DocNormal(l["nfe"]) == alvo)) mesmoDoc.Add(rotulo);
                else if (ctx.Criados.Contains(ch)) continue;      // outra NF desta mesma planilha, conferida e confirmada junto
                else if (l["valor"] != null && Math.Abs(U.Dec(l["valor"]) - total) < 0.01m && l["emissao"] != null && U.ParaData(l["emissao"]) == emissao)
                    parecidos.Add(rotulo + " doc " + U.T(l["doc"]));
            }
            if (mesmoDoc.Count > 0) throw new Pular("NF já lançada no Smart: " + string.Join(", ", mesmoDoc));
            if (parecidos.Count > 0)
                throw new Pular("possível duplicado (mesmo fornecedor, valor e emissão, doc diferente): " + string.Join(", ", parecidos) +
                                ". Se não for, lance à mão.");
        }

        // A CPG tem cpg_chave_acesso_nf (mapa do banco, 19/11/2026): se algum compromisso já tem
        // a chave de acesso desta NF, ela já foi lançada (por importação ou à mão), mesmo com
        // outro número de documento ou outro cadastro de fornecedor.
        public static void VerificarChave(Contexto ctx, string chave)
        {
            if (chave == null || chave.Length != 44 || !ctx.Smart.TemColuna("cpg", "cpg_chave_acesso_nf")) return;
            var r = ctx.Smart.Linhas("SELECT c.cpg_serie AS serie, c.cpg_num AS num, " +
                                     "(SELECT COUNT(*) FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num) AS qt, " +
                                     "(SELECT COUNT(*) FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num AND p.ipg_status = 'C') AS qt_canc " +
                                     "FROM cpg c WHERE c.cpg_chave_acesso_nf = ?", chave);
            var vivos = r.Where(l => U.Dec0(l["qt"]) == 0 || U.Dec0(l["qt"]) != U.Dec0(l["qt_canc"])).ToList();
            if (vivos.Count > 0)
                throw new Pular("NF já lançada no Smart (mesma chave de acesso): " + string.Join(", ", vivos.Select(l => U.TxtS(l["serie"]) + "." + U.TxtS(l["num"]))));
        }

        // NF que já deu entrada no Estoque gera o compromisso por lá.
        public static void VerificarEstoque(Contexto ctx, Cred cred, string doc, decimal total)
        {
            if (!ctx.TemNfe || doc == "" || !doc.All(char.IsDigit)) return;
            long n;
            if (!long.TryParse(doc, out n)) return;
            if (cred.Fnes.Count > 0)
            {
                var ps = cred.Fnes.Cast<object>().ToList();
                ps.Add(n);
                var r = ctx.Smart.Linhas("SELECT nfe_fne_cod AS fne, nfe_serie AS serie, nfe_num AS num FROM nfe " +
                                         "WHERE nfe_fne_cod IN (" + string.Join(",", cred.Fnes.Select(x => "?")) + ") AND nfe_num = ?", ps.ToArray());
                if (r.Count > 0)
                    throw new Pular("NF " + doc + " já deu entrada no Estoque (fornecedor " + U.Py(r[0]["fne"]) + ", série " + U.T(r[0]["serie"]) +
                                    "): o compromisso sai de lá, não lance pela Tesouraria");
            }
            else if (ctx.NfeValor)
            {
                var r = ctx.Smart.Linhas("SELECT TOP 3 nfe_fne_cod AS fne FROM nfe WHERE nfe_num = ? AND nfe_vlr_total = ?", n, total);
                if (r.Count > 0) throw new Pular("possível entrada no Estoque (NF " + doc + ", mesmo valor, fornecedor " + U.Py(r[0]["fne"]) + "): confira");
            }
        }

        // Relê a nota do arquivo XML (a fonte da verdade) e confere com o compras.json.
        public static Tuple<Linha, byte[]> NotaDoXml(Item item)
        {
            string x = item.Xml;
            if (string.IsNullOrEmpty(x) || !File.Exists(x))
                throw new Pular("sem o arquivo XML da nota (precisa dele para conferir tipo, SEFAZ e assinatura)");
            byte[] conteudo = File.ReadAllBytes(x);
            Linha n;
            try { n = NFe.Ler(conteudo); }
            catch (XmlException) { n = null; }
            if (n == null) throw new Pular("XML da nota ilegível (" + Path.GetFileName(x) + ")");
            var j = item.Nota ?? new Linha();
            var difs = new List<string>();
            var comparar = new[] {
                Tuple.Create("chave", U.G(j, "chave"), n["chave"]), Tuple.Create("número", U.G(j, "numero"), n["numero"]),
                Tuple.Create("CNPJ do emitente", (object)U.Digitos(U.G(U.G(j, "emitente"), "cnpj")), (object)U.Digitos(U.G(n["emitente"], "cnpj"))),
                Tuple.Create("valor", U.G(U.G(j, "totais"), "nota"), U.G(n["totais"], "nota")) };
            foreach (var t in comparar)
            {
                if (t.Item2 == null || U.Sv(t.Item2) == "") continue;
                bool diferente = t.Item1 == "valor"
                    ? Math.Abs(U.Dec(t.Item2) - U.Dec(t.Item3)) >= 0.005m
                    : U.Sv(t.Item2) != U.Sv(t.Item3);
                if (diferente) difs.Add(t.Item1 + " " + U.Py(t.Item2) + " x " + U.Py(t.Item3));
            }
            if (difs.Count > 0) throw new Pular("compras.json diferente do XML (" + string.Join("; ", difs) + "): baixe de novo");
            return Tuple.Create(n, conteudo);
        }

        // Checagens que não dependem da classificação. Devolve a base para montar.
        public static Base ChecarNota(Contexto ctx, Item item, Linha registro, HashSet<string> vistas)
        {
            bool manual = item.Manual;
            var lido = NotaDoXml(item);
            var n = lido.Item1;
            byte[] xmlBytes = lido.Item2;
            item.Nota = n;                                   // daqui para frente vale o que está no XML
            string chave = U.Sv(U.G(n, "chave"));
            if (chave == "") chave = U.Digitos(U.G(n["emitente"], "cnpj")) + "-" + U.Sv(n["numero"]);
            if (!vistas.Add(chave)) throw new Pular("nota repetida nesta execução");
            if (registro.ContainsKey(chave))
            {
                object r = registro[chave];
                throw new Pular("já lançada pelo script (" + U.Py(r is Linha ? U.G(r, "compromisso") : r) + ")");
            }
            var fiscais = NFe.Problemas(n);
            if (fiscais.Count > 0) throw new Pular("não é nota de compra comum: " + string.Join("; ", fiscais));
            var assin = NFe.VerificarAssinatura(xmlBytes, U.S(U.G(n["emitente"], "cnpj")));
            if (assin.Ok == false || (manual && assin.Ok != true)) throw new Pular("assinatura digital: " + assin.Motivo);
            if (item.Pagamento != "cartao") throw new Pular(item.PagamentoMotivo ?? "pagamento fora do padrão do cartão");
            if (U.Digitos(U.G(n["destinatario"], "cnpj")) != U.Digitos(Config.CnpjHospital))
                throw new Pular(U.Digitos(Config.CnpjHospital) == ""
                    ? "CNPJ do hospital não configurado (Configuração > Hospital)"
                    : "destinatário " + U.Sv(U.G(n["destinatario"], "cnpj")) + " não é o hospital");
            decimal total = U.Arred2(U.Dec(U.G(n["totais"], "nota")));
            if (total <= 0) throw new Pular("valor da nota zerado");
            string cnpj = U.Digitos(U.G(n["emitente"], "cnpj"));
            if (!U.CnpjValido(cnpj))
                throw new Pular("emitente " + U.Sv(U.G(n["emitente"], "cnpj")) + " sem CNPJ válido (CPF ou inválido): lance à mão");
            var cred = ctx.Credores.Buscar(cnpj);
            if (cred == null)
                throw new Pular("fornecedor " + cnpj + " (" + U.Sv(U.G(n["emitente"], "nome")) + ") não cadastrado no Smart (CADGF > Empresas)");
            var ret = ctx.Credores.Retencoes(cred);
            if (ret.Item1.Count > 0)
                throw new Pular("fornecedor com percentual de retenção no cadastro (" + string.Join(", ", ret.Item1) + "): a tela calcularia o imposto; " +
                                "lance à mão (ou ponha a coluna em Config.EmpColunasImpostoIgnorar)");
            string avisoRetencao = null;
            if (ret.Item2.Count > 0)
            {
                // indicador S/N sozinho: decide pelo que aconteceu nos compromissos já lançados desse fornecedor
                var h = ctx.Credores.HistoricoRetencao(cred.Cods);
                if (h.Item1 == 0 && CadastroEmp.CriadoPeloPrograma(cred.Cods))
                    avisoRetencao = "fornecedor cadastrado pelo programa (padrão da tela: reter IR/PCC = S); compra de mercadoria, lançado sem retenção: confira";
                else if (h.Item1 == 0)
                    throw new Pular("fornecedor marcado com retenção no cadastro (" + string.Join(", ", ret.Item2) + ") e sem nenhum compromisso " +
                                    "anterior para saber se a tela retém: lance o primeiro à mão");
                else if (h.Item2 > 0)
                    throw new Pular("fornecedor com retenção no cadastro (" + string.Join(", ", ret.Item2) + ") e " + h.Item2 + " parcela(s) " +
                                    "anteriores com imposto retido: lance à mão");
                else avisoRetencao = "cadastro do fornecedor marca " + string.Join(", ", ret.Item2) + ", mas nenhum dos " + h.Item1 +
                                " compromissos dele teve imposto retido (compra de mercadoria): confira";
            }
            string numero = U.T(n["numero"]);
            string doc = numero != "" && numero.All(char.IsDigit) ? decimal.Parse(numero, U.Inv).ToString(U.Inv) : numero;
            if (doc.Length > 15) throw new Pular("número da NF '" + doc + "' maior que 15 caracteres (limite da tela)");
            DateTime emissao = U.ParaData(n["emissao"]).Value;
            VerificarChave(ctx, U.Digitos(chave));
            VerificarDuplicado(ctx, cred.Cods, cnpj, doc, total, emissao, ctx.Gravando);
            VerificarEstoque(ctx, cred, doc, total);
            var avisos = new List<string>();
            if (avisoRetencao != null) avisos.Add(avisoRetencao);
            if (item.AvisoPagamento != null) avisos.Add(item.AvisoPagamento);
            if (assin.Ok == null) avisos.Add(assin.Motivo);
            if (item.ValorCartao != null)
            {
                decimal notasPack = item.ValorNotasPack != null ? U.Dec(item.ValorNotasPack) : total;
                decimal dif = U.Dec(item.ValorCartao) - notasPack;
                if (Math.Abs(dif) >= 0.01m)
                    avisos.Add("cobrado no cartão R$ " + U.Moeda(U.Dec(item.ValorCartao)) + " x notas do pedido R$ " + U.Moeda(notasPack) +
                               " (diferença R$ " + U.Moeda(dif) + "): o compromisso vai pelo valor da NF");
            }
            if (item.PagamentoInformado)
                avisos.Add("pagamento no cartão em " + item.Parcelas + "x informado na linha de comando (--xmls-cartao), não veio do " +
                           "Mercado Livre: confira");
            var adiant = cred.Cods.SelectMany(k => ctx.Adiantamentos.ContainsKey(U.T(k)) ? ctx.Adiantamentos[U.T(k)] : new List<string>()).ToList();
            if (adiant.Count > 0)
                avisos.Add("fornecedor tem adiantamento sem uso (" + string.Join(", ", adiant.Take(5)) + "): a tela ofereceria abater; o " +
                           "programa não abate, confira");
            if (ctx.LimiteOrcamento)
                avisos.Add("limite orçamentário ligado (T_LIM_ORC=S): o programa não calcula; confira o orçamento e ponha S em ORÇAMENTO OK");
            if (!ctx.CompetenciaConfirmada) avisos.Add("competência sugerida por " + ctx.CompetenciaOrigem + ": confira");
            return new Base {
                Chave = chave, Item = item, Nota = n, Total = total, Cnpj = cnpj, Cred = cred, Doc = doc, Emissao = emissao,
                Avisos = avisos, ExigeOrcamento = ctx.LimiteOrcamento, ShaXml = U.Sha256(xmlBytes), Assinatura = assin.Motivo };
        }

        // Sugestão de classificação, competência e vencimento (para a planilha).
        public static Escolha Sugerir(Contexto ctx, Base b, Classificador classificador)
        {
            Linha c = classificador != null
                ? classificador.Classificar(b.Nota)
                : RegrasCfo.Classificar(ctx, b.Nota);
            string cfo = U.Sv(c["cfo"]);
            var d = ctx.Destino(cfo);
            int nParc = Math.Max(1, b.Item.Parcelas);
            DateTime venc1 = Montagem.Vencimentos(b.Item.DataCompra, nParc, b.Item.Pagamento == "cartao")[0];
            DateTime refe = ctx.Competencia == "E" ? b.Emissao : DateTime.Today;
            return new Escolha {
                Cfo = cfo, Setor = U.T(d.Item1), Conta = U.T(d.Item2), Obs = U.Sv(c["obs"]), Venc1 = venc1,
                Competencia = Regras.CompetenciaDe(refe, U.G(ctx.Modelo.Cpg, "cpg_yymm_competencia")),
                Fonte = U.Sv(c["fonte"]) + " / setor e conta: " + d.Item3, ConferirCfo = string.IsNullOrEmpty(U.Sv(U.G(c, "conferir_cfo"))) ? null : U.Sv(U.G(c, "conferir_cfo")) };
        }

        public static Classe ValidarClasse(Contexto ctx, string cfo, string setor, string conta, List<string> avisos)
        {
            cfo = (cfo ?? "").Trim();
            if (ctx.CfosProibidas.ContainsKey(cfo))
                throw new Pular("CFO " + cfo + " " + ctx.CfosProibidas[cfo] + " está na lista de classes não autorizadas (Configuração > IA). " +
                                "Escolha outra na conferência");
            if (!ctx.Cfos.ContainsKey(cfo))
                throw new Pular("CFO " + (cfo == "" ? "(vazia)" : cfo) + " não pode ser usada em compromisso (inativa, superior, de consumo " +
                                "de material ou de outro tipo)");
            var info = ctx.Cfos[cfo];
            var m = ctx.Modelo;
            object cct;
            if (m.RegraCct.K == "cfo") cct = info.Cct;
            else if (m.RegraCct.K == "nulo") cct = null;
            else cct = cfo == m.Cfo ? m.RegraCct.V : info.Cct;
            var cc = ctx.Cct(cct);
            if (cc != null && U.T(U.G(cc, "cct_str_cod")) != "")       // a conta contábil fixa o setor
            {
                string fixo = U.T(cc["cct_str_cod"]);
                string s0 = (setor ?? "").Trim().ToUpperInvariant();
                if (s0 != "" && s0 != fixo.ToUpperInvariant())
                    avisos.Add("setor trocado para " + fixo + ": a conta contábil " + U.Py(cct) + " da CFO " + cfo + " exige esse setor");
                setor = fixo;
            }
            var s = ctx.Setor(setor);
            if (s == null) throw new Pular("setor " + (string.IsNullOrWhiteSpace(setor) ? "(vazio)" : setor) + " não existe ou está inativo");
            var c = ctx.Conta(conta);
            if (c == null) throw new Pular("conta corrente " + (string.IsNullOrWhiteSpace(conta) ? "(vazia)" : conta) + " não existe ou está inativa");
            return new Classe { Cfo = cfo, Nome = info.Nome, Tipo = info.Tipo, Cct = cct, Setor = s.Item1, SetorNome = s.Item2, Conta = c.Item1, ContaNome = c.Item2 };
        }

        // Monta o compromisso a partir da base + escolha (sugestão ou planilha).
        public static Novo Montar(Contexto ctx, Base b, Escolha escolha, DateTime agora)
        {
            var m = ctx.Modelo;
            var item = b.Item;
            var avisos = new List<string>(b.Avisos);
            long serie = m.SeriePorAno ? agora.Year - 1900 : m.Serie;
            int nParc = Math.Max(1, item.Parcelas);
            if (escolha.Venc1 == null) throw new Pular("1º vencimento vazio");
            DateTime venc1 = escolha.Venc1.Value;
            if (venc1 < b.Emissao) throw new Pular("1º vencimento " + U.Dma(venc1) + " antes da emissão " + U.Dma(b.Emissao));
            var datas = Enumerable.Range(0, nParc).Select(k => U.SomarMeses(venc1, k, venc1.Day)).ToList();
            object gcc = U.G(m.Cpg, "cpg_gcc_cod");
            foreach (var d in datas)
                if (ctx.Bloqueio.Bloqueado(d, gcc)) throw new Pular("vencimento " + U.Dma(d) + " está bloqueado no Smart");
            var valores = Montagem.Dividir(b.Total, nParc);
            var classe = ValidarClasse(ctx, escolha.Cfo, escolha.Setor, escolha.Conta, avisos);
            string obs = U.Cortar(U.MaiusculoSemAcento(escolha.Obs), 255);
            if (obs.Length < 3) throw new Pular("Obs. vazia");
            if (escolha.Competencia == null) throw new Pular("competência vazia");
            var pdf = Pdfs.Obter(item);
            if (!(pdf.Bytes.Length >= 4 && pdf.Bytes[0] == '%' && pdf.Bytes[1] == 'P' && pdf.Bytes[2] == 'D' && pdf.Bytes[3] == 'F'))
                throw new Pular("o arquivo a anexar (" + pdf.Nome + ") não é PDF");
            if (m.RegraPassivo.K == "fixo") avisos.Add("C. Contábil (passivo) fixo do modelo: " + U.Py(m.RegraPassivo.V));
            return new Novo {
                Serie = serie, Num = null, Agora = agora, EmpCod = b.Cred.Cod, EmpCct = b.Cred.Cct, Cnpj = b.Cnpj,
                Credor = U.Cortar(b.Cred.Razao, 40), Razao = b.Cred.Razao, Doc = b.Doc, Emissao = b.Emissao, Competencia = escolha.Competencia.Value,
                Parcelas = Enumerable.Range(0, nParc).Select(k => new Parcela { Parc = k + 1, Venc = datas[k], Valor = valores[k] }).ToList(),
                Total = b.Total, Obs = obs, Classe = classe, Pdf = pdf, Avisos = avisos, Chave = b.Chave, ShaPdf = U.Sha256(pdf.Bytes) };
        }
    }

    // ================================================================ PDF a anexar
    static class Pdfs
    {
        static bool EhPdf(byte[] b) { return b != null && b.Length >= 4 && b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F'; }

        // PDF a anexar: o do Mercado Livre; senão um PDF posto à mão (mesmo nome do XML, ou a chave
        // da nota, na pasta do XML, na pasta pdf ao lado ou na pasta pdf_manual do programa); senão
        // um DANFE simplificado gerado do XML (guardado em pdf_gerado, para não mudar entre a
        // simulação e a gravação).
        public static PdfNota Obter(Item item)
        {
            var n = item.Nota;
            string chave = U.Sv(U.G(n, "chave"));
            string ident = chave != "" ? chave : U.Sv(U.G(n, "numero"));
            string nome = item.Pedido != null ? "invoice-" + item.Pedido + ".pdf" : "NFe" + ident + ".pdf";
            if (!string.IsNullOrEmpty(item.Pdf) && File.Exists(item.Pdf))
            {
                var b = File.ReadAllBytes(item.Pdf);
                if (EhPdf(b)) return new PdfNota { Nome = nome, Bytes = b, Origem = item.Manual && item.Pedido == null ? "PDF da pasta dos XMLs" : "PDF do Mercado Livre", Caminho = Path.GetFullPath(item.Pdf) };
            }
            var lugares = new List<string>();
            if (!string.IsNullOrEmpty(item.Xml))
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(item.Xml)) ?? "";
                lugares.Add(Path.ChangeExtension(item.Xml, ".pdf"));
                if (chave != "")
                {
                    lugares.Add(Path.Combine(dir, chave + ".pdf"));
                    lugares.Add(Path.Combine(dir, "NFe" + chave + ".pdf"));
                    string irmao = Path.Combine(Path.GetDirectoryName(dir) ?? dir, "pdf");
                    lugares.Add(Path.Combine(irmao, chave + ".pdf"));
                    lugares.Add(Path.Combine(irmao, "NFe" + chave + ".pdf"));
                }
            }
            if (chave != "")
            {
                lugares.Add(Path.Combine(Programa.Pasta, "pdf_manual", chave + ".pdf"));
                lugares.Add(Path.Combine(Programa.Pasta, "pdf_manual", "NFe" + chave + ".pdf"));
            }
            foreach (var l in lugares)
            {
                if (!File.Exists(l)) continue;
                var b = File.ReadAllBytes(l);
                if (EhPdf(b)) return new PdfNota { Nome = nome, Bytes = b, Origem = "PDF posto à mão (" + Path.GetFileName(l) + ")", Caminho = Path.GetFullPath(l) };
            }
            if (!string.IsNullOrEmpty(item.Xml) && File.Exists(item.Xml))
            {
                string destino = Path.Combine(Programa.Pasta, "pdf_gerado", U.NomeSeguro(ident) + ".pdf");
                if (!File.Exists(destino))
                {
                    byte[] pdf;
                    try { pdf = Danfe.Gerar(File.ReadAllBytes(item.Xml)); }
                    catch (Exception e) { throw new Pular("não consegui gerar o DANFE do XML (" + e.GetType().Name + ": " + e.Message + ")"); }
                    Directory.CreateDirectory(Path.GetDirectoryName(destino));
                    File.WriteAllBytes(destino, pdf);
                }
                return new PdfNota { Nome = nome, Bytes = File.ReadAllBytes(destino), Origem = "DANFE simplificado gerado do XML", Caminho = Path.GetFullPath(destino) };
            }
            throw new Pular("sem PDF e sem XML da nota para anexar");
        }
    }
}
﻿namespace SmartCpg
{
    // Datas de um compromisso (sem hora), menos as que estão em ComHora.
    class Datas : Dictionary<string, DateTime?>
    {
        public readonly HashSet<string> ComHora = new HashSet<string>();
    }

    class Regra
    {
        public string K, Fonte, Fmt, Campo;
        public object V;
        public bool ComHora;
        public static Regra Fixo(object v) { return new Regra { K = "fixo", V = v }; }
        public string Descrever()
        {
            if (K == "fixo") return V == null ? "vazio" : "fixo " + U.Repr(V);
            if (K == "data") return "data de " + Fonte + (ComHora ? " (com hora)" : "");
            if (K == "mes") return "mês de " + Fonte + " (" + Fmt + ")";
            return "= " + Campo;
        }
    }

    // ================================================================ padrão aprendido da tela
    // O que a tela grava em cada coluna de cpg/ipg/mcc, aprendido dos últimos compromissos lançados
    // por ela (Config.AmostraTela, fora os feitos por este programa). Vale para as colunas que o
    // programa não define; coluna sem explicação vai para Desconhecidas e faz o programa parar.
    class Padrao
    {
        static readonly Regex ColMes = new Regex("mmyy|yymm|mmaa|aamm|_mes|compet");
        static readonly string[] FormatosMes = { "AAAAMM", "MMAAAA", "AAMM", "MMAA", "AAAA/MM", "MM/AAAA" };
        static readonly string[] FontesData = { "registro", "emissao", "vencimento", "competencia", "movimento" };
        static readonly string[] FontesMes = { "competencia", "registro", "emissao", "vencimento", "movimento" };
        // pedaço do nome da coluna que confirma a ligação com o campo, quando o campo não varia na amostra
        static readonly Dictionary<string, string[]> DicasCampo = new Dictionary<string, string[]> {
            { "serie", new[] { "serie" } }, { "numero", new[] { "_num" } }, { "usuario", new[] { "usr", "login" } },
            { "competencia", new[] { "comp", "mmyy", "yymm" } }, { "parcela", new[] { "parc" } }, { "parcelas", new[] { "parc" } },
            { "cfo", new[] { "cfo" } }, { "setor", new[] { "str" } }, { "conta", new[] { "ccr" } }, { "conta_contabil", new[] { "cct" } },
            { "credor_cod", new[] { "emp" } }, { "documento", new[] { "doc" } }, { "lote", new[] { "lote" } } };

        public readonly Dictionary<string, Regra> Regras = new Dictionary<string, Regra>();
        public readonly Dictionary<string, string> Desconhecidas = new Dictionary<string, string>();
        public readonly List<string> Avisos = new List<string>();
        public readonly int Tamanho;

        public Padrao(Smart smart, Modelo modelo, int serieMin, HashSet<string> excluir)
        {
            var amostra = Carregar(smart, modelo, serieMin, excluir);
            Tamanho = amostra.Count;
            if (Tamanho < 5)
                throw new Erro("Só " + Tamanho + " compromisso(s) lançado(s) pela tela para aprender o padrão das colunas; lance mais pela " +
                               "tela neste banco (Duplicata - NF).");
            var tabelas = new[] { "cpg", "ipg", "mcc" };
            for (int idx = 0; idx < 3; idx++)
            {
                string tabela = tabelas[idx];
                var linhas = amostra.Select(a =>
                {
                    var ctxl = ContextoLinha(a[0], a[1], a[2]);
                    return Tuple.Create(a[idx], ctxl.Item1, ctxl.Item2);
                }).ToList();
                foreach (var c in smart.Colunas(tabela))
                {
                    if (c.Pular || Tipos.Binarios.Contains(c.Tipo) || c.Nome.EndsWith("_gr_ses_id")) continue;
                    string n = c.Nome;
                    var r = AprenderColuna(n, c.Tipo, linhas.Select(l => Tuple.Create(U.G(l.Item1, n), l.Item2, l.Item3)).ToList());
                    if (r.Item1 == null) Desconhecidas[tabela + "." + n] = r.Item2;
                    else
                    {
                        Regras[tabela + "." + n] = r.Item1;
                        if (r.Item2 != null) Avisos.Add(tabela + "." + n + ": " + r.Item2);
                    }
                }
            }
        }

        static string ChaveSN(object s, object n) { return U.TxtS(s) + "." + U.TxtS(n); }

        static List<Linha[]> Carregar(Smart smart, Modelo modelo, int serieMin, HashSet<string> excluir)
        {
            int lim = Config.AmostraTela;
            string filtro = "c.cpg_tipo_compromisso = 'N' AND c.cpg_nfe_num IS NULL AND c.cpg_serie >= ? " +
                            "AND EXISTS (SELECT 1 FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie " +
                            "AND p.ipg_cpg_num = c.cpg_num AND ISNULL(p.ipg_status, '') <> 'C')";
            object cpi = U.G(modelo.Cpg, "cpg_cpi_cod");
            var tentativas = new List<Tuple<string, object[]>>();
            if (cpi != null) tentativas.Add(Tuple.Create(" AND c.cpg_cpi_cod = ?", new object[] { serieMin, cpi }));
            tentativas.Add(Tuple.Create("", new object[] { serieMin }));
            var cpgs = new List<Linha>();
            string sub = "";
            object[] ps = new object[0];
            foreach (var t in tentativas)
            {
                ps = t.Item2;
                sub = "SELECT TOP (" + lim + ") c.cpg_serie AS s, c.cpg_num AS n FROM cpg c WHERE " + filtro + t.Item1 + " " +
                      "ORDER BY c.cpg_serie DESC, c.cpg_num DESC";
                cpgs = smart.Linhas("SELECT c.* FROM cpg c JOIN (" + sub + ") k ON k.s = c.cpg_serie AND k.n = c.cpg_num", ps);
                cpgs = cpgs.Where(c => !excluir.Contains(ChaveSN(c["cpg_serie"], c["cpg_num"]))).ToList();
                if (cpgs.Count >= 30 || t.Item1 == "") break;
            }
            if (cpgs.Count == 0) return new List<Linha[]>();
            var ipgs = smart.Linhas("SELECT p.* FROM ipg p JOIN (" + sub + ") k ON k.s = p.ipg_cpg_serie AND k.n = p.ipg_cpg_num", ps);
            var mccs = smart.Linhas("SELECT m.* FROM mcc m JOIN (" + sub + ") k ON k.s = m.mcc_cpg_serie AND k.n = m.mcc_cpg_num " +
                                    "WHERE " + Banco.FiltroClassificacao(smart), ps);
            var p1 = new Dictionary<string, Linha>();
            foreach (var x in ipgs)
            {
                string k = ChaveSN(x["ipg_cpg_serie"], x["ipg_cpg_num"]);
                if (!p1.ContainsKey(k) || U.Dec(x["ipg_parc"]) < U.Dec(p1[k]["ipg_parc"])) p1[k] = x;
            }
            var m1 = new Dictionary<string, Linha>();
            foreach (var x in mccs.Select((y, i) => new { y, i }).OrderBy(z => U.Dec0(U.G(z.y, "mcc_seq"))).ThenBy(z => z.i).Select(z => z.y))
            {
                string k = ChaveSN(x["mcc_cpg_serie"], x["mcc_cpg_num"]);
                object pp = U.G(x, "mcc_ipg_parc");
                decimal parc = pp == null || U.Dec(pp) == 0 ? 1 : U.Dec(pp);
                if (p1.ContainsKey(k) && !m1.ContainsKey(k) && parc == U.Dec(p1[k]["ipg_parc"])) m1[k] = x;
            }
            var saida = new List<Linha[]>();
            foreach (var c in cpgs)
            {
                string k = ChaveSN(c["cpg_serie"], c["cpg_num"]);
                if (p1.ContainsKey(k) && m1.ContainsKey(k)) saida.Add(new[] { c, p1[k], m1[k] });
            }
            return saida;
        }

        // Colunas desta tabela que o programa não define, que a amostra não explica e que não
        // têm regra em Config.ColunasRegra.
        public List<KeyValuePair<string, string>> Faltando(string tabela, HashSet<string> explicitas)
        {
            return Desconhecidas.Where(kv =>
            {
                var p = kv.Key.Split(new[] { '.' }, 2);
                return p[0] == tabela && !explicitas.Contains(p[1]) && !Config.ColunasRegra.ContainsKey(kv.Key)
                       && !Config.ColunasRegraSeNaoAprendida.ContainsKey(kv.Key);
            }).ToList();
        }

        static DateTime? MesCompetencia(object comp)
        {
            if (comp == null) return null;
            long v;
            try { v = U.Int(comp); } catch { return null; }
            long ano = v > 9999 ? v / 100 : 2000 + v / 100, mes = v % 100;
            if (mes < 1 || mes > 12 || ano < 1 || ano > 9999) return null;
            return new DateTime((int)ano, (int)mes, 1);
        }

        // Datas e campos conhecidos de um compromisso, para explicar as outras colunas.
        public static Tuple<Datas, Linha> ContextoLinha(Linha cpg, Linha ipg, Linha mcc)
        {
            var datas = new Datas {
                { "registro", U.ParaData(U.G(cpg, "cpg_dt_reg")) }, { "emissao", U.ParaData(U.G(cpg, "cpg_dt_doc_emiss")) },
                { "vencimento", ipg != null ? U.ParaData(U.G(ipg, "ipg_dt_vcto")) : null },
                { "competencia", MesCompetencia(U.G(cpg, "cpg_yymm_competencia")) },
                { "movimento", mcc != null ? U.ParaData(U.G(mcc, "mcc_dt")) : null } };
            var campos = new Linha {
                { "serie", U.G(cpg, "cpg_serie") }, { "numero", U.G(cpg, "cpg_num") }, { "credor_cod", U.G(cpg, "cpg_emp_cod") },
                { "documento", U.G(cpg, "cpg_doc") }, { "credor", U.G(cpg, "cpg_credor") }, { "cnpj", U.G(cpg, "cpg_cic_rg") },
                { "obs", U.G(cpg, "cpg_obs") }, { "usuario", U.G(cpg, "cpg_usr_login") }, { "parcelas", U.G(cpg, "cpg_tot_parc") },
                { "competencia", U.G(cpg, "cpg_yymm_competencia") } };
            if (ipg != null) { campos["parcela"] = U.G(ipg, "ipg_parc"); campos["valor"] = U.G(ipg, "ipg_valor"); }
            if (mcc != null)
            {
                campos["cfo"] = U.G(mcc, "mcc_cfo_cod"); campos["setor"] = U.G(mcc, "mcc_str_cod"); campos["conta"] = U.G(mcc, "mcc_ccr");
                campos["conta_contabil"] = U.G(mcc, "mcc_cct_cod"); campos["lote"] = U.G(mcc, "mcc_lote");
            }
            return Tuple.Create(datas, campos);
        }

        // Jeitos de escrever o mês de uma data (o Smart usa vários: 202611, 112026, 2611...).
        public static Dictionary<string, string> FormatosDoMes(DateTime d)
        {
            int a = d.Year, m = d.Month;
            return new Dictionary<string, string> {
                { "AAAAMM", a.ToString("0000") + m.ToString("00") }, { "MMAAAA", m.ToString("00") + a.ToString("0000") },
                { "AAMM", (a % 100).ToString("00") + m.ToString("00") }, { "MMAA", m.ToString("00") + (a % 100).ToString("00") },
                { "AAAA/MM", a.ToString("0000") + "/" + m.ToString("00") }, { "MM/AAAA", m.ToString("00") + "/" + a.ToString("0000") } };
        }

        // Regra de uma coluna a partir de [(valor, datas, campos)] dos compromissos da tela.
        // Devolve (regra, info): regra null = não dá para explicar (info traz exemplos).
        public static Tuple<Regra, string> AprenderColuna(string nome, string tipo, List<Tuple<object, Datas, Linha>> linhas)
        {
            int n = linhas.Count;
            var vals = linhas.Select(l => l.Item1).ToList();
            if (vals.All(v => v == null)) return Tuple.Create(Regra.Fixo(null), (string)null);
            var distintos = vals.Select(U.Txt).Distinct().ToList();
            string exemplos = string.Join(", ", distintos.Take(4).Select(x => U.Repr(x))) + (distintos.Count > 4 ? " ..." : "");
            if (Tipos.Datas.Contains(tipo))
            {
                var naoNulos = vals.Where(v => v != null).ToList();
                bool comHora = naoNulos.Count(v => v is DateTime && ((DateTime)v).TimeOfDay != TimeSpan.Zero) > naoNulos.Count / 2.0;
                var cont = new Dictionary<string, int> { { "nulo", 0 } };
                foreach (var f in FontesData) cont[f] = 0;
                foreach (var l in linhas)
                {
                    if (l.Item1 == null) { cont["nulo"]++; continue; }
                    DateTime? dv = U.ParaData(l.Item1);
                    foreach (var f in FontesData)
                        if (l.Item2.ContainsKey(f) && l.Item2[f] != null && l.Item2[f] == dv) cont[f]++;
                }
                int max = cont.Values.Max();
                foreach (var f in new[] { "nulo" }.Concat(FontesData))
                    if (cont[f] >= 0.8 * n && cont[f] == max)
                        return Tuple.Create(f == "nulo" ? Regra.Fixo(null) : new Regra { K = "data", Fonte = f, ComHora = comHora }, (string)null);
                if (vals.All(v => U.Txt(v) == U.Txt(vals[0]))) return Tuple.Create(Regra.Fixo(vals[0]), (string)null);
                return Tuple.Create((Regra)null, "datas sem relação com registro/emissão/vencimento: " + exemplos);
            }
            bool constante = vals.All(v => U.Txt(v) == U.Txt(vals[0]));
            foreach (var campo in linhas[0].Item3.Keys.ToList())
            {
                var refs = linhas.Select(l => U.Txt(U.G(l.Item3, campo))).ToList();
                if (refs.All(r => r == null)) continue;
                int q = 0;
                for (int i = 0; i < n; i++) if (vals[i] != null && U.Txt(vals[i]) == refs[i]) q++;
                string[] dicas;
                bool dica = DicasCampo.TryGetValue(campo, out dicas) && dicas.Any(h => nome.Contains(h));
                if (q >= 0.8 * n && (dica || (refs.Distinct().Count() > 1 && !constante)))   // coluna constante fica fixa (ex.: cpg_gcc_cod '1' não é 'parcelas')
                    return Tuple.Create(new Regra { K = "campo", Campo = campo }, (string)null);
            }
            if (Tipos.Textos.Contains(tipo) || Tipos.Numericos.Contains(tipo))
            {
                Tuple<int, string, string> melhor = null;
                foreach (var fonte in FontesMes)
                    foreach (var fmt in FormatosMes)
                    {
                        int q = 0;
                        foreach (var l in linhas)
                        {
                            DateTime? d;
                            if (l.Item1 != null && l.Item2.TryGetValue(fonte, out d) && d != null && U.Txt(l.Item1) == FormatosDoMes(d.Value)[fmt]) q++;
                        }
                        if (q >= 0.8 * n && (melhor == null || q > melhor.Item1)) melhor = Tuple.Create(q, fonte, fmt);
                    }
                if (melhor != null && (!constante || ColMes.IsMatch(nome)))
                    return Tuple.Create(new Regra { K = "mes", Fonte = melhor.Item2, Fmt = melhor.Item3 }, (string)null);
            }
            if (constante) return Tuple.Create(Regra.Fixo(vals[0]), (string)null);
            var mc = U.MaisComum(vals.Select(U.TxtS));
            if (mc.Value >= 0.9 * n)
            {
                object original = vals.First(v => U.TxtS(v) == mc.Key);
                return Tuple.Create(Regra.Fixo(original), "varia pouco (" + mc.Value + " de " + n + " = " + U.Repr(mc.Key == "None" ? null : mc.Key) + "); usado o mais comum");
            }
            return Tuple.Create((Regra)null, exemplos);
        }

        // Converte o valor para o tipo da coluna (ex.: competência 202611 numa coluna CHAR).
        public static object NoTipo(object v, string tipo)
        {
            if (v == null) return null;
            if (Tipos.Textos.Contains(tipo) && !(v is string)) return U.Txt(v);
            var s = v as string;
            if (Tipos.Numericos.Contains(tipo) && s != null)
            {
                string t = s.Trim();
                if (Regex.IsMatch(t, @"^-?\d+$")) return long.Parse(t, U.Inv);
                if (Regex.IsMatch(t, @"^-?\d+\.\d+$")) return decimal.Parse(t, U.Inv);
            }
            return v;
        }

        public static object AplicarRegra(Regra regra, Datas datas, Linha campos, string tipo)
        {
            return NoTipo(AplicarRegraBruta(regra, datas, campos, tipo), tipo);
        }

        static object AplicarRegraBruta(Regra regra, Datas datas, Linha campos, string tipo)
        {
            if (regra.K == "fixo") return regra.V;
            if (regra.K == "data")
            {
                DateTime? d;
                if (!datas.TryGetValue(regra.Fonte, out d) || d == null) return null;
                if (datas.ComHora.Contains(regra.Fonte)) return regra.ComHora ? d.Value : d.Value.Date;
                return d.Value.Date;
            }
            if (regra.K == "mes")
            {
                DateTime? d;
                if (!datas.TryGetValue(regra.Fonte, out d) || d == null) return null;
                string s = FormatosDoMes(d.Value.Date)[regra.Fmt];
                if (Tipos.Numericos.Contains(tipo) && s.All(char.IsDigit)) return long.Parse(s, U.Inv);
                return s;
            }
            if (regra.K == "campo") return U.G(campos, regra.Campo);
            throw new Erro("regra desconhecida " + regra.K);
        }
    }

    // ================================================================ montagem das linhas
    static class Montagem
    {
        static readonly string[] CpgExplicitas = {
            "cpg_serie", "cpg_num", "cpg_tipo_compromisso", "cpg_dt_reg", "cpg_psv_cod", "cpg_emp_cod", "cpg_fis_jur",
            "cpg_doc", "cpg_credor", "cpg_cic_rg", "cpg_fone", "cpg_tot_parc", "cpg_yymm_competencia", "cpg_obs",
            "cpg_nfe_fne_cod", "cpg_nfe_serie", "cpg_nfe_num", "cpg_nfe_tipo", "cpg_dt_doc_emiss", "cpg_serie_adianta",
            "cpg_num_adianta", "cpg_usr_login", "cpg_aut_usr_login", "cpg_aut_dthr", "cpg_cod_barra", "cpg_cpg_serie",
            "cpg_cpg_num", "cpg_ipg_parc", "cpg_emp_cod_credito", "cpg_ind_cred_terceiro", "cpg_cct_cod_passivo",
            "cpg_dt_contab", "cpg_transf_ccr_destino", "cpg_cod_receita", "cpg_var_receita" };
        static readonly string[] IpgExplicitas = { "ipg_cpg_serie", "ipg_cpg_num", "ipg_parc", "ipg_dt_vcto", "ipg_valor", "ipg_dt_pgto",
                                                   "ipg_status", "ipg_usr_login" };
        static readonly string[] ZerosIpg = { "ipg_valor_multa", "ipg_valor_complemento", "ipg_iss", "ipg_irrf", "ipg_inss", "ipg_valor_ad",
                                              "ipg_desp_ac", "ipg_imp_pis", "ipg_imp_cofins", "ipg_imp_cssl", "ipg_valor_cpg_desc",
                                              "ipg_valor_cpg_multa", "ipg_valor_cpg_desp_ac", "ipg_valor_pensao", "ipg_diligenciamento",
                                              "ipg_qtd_exames_devol" };
        // ipg_mmyy e ipg_cfo_cod não são forçados a vazio: seguem o padrão aprendido da tela
        static readonly string[] NulosIpg = { "ipg_bcp_serie", "ipg_bcp_num", "ipg_cod_barra", "ipg_pai_parc", "ipg_pai_parc_original",
                                              "ipg_ind_retorno_banco" };
        static readonly string[] MccExplicitas = { "mcc_cfo_cod", "mcc_str_cod", "mcc_ccr", "mcc_cct_cod", "mcc_cpg_serie", "mcc_cpg_num",
                                                   "mcc_ipg_parc", "mcc_tipo", "mcc_deb", "mcc_cre", "mcc_usr_login", "mcc_obs", "mcc_dt",
                                                   "mcc_dt_proc", "mcc_lote", "mcc_seq", "mcc_serie", "mcc_gcc_cod_ger",
                                                   "mcc_reinf_tabela_01_codigo", "mcc_rcc_cod" };
        static readonly string[] NulosMcc = { "mcc_nfs_num", "mcc_nfs_tipo", "mcc_nfs_serie", "mcc_hon_seq", "mcc_mns_serie", "mcc_mns_num",
                                              "mcc_fat_num", "mcc_fat_serie", "mcc_osm_serie", "mcc_osm_num", "mcc_smm_num", "mcc_cfo_estorno",
                                              "mcc_bcp_serie", "mcc_bcp_num" };

        public static string MontarObs(List<object> itens)
        {
            if (itens == null || itens.Count == 0) return Config.ObsPrefixo.Trim();
            string desc = U.MaiusculoSemAcento(U.G(itens[0], "descricao"));
            desc = Regex.Split(desc, @"\s+-\s+|,")[0].Trim();
            if (itens.Count > 1) desc += " E OUTROS";
            return U.Cortar(Config.ObsPrefixo + desc, 255);
        }

        // Datas de vencimento das parcelas.
        public static List<DateTime> Vencimentos(DateTime dataCompra, int nParcelas, bool cartao)
        {
            if (!cartao) return Enumerable.Range(0, nParcelas).Select(k => U.SomarMeses(dataCompra, k)).ToList();
            int dia = Config.CartaoDiaVencimento;
            int? fecha = Config.CartaoDiaFechamento;
            int meses = fecha == null || dataCompra.Day <= fecha.Value ? 1 : 2;
            DateTime primeiro = U.SomarMeses(new DateTime(dataCompra.Year, dataCompra.Month, 1), meses, dia);
            return Enumerable.Range(0, nParcelas).Select(k => U.SomarMeses(primeiro, k, dia)).ToList();
        }

        // Divide o valor em n parcelas; a diferença de centavos fica na 1ª.
        public static List<decimal> Dividir(decimal total, int n)
        {
            total = U.Arred2(total);
            decimal bas = Math.Floor(total / n * 100) / 100;
            var valores = Enumerable.Repeat(bas, n).ToList();
            valores[0] += total - bas * n;
            return valores;
        }

        // Colunas que o programa define por conta própria (o resto segue o padrão da tela).
        public static HashSet<string> ChavesExplicitas(Contexto ctx, string tabela)
        {
            return ChavesExplicitas(ctx.Fixos, ctx.Proced, ctx.Modelo, tabela);
        }

        public static HashSet<string> ChavesExplicitas(Linha fixos, object proced, Modelo modelo, string tabela)
        {
            if (tabela == "cpg") return new HashSet<string>(CpgExplicitas.Concat(fixos.Keys));
            if (tabela == "ipg") return new HashSet<string>(IpgExplicitas.Concat(ZerosIpg).Concat(NulosIpg));
            var k = new HashSet<string>(MccExplicitas.Concat(NulosMcc));
            if (proced != null) k.Add("mcc_proced");
            if (modelo.RegraMccDoc != "trocador") k.Add("mcc_doc");
            return k;
        }

        // Data conforme a regra aprendida do modelo, com a hora no mesmo estilo.
        static object DataRegra(string regra, Novo novo, DateTime venc, object modeloValor)
        {
            if (regra == "nulo") return null;
            if (regra == "registro")
            {
                bool comHora = modeloValor is DateTime && ((DateTime)modeloValor).TimeOfDay != TimeSpan.Zero;
                return comHora ? novo.Agora : novo.Agora.Date;
            }
            return (regra == "emissao" ? novo.Emissao : venc).Date;
        }

        // Como o financeiro lança (produção, 2026): vencimento no dia da fatura (10, 13...) e, se cair
        // em sábado/domingo, a data de pagamento vai para a segunda (13/12/2026 dom -> 14/12).
        public static object DiaUtilPgto(string regra, object data)
        {
            if (!Config.PgtoDiaUtil || regra != "vencimento" || !(data is DateTime)) return data;
            var d = (DateTime)data;
            while (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) d = d.AddDays(1);
            return d;
        }

        public static object DtContab(Contexto ctx, Novo novo)
        {
            return DataRegra(ctx.Modelo.RegraDtContab, novo, novo.Parcelas[0].Venc, U.G(ctx.Modelo.Cpg, "cpg_dt_contab"));
        }

        // Linha completa: o que o programa define + o padrão aprendido da tela no resto.
        static Linha CompletarLinha(Contexto ctx, string tabela, Linha explicitas, Linha molde, Tuple<Datas, Linha> dc)
        {
            var linha = new Linha();
            foreach (var c in ctx.Smart.Colunas(tabela))
            {
                string n = c.Nome;
                if (c.Pular) continue;
                if (n.EndsWith("_gr_ses_id")) { linha[n] = null; continue; }
                if (explicitas.ContainsKey(n)) { linha[n] = explicitas[n]; continue; }
                string chave = tabela + "." + n;
                string cfg;
                Config.ColunasRegra.TryGetValue(chave, out cfg);
                Regra regra;
                if (cfg == "modelo") linha[n] = U.G(molde, n);
                else if (cfg == "nulo") linha[n] = null;
                else if (cfg != null) throw new Erro("Config.ColunasRegra[\"" + chave + "\"] = '" + cfg + "': use \"modelo\" ou \"nulo\".");
                else if (ctx.Padrao.Regras.TryGetValue(chave, out regra)) linha[n] = Padrao.AplicarRegra(regra, dc.Item1, dc.Item2, c.Tipo);
                else if (Config.ColunasRegraSeNaoAprendida.TryGetValue(chave, out cfg))
                    linha[n] = cfg == "modelo" ? U.G(molde, n) : null;
                else if (!Tipos.Binarios.Contains(c.Tipo))
                    throw new Erro(chave + ": o programa não sabe o que a tela grava aqui (rode --inspecionar)");
            }
            return linha;
        }

        static Tuple<Datas, Linha> ContextoNovo(Linha cpg, Linha ipg, Linha mcc, DateTime agora)
        {
            var dc = Padrao.ContextoLinha(cpg, ipg, mcc);
            dc.Item1["registro"] = agora;                   // com a hora, como a tela
            dc.Item1.ComHora.Add("registro");
            return dc;
        }

        static Linha ExplicitasCpg(Contexto ctx, Novo novo)
        {
            var m = ctx.Modelo;
            object passivo = null;
            if (m.RegraPassivo.K == "fornecedor") passivo = novo.EmpCct;
            else if (m.RegraPassivo.K == "fixo") passivo = m.RegraPassivo.V;
            var v = new Linha {
                { "cpg_serie", novo.Serie }, { "cpg_num", novo.Num }, { "cpg_tipo_compromisso", "N" },
                { "cpg_dt_reg", novo.Agora }, { "cpg_psv_cod", null }, { "cpg_emp_cod", novo.EmpCod }, { "cpg_fis_jur", "J" },
                { "cpg_doc", novo.Doc }, { "cpg_credor", novo.Credor }, { "cpg_cic_rg", novo.Cnpj }, { "cpg_fone", null },
                { "cpg_tot_parc", novo.Parcelas.Count }, { "cpg_yymm_competencia", novo.Competencia },
                { "cpg_obs", novo.Obs }, { "cpg_nfe_fne_cod", null }, { "cpg_nfe_serie", null }, { "cpg_nfe_num", null },
                { "cpg_nfe_tipo", null }, { "cpg_dt_doc_emiss", novo.Emissao.Date },
                { "cpg_serie_adianta", null }, { "cpg_num_adianta", null },
                { "cpg_usr_login", ctx.Usuario }, { "cpg_aut_usr_login", null }, { "cpg_aut_dthr", null },    // NÃO autoriza
                { "cpg_cod_barra", null }, { "cpg_cpg_serie", null }, { "cpg_cpg_num", null }, { "cpg_ipg_parc", null },
                { "cpg_emp_cod_credito", null },
                { "cpg_ind_cred_terceiro", U.G(m.Cpg, "cpg_ind_cred_terceiro") != null ? "N" : null },
                { "cpg_cct_cod_passivo", passivo },
                { "cpg_dt_contab", DtContab(ctx, novo) },
                { "cpg_transf_ccr_destino", null }, { "cpg_cod_receita", null }, { "cpg_var_receita", null } };
            foreach (var kv in ctx.Fixos) v[kv.Key] = kv.Value;
            return v;
        }

        static Linha ExplicitasIpg(Contexto ctx, Novo novo, Parcela parcela)
        {
            var molde = ctx.Modelo.IpgMolde;
            var v = new Linha {
                { "ipg_cpg_serie", novo.Serie }, { "ipg_cpg_num", novo.Num }, { "ipg_parc", parcela.Parc },
                { "ipg_dt_vcto", parcela.Venc.Date }, { "ipg_valor", parcela.Valor },
                { "ipg_dt_pgto", DiaUtilPgto(ctx.Modelo.RegraDtPgto, DataRegra(ctx.Modelo.RegraDtPgto, novo, parcela.Venc, U.G(molde, "ipg_dt_pgto"))) },
                { "ipg_status", "R" },
                // a tela deixa o usuário da parcela vazio na inclusão (126.1803): segue o modelo
                { "ipg_usr_login", U.G(molde, "ipg_usr_login") == null ? null : ctx.Usuario } };
            foreach (var c in ZerosIpg) v[c] = U.G(molde, c) != null ? (object)0m : null;
            foreach (var c in NulosIpg) v[c] = null;
            return v;
        }

        static Linha ExplicitasMcc(Contexto ctx, Novo novo, Parcela parcela, object lote, int seq)
        {
            var m = ctx.Modelo;
            var molde = m.MccMolde;
            var cl = novo.Classe;
            bool mesmaCfo = cl.Cfo == m.Cfo;
            var v = new Linha {
                { "mcc_cfo_cod", cl.Cfo }, { "mcc_str_cod", cl.Setor }, { "mcc_ccr", cl.Conta }, { "mcc_cct_cod", cl.Cct },
                { "mcc_cpg_serie", novo.Serie }, { "mcc_cpg_num", novo.Num }, { "mcc_ipg_parc", parcela.Parc },
                { "mcc_tipo", "P" }, { "mcc_deb", parcela.Valor },
                { "mcc_cre", Math.Abs(m.MccPercentual - 100) < 1 ? (object)100m : U.G(molde, "mcc_cre") },
                { "mcc_usr_login", ctx.Usuario },
                { "mcc_obs", ctx.MccObsFornecedor ? U.Cortar(novo.Razao, 50) : null },
                { "mcc_dt", DataRegra(m.RegraMccDt, novo, parcela.Venc, U.G(molde, "mcc_dt")) },
                { "mcc_dt_proc", U.G(molde, "mcc_dt_proc") == null ? null : (object)novo.Agora },
                { "mcc_lote", lote }, { "mcc_seq", seq },
                { "mcc_serie", m.MccSerieESerie ? (object)novo.Serie : U.G(molde, "mcc_serie") },
                // só valem para a mesma classe do modelo; para outra CFO a tela deixa em branco
                { "mcc_gcc_cod_ger", mesmaCfo || cl.Tipo == "D" || cl.Tipo == "I" ? U.G(molde, "mcc_gcc_cod_ger") : null },
                { "mcc_reinf_tabela_01_codigo", mesmaCfo ? U.G(molde, "mcc_reinf_tabela_01_codigo") : null },
                { "mcc_rcc_cod", mesmaCfo && cl.Setor == U.T(U.G(molde, "mcc_str_cod")) ? U.G(molde, "mcc_rcc_cod") : null } };
            if (m.RegraMccDoc == "doc") v["mcc_doc"] = novo.Doc;
            else if (m.RegraMccDoc == "chave") v["mcc_doc"] = U.Py(molde["mcc_doc"]).Replace(m.Serie + "." + m.Num, novo.Serie + "." + U.Py(novo.Num));
            else if (m.RegraMccDoc == "nulo") v["mcc_doc"] = null;
            if (ctx.Proced != null) v["mcc_proced"] = ctx.Proced;
            foreach (var c in NulosMcc) v[c] = null;
            return v;
        }

        // Numera e monta todas as linhas cpg/ipg/mcc do compromisso. gravar=false só espia os
        // contadores (não reserva número nem trava a CNT).
        public static List<KeyValuePair<string, Linha>> MontarLinhas(Contexto ctx, Novo novo, bool gravar)
        {
            var s = ctx.Smart;
            var m = ctx.Modelo;
            novo.Num = Banco.ProximoNumero(s, ctx.RegraContador("cpg.cpg_num"), "cpg", "cpg_num", Banco.Filtros("cpg_serie", novo.Serie), gravar);
            var cpgE = ExplicitasCpg(ctx, novo);
            var ipgEs = novo.Parcelas.Select(p => ExplicitasIpg(ctx, novo, p)).ToList();
            var mccEs = new List<Linha>();
            object lote = null;
            int seq = 0;
            foreach (var parcela in novo.Parcelas)
            {
                object mccSerie = m.MccSerieESerie ? (object)novo.Serie : U.G(m.MccMolde, "mcc_serie");
                if (m.MccMolde.ContainsKey("mcc_lote") && (lote == null || m.LotePorParcela))
                {
                    var filtros = m.MccMolde.ContainsKey("mcc_serie") ? Banco.Filtros("mcc_serie", mccSerie) : Banco.Filtros();
                    lote = Banco.ProximoNumero(s, ctx.RegraContador("mcc.mcc_lote"), "mcc", "mcc_lote", filtros, gravar);
                    seq = 0;
                }
                seq++;
                mccEs.Add(ExplicitasMcc(ctx, novo, parcela, lote, seq));
            }
            var linhas = new List<KeyValuePair<string, Linha>> {
                new KeyValuePair<string, Linha>("cpg", CompletarLinha(ctx, "cpg", cpgE, m.Cpg, ContextoNovo(cpgE, ipgEs[0], mccEs[0], novo.Agora))) };
            for (int i = 0; i < ipgEs.Count; i++)
                linhas.Add(new KeyValuePair<string, Linha>("ipg", CompletarLinha(ctx, "ipg", ipgEs[i], m.IpgMolde, ContextoNovo(cpgE, ipgEs[i], mccEs[i], novo.Agora))));
            for (int i = 0; i < ipgEs.Count; i++)
                linhas.Add(new KeyValuePair<string, Linha>("mcc", CompletarLinha(ctx, "mcc", mccEs[i], m.MccMolde, ContextoNovo(cpgE, ipgEs[i], mccEs[i], novo.Agora))));
            return linhas;
        }

        // Grava cpg, ipg, mcc, anexo e auditoria dentro da transação aberta. gravar=false
        // (simulação): monta tudo e confere cada linha contra a estrutura das tabelas, SEM gravar
        // nada. Devolve (linhas, arquivos a escrever no disco antes do commit, marcou_origem).
        // A tela do Contas a Pagar (d_ dw da classificação) só mostra a MCC com
        //   mcc_tipo = 'P' AND ((mcc_ind_cpg_geracao nulo/'N' AND mcc_cre = 0) OR mcc_ind_cpg_geracao = 'S')
        // e precisa achar a parcela (IPG), a CFO e a conta (CCR). Se a linha montada não passar, para:
        // gravar assim deixaria um compromisso sem classificação visível.
        // Nome do anexo como o pessoal do financeiro dá na tela: "NF 13599 CASA DAS EMBALAGENS.pdf"
        // (produção, 23/11/2026). O nome do PDF do Mercado Livre ("invoice-123.pdf") não diz nada.
        static string NomeAnexo(Novo novo)
        {
            string ext = Path.GetExtension(novo.Pdf.Nome ?? "");
            if (ext == "") ext = ".pdf";
            string razao = new string((novo.Razao ?? novo.Credor ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c != '\'' ).ToArray());
            razao = System.Text.RegularExpressions.Regex.Replace(razao, @"\s+", " ").Trim();
            string nome = ("NF " + novo.Doc + " " + razao).Trim();
            if (nome.Length > 90) nome = nome.Substring(0, 90).TrimEnd();
            return nome + ext.ToLowerInvariant();
        }

        static void ConferirVisivelNaTela(List<KeyValuePair<string, Linha>> linhas)
        {
            var parcelas = new HashSet<string>(linhas.Where(kv => kv.Key == "ipg")
                .Select(kv => U.Py(U.G(kv.Value, "ipg_cpg_serie")) + "." + U.Py(U.G(kv.Value, "ipg_cpg_num")) + "." + U.Py(U.G(kv.Value, "ipg_parc"))));
            foreach (var kv in linhas.Where(x => x.Key == "mcc"))
            {
                var m = kv.Value;
                if (!m.ContainsKey("mcc_tipo")) continue;
                string tipo = U.T(U.G(m, "mcc_tipo")), ger = U.T(U.G(m, "mcc_ind_cpg_geracao"));
                bool temGer = m.ContainsKey("mcc_ind_cpg_geracao");
                decimal cre = U.Dec0(U.G(m, "mcc_cre"));
                bool ok = tipo == "P" && ((!temGer || ger == "" || ger == "N") && cre == 0 || ger == "S");
                if (!ok)
                    throw new Erro("A classificação montada não apareceria na tela do Smart (mcc_tipo=" + U.Py(U.G(m, "mcc_tipo")) +
                                   ", mcc_ind_cpg_geracao=" + U.Py(U.G(m, "mcc_ind_cpg_geracao")) + ", mcc_cre=" + U.Py(U.G(m, "mcc_cre")) +
                                   "). A tela só mostra mcc_tipo 'P' com (geração nula/N e crédito 0) ou geração 'S'. Nada foi gravado.");
                string ch = U.Py(U.G(m, "mcc_cpg_serie")) + "." + U.Py(U.G(m, "mcc_cpg_num")) + "." + U.Py(U.G(m, "mcc_ipg_parc"));
                if (!parcelas.Contains(ch)) throw new Erro("A classificação " + ch + " não tem parcela correspondente. Nada foi gravado.");
                if (string.IsNullOrEmpty(U.T(U.G(m, "mcc_cfo_cod"))) || string.IsNullOrEmpty(U.T(U.G(m, "mcc_ccr"))))
                    throw new Erro("A classificação " + ch + " está sem CFO ou sem conta (CCR). Nada foi gravado.");
            }
        }

        public static Tuple<List<KeyValuePair<string, Linha>>, List<Pendente>, bool> Lancar(Contexto ctx, Novo novo, bool gravar = true)
        {
            var s = ctx.Smart;
            var problemas = new List<string>();
            var gravadas = new List<KeyValuePair<string, Linha>>();
            var arquivos = new List<Pendente>();
            Action<string, Linha> guardar = (tabela, linha) =>
            {
                if (gravar) s.Inserir(tabela, linha);
                else problemas.AddRange(Banco.ValidarLinha(s, tabela, linha).Select(x => tabela + ": " + x));
                gravadas.Add(new KeyValuePair<string, Linha>(tabela, linha));
            };
            var montadas = MontarLinhas(ctx, novo, gravar).ToList();
            ConferirVisivelNaTela(montadas);
            foreach (var kv in montadas) guardar(kv.Key, kv.Value);
            var anexo = ctx.Anexo.Gravar(novo.Serie, novo.Num, NomeAnexo(novo), novo.Pdf.Bytes, ctx.Usuario, ctx.RegraContador("img.img_cod"), gravar,
                                         novo.Pdf.Caminho);
            if (!gravar)
                foreach (var kv in anexo.Item1) problemas.AddRange(Banco.ValidarLinha(s, kv.Key, kv.Value).Select(x => kv.Key + ": " + x));
            gravadas.AddRange(anexo.Item1);
            if (anexo.Item2 != null) arquivos.Add(anexo.Item2);
            var auds = ctx.Auditoria.FormatoPixeon
                ? Tuple.Create(ctx.Auditoria.LinhasPixeon(gravadas.ToList(), ctx.Usuario),
                               !string.Equals(Config.AudModulo, "tesour50", StringComparison.OrdinalIgnoreCase))
                : ctx.Auditoria.Linhas(novo.Serie, novo.Num, novo.Parcelas.Select(p => p.Parc).ToList(), ctx.Usuario, ctx.Origem);
            foreach (var aud in auds.Item1)
            {
                if (ctx.Auditoria.Contador != null)
                {
                    string sp = ctx.Auditoria.ColSeriePk;
                    aud[ctx.Auditoria.Contador] = Banco.ProximoNumero(s, ctx.RegraContador("aud"), "aud", ctx.Auditoria.Contador,
                                                                      sp != null ? Banco.Filtros(sp, aud[sp]) : Banco.Filtros(), gravar);
                }
                guardar("aud", aud);
            }
            if (problemas.Count > 0) throw new Erro("o banco recusaria: " + string.Join("; ", problemas));
            return Tuple.Create(gravadas, arquivos, auds.Item2);
        }
    }
}
namespace SmartCpg
{
    // ================================================================ planilha de conferência (.xlsx sem biblioteca)
    class ColConf
    {
        public string K, Titulo;
        public double Largura;
        public bool Editavel;
        public ColConf(string k, string t, double l, bool e) { K = k; Titulo = t; Largura = l; Editavel = e; }
    }

    static class Planilha
    {
        public static readonly ColConf[] Cols = {
            new ColConf("id", "Id", 7, false), new ColConf("situacao", "Situação", 11, false), new ColConf("motivo", "Motivo / avisos", 55, false),
            new ColConf("nf", "NF", 9, false), new ColConf("emissao", "Emissão", 11, false), new ColConf("fornecedor", "Fornecedor (NF)", 34, false),
            new ColConf("credor", "Credor no Smart", 30, false), new ColConf("valor_nf", "Valor NF", 11, false),
            new ColConf("valor_cartao", "Cobrado no cartão", 13, false), new ColConf("parcelas", "Parcelas", 8, false),
            new ColConf("venc1", "1º vencimento", 13, true), new ColConf("competencia", "Competência (AAAA/MM)", 13, true),
            new ColConf("cfo", "CFO", 7, true), new ColConf("cfo_nome", "Nome da CFO", 30, false), new ColConf("setor", "Setor", 7, true),
            new ColConf("conta", "Conta corrente", 10, true), new ColConf("nomes_destino", "Setor / conta sugeridos", 34, false),
            new ColConf("obs", "Obs.", 50, true), new ColConf("produtos", "Produtos da NF", 60, false),
            new ColConf("fonte", "Sugestão por", 30, false), new ColConf("pdf", "PDF que será anexado", 26, false),
            new ColConf("orcamento", "ORÇAMENTO OK (S/N)", 12, true),
            new ColConf("confirma", "CONFIRMA (S/N)", 10, true) };

        static readonly HashSet<string> ColsTexto = new HashSet<string> { "cfo", "setor", "conta", "competencia", "obs", "confirma", "nf" };

        // ---------- estilos: cada combinação vira um xf
        class Estilos
        {
            public readonly List<string> Xfs = new List<string>();
            readonly Dictionary<string, int> idx = new Dictionary<string, int>();
            // fontes: 0 normal, 1 negrito, 2 negrito 13 | fills: 0 nenhum, 1 gray125, 2 amarelo, 3 cinza
            // numFmt: 0 geral, 4 #,##0.00, 49 texto, 164 dd/mm/yyyy
            public int Get(int fonte, int fill, int numFmt, bool quebra, bool topo, bool travada)
            {
                string k = fonte + "|" + fill + "|" + numFmt + "|" + quebra + "|" + topo + "|" + travada;
                int i;
                if (idx.TryGetValue(k, out i)) return i;
                var sb = new StringBuilder();
                sb.Append("<xf numFmtId=\"").Append(numFmt).Append("\" fontId=\"").Append(fonte).Append("\" fillId=\"").Append(fill)
                  .Append("\" borderId=\"0\" xfId=\"0\"");
                if (numFmt != 0) sb.Append(" applyNumberFormat=\"1\"");
                if (fonte != 0) sb.Append(" applyFont=\"1\"");
                if (fill != 0) sb.Append(" applyFill=\"1\"");
                sb.Append(" applyAlignment=\"1\" applyProtection=\"1\">");
                sb.Append("<alignment").Append(topo ? " vertical=\"top\"" : "").Append(quebra ? " wrapText=\"1\"" : "").Append("/>");
                sb.Append("<protection locked=\"").Append(travada ? 1 : 0).Append("\"/></xf>");
                Xfs.Add(sb.ToString());
                idx[k] = Xfs.Count - 1;
                return Xfs.Count - 1;
            }
        }

        static string X(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "")
            {
                if (c == '&') sb.Append("&amp;");
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '"') sb.Append("&quot;");
                else if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') continue;
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static string Letra(int col)      // 1 -> A
        {
            string s = "";
            while (col > 0) { int r = (col - 1) % 26; s = (char)('A' + r) + s; col = (col - 1) / 26; }
            return s;
        }

        static string CelTexto(string refe, int s, string v)
        {
            return "<c r=\"" + refe + "\" s=\"" + s + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">" + X(v) + "</t></is></c>";
        }

        static string CelNum(string refe, int s, double v)
        {
            return "<c r=\"" + refe + "\" s=\"" + s + "\"><v>" + v.ToString("R", U.Inv) + "</v></c>";
        }

        static string CelVazia(string refe, int s) { return "<c r=\"" + refe + "\" s=\"" + s + "\"/>"; }

        // Hash da senha de proteção da planilha (algoritmo antigo do Excel, o mesmo do openpyxl).
        static string HashSenha(string senha)
        {
            int h = 0;
            for (int i = 0; i < senha.Length; i++)
            {
                int v = senha[i] << (i + 1);
                int rot = v >> 15;
                v &= 0x7fff;
                h ^= v | rot;
            }
            h ^= senha.Length;
            h ^= 0xCE4B;
            return h.ToString("X");
        }

        const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        static string Planilhona(string sheetViews, string cols, string dados, string depois)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<worksheet xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\">" +
                   sheetViews + "<sheetFormatPr defaultRowHeight=\"15\"/>" + cols + "<sheetData>" + dados + "</sheetData>" + depois + "</worksheet>";
        }

        public static void Gravar(string caminho, List<Linha> linhas, Dictionary<string, CfoInfo> cfos)
        {
            var est = new Estilos();
            est.Get(0, 0, 0, false, false, true);           // 0: padrão
            // ---- Conferencia
            var sb = new StringBuilder();
            sb.Append("<row r=\"1\">");
            for (int j = 0; j < Cols.Length; j++)
                sb.Append(CelTexto(Letra(j + 1) + "1", est.Get(1, Cols[j].Editavel ? 2 : 3, 0, true, true, true), Cols[j].Titulo));
            sb.Append("</row>");
            int col = Array.FindIndex(Cols, c => c.K == "cfo") + 1;
            for (int i = 0; i < linhas.Count; i++)
            {
                var l = linhas[i];
                int r = i + 2;
                sb.Append("<row r=\"").Append(r).Append("\">");
                for (int j = 0; j < Cols.Length; j++)
                {
                    var cc = Cols[j];
                    string refe = Letra(j + 1) + r;
                    object v = U.G(l, cc.K);
                    bool editavel = cc.Editavel && U.Sv(U.G(l, "situacao")) == "PRONTA" &&
                                    (cc.K != "orcamento" || (U.G(l, "exige_orcamento") is bool && (bool)l["exige_orcamento"]));
                    int fill = editavel ? 2 : 0;
                    bool quebra = cc.K == "motivo" || cc.K == "produtos" || cc.K == "obs";
                    if (cc.K == "cfo_nome")
                    {
                        int s = est.Get(0, fill, 0, quebra, true, !editavel);
                        sb.Append("<c r=\"").Append(refe).Append("\" s=\"").Append(s).Append("\" t=\"str\"><f>")
                          .Append(X("IFERROR(VLOOKUP(" + Letra(col) + r + ",Classes!$A:$B,2,FALSE),\"\")")).Append("</f></c>");
                    }
                    else if (cc.K == "venc1" && v is DateTime)
                        sb.Append(CelNum(refe, est.Get(0, fill, 164, quebra, true, !editavel), ((DateTime)v).Date.ToOADate()));
                    else if ((cc.K == "valor_nf" || cc.K == "valor_cartao") && v != null)
                        sb.Append(CelNum(refe, est.Get(0, fill, 4, quebra, true, !editavel), Convert.ToDouble(U.Dec(v))));
                    else if (cc.K == "orcamento")
                    {
                        bool exige = U.G(l, "exige_orcamento") is bool && (bool)l["exige_orcamento"];
                        int s = est.Get(0, fill, 0, quebra, true, !editavel);
                        sb.Append(exige ? CelVazia(refe, s) : CelTexto(refe, s, "não precisa"));
                    }
                    else
                    {
                        int s = est.Get(0, fill, ColsTexto.Contains(cc.K) ? 49 : 0, quebra, true, !editavel);
                        if (v == null) sb.Append(CelVazia(refe, s));
                        else if (U.EhNumero(v)) sb.Append(CelNum(refe, s, Convert.ToDouble(v, U.Inv)));
                        else if (v is DateTime) sb.Append(CelTexto(refe, s, U.Dma((DateTime)v)));
                        else sb.Append(CelTexto(refe, s, U.Sv(v)));
                    }
                }
                sb.Append("</row>");
            }
            int n = linhas.Count + 1;
            string ultima = Letra(Cols.Length);
            var colsXml = new StringBuilder("<cols>");
            for (int j = 0; j < Cols.Length; j++)
                colsXml.Append("<col min=\"" + (j + 1) + "\" max=\"" + (j + 1) + "\" width=\"" + Cols[j].Largura.ToString(U.Inv) + "\" customWidth=\"1\"/>");
            colsXml.Append("</cols>");
            string senha = Guid.NewGuid().ToString("N").Substring(0, 16);
            var cfosOrd = cfos.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            int maxClasses = cfosOrd.Count + 1;
            string depois = "<sheetProtection password=\"" + HashSenha(senha) + "\" sheet=\"1\" objects=\"1\" scenarios=\"1\" " +
                            "formatColumns=\"0\" formatRows=\"0\" sort=\"0\" autoFilter=\"0\"/>" +
                            "<autoFilter ref=\"A1:" + ultima + n + "\"/>";
            if (n >= 2)
            {
                Func<string, string> letra = k => Letra(Array.FindIndex(Cols, c => c.K == k) + 1);
                depois += "<dataValidations count=\"2\">" +
                          "<dataValidation type=\"list\" allowBlank=\"1\" sqref=\"" + letra("confirma") + "2:" + letra("confirma") + n + " " +
                          letra("orcamento") + "2:" + letra("orcamento") + n + "\"><formula1>\"S,N\"</formula1></dataValidation>" +
                          "<dataValidation type=\"list\" allowBlank=\"1\" showErrorMessage=\"1\" errorTitle=\"CFO\" error=\"Use uma CFO da aba Classes.\" sqref=\"" +
                          letra("cfo") + "2:" + letra("cfo") + n + "\"><formula1>Classes!$A$2:$A$" + maxClasses + "</formula1></dataValidation>" +
                          "</dataValidations>";
            }
            string conf = Planilhona("<sheetViews><sheetView tabSelected=\"1\" workbookViewId=\"0\"><pane xSplit=\"3\" ySplit=\"1\" topLeftCell=\"D2\" " +
                                     "activePane=\"bottomRight\" state=\"frozen\"/><selection pane=\"bottomRight\" activeCell=\"D2\" sqref=\"D2\"/></sheetView></sheetViews>",
                                     colsXml.ToString(), sb.ToString(), depois);
            // ---- Classes
            var cl = new StringBuilder();
            int s0 = est.Get(0, 0, 0, false, false, true), sTxt = est.Get(0, 0, 49, false, false, true);
            cl.Append("<row r=\"1\">").Append(CelTexto("A1", s0, "CFO")).Append(CelTexto("B1", s0, "Nome")).Append(CelTexto("C1", s0, "Tipo")).Append("</row>");
            for (int i = 0; i < cfosOrd.Count; i++)
            {
                int r = i + 2;
                cl.Append("<row r=\"" + r + "\">").Append(CelTexto("A" + r, sTxt, cfosOrd[i].Key)).Append(CelTexto("B" + r, s0, cfosOrd[i].Value.Nome))
                  .Append(CelTexto("C" + r, s0, cfosOrd[i].Value.Tipo)).Append("</row>");
            }
            string classes = Planilhona("<sheetViews><sheetView workbookViewId=\"0\"/></sheetViews>",
                                        "<cols><col min=\"2\" max=\"2\" width=\"45\" customWidth=\"1\"/></cols>", cl.ToString(), "");
            // ---- Como usar
            var ajuda = new[] {
                "CONFERÊNCIA DOS COMPROMISSOS ANTES DE GRAVAR NO SMART", "",
                "1. Na aba Conferencia, cada linha é uma nota. Só as PRONTAS podem ser lançadas.",
                "2. Confira e corrija as células amarelas: 1º vencimento, competência, CFO (lista na aba Classes),",
                "   setor, conta corrente e Obs. O resto não muda.",
                "3. Ponha S em CONFIRMA nas notas que podem ir para o Smart. Vazio ou N = não lança.",
                "   Se a coluna ORÇAMENTO OK estiver amarela, o Smart controla orçamento (T_LIM_ORC=S):",
                "   confira o orçamento da CFO/setor e ponha S; sem S a nota não é gravada.",
                "4. Leia a coluna Motivo / avisos: competência por palpite, adiantamento em aberto,",
                "   diferença entre cartão e nota etc. aparecem ali.",
                "5. Salve (mantenha .xlsx e o mesmo nome) e rode, com o MESMO login da simulação:",
                "   SmartCpg.exe --gravar --conferencia ESTE_ARQUIVO.xlsx --usuario SEU_LOGIN",
                "   (ou --arquivo-importacao no lugar de --gravar, para importar pela tela do Smart)",
                "6. Os compromissos entram REGISTRADOS e NÃO AUTORIZADOS. Quem autoriza faz no Smart.", "",
                "Não apague o arquivo .json com o mesmo nome desta planilha: a gravação usa os dois.",
                "Se o XML ou o PDF de uma nota mudar depois desta conferência, a nota não é gravada." };
            var aj = new StringBuilder();
            int sTit = est.Get(2, 0, 0, false, false, true);
            for (int i = 0; i < ajuda.Length; i++)
                aj.Append("<row r=\"" + (i + 1) + "\">").Append(ajuda[i] == "" ? "" : CelTexto("A" + (i + 1), i == 0 ? sTit : s0, ajuda[i])).Append("</row>");
            string comoUsar = Planilhona("<sheetViews><sheetView workbookViewId=\"0\"/></sheetViews>",
                                         "<cols><col min=\"1\" max=\"1\" width=\"110\" customWidth=\"1\"/></cols>", aj.ToString(), "");
            // ---- partes do pacote
            string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<styleSheet xmlns=\"" + NsMain + "\">" +
                "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"dd/mm/yyyy\"/></numFmts>" +
                "<fonts count=\"3\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"13\"/><name val=\"Calibri\"/></font></fonts>" +
                "<fills count=\"4\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFFF2CC\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFD9D9D9\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"" + est.Xfs.Count + "\">" + string.Join("", est.Xfs) + "</cellXfs>" +
                "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
            string workbook = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<workbook xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\">" +
                "<bookViews><workbookView activeTab=\"1\"/></bookViews><sheets>" +
                "<sheet name=\"Como usar\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Conferencia\" sheetId=\"2\" r:id=\"rId2\"/>" +
                "<sheet name=\"Classes\" sheetId=\"3\" r:id=\"rId3\"/></sheets>" +
                "<definedNames><definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"1\" hidden=\"1\">Conferencia!$A$1:$" + ultima + "$" + n + "</definedName></definedNames>" +
                "<calcPr calcId=\"191029\" fullCalcOnLoad=\"1\"/></workbook>";
            string relsWb = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"" + NsRel + "/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                "<Relationship Id=\"rId2\" Type=\"" + NsRel + "/worksheet\" Target=\"worksheets/sheet2.xml\"/>" +
                "<Relationship Id=\"rId3\" Type=\"" + NsRel + "/worksheet\" Target=\"worksheets/sheet3.xml\"/>" +
                "<Relationship Id=\"rId4\" Type=\"" + NsRel + "/styles\" Target=\"styles.xml\"/></Relationships>";
            string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"" + NsRel + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>";
            string tipos = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet3.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>";
            var partes = new List<KeyValuePair<string, string>> {
                new KeyValuePair<string, string>("[Content_Types].xml", tipos), new KeyValuePair<string, string>("_rels/.rels", rels),
                new KeyValuePair<string, string>("xl/workbook.xml", workbook), new KeyValuePair<string, string>("xl/_rels/workbook.xml.rels", relsWb),
                new KeyValuePair<string, string>("xl/styles.xml", styles), new KeyValuePair<string, string>("xl/worksheets/sheet1.xml", comoUsar),
                new KeyValuePair<string, string>("xl/worksheets/sheet2.xml", conf), new KeyValuePair<string, string>("xl/worksheets/sheet3.xml", classes) };
            if (File.Exists(caminho)) File.Delete(caminho);
            using (var fs = new FileStream(caminho, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (var p in partes)
                {
                    var e = zip.CreateEntry(p.Key, CompressionLevel.Optimal);
                    using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(p.Value);
                }
        }

        // ---------- leitura (o arquivo pode ter sido salvo pelo Excel ou pelo LibreOffice)
        static XmlDocument LerParte(ZipArchive zip, string nome)
        {
            var e = zip.GetEntry(nome) ?? zip.Entries.FirstOrDefault(x => string.Equals(x.FullName, nome, StringComparison.OrdinalIgnoreCase));
            if (e == null) return null;
            var doc = new XmlDocument { XmlResolver = null };
            using (var s = e.Open())
            using (var rd = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                doc.Load(rd);
            return doc;
        }

        static int IndiceColuna(string refe)
        {
            int c = 0;
            foreach (char ch in refe)
            {
                if (ch >= 'A' && ch <= 'Z') c = c * 26 + (ch - 'A' + 1);
                else if (ch >= 'a' && ch <= 'z') c = c * 26 + (ch - 'a' + 1);
                else break;
            }
            return c;
        }

        // Linhas da aba Conferencia: {id: {chave: valor}}. Números vêm como double, texto como string.
        public static Dictionary<string, Linha> Ler(string caminho)
        {
            using (var fs = File.OpenRead(caminho))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var wb = LerParte(zip, "xl/workbook.xml");
                if (wb == null) throw new Sair(caminho + " não é uma planilha .xlsx.");
                var ns = new XmlNamespaceManager(wb.NameTable);
                ns.AddNamespace("m", NsMain);
                ns.AddNamespace("r", NsRel);
                var folha = wb.SelectNodes("//m:sheets/m:sheet", ns).Cast<XmlElement>().FirstOrDefault(e => e.GetAttribute("name") == "Conferencia");
                if (folha == null) throw new Sair(caminho + " não é uma planilha de conferência do SmartCpg.");
                string rid = folha.GetAttribute("id", NsRel);
                var rels = LerParte(zip, "xl/_rels/workbook.xml.rels");
                string alvo = null;
                foreach (XmlElement r in rels.GetElementsByTagName("Relationship"))
                    if (r.GetAttribute("Id") == rid) alvo = r.GetAttribute("Target");
                if (alvo == null) throw new Sair(caminho + ": não achei a aba Conferencia dentro do arquivo.");
                alvo = alvo.StartsWith("/") ? alvo.TrimStart('/') : "xl/" + alvo;
                var compart = new List<string>();
                var ss = LerParte(zip, "xl/sharedStrings.xml");
                if (ss != null)
                    foreach (XmlElement si in ss.GetElementsByTagName("si", NsMain))
                        compart.Add(string.Concat(si.GetElementsByTagName("t", NsMain).Cast<XmlElement>()
                                                    .Where(t => t.ParentNode.LocalName != "rPh").Select(t => t.InnerText)));
                var sh = LerParte(zip, alvo);
                var nsS = new XmlNamespaceManager(sh.NameTable);
                nsS.AddNamespace("m", NsMain);
                var linhas = new List<Dictionary<int, object>>();
                foreach (XmlElement row in sh.SelectNodes("//m:sheetData/m:row", nsS))
                {
                    var d = new Dictionary<int, object>();
                    int prox = 1;
                    foreach (XmlElement c in row.SelectNodes("m:c", nsS))
                    {
                        string refe = c.GetAttribute("r");
                        int col = refe != "" ? IndiceColuna(refe) : prox;
                        prox = col + 1;
                        string t = c.GetAttribute("t");
                        var vNo = c.SelectSingleNode("m:v", nsS);
                        object v = null;
                        if (t == "inlineStr") v = string.Concat(c.GetElementsByTagName("t", NsMain).Cast<XmlElement>().Select(x => x.InnerText));
                        else if (vNo != null)
                        {
                            string txt = vNo.InnerText;
                            if (t == "s") { int i; v = int.TryParse(txt, out i) && i < compart.Count ? compart[i] : ""; }
                            else if (t == "str" || t == "e") v = txt;
                            else if (t == "b") v = txt == "1";
                            else { double dd; v = double.TryParse(txt, NumberStyles.Float, U.Inv, out dd) ? (object)dd : txt; }
                        }
                        d[col] = v;
                    }
                    linhas.Add(d);
                }
                if (linhas.Count == 0) throw new Sair(caminho + ": aba Conferencia vazia.");
                var porTitulo = Cols.ToDictionary(c => c.Titulo, c => c.K);
                var idx = new Dictionary<string, int>();
                foreach (var kv in linhas[0])
                {
                    string tit = U.T(kv.Value);
                    if (porTitulo.ContainsKey(tit)) idx[porTitulo[tit]] = kv.Key;
                }
                var faltam = Cols.Where(c => c.Editavel && !idx.ContainsKey(c.K)).Select(c => c.K).ToList();
                if (!idx.ContainsKey("id")) faltam.Add("id");
                if (faltam.Count > 0) throw new Sair("Planilha sem as colunas " + string.Join(", ", faltam) + ": não mude os títulos.");
                var saida = new Dictionary<string, Linha>();
                foreach (var l in linhas.Skip(1))
                {
                    object idv;
                    string ident = l.TryGetValue(idx["id"], out idv) ? U.T(idv) : "";
                    if (ident == "") continue;
                    var dec = new Linha();
                    foreach (var kv in idx) { object v; dec[kv.Key] = l.TryGetValue(kv.Value, out v) ? v : null; }
                    saida[ident] = dec;
                }
                return saida;
            }
        }

        // Escolha feita na planilha (CFO, setor, conta, Obs., 1º vencimento, competência).
        public static Escolha EscolhaDaPlanilha(Contexto ctx, Linha dec)
        {
            Func<string, string> texto = k =>
            {
                object v = U.G(dec, k);
                if (v == null) return "";
                if (v is double && Math.Floor((double)v) == (double)v) return ((long)(double)v).ToString(U.Inv);
                return U.Sv(v).Trim();
            };
            DateTime? venc1;
            object vv = U.G(dec, "venc1");
            try
            {
                if (vv is double) venc1 = DateTime.FromOADate((double)vv).Date;
                else venc1 = U.ParaData(vv);
            }
            catch (Exception) { throw new Pular("1º vencimento '" + U.Py(vv) + "' inválido (use dd/mm/aaaa)"); }
            int? comp;
            try
            {
                object cv = U.G(dec, "competencia");
                if (cv is double)
                {
                    double d = (double)cv;
                    if (d > 20000 && d < 80000 && Math.Floor(d) == d && !(d >= 200001 && d <= 210012)) cv = DateTime.FromOADate(d);
                    else cv = ((long)d).ToString(U.Inv);
                }
                comp = Regras.ParseCompetencia(cv, U.G(ctx.Modelo.Cpg, "cpg_yymm_competencia"));
            }
            catch (FormatException e) { throw new Pular(e.Message); }
            return new Escolha { Cfo = texto("cfo"), Setor = texto("setor"), Conta = texto("conta"), Obs = texto("obs"),
                                 Venc1 = venc1, Competencia = comp, Fonte = "planilha de conferência" };
        }
    }
}
﻿namespace SmartCpg
{
    class Args
    {
        public string Classe, ReclassAplicar;
        public bool Reclassificar;
        public string Usuario, Conferencia, Compras, Xmls, Modelo, Tokens, Codigo, De, Ate, MlAutorizar, CadastrarCnpj;
        public bool GravarCadastro, RodarTudo, TudoBaixar = true, TudoCadastrar = true, TudoLancar = true;
        public List<string> Confirmar = new List<string>();
        public bool Gravar, ArquivoImportacao, Inspecionar, TestarGravacao, SemIa, SemPausa, ReverSemNota, SoBaixar;
        public int Dias = 30;
        public int? XmlsCartao;
    }

    static class Programa
    {
        public static string Pasta;

        public static double Epoch() { return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        static string Registro { get { return Path.Combine(Pasta, "lancados_smart.json"); } }

        static readonly Dictionary<string, string> Formas = new Dictionary<string, string> {
            { "credit_card", "cartão de crédito" }, { "debit_card", "cartão de débito" }, { "account_money", "saldo Mercado Pago" },
            { "bank_transfer", "Pix/transferência" }, { "ticket", "boleto" }, { "digital_currency", "Mercado Crédito" },
            { "digital_wallet", "carteira digital" } };

        // ============================================================== leitura das notas
        static List<Item> NotasDeComprasJson(string caminho)
        {
            caminho = Path.GetFullPath(caminho);
            object lido = Json.LerArquivo(caminho);
            var compras = lido as List<object>;
            if (compras == null || (compras.Count > 0 && !(compras[0] is Linha)) || (compras.Count > 0 && !((Linha)compras[0]).ContainsKey("notas")))
                throw new Sair(caminho + " não é um compras.json do MlNotasCompras.\nO arquivo certo fica em notas_ml\\AAAAMMDD\\compras.json (não é o ml_tokens.json).");
            string bas = Path.GetDirectoryName(caminho);
            var saida = new List<Item>();
            foreach (Linha c in compras)
            {
                var notas = U.L(U.G(c, "notas"));
                if (notas.Count == 0) continue;
                var aprovados = U.L(U.G(c, "parcelamento")).Where(p => { var s = U.S(U.G(p, "status")); return s == null || s == "approved"; }).ToList();
                var formas = aprovados.Select(p => U.S(U.G(p, "forma")) ?? "?").Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                string valorCartao = null, pag, motivo = null, aviso = null;
                int nParc = 1;
                if (aprovados.Count == 0) { pag = "sem_pagamento"; motivo = "sem pagamento aprovado no Mercado Livre"; }
                else if (formas.All(f => Config.FormasComoCartao.Contains(f)))
                {
                    if (formas.Contains("account_money"))
                        aviso = "pago com " + string.Join(" + ", formas.Select(f => Formas.ContainsKey(f) ? Formas[f] : f)) +
                                ": lançado como COMPRAS CARTAO BB (como a NF 7548), confira o vencimento";
                    var parcelas = aprovados.Select(p => U.G(p, "parcelas") == null ? 1 : (int)U.Int(p is Linha ? ((Linha)p)["parcelas"] : 1)).Distinct().ToList();
                    if (parcelas.Count > 1) { pag = "misto"; motivo = "pago em mais de um cartão/parcelamento: lance à mão"; }
                    else
                    {
                        pag = "cartao"; nParc = Math.Max(1, parcelas[0]);
                        valorCartao = aprovados.Sum(p => U.Dec0(U.G(p, "total_pago"))).ToString(U.Inv);
                    }
                }
                else
                {
                    pag = "outro";
                    motivo = "pago com " + string.Join(", ", formas.Select(f => Formas.ContainsKey(f) ? Formas[f] : f)) +
                             ": fora do padrão COMPRAS CARTAO BB, lance à mão";
                }
                decimal valorNotas = notas.Sum(n => U.Dec0(U.G(U.G(n, "totais"), "nota")));
                var pedidos = U.L(U.G(c, "pedidos"));
                foreach (var n0 in notas)
                {
                    var n = U.D(n0);
                    saida.Add(new Item {
                        Nota = n, Manual = U.S(U.G(n, "origem_xml")) == "manual",
                        DataCompra = (U.ParaData(U.G(c, "data") ?? U.G(n, "emissao")) ?? DateTime.Today),
                        Parcelas = nParc, Pagamento = pag, PagamentoMotivo = motivo, AvisoPagamento = aviso, ValorCartao = valorCartao,
                        ValorNotasPack = valorNotas.ToString(U.Inv), NotasNoPack = notas.Count,
                        Pedido = pedidos.Count > 0 ? U.Py(pedidos[0]) : null,
                        Origem = "pedido " + string.Join(",", pedidos.Select(U.Py)),
                        Xml = U.S(U.G(n, "xml")) != null ? Path.Combine(bas, U.S(n["xml"]).Replace('/', Path.DirectorySeparatorChar)) : null,
                        Pdf = U.S(U.G(n, "pdf")) != null ? Path.Combine(bas, U.S(n["pdf"]).Replace('/', Path.DirectorySeparatorChar)) : null });
                }
            }
            return saida;
        }

        // XMLs avulsos (sem dados do Mercado Livre). Sem --xmls-cartao, a forma de pagamento é
        // desconhecida e a nota é pulada (o programa não presume cartão).
        static List<Item> NotasDePasta(string pasta, int? parcelasCartao)
        {
            var saida = new List<Item>();
            foreach (var arq in Directory.GetFiles(pasta, "*.xml").OrderBy(x => x, StringComparer.Ordinal))
            {
                Linha n;
                try { n = NFe.Ler(File.ReadAllBytes(arq)); }
                catch (XmlException) { n = null; }
                if (n == null) continue;
                string pdf = Path.ChangeExtension(arq, ".pdf");
                bool cartao = parcelasCartao != null;
                saida.Add(new Item {
                    Nota = n, Manual = true, DataCompra = U.ParaData(n["emissao"]) ?? DateTime.Today,
                    Parcelas = cartao ? parcelasCartao.Value : 1, Pagamento = cartao ? "cartao" : "desconhecido",
                    PagamentoMotivo = cartao ? null : "XML avulso sem dados de pagamento: se foi no cartão, rode com --xmls-cartao N_PARCELAS",
                    PagamentoInformado = cartao, ValorCartao = null, ValorNotasPack = U.Dec0(U.G(n["totais"], "nota")).ToString(U.Inv),
                    NotasNoPack = 1, Pedido = null, Origem = Path.GetFileName(arq), Xml = arq, Pdf = File.Exists(pdf) ? pdf : null });
            }
            return saida;
        }

        // Roda o MlNotasCompras.exe NA PASTA DELE (usa o ml_tokens.json de lá).
        // Baixa as notas do Mercado Livre aqui mesmo (parte 2 deste arquivo) e devolve o compras.json.
        static string BaixarNotasMl(Args a)
        {
            Console.WriteLine("== 1/2 Baixando as notas do Mercado Livre (" + (a.De != null || a.Ate != null ? (a.De ?? "...") + " a " + (a.Ate ?? "hoje") : a.Dias + " dias") + ") ==");
            var args = new List<string> { "--dias", a.Dias.ToString(U.Inv), "--sem-pausa" };
            if (a.De != null) { args.Add("--de"); args.Add(a.De); }
            if (a.Ate != null) { args.Add("--ate"); args.Add(a.Ate); }
            if (a.Tokens != null) { args.Add("--tokens"); args.Add(a.Tokens); }
            if (a.Codigo != null) { args.Add("--codigo"); args.Add(a.Codigo); }
            if (a.ReverSemNota) args.Add("--rever-sem-nota");
            int r = global::MlNotasCompras.Programa.Rodar(args.ToArray(), Pasta);
            if (r != 0) throw new Sair("O download das notas do Mercado Livre deu erro (veja acima). Nada foi lançado.");
            string notas = Path.Combine(Pasta, "notas_ml");
            var arquivos = Directory.Exists(notas)
                ? Directory.GetDirectories(notas).Select(d => Path.Combine(d, "compras.json")).Where(File.Exists).OrderBy(File.GetLastWriteTimeUtc).ToList()
                : new List<string>();
            if (arquivos.Count == 0) throw new Sair("O download não gerou compras.json (nenhuma compra no período?).");
            Console.WriteLine("\n== 2/2 Conferindo no Smart o que ainda não foi lançado ==");
            return arquivos.Last();
        }

        public static int UltimasGravadas;
        public static void SimularPublico(Args a) { Simular(a); }
        public static string BaixarPublico(Args a) { return BaixarNotasMl(a); }
        public static void GravarPublico(Args a) { Gravar(a); }

        static List<Item> CarregarItens(Args a)
        {
            if (a.Xmls != null) return NotasDePasta(a.Xmls, a.XmlsCartao);
            var itens = NotasDeComprasJson(a.Compras ?? BaixarNotasMl(a));
            if (a.Compras != null && (a.De != null || a.Ate != null))
            {
                // compras.json importado: fica só o período pedido (pela data da compra)
                DateTime de = a.De != null ? DataArg(a.De) : DateTime.MinValue, ate = a.Ate != null ? DataArg(a.Ate) : DateTime.MaxValue.Date;
                int antes = itens.Count;
                itens = itens.Where(i => i.DataCompra.Date >= de && i.DataCompra.Date <= ate).ToList();
                Console.WriteLine("   período " + (a.De ?? "...") + " a " + (a.Ate ?? "...") + ": " + itens.Count + " de " + antes + " nota(s)");
            }
            return itens;
        }

        public static DateTime DataArgPublico(string t) { return DataArg(t); }

        static DateTime DataArg(string t)
        {
            DateTime d;
            if (!DateTime.TryParseExact(t, new[] { "dd/MM/yyyy", "yyyy-MM-dd", "d/M/yyyy" }, U.Inv, System.Globalization.DateTimeStyles.None, out d))
                throw new Sair("Data inválida: '" + t + "' (use dd/mm/aaaa)");
            return d.Date;
        }

        public static Linha CarregarRegistro()
        {
            if (!File.Exists(Registro)) return new Linha();
            try { return U.D(Json.LerArquivo(Registro)); }
            catch (Exception) { throw new Sair(Registro + " está corrompido. Conserte ou renomeie (ele evita lançar a mesma nota duas vezes)."); }
        }

        public static HashSet<string> FeitosPeloScript(Linha registro)
        {
            var feitos = new HashSet<string>();
            if (registro == null) return feitos;
            foreach (var v in registro.Values)
            {
                string num = U.Sv(v is Linha ? U.G(v, "compromisso") : v);
                var p = num.Split('.');
                long a, b;
                if (p.Length == 2 && long.TryParse(p[0], out a) && long.TryParse(p[1], out b)) feitos.Add(a + "." + b);
            }
            return feitos;
        }

        static Linha InfoBasica(Item item)
        {
            var n = item.Nota;
            var itens = U.L(U.G(n, "itens"));
            string produtos = string.Join("; ", itens.Take(4).Select(i => U.Cortar(U.MaiusculoSemAcento(U.G(i, "descricao")), 70))) +
                              (itens.Count > 4 ? " (+" + (itens.Count - 4) + ")" : "");
            return new Linha {
                { "nf", U.Sv(U.G(n, "numero")) }, { "emissao", U.Cortar(U.Sv(U.G(n, "emissao")), 10) },
                { "fornecedor", U.Sv(U.G(U.G(n, "emitente"), "nome")) }, { "valor_nf", U.Dec0(U.G(U.G(n, "totais"), "nota")) },
                { "valor_cartao", item.ValorCartao != null ? (object)U.Dec(item.ValorCartao) : null }, { "parcelas", item.Parcelas },
                { "produtos", produtos } };
        }

        static void Juntar(Linha a, Linha b) { foreach (var kv in b) a[kv.Key] = kv.Value; }

        static DateTime AgoraMinuto() { var a = DateTime.Now; return new DateTime(a.Year, a.Month, a.Day, a.Hour, a.Minute, 0); }

        static string Carimbo() { return DateTime.Now.ToString("yyyyMMdd_HHmmss", U.Inv); }

        // ============================================================== simulação
        static void Simular(Args a)
        {
            var itens = CarregarItens(a);
            var registro = CarregarRegistro();
            var smart = Banco.Conectar();
            try
            {
                var ctx = new Contexto(smart, a.Usuario, false, registro);
                Console.WriteLine("   modelo " + ctx.Modelo.Chave + " | competência: " + (ctx.Competencia == "E" ? "emissão" : "registro") + " (" +
                                  ctx.CompetenciaOrigem + ") | auditoria: " + ctx.Auditoria.Descricao + " | " + ctx.Anexo.Descricao);
                Console.WriteLine("   padrão das colunas aprendido de " + ctx.Padrao.Tamanho + " compromissos lançados pela tela");
                foreach (var x in ctx.Modelo.Avisos.Concat(ctx.Padrao.Avisos).Concat(ctx.Auditoria.Avisos).Concat(ctx.Anexo.Avisos))
                    Console.WriteLine("   aviso: " + x);
                if (a.TestarGravacao)
                {
                    Console.WriteLine("   ATENÇÃO: --testar-gravacao grava e desfaz cada nota; nesse meio tempo o contador (CNT)");
                    Console.WriteLine("   fica travado para quem estiver lançando na tela.");
                }
                Classificador classificador = null;
                if (Config.LlmAtivo && !a.SemIa)
                {
                    classificador = new Classificador(ctx);
                    classificador.Testar();
                    Console.WriteLine("   IA: " + (Config.LlmProvedor == "gemini" ? "Gemini (Google)" : Classificador.Url) + ", " + classificador.Cfos.Count + " classes possíveis");
                }
                smart.Rollback();
                Console.WriteLine("\n== " + itens.Count + " nota(s) | " + (a.TestarGravacao ? "SIMULAÇÃO gravando e desfazendo" : "SIMULAÇÃO (só leitura, nada é gravado)") + " ==");
                var vistas = new HashSet<string>();
                var linhas = new List<Linha>();
                var side = new Linha();
                for (int k = 0; k < itens.Count; k++)
                {
                    var item = itens[k];
                    string ident = "N" + (k + 1).ToString("000");
                    var linha = new Linha { { "id", ident } };
                    Juntar(linha, InfoBasica(item));
                    var extra = new Linha();
                    try
                    {
                        var b = Checagens.ChecarNota(ctx, item, registro, vistas);
                        Juntar(linha, InfoBasica(item));              // agora com os dados do XML
                        var escolha = Checagens.Sugerir(ctx, b, classificador);
                        var novo = Checagens.Montar(ctx, b, escolha, AgoraMinuto());
                        Montagem.Lancar(ctx, novo, a.TestarGravacao);
                        smart.Rollback();
                        var cl = novo.Classe;
                        var avisosLinha = new List<string>(novo.Avisos);
                        if (escolha.ConferirCfo != null) avisosLinha.Insert(0, "CONFERIR A CFO: " + escolha.ConferirCfo);
                        Juntar(linha, new Linha {
                            { "situacao", "PRONTA" }, { "motivo", string.Join("; ", avisosLinha) }, { "conferir_cfo", escolha.ConferirCfo },
                            { "produtos", string.Join(" | ", U.L(U.G(b.Nota, "itens")).Select(i => U.Sv(U.G(i, "descricao"))).Where(x => x != "").Take(8)) },
                            { "credor", U.Py(b.Cred.Cod) + " - " + b.Cred.Razao }, { "venc1", escolha.Venc1 },
                            { "competencia", Regras.CompetenciaTexto(escolha.Competencia.Value) },
                            { "cfo", cl.Cfo }, { "setor", cl.Setor }, { "conta", cl.Conta },
                            { "nomes_destino", cl.Setor + " " + cl.SetorNome + " / " + cl.Conta + " " + cl.ContaNome },
                            { "obs", novo.Obs }, { "fonte", escolha.Fonte }, { "pdf", novo.Pdf.Origem }, { "confirma", null },
                            { "exige_orcamento", b.ExigeOrcamento } });
                        extra = new Linha { { "sha_xml", b.ShaXml }, { "sha_pdf", novo.ShaPdf }, { "exige_orcamento", b.ExigeOrcamento } };
                        Console.WriteLine("   PRONTA " + ident + ": NF " + linha["nf"] + " " + U.Cortar(b.Cred.Razao, 35) + " R$ " + U.Moeda(b.Total) +
                                          " | CFO " + cl.Cfo + " " + U.Cortar(ctx.Cfos.ContainsKey(cl.Cfo) ? ctx.Cfos[cl.Cfo].Nome : "", 30) + " | " + U.Cortar(novo.Obs, 60) +
                                          (escolha.ConferirCfo != null ? "  [CONFERIR A CFO]" : ""));
                    }
                    catch (Pular e)
                    {
                        smart.Rollback();
                        linha["situacao"] = "PULADA"; linha["motivo"] = e.Message;
                        Console.WriteLine("   PULADA " + ident + ": NF " + linha["nf"] + " " + U.Cortar(U.Sv(linha["fornecedor"]), 35) + " - " + e.Message);
                    }
                    catch (Exception e)
                    {
                        if (e is Sair) throw;
                        smart.Rollback();
                        linha["situacao"] = "ERRO"; linha["motivo"] = e.GetType().Name + ": " + e.Message;
                        Console.WriteLine("   ERRO   " + ident + ": NF " + linha["nf"] + " - " + e.GetType().Name + ": " + e.Message);
                    }
                    linhas.Add(linha);
                    var s = new Linha { { "situacao", linha["situacao"] }, { "item", item.ParaJson() }, { "linha", linha } };
                    Juntar(s, extra);
                    side[ident] = s;
                }
                string carimbo = Carimbo();
                string xlsx = Path.Combine(Pasta, "conferencia_" + carimbo + ".xlsx");
                Planilha.Gravar(xlsx, linhas, ctx.Cfos);
                Json.Gravar(Path.ChangeExtension(xlsx, ".json"), new Linha {
                    { "versao", 3 }, { "gerado_em", carimbo }, { "banco", Config.BancoPermitido }, { "modelo", ctx.Modelo.Chave },
                    { "modelo_assinatura", ctx.Modelo.Assinatura }, { "usuario", ctx.Usuario }, { "rodado_por", ctx.Origem }, { "itens", side },
                    { "cfos", ctx.Cfos.Select(kv => (object)new Linha { { "cod", kv.Key }, { "nome", kv.Value.Nome } }).ToList() } });
                Func<Linha, bool> jaLancada = l => U.Sv(U.G(l, "motivo")).StartsWith("NF já lançada") || U.Sv(U.G(l, "motivo")).StartsWith("já lançada pelo script");
                int prontas = linhas.Count(l => U.Sv(l["situacao"]) == "PRONTA"), ja = linhas.Count(jaLancada);
                var semCadastro = linhas.Where(l => U.Sv(U.G(l, "motivo")).Contains("não cadastrado no Smart")).ToList();
                Console.WriteLine("\n== O QUE FALTA LANÇAR ==");
                Console.WriteLine("   já estão no Smart:              " + ja);
                Console.WriteLine("   prontas para lançar:            " + prontas);
                Console.WriteLine("   fornecedor sem cadastro:        " + semCadastro.Count + (semCadastro.Count > 0 ? "  (cadastre em CADGF > Empresas e rode de novo)" : ""));
                Console.WriteLine("   outras (lance à mão ou confira): " + (linhas.Count - prontas - ja - semCadastro.Count) + "  (motivo de cada uma na planilha)");
                if (a.RodarTudo) { Console.WriteLine("\nResumo da conferência: " + Resumo(linhas)); return; }
#if SMARTCPG_GUI
                Console.WriteLine("\nResumo: " + Resumo(linhas) + "\nConferência salva: " + xlsx + "\nRevise na aba 3 (Revisar e lançar), marque as notas e clique em Lançar.");
                if (true) return;
#endif
                Console.WriteLine("\nResumo: " + Resumo(linhas) + "\nPlanilha de conferência: " + xlsx + "\nConfira, ponha S em CONFIRMA e rode:\n" +
                                  "   " + Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName) + " --gravar --conferencia " + Path.GetFileName(xlsx) + " --usuario " + ctx.Usuario);
            }
            finally { smart.Fechar(); }
        }

        static string Resumo(IEnumerable<Linha> linhas)
        {
            return "{" + string.Join(", ", linhas.GroupBy(l => U.Sv(U.G(l, "situacao"))).Select(g => "'" + g.Key + "': " + g.Count())) + "}";
        }

        // ============================================================== conferência -> gravação
        static Tuple<string, Linha, Dictionary<string, Linha>> AbrirConferencia(Args a)
        {
            string xlsx = a.Conferencia;
            if (!Path.IsPathRooted(xlsx) && !File.Exists(xlsx)) xlsx = Path.Combine(Pasta, xlsx);
            string sideArq = Path.ChangeExtension(xlsx, ".json");
            if (!File.Exists(xlsx) || !File.Exists(sideArq)) throw new Sair("Não achei " + xlsx + " e/ou " + sideArq + " (os dois saem da simulação).");
            var side = U.D(Json.LerArquivo(sideArq));
            if (U.Sv(U.G(side, "versao")) != "3") throw new Sair("Essa conferência foi gerada por uma versão antiga: rode a simulação de novo.");
            if (!string.Equals(U.Sv(U.G(side, "banco")), Config.BancoPermitido, StringComparison.OrdinalIgnoreCase))
                throw new Sair("A conferência foi gerada no banco " + U.Py(U.G(side, "banco")) + "; este programa só usa " + Config.BancoPermitido + ".");
            var decisoes = Planilha.Ler(xlsx);
            // revisão feita no aplicativo de janela: valores por Id que valem por cima da planilha
            string edicoes = Path.ChangeExtension(xlsx, ".edicoes.json");
            if (File.Exists(edicoes))
            {
                int n = 0;
                foreach (var kv in U.D(Json.LerArquivo(edicoes)))
                {
                    Linha l;
                    if (!decisoes.TryGetValue(kv.Key, out l)) decisoes[kv.Key] = l = new Linha { { "id", kv.Key } };
                    foreach (var c in U.D(kv.Value)) l[c.Key] = c.Value;
                    n++;
                }
                Console.WriteLine("   revisão do aplicativo: " + n + " linha(s) de " + Path.GetFileName(edicoes));
            }
            return Tuple.Create(xlsx, side, decisoes);
        }

        // Mesmo modelo e mesmo usuário da simulação, senão para.
        static Contexto ContextoDaConferencia(Smart smart, Args a, Linha side, Linha registro, bool gravar)
        {
            if (!string.Equals(Regras.ValidarUsuario(smart, a.Usuario), U.T(U.G(side, "usuario")), StringComparison.OrdinalIgnoreCase))
                throw new Erro("A conferência foi simulada com --usuario " + U.Py(U.G(side, "usuario")) + "; rode com o mesmo login " +
                               "(ou simule de novo com o seu).");
            Config.Modelo = U.Sv(side["modelo"]);
            var ctx = new Contexto(smart, a.Usuario, gravar, registro);
            if (ctx.Modelo.Assinatura != U.Sv(U.G(side, "modelo_assinatura")))
                throw new Erro("O compromisso-modelo " + ctx.Modelo.Chave + " mudou depois da simulação. Rode a simulação de novo e confira a planilha nova.");
            return ctx;
        }

        // Refaz as checagens da nota para gravar/importar exatamente o que foi conferido.
        static Tuple<Item, Base, Novo> PrepararNota(Contexto ctx, Linha dados, Linha dec, Linha registro, HashSet<string> vistas)
        {
            var item = Item.DeJson(U.D(dados["item"]));
            if (string.IsNullOrEmpty(item.Xml) || !File.Exists(item.Xml) || U.Sha256(File.ReadAllBytes(item.Xml)) != U.Sv(U.G(dados, "sha_xml")))
                throw new Pular("o XML da nota mudou (ou sumiu) depois da conferência: rode a simulação de novo");
            var b = Checagens.ChecarNota(ctx, item, registro, vistas);
            if (b.ExigeOrcamento && U.T(U.G(dec, "orcamento")).ToUpperInvariant() != "S")
                throw new Pular("limite orçamentário ligado e a coluna ORÇAMENTO OK não está com S");
            var escolha = Planilha.EscolhaDaPlanilha(ctx, dec);
            var novo = Checagens.Montar(ctx, b, escolha, AgoraMinuto());
            if (novo.ShaPdf != U.Sv(U.G(dados, "sha_pdf"))) throw new Pular("o PDF a anexar mudou depois da conferência: rode a simulação de novo");
            return Tuple.Create(item, b, novo);
        }

        static IEnumerable<Tuple<string, Linha, Linha>> Confirmadas(Linha side, Dictionary<string, Linha> decisoes, List<Linha> relatorio, List<string> porComando)
        {
            foreach (var id in porComando)
                if (!decisoes.ContainsKey(id)) Console.WriteLine("   aviso: --confirmar " + id + ": esse Id não está na planilha");
            var confirmadas = decisoes.Where(kv => U.T(U.G(kv.Value, "confirma")).ToUpperInvariant() == "S" || porComando.Contains(kv.Key.ToUpperInvariant())).ToList();
            Console.WriteLine("\n== " + confirmadas.Count + " nota(s) confirmada(s) de " + decisoes.Count + " ==");
            var itens = U.D(U.G(side, "itens"));
            if (confirmadas.Count == 0)
            {
                Console.WriteLine("   Nenhuma linha com S na coluna CONFIRMA (S/N). O que está na planilha para as PRONTAS:");
                foreach (var kv in decisoes)
                {
                    if (!itens.ContainsKey(kv.Key) || U.Sv(U.G(itens[kv.Key], "situacao")) != "PRONTA") continue;
                    object v = U.G(kv.Value, "confirma");
                    Console.WriteLine("      " + kv.Key + ": CONFIRMA = " + (v == null || U.T(v) == "" ? "(vazio)" : "'" + U.T(v) + "'"));
                }
                Console.WriteLine("   Ponha S, SALVE a planilha (Ctrl+B / Ctrl+S) e feche o Excel antes de rodar o --gravar,");
                Console.WriteLine("   ou confirme pelo comando:  --confirmar N057   (vários: --confirmar N057,N063)");
            }
            foreach (var kv in confirmadas)
            {
                if (!itens.ContainsKey(kv.Key))
                {
                    relatorio.Add(new Linha { { "id", kv.Key }, { "situacao", "ERRO" }, { "motivo", "id não existe no .json da conferência" } });
                    Console.WriteLine("   ERRO " + kv.Key + ": esse Id não existe no .json da conferência");
                    continue;
                }
                var dados = U.D(itens[kv.Key]);
                if (U.Sv(dados["situacao"]) != "PRONTA")
                {
                    var l = new Linha { { "id", kv.Key } };
                    Juntar(l, InfoBasica(Item.DeJson(U.D(dados["item"]))));
                    l["situacao"] = "PULADA"; l["motivo"] = "estava " + U.Sv(dados["situacao"]) + " na simulação";
                    relatorio.Add(l);
                    Console.WriteLine("   PULADA " + kv.Key + ": NF " + U.Sv(l["nf"]) + " " + U.Cortar(U.Sv(l["fornecedor"]), 35) + " - não estava PRONTA nesta conferência (" +
                                      U.Sv(dados["situacao"]) + "). Os Ids mudam a cada simulação: confira o Id na planilha nova.");
                    continue;
                }
                yield return Tuple.Create(kv.Key, kv.Value, dados);
            }
        }

        static string Csv(object v)
        {
            string s = v is decimal ? U.Moeda((decimal)v) : U.Sv(v);
            if (s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0) s = "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        static void GravarCsv(string arq, List<string> campos, IEnumerable<Linha> linhas)
        {
            var sb = new StringBuilder();
            sb.Append(string.Join(";", campos)).Append("\r\n");
            foreach (var l in linhas) sb.Append(string.Join(";", campos.Select(c => Csv(U.G(l, c))))).Append("\r\n");
            File.WriteAllText(arq, sb.ToString(), new UTF8Encoding(true));
        }

        static void Gravar(Args a)
        {
            var conf = AbrirConferencia(a);
            var registro = CarregarRegistro();
            var smart = Banco.Conectar();
            var relatorio = new List<Linha>();
            var detalhe = new List<object>();
            try
            {
                var ctx = ContextoDaConferencia(smart, a, conf.Item2, registro, true);
                var vistas = new HashSet<string>();
                foreach (var t in Confirmadas(conf.Item2, conf.Item3, relatorio, a.Confirmar).ToList())
                {
                    string ident = t.Item1;
                    var dadosItem = Item.DeJson(U.D(t.Item3["item"]));
                    var info = new Linha { { "id", ident } };
                    Juntar(info, InfoBasica(dadosItem));
                    info["chave"] = U.G(dadosItem.Nota, "chave");
                    var escritos = new List<string>();
                    try
                    {
                        var prep = PrepararNota(ctx, t.Item3, t.Item2, registro, vistas);
                        var b = prep.Item2; var novo = prep.Item3;
                        var res = Montagem.Lancar(ctx, novo, true);
                        foreach (var p in res.Item2)           // arquivo do anexo, se o Smart guarda em pasta
                        {
                            string tmp = p.Destino + ".tmp";
                            escritos.Add(tmp);
                            File.WriteAllBytes(tmp, p.Conteudo);
                            File.Move(tmp, p.Destino);
                            escritos[escritos.Count - 1] = p.Destino;
                        }
                        smart.Commit();
                        string numero = novo.Serie + "." + U.Py(novo.Num);
                        ctx.Criados.Add(numero);
                        registro[b.Chave] = new Linha {
                            { "compromisso", numero }, { "quando", DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", U.Inv) },
                            { "usuario_smart", ctx.Usuario }, { "rodado_por", ctx.Origem }, { "banco", Config.BancoPermitido },
                            { "conferencia", Path.GetFileName(conf.Item1) } };
                        Json.Gravar(Registro, registro);
                        var avisos = new List<string>(novo.Avisos);
                        if (ctx.Auditoria.Ativo && !res.Item3)
                            avisos.Add("a auditoria (AUD) não tem espaço para a marca de origem; ela fica no lancados_smart.json");
                        var cl = novo.Classe;
                        string parc = string.Join(" | ", novo.Parcelas.Select(p => p.Parc + ": " + U.Dma(p.Venc) + " R$ " + U.Moeda(p.Valor)));
                        var l = new Linha(info);
                        Juntar(l, new Linha { { "situacao", "GRAVADA" }, { "compromisso", numero }, { "credor", novo.Credor }, { "parcelas_venc", parc },
                                              { "cfo", cl.Cfo + " " + cl.Nome }, { "setor", cl.Setor + " " + cl.SetorNome },
                                              { "conta", cl.Conta + " " + cl.ContaNome }, { "obs", novo.Obs }, { "motivo", string.Join("; ", avisos) } });
                        relatorio.Add(l);
                        detalhe.Add(new Linha { { "id", ident }, { "compromisso", numero },
                            { "linhas", res.Item1.Select(kv => { var x = new Linha { { "tabela", kv.Key } }; Juntar(x, kv.Value); return (object)x; }).ToList() } });
                        Console.WriteLine("   GRAVADA " + ident + ": NF " + info["nf"] + " " + novo.Credor + " -> " + numero + " (" + parc + ") - aguardando autorização");
                    }
                    catch (Exception e)
                    {
                        if (e is Sair) throw;
                        smart.Rollback();
                        foreach (var x in escritos) { try { File.Delete(x); } catch { } }
                        var l = new Linha(info);
                        bool pulou = e is Pular;
                        l["situacao"] = pulou ? "PULADA" : "ERRO";
                        l["motivo"] = pulou ? e.Message : e.GetType().Name + ": " + e.Message;
                        relatorio.Add(l);
                        Console.WriteLine("   " + (pulou ? "PULADA" : "ERRO") + " " + ident + ": NF " + info["nf"] + " - " + l["motivo"]);
                    }
                }
            }
            finally { smart.Fechar(); }
            UltimasGravadas = relatorio.Count(l => U.T(U.G(l, "situacao")) == "GRAVADA");
            string carimbo = Carimbo();
            string rel = Path.Combine(Pasta, "lancamentos_smart_" + carimbo + ".csv");
            GravarCsv(rel, new List<string> { "situacao", "id", "compromisso", "nf", "fornecedor", "credor", "valor_nf", "parcelas_venc",
                                              "cfo", "setor", "conta", "obs", "motivo", "chave" }, relatorio);
            string det = Path.Combine(Pasta, "lancamentos_smart_" + carimbo + "_linhas.json");
            Json.Gravar(det, detalhe);
            Console.WriteLine("\nResumo: " + Resumo(relatorio) + "\nRelatório: " + rel + "\nLinhas gravadas: " + det +
                              "\nOs compromissos gravados estão NÃO AUTORIZADOS: autorize no Smart.");
        }

        // ============================================================== importação oficial (tela do Smart)
        static string CampoTxt(object v) { return U.Sv(v).Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim(); }

        static string Centavos(decimal v) { return Math.Round(v * 100, 0, MidpointRounding.AwayFromZero).ToString("0", U.Inv); }

        static string Ddmmaaaa(object d) { DateTime? x = U.ParaData(d); return x == null ? "" : x.Value.ToString("ddMMyyyy", U.Inv); }

        // Arquivo da tela Importar Lançamentos (layout da documentação Pixeon), para a PBL do Smart
        // fazer a gravação. ATENÇÃO: a documentação tem exemplos contraditórios: teste com UMA nota.
        static void GerarImportacao(Args a)
        {
            var conf = AbrirConferencia(a);
            var registro = CarregarRegistro();
            var smart = Banco.Conectar();
            var linhasTxt = new List<string>();
            var pendencias = new List<Linha>();
            var relatorio = new List<Linha>();
            string carimbo = Carimbo();
            string pastaPdf = Path.Combine(Pasta, "importacao_smart_" + carimbo + "_pdfs");
            try
            {
                var ctx = ContextoDaConferencia(smart, a, conf.Item2, registro, false);
                var m = ctx.Modelo;
                if (ctx.Ini.Get("TESOUR", "IMP_CPGAUT").ToUpperInvariant() != "N")
                    Console.WriteLine("   aviso: TESOUR/IMP_CPGAUT não é N na INI: a tela vai importar como AUTORIZADO. Peça para cadastrar " +
                                      "IMP_CPGAUT=N antes de importar.");
                object gcc = U.G(m.Cpg, "cpg_gcc_cod");
                var vistas = new HashSet<string>();
                foreach (var t in Confirmadas(conf.Item2, conf.Item3, relatorio, a.Confirmar).ToList())
                {
                    string ident = t.Item1;
                    var info = new Linha { { "id", ident } };
                    Juntar(info, InfoBasica(Item.DeJson(U.D(t.Item3["item"]))));
                    try
                    {
                        if (gcc == null || U.Sv(gcc) == "") throw new Pular("o modelo não tem empresa (cpg_gcc_cod), campo obrigatório da importação");
                        var prep = PrepararNota(ctx, t.Item3, t.Item2, registro, vistas);
                        var novo = prep.Item3;
                        var cl = novo.Classe;
                        var p1 = novo.Parcelas[0];
                        object passivo = null;
                        if (m.RegraPassivo.K == "fornecedor") passivo = novo.EmpCct;
                        else if (m.RegraPassivo.K == "fixo") passivo = m.RegraPassivo.V;
                        if ((passivo == null || U.Sv(passivo) == "") && novo.EmpCct != null && U.Sv(novo.EmpCct) != "")
                        {
                            passivo = novo.EmpCct;
                            novo.Avisos.Add("CCT_PASS = " + U.Py(passivo) + ", conta contábil do cadastro do fornecedor (a tela deixa o campo C. " +
                                            "Contábil em branco): confira");
                        }
                        if (passivo == null || U.Sv(passivo) == "")
                            throw new Pular("sem conta contábil do passivo (CCT_PASS é obrigatória na importação e o fornecedor não tem conta " +
                                            "contábil no cadastro)");
                        if (cl.Cct == null || U.Sv(cl.Cct) == "") throw new Pular("classificação sem conta contábil (CCT_COD, obrigatória na importação)");
                        object dtContab = Montagem.DtContab(ctx, novo);
                        var cpg = new object[] { "CPG", gcc, novo.Parcelas.Count, novo.Doc, "N", "J", novo.EmpCod, novo.Obs, passivo,
                                                 Ddmmaaaa(dtContab), Centavos(novo.Total), Ddmmaaaa(p1.Venc),
                                                 novo.Parcelas.Count > 1 ? "30" : "", U.G(m.Cpg, "cpg_exp_contab"), "", "" };
                        var mcc = new object[] { "MCC", cl.Cfo, cl.Setor, ctx.MccObsFornecedor ? U.Cortar(novo.Razao, 50) : "",
                                                 Centavos(novo.Total), cl.Cct, cl.Conta };
                        linhasTxt.Add(string.Join("|", cpg.Select(CampoTxt)) + "|");
                        linhasTxt.Add(string.Join("|", mcc.Select(CampoTxt)) + "|");
                        Directory.CreateDirectory(pastaPdf);
                        string arqPdf = Path.Combine(pastaPdf, U.NomeSeguro("NF" + novo.Doc + "_" + novo.Pdf.Nome));
                        File.WriteAllBytes(arqPdf, novo.Pdf.Bytes);
                        var fixoCpi = Config.Fixos.FirstOrDefault(f => f.Campo == "cpg_cpi_cod");
                        var fixoTpg = Config.Fixos.FirstOrDefault(f => f.Campo == "cpg_tpg_cod");
                        pendencias.Add(new Linha {
                            { "id", ident }, { "nf", novo.Doc }, { "credor", novo.Credor }, { "valor", U.Moeda(novo.Total) },
                            { "emissao", U.Dma(novo.Emissao) }, { "competencia", Regras.CompetenciaTexto(novo.Competencia) },
                            { "vencimentos", string.Join(" | ", novo.Parcelas.Select(p => p.Parc + ": " + U.Dma(p.Venc))) },
                            { "id_identificador", fixoCpi != null ? fixoCpi.Descricao ?? U.Py(fixoCpi.Codigo) : "" },
                            { "pagamento", "banco " + U.Py(U.G(ctx.Fixos, "cpg_pagamento")) + " / conta " + U.Py(U.G(ctx.Fixos, "cpg_ccr_banco")) + " / " +
                                           (fixoTpg != null ? fixoTpg.Descricao ?? U.Py(fixoTpg.Codigo) : "") },
                            { "anexar_pdf", arqPdf }, { "avisos", string.Join("; ", novo.Avisos) } });
                        var l = new Linha(info);
                        l["situacao"] = "NO ARQUIVO"; l["motivo"] = string.Join("; ", novo.Avisos);
                        relatorio.Add(l);
                        Console.WriteLine("   NO ARQUIVO " + ident + ": NF " + novo.Doc + " " + novo.Credor + " R$ " + U.Moeda(novo.Total));
                    }
                    catch (Exception e)
                    {
                        if (e is Sair) throw;
                        bool pulou = e is Pular;
                        var l = new Linha(info);
                        l["situacao"] = pulou ? "PULADA" : "ERRO";
                        l["motivo"] = pulou ? e.Message : e.GetType().Name + ": " + e.Message;
                        relatorio.Add(l);
                        Console.WriteLine("   " + (pulou ? "PULADA" : "ERRO") + " " + ident + ": NF " + info["nf"] + " - " + l["motivo"]);
                    }
                    finally { smart.Rollback(); }
                }
            }
            finally { smart.Fechar(); }
            if (linhasTxt.Count == 0) { Console.WriteLine("\nNenhuma nota foi para o arquivo."); return; }
            string txt = Path.Combine(Pasta, "importacao_smart_" + carimbo + ".txt");
            File.WriteAllBytes(txt, U.Cp1252().GetBytes(string.Join("\r\n", linhasTxt) + "\r\n"));
            string pend = Path.Combine(Pasta, "importacao_smart_" + carimbo + "_completar_na_tela.csv");
            GravarCsv(pend, pendencias[0].Keys.ToList(), pendencias);
            Console.WriteLine("\nArquivo para a tela Importar Lançamentos: " + txt + "\nDepois de importar, complete em cada compromisso (lista em " +
                              Path.GetFileName(pend) + "):\n   Id, banco/tipo de pagamento, emissão, competência, vencimentos das parcelas 2+ e anexe o PDF\n" +
                              "   (os PDFs estão em " + Path.GetFileName(pastaPdf) + ").\nO layout foi montado pela documentação, que tem exemplos " +
                              "contraditórios: importe UMA nota\nno smart_hml primeiro e confira na tela antes de importar as outras.");
        }

        // ============================================================== main
        static Args LerArgs(string[] argv)
        {
            var a = new Args();
            for (int i = 0; i < argv.Length; i++)
            {
                string x = argv[i];
                Func<string> prox = () =>
                {
                    if (i + 1 >= argv.Length) throw new Sair("Falta o valor depois de " + x);
                    return argv[++i];
                };
                switch (x)
                {
                    case "--usuario": a.Usuario = prox(); break;
                    case "--gravar": a.Gravar = true; break;
                    case "--arquivo-importacao": a.ArquivoImportacao = true; break;
                    case "--conferencia": a.Conferencia = prox(); break;
                    case "--dias": a.Dias = int.Parse(prox(), U.Inv); break;
                    case "--de": a.De = prox(); DataArg(a.De); break;
                    case "--ate": a.Ate = prox(); DataArg(a.Ate); break;
                    case "--ml-autorizar": a.MlAutorizar = prox(); break;
                    case "--cadastrar-cnpj": a.CadastrarCnpj = prox(); break;
                    case "--rodar-tudo": a.RodarTudo = true; break;
                    case "--reclassificar": a.Reclassificar = true; break;
                    case "--classe": a.Classe = prox(); break;
                    case "--reclassificar-aplicar": a.ReclassAplicar = prox(); break;
                    case "--sem-baixar": a.TudoBaixar = false; break;
                    case "--sem-cadastrar": a.TudoCadastrar = false; break;
                    case "--sem-lancar": a.TudoLancar = false; break;
                    case "--liberar-banco": Config.BancoPermitido = prox().Trim(); break;
                    case "--tokens": a.Tokens = prox(); break;
                    case "--codigo": a.Codigo = prox(); break;
                    case "--rever-sem-nota": a.ReverSemNota = true; break;
                    case "--so-baixar": a.SoBaixar = true; break;
                    case "--confirmar":
                        foreach (var id in prox().Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)) a.Confirmar.Add(id.Trim().ToUpperInvariant());
                        break;
                    case "--pasta-ml": case "--ml-exe":
                        prox();
                        Console.WriteLine("   aviso: " + x + " não é mais usado: o download das notas agora é feito por este mesmo programa.");
                        break;
                    case "--compras": a.Compras = prox(); break;
                    case "--xmls": a.Xmls = prox(); break;
                    case "--xmls-cartao": a.XmlsCartao = int.Parse(prox(), U.Inv); break;
                    case "--modelo": a.Modelo = prox(); break;
                    case "--inspecionar": a.Inspecionar = true; break;
                    case "--testar-gravacao": a.TestarGravacao = true; break;
                    case "--sem-ia": a.SemIa = true; break;
                    case "--sem-pausa": a.SemPausa = true; break;
                    case "--ajuda": case "-h": case "/?":
                        throw new Sair("SmartCpg.exe --usuario LOGIN [--dias N | --compras compras.json | --xmls PASTA [--xmls-cartao N]] " +
                                       "[--modelo SERIE.NUM] [--sem-ia] [--testar-gravacao] [--tokens ml_tokens.json] [--codigo URL] [--rever-sem-nota]\n" +
                                       "SmartCpg.exe --so-baixar [--dias N]      só baixa as notas do Mercado Livre\n" +
                                       "SmartCpg.exe --inspecionar --usuario LOGIN\n" +
                                       "SmartCpg.exe --gravar --conferencia conferencia_....xlsx --usuario LOGIN [--confirmar N057,N063]\n" +
                                       "SmartCpg.exe --arquivo-importacao --conferencia conferencia_....xlsx --usuario LOGIN", 0);
                    default: throw new Sair("Opção desconhecida: " + x + " (use --ajuda)");
                }
            }
            return a;
        }

#if !SMARTCPG_GUI
        static int Main(string[] argv) { return Rodar(argv); }
#endif

        public static int Rodar(string[] argv)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
#if NETCOREAPP
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
            Pasta = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string pastaTeste = Environment.GetEnvironmentVariable("SMARTCPG_PASTA");
            if (!string.IsNullOrEmpty(pastaTeste)) Pasta = pastaTeste;
            bool semPausa = argv.Contains("--sem-pausa");
            int codigo = 0;
            try
            {
                Config.CarregarAjustes(Pasta);
                var a = LerArgs(argv);
                if (a.Modelo != null) Config.Modelo = a.Modelo;
                if (a.MlAutorizar != null)
                {
                    global::MlNotasCompras.Autenticacao.Pasta = Pasta;
                    if (a.Tokens != null) global::MlNotasCompras.Autenticacao.ArqTokensEscolhido = a.Tokens;
                    try { global::MlNotasCompras.Autenticacao.TrocarCodigo(a.MlAutorizar); }
                    catch (global::MlNotasCompras.FimComErro e) { throw new Sair(e.Message); }
                    Console.WriteLine("Mercado Livre autorizado. Token salvo.");
                    goto fim;
                }
                if (a.CadastrarCnpj != null)
                {
                    a.GravarCadastro = a.Gravar;
                    CadastroEmp.Rodar(a);
                    goto fim;
                }
                if (a.SoBaixar) { BaixarNotasMl(a); goto fim; }
                if (string.IsNullOrEmpty(a.Usuario)) throw new Sair("Informe --usuario LOGIN_DO_SMART (quem está lançando; vai como usuário do compromisso).");
                if (a.Gravar && a.ArquivoImportacao) throw new Sair("Use --gravar OU --arquivo-importacao, não os dois.");
                if ((a.Gravar || a.ArquivoImportacao) && a.Conferencia == null)
                    throw new Sair("--gravar/--arquivo-importacao precisam de --conferencia PLANILHA.xlsx (rode antes sem eles para gerar).");
                if (a.XmlsCartao != null && (a.Xmls == null || a.XmlsCartao < 1)) throw new Sair("--xmls-cartao N só vale junto com --xmls, com N >= 1.");
                if (a.ReclassAplicar != null) Reclassificar.Aplicar(a);
                else if (a.Reclassificar) Reclassificar.Simular(a);
                else if (a.RodarTudo) Tudo.Rodar(a);
                else if (a.Inspecionar)
                {
                    var smart = Banco.Conectar();
                    try { Inspecao.Rodar(smart, a.Usuario); } finally { smart.Fechar(); }
                }
                else if (a.Gravar) Gravar(a);
                else if (a.ArquivoImportacao) GerarImportacao(a);
                else Simular(a);
            fim: ;
            }
            catch (Sair e) { Console.WriteLine(e.Message); codigo = e.Codigo; }
            catch (Erro e) { Console.WriteLine("\nParei antes de lançar qualquer coisa:\n" + e.Message); codigo = 1; }
            catch (Exception e) { Console.WriteLine("\nERRO: " + e); codigo = 1; }
            if (!semPausa && !Console.IsInputRedirected)
            {
                Console.WriteLine("\nAperte Enter para fechar.");
                try { Console.ReadLine(); } catch { }
            }
            return codigo;
        }
    }
}
﻿namespace SmartCpg
{
    // ================================================================ inspeção (só lê)
    static class Inspecao
    {
        static string L(Linha l) { return string.Join(", ", l.Where(kv => kv.Value != null && U.Sv(kv.Value) != "").Select(kv => kv.Key + "=" + U.Repr(kv.Value))); }

        public static void Rodar(Smart smart, string usuario)
        {
            var saida = new List<string>();
            Action<string> p = t => { Console.WriteLine(t); saida.Add(t); };
            Action<string, Action> secao = (titulo, f) =>
            {
                p("\n== " + titulo + " ==");
                try { f(); }
                catch (Exception e) { p("   !! " + e.GetType().Name + ": " + e.Message); try { smart.Rollback(); } catch { } }
            };
            IniSmart ini = new IniSmart();
            Modelo m = null;
            int serieMin = DateTime.Today.Year - 1900 - Config.SeriesHistorico;

            secao("Conexão", () =>
            {
                var lido = Banco.LerSmartIni();
                Func<string, string> g = k => lido.Value.ContainsKey(k) ? lido.Value[k] : "None";
                p("   Smart.ini: " + lido.Key);
                p("   servidor " + g("SERVERNAME") + " | banco " + g("DATABASE") + " | login " + g("LOGID") + " | banco permitido pelo programa: " + Config.BancoPermitido);
                p("   banco conectado agora: " + U.Py(smart.Valor("SELECT DB_NAME() AS b")));
                if (Config.ArquivoAjustes != null) p("   ajustes lidos de " + Config.ArquivoAjustes);
            });
            secao("Parâmetros (tabela INI)", () =>
            {
                ini = Regras.LerIni(smart);
                foreach (var gc in Regras.IniRelevantes.Concat(new[] { new[] { "TESOUR", "CP_AD_AUTO" }, new[] { "TESOUR", "CPG_F_STR" } }))
                    p("   " + gc[0] + "/" + gc[1] + " = " + (ini.Tem(gc[0], gc[1]) ? U.Repr(ini.Get(gc[0], gc[1])) : "None  (não existe: padrão da tela)"));
                foreach (var e in Regras.ChecarIni(ini)) p("   !! " + e);
                if (ini.Get("TESOUR", "T_LIM_ORC").ToUpperInvariant() == "S")
                    p("   limite orçamentário ligado: cada nota vai pedir S em ORÇAMENTO OK na planilha");
                if (ini.Get("TESOUR", "IMP_CPGAUT").ToUpperInvariant() != "N")
                    p("   IMP_CPGAUT não é N: no --arquivo-importacao, os importados entrariam AUTORIZADOS");
            });
            secao("Usuário", () => p("   " + Regras.ValidarUsuario(smart, usuario) + " ok (quem roda: " + U.UsuarioWindows() + ")"));
            secao("Funções de acesso (FNC) - informativo", () =>
            {
                if (!smart.ExisteTabela("fnc")) { p("   tabela FNC não existe"); return; }
                var cols = smart.Nomes("fnc");
                string cod = cols.FirstOrDefault(c => c.EndsWith("fnc_cod"));
                if (cod == null) { p("   FNC sem coluna de código: " + string.Join(", ", cols)); return; }
                foreach (var f in new[] { "TE_CPG_L", "CPG_AUT", "IMG_CPG" })
                {
                    var r = smart.Linhas("SELECT * FROM fnc WHERE UPPER(LTRIM(RTRIM([" + cod + "]))) = ?", f);
                    p("   função " + f + ": " + (r.Count > 0 ? L(r[0]) : "não cadastrada (a tela não restringe)"));
                }
                foreach (var r in smart.Linhas(@"SELECT DISTINCT LOWER(t.name) AS tabela FROM sys.tables t
                                   JOIN sys.columns c ON c.object_id = t.object_id
                                  WHERE c.name LIKE '%fnc[_]cod' AND t.name <> 'fnc'"))
                    p("   tabela de acesso possível: " + r["tabela"] + " [" + string.Join(", ", smart.Nomes(U.Sv(r["tabela"]))) + "]");
            });
            secao("Modelo", () =>
            {
                try { m = Modelo.Carregar(smart, serieMin, true, t => p("   " + t.Trim())); }
                catch (Sair e) { p("   " + e.Message.Trim()); throw new Erro("sem modelo"); }
                if (!m.SeriePorAno) serieMin = (int)m.Serie - Config.SeriesHistorico;
                p("   Modelo " + m.Chave + " (série = ano-1900? " + m.SeriePorAno + ")");
                foreach (var kv in m.Cpg) if (kv.Value != null && U.Sv(kv.Value) != "") p("   cpg." + kv.Key + " = " + U.Repr(kv.Value));
                foreach (var t in new[] { "ipg", "mcc" }) foreach (var l in m.FilhosT[t].Linhas) p("   " + t + ": " + L(l));
                p("   regras: dt_contab=" + m.RegraDtContab + ", ipg_dt_pgto=" + m.RegraDtPgto + ", mcc_dt=" + m.RegraMccDt + ", mcc_cct_cod=" +
                  m.RegraCct.Descrever() + ", passivo=" + m.RegraPassivo.Descrever() + ", mcc_doc=" + m.RegraMccDoc + ", lote por parcela=" + m.LotePorParcela);
                foreach (var a in m.Avisos) p("   aviso: " + a);
                foreach (var kv in m.Outras)
                    p("   o modelo também tem linhas em " + kv.Key + ": " + U.Py(kv.Value) + " -> o programa NÃO grava essa tabela: " +
                      (Config.TabelasLigadasIgnorar.ContainsKey(kv.Key) ? "ignorada (" + Config.TabelasLigadasIgnorar[kv.Key] + ")" : "O PROGRAMA VAI PARAR"));
                p("   fixos forçados: " + L(Regras.ResolverFixos(smart)));
            });
            secao("Compromissos existentes neste banco", () =>
            {
                foreach (var x in smart.Linhas(@"
            SELECT c.cpg_tipo_compromisso AS tipo,
                   CASE WHEN c.cpg_nfe_num IS NULL THEN 'tela da Tesouraria' ELSE 'Estoque (NF de entrada)' END AS origem,
                   COUNT(*) AS qt, MIN(c.cpg_dt_reg) AS desde, MAX(c.cpg_dt_reg) AS ate
              FROM cpg c WHERE c.cpg_serie >= ?
             GROUP BY c.cpg_tipo_compromisso, CASE WHEN c.cpg_nfe_num IS NULL THEN 'tela da Tesouraria'
                      ELSE 'Estoque (NF de entrada)' END
             ORDER BY COUNT(*) DESC", serieMin))
                {
                    var d1 = U.ParaData(x["desde"]); var d2 = U.ParaData(x["ate"]);
                    p("   tipo " + (U.T(x["tipo"]) == "" ? "?" : U.T(x["tipo"])) + " | " + x["origem"] + ": " + U.Py(x["qt"]) + " (de " +
                      (d1 == null ? "?" : U.IsoData(d1.Value)) + " a " + (d2 == null ? "?" : U.IsoData(d2.Value)) + ")");
                }
                p("   o programa aprende só com 'tipo N | tela da Tesouraria' (precisa de 5 ou mais; o ideal é 15 ou mais)");
            });
            secao("Padrão das colunas (compromissos lançados pela tela)", () =>
            {
                if (m == null) { p("   (sem modelo)"); return; }
                var pad = new Padrao(smart, m, serieMin, Programa.FeitosPeloScript(Programa.CarregarRegistro()));
                var fixos = Regras.ResolverFixos(smart);
                object proced = Config.MccProced ?? (object)"?";
                p("   aprendido de " + pad.Tamanho + " compromissos lançados pela tela");
                var faltando = new List<KeyValuePair<string, string>>();
                foreach (var t in new[] { "cpg", "ipg", "mcc" })
                {
                    var exp = Montagem.ChavesExplicitas(fixos, proced, m, t);
                    var aprendidas = pad.Regras.Where(kv => kv.Key.StartsWith(t + ".") && !exp.Contains(kv.Key.Substring(t.Length + 1))).ToList();
                    p("   " + t + ": " + exp.Count + " colunas definidas pelo programa; seguindo a tela: " +
                      string.Join("; ", aprendidas.Select(kv => kv.Key.Substring(t.Length + 1) + "=" + kv.Value.Descrever())));
                    faltando.AddRange(pad.Faltando(t, exp));
                }
                foreach (var a in pad.Avisos) p("   aviso: " + a);
                if (faltando.Count > 0)
                {
                    p("   !! colunas sem explicação (o programa vai parar):");
                    foreach (var kv in faltando) p("      " + kv.Key + ": " + kv.Value);
                    p("   ponha no SmartCpg.config.json (troque \"modelo\" por \"nulo\" onde a tela deixa vazio):");
                    p("      \"colunas_regra\": {" + string.Join(", ", faltando.Select(kv => "\"" + kv.Key + "\": \"modelo\"")) + "}");
                }
            });
            secao("CFOs", () =>
            {
                var c = Regras.CfosPermitidas(smart);
                p("   " + c.Count + " CFOs aceitas pela tela; CFO do modelo (" + (m != null ? m.Cfo : "?") + ") " +
                  (m != null && c.ContainsKey(m.Cfo) ? "aceita" : "NÃO aceita pelas regras"));
                var fora = Config.LlmCfos.Where(x => !c.ContainsKey(x)).ToList();
                p("   CFOs da lista da IA descartadas: " + (fora.Count > 0 ? string.Join(", ", fora) : "nenhuma"));
            });
            secao("Competência", () =>
            {
                var r = Regras.RegraCompetencia(smart, ini, serieMin);
                p("   competência = " + (r.Item1 == "E" ? "mês da emissão" : "mês do registro") + " (" + r.Item2 + ")" +
                  (r.Item3 ? "" : "  -> cada nota vai com aviso para conferir"));
            });
            secao("Contadores", () =>
            {
                long serie = m == null || m.SeriePorAno ? DateTime.Today.Year - 1900 : m.Serie;
                foreach (var tipo in new[] { "CPG", "MCC" })
                    foreach (var r in smart.Linhas("SELECT * FROM cnt WHERE cnt_tipo = ? AND cnt_serie = ?", tipo, serie)) p("   CNT " + L(r));
                p("   MAX(cpg_num) série " + serie + " = " + U.Py(smart.Valor("SELECT MAX(cpg_num) AS mx FROM cpg WHERE cpg_serie = ?", serie)));
                p("   índices mcc: " + string.Join(" ", smart.Indices("mcc").Select(ix => "[" + string.Join(", ", ix) + "]")));
                foreach (var tc in new[] { Tuple.Create("img", "img_cod"), Tuple.Create("aud", (string)null) })
                {
                    string tabela = tc.Item1, coluna = tc.Item2;
                    if (!smart.ExisteTabela(tabela)) continue;
                    var pk = smart.Pk(tabela);
                    if (coluna == null && pk.Count == 2)
                    {
                        string s_ = pk.FirstOrDefault(c => c.Contains("serie")) ?? pk[0];
                        string n_ = pk.First(c => c != s_);
                        object mxs = tabela == "aud" ? Auditoria.SerieRecente(smart, s_, n_) : smart.Valor("SELECT MAX([" + s_ + "]) AS mx FROM [" + tabela + "]");
                        object mxn = smart.Valor("SELECT MAX([" + n_ + "]) AS mx FROM [" + tabela + "] WHERE [" + s_ + "] = ?", mxs);
                        var cands = mxn != null ? smart.Linhas("SELECT * FROM cnt WHERE cnt_num BETWEEN ? AND ?", U.Int(mxn) - 5, U.Int(mxn) + 50) : new List<Linha>();
                        p("   " + tabela + ": chave (" + s_ + ", " + n_ + "); série mais nova " + U.Py(mxs) + ", maior " + n_ + " = " + U.Py(mxn) +
                          "; contadores CNT perto: " + string.Join(" ", cands.Select(x => "{" + L(x) + "}")));
                        p("      -> ponha em Config.Contadores[\"" + tabela + "\"] (ou \"contadores\": {\"" + tabela + "\": \"TIPO\"} no SmartCpg.config.json) " +
                          "o cnt_tipo certo (a série vem de " + s_ + ")");
                        continue;
                    }
                    coluna = coluna ?? (pk.Count == 1 ? pk[0] : null);
                    if (coluna == null) { p("   " + tabela + ": chave composta [" + string.Join(", ", pk) + "] (sem contador)"); continue; }
                    var col = smart.Coluna(tabela, coluna);
                    if (col != null && col.Identidade) p("   " + tabela + "." + coluna + ": IDENTITY (o banco numera)");
                    else
                    {
                        var sg = Banco.SugerirContador(smart, tabela, coluna);
                        p("   " + tabela + "." + coluna + ": NÃO é IDENTITY; maior = " + U.Py(sg.Key) + "; contadores CNT perto: " +
                          string.Join(" ", sg.Value.Select(x => "{" + L(x) + "}")));
                        p("      -> ponha em Config.Contadores o (cnt_tipo, cnt_serie) certo");
                    }
                }
            });
            Action audCru = () =>
            {
                var pk = smart.Pk("aud");
                var cols = smart.Nomes("aud");
                string pad = cols.FirstOrDefault(c => c.EndsWith("pad_num"));
                if (pad == null) return;
                List<Linha> r;
                if (pk.Count == 2)
                {
                    string s_ = pk.FirstOrDefault(c => c.Contains("serie")) ?? pk[0];
                    string n_ = pk.First(c => c != s_);
                    object mxs = Auditoria.SerieRecente(smart, s_, n_);
                    r = smart.Linhas("SELECT TOP 30 * FROM [aud] WHERE [" + s_ + "] = ? AND [" + pad + "] = ? ORDER BY [" + n_ + "] DESC", mxs, Config.FuncaoAuditoria);
                }
                else if (pk.Count == 1)
                    r = smart.Linhas("SELECT TOP 30 * FROM [aud] WHERE [" + pad + "] = ? ORDER BY [" + pk[0] + "] DESC", Config.FuncaoAuditoria);
                else r = new List<Linha>();
                if (r.Count == 0 && pk.Count >= 1)
                    r = smart.Linhas("SELECT TOP 30 * FROM [aud] WHERE [" + pad + "] = ? ORDER BY " + string.Join(", ", pk.Select(c => "[" + c + "] DESC")), Config.FuncaoAuditoria);
                p("   últimas " + r.Count + " linhas da AUD da função " + Config.FuncaoAuditoria + ":");
                foreach (var x in r) p("      " + U.Cortar(string.Join(" | ", x.Where(kv => kv.Value != null && U.Sv(kv.Value) != "").Select(kv => kv.Key + "=" + U.Repr(kv.Value))), 600));
                if (m != null)
                {
                    var textos = smart.Colunas("aud").Where(c => Tipos.Textos.Contains(c.Tipo)).Select(c => c.Nome).ToList();
                    if (textos.Count > 0)
                    {
                        var ps = new List<object>();
                        string w = string.Join(" OR ", textos.Select(c => { ps.Add(m.Chave); ps.Add(m.Chave + ".%"); return "[" + c + "] = ? OR [" + c + "] LIKE ?"; }));
                        if (pk.Count == 2)
                        {
                            // a AUD da produção tem milhões de linhas: procura só nas ~300 mil mais novas, pela chave
                            string s_ = pk.FirstOrDefault(c => c.Contains("serie")) ?? pk[0];
                            string n_ = pk.First(c => c != s_);
                            object sr = Auditoria.SerieRecente(smart, s_, n_);
                            object mxn = sr == null ? null : smart.Valor("SELECT MAX([" + n_ + "]) AS mx FROM [aud] WHERE [" + s_ + "] = ?", sr);
                            if (mxn != null)
                            {
                                w = "[" + s_ + "] = ? AND [" + n_ + "] > ? AND (" + w + ")";
                                ps.InsertRange(0, new object[] { sr, U.Int(mxn) - 300000 });
                            }
                        }
                        var rm = smart.Linhas("SELECT TOP 80 * FROM [aud] WHERE " + w, ps.ToArray());
                        p("   linhas da AUD que citam o compromisso-modelo " + m.Chave + " (lançado pela tela): " + rm.Count);
                        foreach (var x in rm) p("      " + U.Cortar(string.Join(" | ", x.Where(kv => kv.Value != null && U.Sv(kv.Value) != "").Select(kv => kv.Key + "=" + U.Repr(kv.Value))), 600));
                    }
                }
            };
            secao("Auditoria (AUD)", () =>
            {
                Auditoria a;
                try { a = new Auditoria(smart, Config.FuncaoAuditoria, Config.BancoPermitido, m != null ? m.Chave : null); }
                catch (Erro) { smart.Rollback(); audCru(); throw; }
                p("   " + a.Descricao);
                if (m != null && a.Ativo) p("   linhas da AUD do compromisso-modelo " + m.Chave + ": " + a.LinhasDoModelo.Count);
                foreach (var x in a.LinhasDoModelo.Take(10)) p("      " + U.Cortar(L(x), 500));
                if (a.Ativo)
                {
                    p("   índices da AUD: " + string.Join(" ", smart.Indices("aud").Select(ix => "[" + string.Join(", ", ix) + "]")) +
                      " (sem índice pela função, a leitura é feita por janelas)");
                    foreach (var nv in a.Niveis)
                        foreach (var v in nv.Value)
                            p("   nível " + nv.Key + (v.Col != null ? " [" + v.Col + "=" + U.Py(v.Val) + "]" : "") + ": " +
                              string.Join("; ", v.Pol.Select(kv => kv.Key + "=" + kv.Value.Descrever())));
                    if (a.FormatoPixeon) foreach (var x in a.DescreverPixeon()) p("   " + x);
                    else p("   marca de origem vai em: " + (a.ColMarca ?? "nenhuma coluna de texto (fica só no lancados_smart.json)"));
                    foreach (var x in a.Amostra.Take(4)) p("   exemplo da tela: " + U.Cortar(L(x), 500));
                    if (a.Contador != null) p("   chave " + a.Contador + " não é IDENTITY: precisa de Config.Contadores[\"aud\"]" +
                                             (Config.Contadores.ContainsKey("aud") && Config.Contadores["aud"] != null ? " (está " + Config.Contadores["aud"] + ")" : ""));
                }
                foreach (var x in a.Avisos) p("   aviso: " + x);
            });
            secao("Anexo do PDF (IMG/IMG_CPG)", () =>
            {
                var a = new Anexo(smart, ini);
                p("   " + a.Descricao + "; nome com extensão=" + a.NomeComExt + "; extensão maiúscula=" + a.ExtMaiuscula);
                if (a.Guarda == "pasta") p("   nome do arquivo na pasta: " + a.Padrao.Item1 + "; escrita permitida: " + a.PodeEscrever());
                p("   img: " + string.Join("; ", a.PolImg.Select(kv => kv.Key + "=" + kv.Value.Descrever())));
                p("   img_cpg: " + string.Join("; ", a.PolIc.Select(kv => kv.Key + "=" + kv.Value.Descrever())));
                foreach (var x in a.Avisos) p("   aviso: " + x);
            });
            secao("Credores", () =>
            {
                var c = new Credores(smart, serieMin);
                p("   " + c.PorCnpj.Values.Sum(v => v.Count) + " empresas com CNPJ; colunas de retenção vigiadas: " +
                  (c.ColsImposto.Count > 0 ? string.Join(", ", c.ColsImposto) : "nenhuma"));
                if (m != null)
                {
                    var cred = c.Buscar(U.G(m.Cpg, "cpg_cic_rg"));
                    p("   teste com o CNPJ do modelo: " + (cred == null ? "None" : "cod " + U.Py(cred.Cod) + ", cods [" + string.Join(", ", cred.Cods.Select(U.Py)) +
                      "], razão " + cred.Razao + ", fnes [" + string.Join(", ", cred.Fnes) + "], cct " + U.Py(cred.Cct)));
                    if (cred != null)
                    {
                        var ret = c.Retencoes(cred);
                        var h = c.HistoricoRetencao(cred.Cods);
                        p("   retenções no cadastro do credor do modelo: percentuais " + (ret.Item1.Count > 0 ? string.Join(", ", ret.Item1) : "nenhum") +
                          "; indicadores " + (ret.Item2.Count > 0 ? string.Join(", ", ret.Item2) : "nenhum") + "; histórico: " + h.Item1 +
                          " compromissos, " + h.Item2 + " parcela(s) com imposto retido -> " +
                          (ret.Item1.Count > 0 || (ret.Item2.Count > 0 && (h.Item1 == 0 || h.Item2 > 0)) ? "notas desse fornecedor são PULADAS" : "notas seguem (com aviso)"));
                    }
                }
                p("   Estoque (nfe): " + (smart.ExisteTabela("nfe") ? "conferido pela nfe_fne_cod" : "tabela NFE não existe") + "; emp_fne_cod " +
                  (c.ColFne != null ? "existe" : "NÃO existe"));
            });
            secao("Orçamento (ORC)", () =>
            {
                if (!smart.ExisteTabela("orc")) { p("   tabela ORC não existe"); return; }
                p("   ORC (orçamento apurado): colunas " + string.Join(", ", smart.Nomes("orc")));
                p("   o programa não calcula o limite; com T_LIM_ORC=S a planilha pede a conferência (ORÇAMENTO OK)");
            });
            secao("Bloqueio de vencimento", () => p("   " + new BloqueioVencimento(smart).Descricao));
            secao("Triggers (rodam também nos INSERTs do programa)", () =>
            {
                foreach (var t in new[] { "cpg", "ipg", "mcc", "img", "img_cpg", "aud", "cnt" })
                    if (smart.ExisteTabela(t))
                    {
                        var nomes = smart.Linhas("SELECT name FROM sys.triggers WHERE parent_id = OBJECT_ID(?)", t).Select(r => U.Sv(r["name"])).ToList();
                        p("   " + t + ": " + (nomes.Count > 0 ? string.Join(", ", nomes) : "nenhum"));
                    }
            });
            smart.Rollback();
            string arq = Path.Combine(Programa.Pasta, "inspecao_smart_" + DateTime.Now.ToString("yyyyMMdd_HHmm", U.Inv) + ".txt");
            File.WriteAllText(arq, string.Join("\n", saida), new UTF8Encoding(false));
            Console.WriteLine("\nSalvo em " + arq);
        }
    }
}
namespace SmartCpg
{
    // ================================================================ DANFE simplificado (PDF) gerado do XML
    // Só para as notas que vieram sem PDF: um resumo da NF-e autorizada (emitente, destinatário,
    // chave com código de barras, protocolo, itens e totais). Não é o DANFE no layout oficial.
    static class Danfe
    {
        static readonly string[] Code128 = { "11011001100","11001101100","11001100110","10010011000","10010001100","10001001100","10011001000","10011000100","10001100100","11001001000","11001000100","11000100100","10110011100","10011011100","10011001110","10111001100","10011101100","10011100110","11001110010","11001011100","11001001110","11011100100","11001110100","11101101110","11101001100","11100101100","11100100110","11101100100","11100110100","11100110010","11011011000","11011000110","11000110110","10100011000","10001011000","10001000110","10110001000","10001101000","10001100010","11010001000","11000101000","11000100010","10110111000","10110001110","10001101110","10111011000","10111000110","10001110110","11101110110","11010001110","11000101110","11011101000","11011100010","11011101110","11101011000","11101000110","11100010110","11101101000","11101100010","11100011010","11101111010","11001000010","11110001010","10100110000","10100001100","10010110000","10010000110","10000101100","10000100110","10110010000","10110000100","10011010000","10011000010","10000110100","10000110010","11000010010","11001010000","11110111010","11000010100","10001111010","10100111100","10010111100","10010011110","10111100100","10011110100","10011110010","11110100100","11110010100","11110010010","11011011110","11011110110","11110110110","10101111000","10100011110","10001011110","10111101000","10111100010","11110101000","11110100010","10111011110","10111101110","11101011110","11110101110","11010000100","11010010000","11010011100" };
        const string Stop = "1100011101011";

        class Pagina { public StringBuilder S = new StringBuilder(); }

        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "")
            {
                if (c == '(' || c == ')' || c == '\\') sb.Append('\\').Append(c);
                else if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static string N(double v) { return v.ToString("0.##", U.Inv); }

        static void Texto(Pagina p, double x, double y, double tam, string s, bool negrito = false)
        {
            p.S.Append("BT /").Append(negrito ? "F2" : "F1").Append(' ').Append(N(tam)).Append(" Tf ").Append(N(x)).Append(' ').Append(N(y))
             .Append(" Td (").Append(Esc(s)).Append(") Tj ET\n");
        }

        static void Caixa(Pagina p, double x, double y, double w, double h)
        {
            p.S.Append(N(x)).Append(' ').Append(N(y)).Append(' ').Append(N(w)).Append(' ').Append(N(h)).Append(" re S\n");
        }

        static void Linha(Pagina p, double x1, double y1, double x2, double y2)
        {
            p.S.Append(N(x1)).Append(' ').Append(N(y1)).Append(" m ").Append(N(x2)).Append(' ').Append(N(y2)).Append(" l S\n");
        }

        static void Barras(Pagina p, double x, double y, double h, string digitos, double modulo)
        {
            var vals = new List<int> { 105 };
            for (int i = 0; i + 1 < digitos.Length; i += 2) vals.Add(int.Parse(digitos.Substring(i, 2)));
            int soma = 105;
            for (int i = 1; i < vals.Count; i++) soma += i * vals[i];
            vals.Add(soma % 103);
            string bits = string.Concat(vals.Select(v => Code128[v])) + Stop;
            for (int i = 0; i < bits.Length; i++)
            {
                if (bits[i] != '1') continue;
                int j = i;
                while (j < bits.Length && bits[j] == '1') j++;
                p.S.Append(N(x + i * modulo)).Append(' ').Append(N(y)).Append(' ').Append(N((j - i) * modulo)).Append(' ').Append(N(h)).Append(" re f\n");
                i = j - 1;
            }
        }

        static List<string> Quebrar(string s, int max)
        {
            var linhas = new List<string>();
            var atual = "";
            foreach (var w in (s ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string pedaco = w;
                while (pedaco.Length > max) { if (atual != "") { linhas.Add(atual); atual = ""; } linhas.Add(pedaco.Substring(0, max)); pedaco = pedaco.Substring(max); }
                if (atual.Length + pedaco.Length + 1 > max) { linhas.Add(atual); atual = pedaco; }
                else atual = atual == "" ? pedaco : atual + " " + pedaco;
            }
            if (atual != "") linhas.Add(atual);
            if (linhas.Count == 0) linhas.Add("");
            return linhas;
        }

        static string Moeda(string v) { double d; return double.TryParse(v, NumberStyles.Float, U.Inv, out d) ? d.ToString("N2", U.Br) : v; }

        static string Qtd(string v) { double d; return double.TryParse(v, NumberStyles.Float, U.Inv, out d) ? d.ToString("0.####", U.Br) : v; }

        static string DataBr(string iso)
        {
            if (string.IsNullOrEmpty(iso) || iso.Length < 10) return iso ?? "";
            string d = iso.Substring(8, 2) + "/" + iso.Substring(5, 2) + "/" + iso.Substring(0, 4);
            return iso.Length >= 16 ? d + " " + iso.Substring(11, 5) : d;
        }

        public static byte[] Gerar(byte[] xml)
        {
            var doc = NFe.Carregar(xml);
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("n", NFe.NsNfe);
            var inf = doc.SelectSingleNode("//n:infNFe", ns);
            if (inf == null) throw new FormatException("XML não é NF-e");
            Func<XmlNode, string, string> t = (e, xp) => { if (e == null) return ""; var x = e.SelectSingleNode(xp, ns); return x == null ? "" : x.InnerText.Trim(); };
            var ide = inf.SelectSingleNode("n:ide", ns); var emit = inf.SelectSingleNode("n:emit", ns); var dest = inf.SelectSingleNode("n:dest", ns);
            var tot = inf.SelectSingleNode("n:total/n:ICMSTot", ns); var prot = doc.SelectSingleNode("//n:protNFe/n:infProt", ns);
            var end = emit == null ? null : emit.SelectSingleNode("n:enderEmit", ns);
            var endD = dest == null ? null : dest.SelectSingleNode("n:enderDest", ns);
            string chave = t(prot, "n:chNFe");
            if (chave == "") chave = ((XmlElement)inf).GetAttribute("Id").Replace("NFe", "");
            string chaveFmt = string.Join(" ", Enumerable.Range(0, (chave.Length + 3) / 4).Select(i => chave.Substring(i * 4, Math.Min(4, chave.Length - i * 4))));
            string emissao = t(ide, "n:dhEmi"); if (emissao == "") emissao = t(ide, "n:dEmi");
            string cnpjE = t(emit, "n:CNPJ"); if (cnpjE == "") cnpjE = t(emit, "n:CPF");
            string cnpjD = t(dest, "n:CNPJ"); if (cnpjD == "") cnpjD = t(dest, "n:CPF");

            var paginas = new List<Pagina>();
            Pagina p = null;
            double y = 0;
            const double X0 = 28, W = 539;
            Action novaPagina = () =>
            {
                p = new Pagina();
                paginas.Add(p);
                p.S.Append("0.6 w\n");
                y = 814;
                Caixa(p, X0, 742, 330, 72);
                Texto(p, X0 + 6, 798, 10, U.Cortar(t(emit, "n:xNome"), 55), true);
                Texto(p, X0 + 6, 785, 8, U.Cortar(t(end, "n:xLgr") + ", " + t(end, "n:nro") + " " + t(end, "n:xCpl"), 75));
                Texto(p, X0 + 6, 775, 8, U.Cortar(t(end, "n:xBairro") + " - " + t(end, "n:xMun") + "/" + t(end, "n:UF") + " - CEP " + t(end, "n:CEP"), 75));
                Texto(p, X0 + 6, 765, 8, "CNPJ " + U.CnpjFormatado(cnpjE) + "   IE " + t(emit, "n:IE"));
                Texto(p, X0 + 6, 750, 7, "DANFE SIMPLIFICADO - resumo da NF-e gerado do XML (não é o layout oficial)");
                Caixa(p, X0 + 334, 742, W - 334, 72);
                Texto(p, X0 + 342, 798, 12, "DANFE", true);
                Texto(p, X0 + 342, 786, 7, "Documento auxiliar da NF-e");
                Texto(p, X0 + 342, 772, 9, "Nº " + t(ide, "n:nNF") + "   Série " + t(ide, "n:serie"), true);
                Texto(p, X0 + 342, 760, 8, (t(ide, "n:tpNF") == "1" ? "1 - SAÍDA" : "0 - ENTRADA") + "   Folha " + paginas.Count + "/{TOTAL}");
                Texto(p, X0 + 342, 748, 8, "Emissão " + DataBr(emissao));
                Caixa(p, X0, 690, W, 48);
                Barras(p, X0 + 8, 708, 26, chave.All(char.IsDigit) && chave.Length % 2 == 0 ? chave : "", 0.85);
                Texto(p, X0 + 8, 696, 8, "CHAVE DE ACESSO  " + chaveFmt, true);
                y = 686;
            };
            novaPagina();
            Caixa(p, X0, y - 34, W, 34);
            Texto(p, X0 + 6, y - 11, 7, "NATUREZA DA OPERAÇÃO");
            Texto(p, X0 + 6, y - 22, 9, U.Cortar(t(ide, "n:natOp"), 60));
            Texto(p, X0 + 300, y - 11, 7, "PROTOCOLO DE AUTORIZAÇÃO DE USO");
            Texto(p, X0 + 300, y - 22, 9, prot == null ? "(sem protocolo no XML)" : t(prot, "n:nProt") + " - " + DataBr(t(prot, "n:dhRecbto")) +
                                               " (cStat " + t(prot, "n:cStat") + ")");
            y -= 38;
            Caixa(p, X0, y - 44, W, 44);
            Texto(p, X0 + 6, y - 11, 7, "DESTINATÁRIO");
            Texto(p, X0 + 6, y - 22, 9, U.Cortar(t(dest, "n:xNome"), 70), true);
            Texto(p, X0 + 6, y - 33, 8, "CNPJ/CPF " + U.CnpjFormatado(cnpjD) + "   " + U.Cortar(t(endD, "n:xLgr") + ", " + t(endD, "n:nro") + " - " +
                                                     t(endD, "n:xMun") + "/" + t(endD, "n:UF"), 70));
            y -= 48;
            Caixa(p, X0, y - 34, W, 34);
            var totais = new[] { Tuple.Create("PRODUTOS", "n:vProd"), Tuple.Create("FRETE", "n:vFrete"), Tuple.Create("DESCONTO", "n:vDesc"),
                                 Tuple.Create("OUTRAS", "n:vOutro"), Tuple.Create("IPI", "n:vIPI"), Tuple.Create("ICMS", "n:vICMS"), Tuple.Create("TOTAL DA NOTA", "n:vNF") };
            double colw = W / totais.Length;
            for (int i = 0; i < totais.Length; i++)
            {
                Texto(p, X0 + 6 + i * colw, y - 11, 7, totais[i].Item1);
                Texto(p, X0 + 6 + i * colw, y - 25, 9, Moeda(t(tot, totais[i].Item2)), i == totais.Length - 1);
            }
            y -= 42;
            double[] cx = { X0, X0 + 52, X0 + 280, X0 + 322, X0 + 352, X0 + 378, X0 + 426, X0 + 481 };
            string[] cab = { "CÓDIGO", "DESCRIÇÃO", "NCM", "CFOP", "UN", "QTD", "V. UNIT.", "V. TOTAL" };
            Action cabecalho = () =>
            {
                Texto(p, X0 + 6, y - 9, 8, "DADOS DOS PRODUTOS", true);
                y -= 13;
                Linha(p, X0, y, X0 + W, y);
                for (int i = 0; i < cab.Length; i++) Texto(p, cx[i] + 3, y - 9, 7, cab[i], true);
                y -= 12;
                Linha(p, X0, y, X0 + W, y);
            };
            cabecalho();
            foreach (XmlNode det in inf.SelectNodes("n:det", ns))
            {
                var pr = det.SelectSingleNode("n:prod", ns);
                var desc = Quebrar(t(pr, "n:xProd"), 52);
                double alt = 10 * desc.Count + 3;
                if (y - alt < 90) { novaPagina(); cabecalho(); }
                Texto(p, cx[0] + 3, y - 9, 7, U.Cortar(t(pr, "n:cProd"), 12));
                for (int k = 0; k < desc.Count; k++) Texto(p, cx[1] + 3, y - 9 - 10 * k, 7, desc[k]);
                Texto(p, cx[2] + 3, y - 9, 7, t(pr, "n:NCM"));
                Texto(p, cx[3] + 3, y - 9, 7, t(pr, "n:CFOP"));
                Texto(p, cx[4] + 3, y - 9, 7, U.Cortar(t(pr, "n:uCom"), 6));
                Texto(p, cx[5] + 3, y - 9, 7, Qtd(t(pr, "n:qCom")));
                Texto(p, cx[6] + 3, y - 9, 7, Moeda(t(pr, "n:vUnCom")));
                Texto(p, cx[7] + 3, y - 9, 7, Moeda(t(pr, "n:vProd")));
                y -= alt;
                Linha(p, X0, y, X0 + W, y);
            }
            string adic = t(inf, "n:infAdic/n:infCpl");
            if (adic != "")
            {
                var l = Quebrar(adic, 120).Take(6).ToList();
                if (y - 14 - 9 * l.Count < 60) novaPagina();
                Texto(p, X0 + 6, y - 14, 7, "INFORMAÇÕES COMPLEMENTARES", true);
                for (int k = 0; k < l.Count; k++) Texto(p, X0 + 6, y - 24 - 9 * k, 7, l[k]);
            }
            foreach (var pg in paginas)
                Texto(pg, X0, 40, 7, "Resumo gerado pelo SmartCpg a partir do XML autorizado. Consulte a autenticidade em www.nfe.fazenda.gov.br/portal com a chave acima.");
            return MontarPdf(paginas);
        }

        static byte[] MontarPdf(List<Pagina> paginas)
        {
            var enc = U.Cp1252();
            var objs = new List<byte[]>();
            int nPag = paginas.Count;
            // 1 catálogo, 2 páginas, 3 Helvetica, 4 Helvetica-Bold, depois (página, conteúdo) por página
            Func<string, byte[]> b = s => enc.GetBytes(s);
            objs.Add(b("<< /Type /Catalog /Pages 2 0 R >>"));
            objs.Add(b("<< /Type /Pages /Count " + nPag + " /Kids [" + string.Join(" ", Enumerable.Range(0, nPag).Select(i => (5 + 2 * i) + " 0 R")) + "] >>"));
            objs.Add(b("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
            objs.Add(b("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"));
            for (int i = 0; i < nPag; i++)
            {
                byte[] conteudo = enc.GetBytes(paginas[i].S.ToString().Replace("{TOTAL}", nPag.ToString(U.Inv)));
                objs.Add(b("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents " +
                           (6 + 2 * i) + " 0 R >>"));
                var ms0 = new MemoryStream();
                var cab = b("<< /Length " + conteudo.Length + " >>\nstream\n");
                ms0.Write(cab, 0, cab.Length); ms0.Write(conteudo, 0, conteudo.Length);
                var fim = b("\nendstream");
                ms0.Write(fim, 0, fim.Length);
                objs.Add(ms0.ToArray());
            }
            var ms = new MemoryStream();
            Action<byte[]> w = x => ms.Write(x, 0, x.Length);
            w(b("%PDF-1.4\n%âãÏÓ\n"));
            var offs = new List<long>();
            for (int i = 0; i < objs.Count; i++)
            {
                offs.Add(ms.Position);
                w(b((i + 1) + " 0 obj\n")); w(objs[i]); w(b("\nendobj\n"));
            }
            long xref = ms.Position;
            var sb = new StringBuilder();
            sb.Append("xref\n0 ").Append(objs.Count + 1).Append("\n0000000000 65535 f \n");
            foreach (var o in offs) sb.Append(o.ToString("0000000000")).Append(" 00000 n \n");
            sb.Append("trailer\n<< /Size ").Append(objs.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
            w(b(sb.ToString()));
            return ms.ToArray();
        }
    }
}
﻿namespace SmartCpg
{
    // ===================================================================================
    // Cadastro automático de fornecedor (EMP) a partir do CNPJ, com os dados da Receita
    // Federal pelo ReceitaWS. Preenche SÓ o que aparece na tela de Empresas (CADGF) de um
    // cadastro mínimo (ex.: 1924 - 1 OFICIO DE NOTAS BARREIRAS, 23/11/2026):
    //   Cód., Nome Fantasia, Razão Social, Status Ativa, Número (CNPJ, J), INSS/IRRF/ISS = 0,
    //   Reter IR e PCC = S, Escopo ISS = Ambos.
    // O resto fica com o padrão do banco (DEFAULT), como a tela faz (ela só manda no INSERT
    // as colunas preenchidas). A inclusão é auditada na AUD igual à tela, quando a tela audita.
    // ===================================================================================
    static class Receita
    {
        public static string Base
        {
            get
            {
                string b = Environment.GetEnvironmentVariable("RECEITAWS_BASE");
                return string.IsNullOrEmpty(b) ? "https://www.receitaws.com.br/v1/cnpj/" : b.TrimEnd('/') + "/";
            }
        }

        // plano grátis: 3 consultas por minuto
        public static int IntervaloSegundos = Environment.GetEnvironmentVariable("RECEITAWS_BASE") != null ? 0 : 21;
        static DateTime ultima = DateTime.MinValue;
        static System.Net.Http.HttpClient http;

        public static string BaseBrasilApi
        {
            get
            {
                string b = Environment.GetEnvironmentVariable("BRASILAPI_BASE");
                return string.IsNullOrEmpty(b) ? "https://brasilapi.com.br/api/cnpj/v1/" : b.TrimEnd('/') + "/";
            }
        }

        // Primeiro a BrasilAPI (grátis, sem a espera de 21 s); se ela falhar, a ReceitaWS.
        // Devolve no formato da ReceitaWS: nome, fantasia, situacao, uf, municipio.
        public static Linha Consultar(string cnpj)
        {
            string d = U.Digitos(cnpj);
            if (d.Length != 14) throw new Pular("CNPJ " + cnpj + " inválido (precisa de 14 dígitos)");
            if (http == null) { http = new System.Net.Http.HttpClient(); http.Timeout = TimeSpan.FromSeconds(40); }
            string motivoBrasil;
            try
            {
                var r = http.GetAsync(BaseBrasilApi + d).Result;
                string corpo = r.Content.ReadAsStringAsync().Result;
                if (r.IsSuccessStatusCode)
                {
                    var j = U.D(Json.Ler(corpo));
                    if (U.T(U.G(j, "razao_social")) != "")
                        return new Linha {
                            { "status", "OK" }, { "fonte", "BrasilAPI" },
                            { "nome", U.Sv(U.G(j, "razao_social")) }, { "fantasia", U.Sv(U.G(j, "nome_fantasia")) ?? "" },
                            { "situacao", U.Sv(U.G(j, "descricao_situacao_cadastral")) ?? "" },
                            { "uf", U.Sv(U.G(j, "uf")) ?? "" }, { "municipio", U.Sv(U.G(j, "municipio")) ?? "" } };
                    motivoBrasil = "resposta sem razão social";
                }
                else motivoBrasil = "HTTP " + (int)r.StatusCode;
            }
            catch (Exception e) { motivoBrasil = (e.GetBaseException()).Message; }
            Console.WriteLine("      BrasilAPI não respondeu (" + motivoBrasil + "); tentando a ReceitaWS...");
            return ConsultarReceitaWs(d);
        }

        static Linha ConsultarReceitaWs(string d)
        {
            for (int tentativa = 1; ; tentativa++)
            {
                double falta = IntervaloSegundos - (DateTime.Now - ultima).TotalSeconds;
                if (falta > 0)
                {
                    Console.WriteLine("      aguardando " + Math.Ceiling(falta) + "s (ReceitaWS grátis: 3 consultas por minuto)...");
                    System.Threading.Thread.Sleep(TimeSpan.FromSeconds(falta));
                }
                ultima = DateTime.Now;
                System.Net.Http.HttpResponseMessage r;
                string corpo;
                try
                {
                    r = http.GetAsync(Base + d).Result;
                    corpo = r.Content.ReadAsStringAsync().Result;
                }
                catch (Exception e)
                {
                    var ex = e is AggregateException && e.InnerException != null ? e.InnerException : e;
                    if (tentativa < 3) { Console.WriteLine("      ReceitaWS não respondeu (" + ex.Message + "); tentando de novo..."); continue; }
                    throw new Pular("ReceitaWS não respondeu: " + ex.Message);
                }
                if ((int)r.StatusCode == 429 || (int)r.StatusCode == 504)
                {
                    if (tentativa < 4) { Console.WriteLine("      ReceitaWS pediu para esperar (HTTP " + (int)r.StatusCode + ")..."); ultima = DateTime.Now.AddSeconds(30); continue; }
                    throw new Pular("ReceitaWS: limite de consultas; tente de novo em alguns minutos");
                }
                if (!r.IsSuccessStatusCode) throw new Pular("ReceitaWS respondeu HTTP " + (int)r.StatusCode);
                Linha j;
                try { j = U.D(Json.Ler(corpo)); }
                catch { throw new Pular("ReceitaWS devolveu algo que não é JSON"); }
                if (U.T(U.G(j, "status")).ToUpperInvariant() == "ERROR")
                    throw new Pular("ReceitaWS: " + U.T(U.G(j, "message")));
                j["fonte"] = "ReceitaWS";
                return j;
            }
        }
    }

    static class CadastroEmp
    {
        public static string Registro { get { return Path.Combine(Programa.Pasta, "emp_criadas.json"); } }

        public static Linha CarregarRegistro()
        {
            try { if (File.Exists(Registro)) return U.D(Json.LerArquivo(Registro)); } catch { }
            return new Linha();
        }

        // Fornecedor cadastrado pelo programa (para a regra de retenção não barrar a 1ª nota).
        public static bool CriadoPeloPrograma(IEnumerable<object> empCods)
        {
            var r = CarregarRegistro();
            var cods = new HashSet<string>(empCods.Select(U.TxtS));
            return r.Values.Any(v => cods.Contains(U.TxtS(U.G(U.D(v), "emp_cod"))));
        }

        static string Limpo(string s, int max)
        {
            s = Regex.Replace((s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '), @"\s+", " ").Trim().ToUpperInvariant();
            return s.Length > max ? s.Substring(0, max).TrimEnd() : s;
        }

        static int Limite(Smart smart, string col, int dw)
        {
            var c = smart.Coluna("emp", col);
            if (c == null) return dw;
            return c.Limite > 0 ? Math.Min(dw, c.Limite) : dw;
        }

        // Linha da EMP com o que a tela mostra num cadastro mínimo. emp_cod fica de fora (contador).
        public static Linha Montar(Smart smart, Linha rf, string cnpj)
        {
            string razaoCompleta = U.Sv(U.G(rf, "nome")) ?? "";
            string fantasia = U.Sv(U.G(rf, "fantasia")) ?? "";
            if (fantasia.Trim() == "" || fantasia.Trim().Trim('*') == "") fantasia = razaoCompleta;
            int limRaz = Limite(smart, "emp_raz_soc", 40), limFan = Limite(smart, "emp_nome_fantasia", 40);
            var l = new Linha();
            Action<string, object> por = (c, v) => { if (smart.TemColuna("emp", c)) l[c] = v; };
            por("emp_nome_fantasia", Limpo(fantasia, limFan));
            por("emp_raz_soc", Limpo(razaoCompleta, limRaz));
            por("emp_cgc", U.Digitos(cnpj));
            por("emp_fis_jur", "J");
            por("emp_status", "A");
            por("emp_iss_padrao", 0m);
            por("emp_inss_padrao", 0m);
            por("emp_irrf_padrao", 0m);
            por("emp_ind_irrf_ret", "S");
            por("emp_ind_pcc_ret", "S");
            por("emp_iss_escopo", "T");
            // razão social maior que o campo (40): a completa vai em "Raz Soc Completa"
            if (Limpo(razaoCompleta, 1000).Length > limRaz) por("emp_raz_soc_extendida", Limpo(razaoCompleta, Limite(smart, "emp_raz_soc_extendida", 255)));
            // obrigatórias sem DEFAULT no banco que não estão na tela: o valor mais comum nos cadastros recentes
            foreach (var c in smart.Colunas("emp"))
            {
                if (l.ContainsKey(c.Nome) || c.Nome == "emp_cod" || c.Nulo || c.TemDefault || c.Identidade || c.Pular) continue;
                var v = smart.Linhas("SELECT TOP 1 [" + c.Nome + "] AS v, COUNT(*) AS qt FROM (SELECT TOP 200 [" + c.Nome + "] FROM emp ORDER BY emp_cod DESC) x " +
                                     "GROUP BY [" + c.Nome + "] ORDER BY COUNT(*) DESC");
                if (v.Count == 0 || U.G(v[0], "v") == null)
                    throw new Erro("EMP." + c.Nome + " é obrigatória, não tem padrão no banco e não sei o valor: cadastre pela tela.");
                l[c.Nome] = v[0]["v"];
            }
            return l;
        }

        // Numeração do emp_cod: contador CNT EMP (se houver) ou o maior + 1.
        public static long ProximoCodigo(Smart smart, bool gravar)
        {
            object mx = smart.Valor("SELECT MAX(emp_cod) AS mx FROM emp");
            long maior = mx == null ? 0 : U.Int(mx);
            if (Config.Contadores.ContainsKey("emp.emp_cod"))
                return Banco.ProximoNumero(smart, Config.Contadores["emp.emp_cod"], "emp", "emp_cod", Banco.Filtros(), gravar);
            if (smart.ExisteTabela("cnt"))
            {
                var cnt = smart.Linhas("SELECT cnt_serie AS serie, cnt_num AS num FROM cnt WHERE cnt_tipo = 'EMP'");
                var perto = cnt.Where(c => U.G(c, "num") != null && Math.Abs(U.Int(c["num"]) - maior) <= 50).ToList();
                if (perto.Count > 0)
                    return Banco.ProximoNumero(smart, new RegraContador("EMP", perto[0]["serie"]), "emp", "emp_cod", Banco.Filtros(), gravar);
            }
            return maior + 1;
        }

        // A tela de Empresas audita a inclusão? Procura nas auditorias recentes um INSERT na EMP
        // para saber a função (PAD) e o formato. Sem isso, cadastra sem AUD (com aviso).
        public static int? FuncaoAuditoria(Smart smart)
        {
            if (Config.FuncaoAuditoriaEmp.HasValue) return Config.FuncaoAuditoriaEmp.Value > 0 ? Config.FuncaoAuditoriaEmp : null;
            if (!smart.ExisteTabela("aud") || !smart.TemColuna("aud", "aud_sqlsyntax")) return null;
            object sr = Auditoria.SerieRecente(smart, "aud_serie", "aud_num");
            if (sr == null) return null;
            object mx = smart.Valor("SELECT MAX(aud_num) AS mx FROM aud WHERE aud_serie = ?", sr);
            if (mx == null) return null;
            var r = smart.Linhas("SELECT TOP 1 aud_pad_num AS pad FROM aud WHERE aud_serie = ? AND aud_num > ? AND aud_tipo = 'I' " +
                                 "AND aud_sqlsyntax LIKE 'INSERT INTO emp %' ORDER BY aud_num DESC", sr, U.Int(mx) - 300000);
            return r.Count > 0 && U.G(r[0], "pad") != null ? (int?)U.Int(r[0]["pad"]) : null;
        }

        // --cadastrar-cnpj: consulta a Receita, monta e (com --gravar) inclui na EMP + AUD.
        public static int Rodar(Args a)
        {
            int criados = 0;
            var cnpjs = (a.CadastrarCnpj ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(U.Digitos).Where(x => x != "").Distinct().ToList();
            if (cnpjs.Count == 0) throw new Sair("--cadastrar-cnpj precisa de pelo menos um CNPJ");
            var smart = Banco.Conectar();
            var registro = CarregarRegistro();
            try
            {
                string usuario = Regras.ValidarUsuario(smart, a.Usuario);
                int? pad = FuncaoAuditoria(smart);
                Auditoria aud = pad.HasValue ? new Auditoria(smart, pad.Value, Config.BancoPermitido) : null;
                Console.WriteLine(a.GravarCadastro ? "== Cadastro de fornecedores (GRAVANDO na EMP) ==" : "== Cadastro de fornecedores (simulação: nada é gravado) ==");
                Console.WriteLine("   auditoria: " + (aud == null ? "não achei inclusão de empresa auditada pela tela; o cadastro vai sem linha na AUD"
                                                                 : aud.Ativo ? "AUD função " + pad + " (" + (aud.FormatoPixeon ? "formato da tela" : "formato antigo") + ")"
                                                                             : "função " + pad + ": " + aud.Descricao));
                foreach (var cnpj in cnpjs)
                {
                    string rot = ItemConfCnpj(cnpj);
                    try
                    {
                        var ja = smart.Linhas("SELECT emp_cod AS cod, emp_cgc AS cgc FROM emp WHERE emp_cgc IS NOT NULL");
                        var achado = ja.FirstOrDefault(e => U.Digitos(e["cgc"]) == cnpj);
                        if (achado != null) throw new Pular("já cadastrado no Smart (emp_cod " + U.Py(achado["cod"]) + ")");
                        Console.WriteLine("   " + rot + ": consultando o CNPJ...");
                        var rf = Receita.Consultar(cnpj);
                        string situacao = U.T(U.G(rf, "situacao")).ToUpperInvariant();
                        if (situacao != "ATIVA") throw new Pular("situação na Receita: " + (situacao == "" ? "?" : situacao) + " (só cadastro empresa ATIVA)");
                        var linha = Montar(smart, rf, cnpj);
                        long cod = ProximoCodigo(smart, a.GravarCadastro);
                        linha["emp_cod"] = cod;
                        var problemas = Banco.ValidarLinha(smart, "emp", linha);
                        if (problemas.Count > 0) throw new Erro("EMP: " + string.Join("; ", problemas));
                        var auds = aud != null && aud.Ativo && aud.FormatoPixeon
                            ? aud.LinhasPixeon(new[] { new KeyValuePair<string, Linha>("emp", linha) }, usuario) : new List<Linha>();
                        string desc = "emp_cod " + cod + " | " + U.Py(linha["emp_raz_soc"]) + " | fantasia " + U.Py(linha["emp_nome_fantasia"]) +
                                      " | " + U.T(U.G(rf, "municipio")) + "/" + U.T(U.G(rf, "uf")) + " (" + U.T(U.G(rf, "fonte")) + ")";
                        if (!a.GravarCadastro)
                        {
                            foreach (var x in auds)
                            {
                                x["aud_num"] = Banco.ProximoNumero(smart, Config.Contadores["aud"], "aud", "aud_num", Banco.Filtros("aud_serie", x["aud_serie"]), false);
                                var pa = Banco.ValidarLinha(smart, "aud", x);
                                if (pa.Count > 0) throw new Erro("AUD: " + string.Join("; ", pa));
                            }
                            Console.WriteLine("   OK     " + rot + " -> seria cadastrado: " + desc);
                            continue;
                        }
                        smart.Inserir("emp", linha);
                        foreach (var x in auds)
                        {
                            x["aud_num"] = Banco.ProximoNumero(smart, Config.Contadores["aud"], "aud", "aud_num", Banco.Filtros("aud_serie", x["aud_serie"]), true);
                            smart.Inserir("aud", x);
                        }
                        smart.Commit();
                        registro[cnpj] = new Linha { { "emp_cod", cod }, { "razao", linha["emp_raz_soc"] }, { "quando", DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", U.Inv) },
                                                     { "usuario_smart", usuario }, { "banco", Config.BancoPermitido }, { "receita_situacao", situacao } };
                        Json.Gravar(Registro, registro);
                        Console.WriteLine("   CADASTRADO " + rot + " -> " + desc);
                        criados++;
                    }
                    catch (Exception e)
                    {
                        if (e is Sair) throw;
                        smart.Rollback();
                        Console.WriteLine("   " + (e is Pular ? "PULADO" : "ERRO") + "  " + rot + ": " + e.Message);
                    }
                }
            }
            finally { smart.Fechar(); }
            if (a.GravarCadastro && !a.RodarTudo) Console.WriteLine("\nBusque as notas de novo para lançar as destes fornecedores.");
            return criados;
        }

        static string ItemConfCnpj(string c)
        {
            c = U.Digitos(c);
            return c.Length == 14 ? c.Substring(0, 2) + "." + c.Substring(2, 3) + "." + c.Substring(5, 3) + "/" + c.Substring(8, 4) + "-" + c.Substring(12) : c;
        }
    }
}
﻿namespace SmartCpg
{
    // ===================================================================================
    // --rodar-tudo: o serviço inteiro de uma vez, sem planilha no meio:
    //   1. baixa as notas do Mercado Livre do período (ou usa o último download / --compras)
    //   2. confere no Smart o que já foi lançado
    //   3. cadastra pela Receita os fornecedores que faltam e confere de novo
    //   4. lança no Smart todas as notas PRONTAS
    // Cada etapa pode ser desligada (--sem-baixar, --sem-cadastrar, --sem-lancar).
    // As travas continuam as mesmas: só PRONTA é lançada; o resto fica no relatório com o motivo.
    // ===================================================================================
    static class Tudo
    {
        static string UltimoCompras()
        {
            string notas = Path.Combine(Programa.Pasta, "notas_ml");
            if (!Directory.Exists(notas)) return null;
            return Directory.GetDirectories(notas).Select(d => Path.Combine(d, "compras.json")).Where(File.Exists)
                            .OrderBy(File.GetLastWriteTimeUtc).LastOrDefault();
        }

        static HashSet<string> Conferencias()
        {
            return new HashSet<string>(Directory.GetFiles(Programa.Pasta, "conferencia_*.xlsx"));
        }

        // Roda a conferência (simulação) e devolve a planilha nova (com o .json ao lado).
        static string Conferir(Args a)
        {
            var inicio = DateTime.UtcNow.AddSeconds(-1);
            Programa.SimularPublico(a);
            var nova = Conferencias().Where(f => File.GetLastWriteTimeUtc(f) >= inicio)
                                     .OrderBy(File.GetLastWriteTimeUtc).ThenBy(f => f, StringComparer.Ordinal).LastOrDefault();
            if (nova == null) throw new Sair("A conferência não gerou planilha (nenhuma nota no período?). Nada foi lançado.");
            return nova;
        }

        static Linha Itens(string xlsx)
        {
            return U.D(U.G(U.D(Json.LerArquivo(Path.ChangeExtension(xlsx, ".json"))), "itens"));
        }

        static string CnpjEmitente(Linha it)
        {
            var emit = U.D(U.G(U.D(U.G(U.D(U.G(it, "item")), "nota")), "emitente"));
            return U.Digitos(U.G(emit, "cnpj"));
        }

        static string Motivo(Linha it) { return U.T(U.G(U.D(U.G(it, "linha")), "motivo")); }

        public static void Rodar(Args a)
        {
            string periodo = a.De != null || a.Ate != null ? (a.De ?? "...") + " a " + (a.Ate ?? "hoje") : "últimos " + a.Dias + " dias";
            Console.WriteLine("==== RODAR TUDO (" + periodo + "): " +
                              string.Join(", ", new[] { a.TudoBaixar ? "baixar" : null, "conferir", a.TudoCadastrar ? "cadastrar fornecedores" : null,
                                                        a.TudoLancar ? "lançar" : null }.Where(x => x != null)) + " ====");
            // 1. notas
            if (a.Compras == null && a.Xmls == null)
            {
                if (a.TudoBaixar) a.Compras = Programa.BaixarPublico(a);
                else
                {
                    a.Compras = UltimoCompras();
                    if (a.Compras == null) throw new Sair("Não há notas baixadas ainda: marque \"Baixar as notas do Mercado Livre\".");
                    Console.WriteLine("== Usando as notas já baixadas: " + a.Compras);
                }
            }
            // a partir daqui as notas vêm do compras.json, filtradas pelo período (não baixa de novo)

            // 2. conferir
            Console.WriteLine("\n==== Conferindo no Smart ====");
            string conf = Conferir(a);
            int criados = 0;

            // 3. fornecedores sem cadastro
            if (a.TudoCadastrar)
            {
                var itens = Itens(conf);
                var cnpjs = itens.Values.Select(U.D).Where(it => Motivo(it).Contains("não cadastrado no Smart"))
                                 .Select(CnpjEmitente).Where(c => c.Length == 14).Distinct().ToList();
                if (cnpjs.Count > 0)
                {
                    Console.WriteLine("\n==== Cadastrando " + cnpjs.Count + " fornecedor(es) pela Receita ====");
                    a.CadastrarCnpj = string.Join(",", cnpjs);
                    a.GravarCadastro = true;
                    criados = CadastroEmp.Rodar(a);
                    if (criados > 0)
                    {
                        Console.WriteLine("\n==== Conferindo de novo com os fornecedores novos ====");
                        conf = Conferir(a);
                    }
                }
                else Console.WriteLine("\n   nenhum fornecedor faltando no Smart");
            }

            // 4. lançar
            var finais = Itens(conf);
            var todasProntas = finais.Where(kv => U.T(U.G(U.D(kv.Value), "situacao")) == "PRONTA").ToList();
            // CFO não identificada pela descrição (nem pela IA): não lança sozinho, fica para conferir
            var conferirCfo = todasProntas.Where(kv => U.T(U.G(U.D(U.G(U.D(kv.Value), "linha")), "conferir_cfo")) != "").Select(kv => kv.Key).ToList();
            var prontas = todasProntas.Select(kv => kv.Key).Where(k => !conferirCfo.Contains(k)).ToList();
            if (conferirCfo.Count > 0)
                Console.WriteLine("\n   " + conferirCfo.Count + " nota(s) com a CFO para conferir (não lanço sozinho): " + string.Join(", ", conferirCfo));
            int jaNoSmart = finais.Values.Select(U.D).Count(it => Motivo(it).StartsWith("NF já lançada") || Motivo(it).StartsWith("já lançada pelo script"));
            int lancadas = 0;
            if (a.TudoLancar && prontas.Count > 0)
            {
                Console.WriteLine("\n==== Lançando " + prontas.Count + " nota(s) no Smart ====");
                a.Conferencia = conf;
                a.Confirmar = prontas;
                a.Gravar = true;
                Programa.GravarPublico(a);
                lancadas = Programa.UltimasGravadas;
            }
            else if (a.TudoLancar) Console.WriteLine("\n   nenhuma nota pronta para lançar");

            Console.WriteLine("\n==== FIM ====");
            Console.WriteLine("   notas no período: " + finais.Count + " | já estavam no Smart: " + jaNoSmart + " | fornecedores cadastrados: " + criados +
                              " | " + (a.TudoLancar ? "lançadas agora: " + lancadas + " de " + prontas.Count : "prontas para lançar: " + prontas.Count) +
                              " | CFO para conferir: " + conferirCfo.Count +
                              " | resto (lançar à mão): " + (finais.Count - jaNoSmart - prontas.Count - conferirCfo.Count));
            Console.WriteLine("   conferência: " + conf);
        }
    }
}
namespace SmartCpg
{
    // ===================================================================================
    // Classificação (CFO) pela DESCRIÇÃO dos produtos da nota, sem IA.
    // Antes, sem IA, toda nota ia com a CFO do modelo (161 MAT/MED), até SSD e monitor.
    // Agora: palavra da descrição -> grupo -> a CFO do Smart cujo nome bate com o grupo.
    //   (ou o código fixado em "regras_cfo": {"INFORMATICA": "180", ...} no SmartCpg.config.json)
    // Se nenhuma palavra bate, fica a CFO do modelo, mas a nota NÃO é lançada sozinha:
    // vai para "conferir a CFO" (aba Conferir e lançar à mão).
    // ===================================================================================
    static class RegrasCfo
    {
        public class Grupo
        {
            public string Nome;
            public string[] Palavras;     // na descrição do produto (maiúsculas, sem acento)
            public string[] NomesCfo;     // pedaços do nome da CFO no Smart, em ordem de preferência
        }

        // Ordem importa: material/equipamento médico primeiro ("MONITOR MULTIPARAMETRICO", "LAMPADA DE LARINGO").
        public static readonly List<Grupo> Grupos = new List<Grupo> {
            new Grupo { Nome = "EQUIP MEDICO", NomesCfo = new[] { "EQUIPAMENTOS MEDICO", "EQUIPAMENTO MEDICO", "EQUIP MED", "EQUIP. MED" },
                Palavras = new[] { "MULTIPARAMETRICO", "OXIMETRO", "ELETROCARDIOGRAFO", "ECG", "AUTOCLAVE", "DESFIBRILADOR", "ESFIGMOMANOMETRO",
                                   "ESTETOSCOPIO", "LARINGOSCOPIO", "ASPIRADOR CIRURGICO", "NEBULIZADOR", "BOMBA DE INFUSAO", "CARDIOVERSOR", "DOPPLER",
                                   "FOCO CIRURGICO", "BISTURI ELETRICO", "OTOSCOPIO", "OFTALMOSCOPIO", "BALANCA PEDIATRICA" } },
            new Grupo { Nome = "MAT MEDICO", NomesCfo = new[] { "MATERIAIS MEDICO", "MATERIAL MEDICO", "MAT MED", "MAT. MED", "MATERIAL HOSPITALAR" },
                Palavras = new[] { "LUVA", "SERINGA", "SONDA", "CATETER", "GAZE", "BOCAL", "EQUIPO", "AGULHA", "MASCARA CIRURGICA", "FIO GUIA",
                                   "INTUBACAO", "LARINGO", "GRAU CIRURGICO", "SELADORA", "ESPARADRAPO", "ATADURA", "COMPRESSA", "CURATIVO",
                                   "SCALP", "JELCO", "BISTURI", "LAMINA DE BISTURI", "FIO DE SUTURA", "SUTURA", "TUBO ENDOTRAQUEAL", "COLETOR",
                                   "ABAIXADOR DE LINGUA", "TOUCA DESCARTAVEL", "AVENTAL DESCARTAVEL", "PRO PE", "ELETRODO", "ENDOSCOPIA" } },
            new Grupo { Nome = "MEDICAMENTO", NomesCfo = new[] { "MEDICAMENTO" },
                Palavras = new[] { "COMPRIMIDO", "AMPOLA", "INJETAVEL", "XAROPE", "POMADA", "CAPSULA", "DIPIRONA", "SORO FISIOLOGICO" } },
            new Grupo { Nome = "SANEANTE", NomesCfo = new[] { "SANEANTE", "ANTISSEPTICO", "ANTI-SEPTICO" },
                Palavras = new[] { "ALCOOL", "CLOREXIDINA", "HIPOCLORITO", "QUATERNARIO", "DESINFETANTE HOSPITALAR", "ANTISSEPTICO", "SANITIZANTE" } },
            new Grupo { Nome = "INFORMATICA", NomesCfo = new[] { "INFORMATICA", "COMPUTADOR", "PERIFERICO", "PROCESSAMENTO DE DADOS", "TECNOLOGIA" },
                Palavras = new[] { "SSD", "HD EXTERNO", "HDD", "NVME", "MEMORIA RAM", "PENDRIVE", "PEN DRIVE", "HDMI", "DISPLAYPORT", "VGA", "USB",
                                   "TECLADO", "MOUSE", "NOTEBOOK", "COMPUTADOR", "MINI PC", "DESKTOP", "MONITOR", "WEBCAM", "MICROFONE", "HEADSET",
                                   "ROTEADOR", "SWITCH", "CABO DE REDE", "RJ45", "NOBREAK", "IMPRESSORA", "TONER", "CARTUCHO", "KINGSTON",
                                   "ADATA", "LENOVO", "SUPORTE MONITOR", "SUPORTE DE MONITOR", "CONVERSOR", "ADAPTADOR", "LEITOR DE CODIGO" } },
            new Grupo { Nome = "LIMPEZA", NomesCfo = new[] { "LIMPEZA", "HIGIENE" },
                Palavras = new[] { "PANO", "MICROFIBRA", "PERFEX", "DETERGENTE", "RODO", "VASSOURA", "SACO DE LIXO", "SACO PARA LIXO", "SACO LIXO",
                                   "PAPEL TOALHA", "PAPEL HIGIENICO", "ESPONJA", "SABAO", "SABONETE", "DESINFETANTE", "LIMPADOR", "MOP", "BALDE",
                                   "LIXEIRA", "AROMATIZANTE", "ODORIZADOR" } },
            new Grupo { Nome = "ESCRITORIO", NomesCfo = new[] { "EXPEDIENTE", "ESCRITORIO", "PAPELARIA" },
                Palavras = new[] { "ETIQUETA", "BOBINA TERMICA", "PAPEL A4", "SULFITE", "CANETA", "LAPIS", "GRAMPEADOR", "GRAMPO", "CLIPS",
                                   "ENVELOPE", "PASTA", "CADERNO", "PRANCHETA", "CARIMBO", "SACO PLASTICO A4", "FITA ADESIVA", "DUREX", "MARCA TEXTO",
                                   "CALCULADORA", "FITA METRICA" } },
            new Grupo { Nome = "EMBALAGEM", NomesCfo = new[] { "EMBALAGE", "DESCARTAVE", "LIMPEZA" },
                Palavras = new[] { "BOBINA PICOTADA", "SACO PICOTADO", "SACOS TRANSPARENTE", "SACO TRANSPARENTE", "EMBALAGEM", "PLASTICO FILME",
                                   "FILME PVC", "COPO DESCARTAVEL", "SACOLA" } },
            new Grupo { Nome = "COPA", NomesCfo = new[] { "COPA", "COZINHA", "GENEROS ALIMENTICIOS", "ALIMENTACAO" },
                Palavras = new[] { "CAFE", "ACUCAR", "ADOCANTE", "CHA", "COPO", "XICARA", "GARRAFA TERMICA", "TIMER", "COZINHA", "TALHER",
                                   "PRATO", "PANELA", "FILTRO DE CAFE", "CAFETEIRA", "MICROONDAS", "MICRO-ONDAS", "FRIGOBAR", "GELADEIRA" } },
            new Grupo { Nome = "MOVEIS", NomesCfo = new[] { "MOVEIS", "MOBILIARIO", "UTENSILIO" },
                Palavras = new[] { "CADEIRA", "MESA", "ARMARIO", "ESTANTE", "GAVETEIRO", "POLTRONA", "SOFA", "CESTA", "CESTINHA", "PRATELEIRA" } },
            new Grupo { Nome = "MANUTENCAO", NomesCfo = new[] { "MANUTENCAO PREDIAL", "MANUT PREDIAL", "INSTALAC", "MANUTENCAO E CONSERVACAO", "MANUTENCAO" },
                Palavras = new[] { "FITA VHB", "VHB", "CHAVE", "FERRAMENTA", "PARAFUSO", "BUCHA", "TOMADA", "INTERRUPTOR", "DISJUNTOR", "LAMPADA",
                                   "TINTA", "PINCEL", "ROLO", "CANO", "TORNEIRA", "REGISTRO", "MOTOR", "PORTAO", "FECHADURA", "CADEADO",
                                   "ABRASIVO", "LIXA", "BROCA", "SILICONE", "COLA", "CABO ELETRICO", "FIO ELETRICO", "EXTENSAO", "MEGAMAT",
                                   "HEXALOBULAR", "ALICATE", "MARTELO", "TRENA", "REATOR", "LED" } },
            new Grupo { Nome = "ENXOVAL", NomesCfo = new[] { "ENXOVA", "ROUPARIA", "ROUPA" },
                Palavras = new[] { "LENCOL", "TOALHA DE BANHO", "FRONHA", "COBERTOR", "UNIFORME", "JALECO", "PIJAMA", "CAMISOLA" } },
        };

        static string Norm(object s) { return " " + Regex.Replace(U.MaiusculoSemAcento(s), @"[^A-Z0-9]+", " ").Trim() + " "; }

        // CFO do Smart para um grupo (o nome da CFO contém um dos pedaços). Config "regras_cfo" manda.
        public static string CfoDoGrupo(Contexto ctx, Grupo g)
        {
            string fixo;
            if (Config.RegrasCfo.TryGetValue(g.Nome, out fixo)) return ctx.Cfos.ContainsKey(fixo) ? fixo : null;
            var validas = Config.LlmCfos.Count > 0 ? ctx.Cfos.Where(kv => Config.LlmCfos.Contains(kv.Key)).ToList() : ctx.Cfos.ToList();
            if (validas.Count == 0) validas = ctx.Cfos.ToList();
            foreach (var pedaco in g.NomesCfo)
            {
                string p = Norm(pedaco).Trim();
                var achou = validas.Where(kv => Norm(kv.Value.Nome).Contains(" " + p))
                                   .OrderBy(kv => kv.Value.Nome.Length).Select(kv => kv.Key).FirstOrDefault();
                if (achou != null) return achou;
            }
            return null;
        }

        static Tuple<Grupo, string> Achar(string texto)
        {
            string t = Norm(texto);
            foreach (var g in Grupos)
                foreach (var p in g.Palavras)
                    if (t.Contains(Norm(p))) return Tuple.Create(g, p);
            return null;
        }

        // Prefixo da Obs. sem IA: o da config, o mais usado no Smart para essa CFO, ou o nome cortado.
        public static string Prefixo(Contexto ctx, string cfo)
        {
            if (Config.LlmPrefixos.ContainsKey(cfo)) return U.MaiusculoSemAcento(Config.LlmPrefixos[cfo]);
            try
            {
                var r = ctx.Smart.Linhas(@"
                SELECT TOP 200 c.cpg_obs AS obs
                  FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
                 WHERE c.cpg_serie >= ? AND " + Banco.FiltroClassificacao(ctx.Smart) + @" AND m.mcc_cfo_cod = ?
                   AND c.cpg_obs LIKE '%-%COMPRA%'
                 ORDER BY c.cpg_serie DESC, c.cpg_num DESC", ctx.SerieMin, cfo);
                var contagem = r.Select(x => Regex.Split(U.MaiusculoSemAcento(x["obs"]), @"\s*-\s*COMPRA")[0].Trim())
                                .Where(pre => pre.Length >= 2 && pre.Length <= 25).ToList();
                if (contagem.Count > 0) return U.MaisComum(contagem).Key;
            }
            catch { }
            string nome = ctx.Cfos.ContainsKey(cfo) ? ctx.Cfos[cfo].Nome : "";
            return U.Cortar(Regex.Replace(U.MaiusculoSemAcento(nome), "^COMPRAS? (DE )?", ""), 20);
        }

        public static Linha Classificar(Contexto ctx, Linha nota)
        {
            var itens = U.L(U.G(nota, "itens"));
            var ordenados = itens.OrderByDescending(i => U.Dec0(U.G(i, "valor_total"))).ToList();
            Tuple<Grupo, string> achado = null;
            string cfo = null;
            // 1º o produto de maior valor; depois os outros
            foreach (var it in ordenados)
            {
                var a = Achar(U.Sv(U.G(it, "descricao")));
                if (a == null) continue;
                string c = CfoDoGrupo(ctx, a.Item1);
                if (c != null) { achado = a; cfo = c; break; }
            }
            string desc = ordenados.Count > 0 ? Regex.Split(U.MaiusculoSemAcento(U.G(ordenados[0], "descricao")), @"\s+-\s+|,")[0].Trim() : "";
            if (ordenados.Count > 1) desc += " E OUTROS";
            if (cfo == null)
            {
                string pre0 = Prefixo(ctx, ctx.Modelo.Cfo);
                return new Linha { { "cfo", ctx.Modelo.Cfo }, { "obs", U.Cortar(pre0 + "-COMPRA DE " + desc, 255) }, { "fonte", "modelo" },
                                   { "conferir_cfo", "a descrição dos produtos não indica a classe; ficou a CFO do modelo (" + ctx.Modelo.Cfo + ")" } };
            }
            string pre = Prefixo(ctx, cfo);
            return new Linha { { "cfo", cfo }, { "obs", U.Cortar(pre + "-COMPRA DE " + desc, 255) },
                               { "fonte", "descrição (" + achado.Item1.Nome + ": " + achado.Item2 + ")" } };
        }
    }
}
namespace SmartCpg
{
    // ===================================================================================
    // --reclassificar: compromissos JÁ GRAVADOS pelo programa que ficaram numa classe errada
    // (ex.: COMPRAS NÃO PADRONIZADOS). Pega os do período (data da NF), pede a classe de novo
    // à IA (ou às regras) SEM as classes escolhidas e sem as não autorizadas, e gera
    // reclassificar_AAAAMMDD_HHMMSS.json para conferir. Nada é gravado nessa etapa.
    // --reclassificar-aplicar ARQ.json: troca, em cada compromisso marcado, a CFO, o setor, a
    // conta e a conta contábil da classificação (mcc) e o prefixo da Obs (cpg), com AUD 'A'.
    // Só mexe no que o programa lançou e em compromisso sem parcela paga ou cancelada.
    // ===================================================================================
    static class Reclassificar
    {
        static string Arquivo(string ts) { return Path.Combine(Programa.Pasta, "reclassificar_" + ts + ".json"); }
        static string RegistroRe { get { return Path.Combine(Programa.Pasta, "reclassificados_smart.json"); } }

        // Códigos das classes pedidas (código, "código - nome", nome igual ou nome que contém)
        static Dictionary<string, string> ResolverClasses(Smart smart, string texto)
        {
            var todas = smart.Linhas("SELECT LTRIM(RTRIM(cfo_cod)) AS cod, LTRIM(RTRIM(cfo_nome)) AS nome FROM cfo")
                             .ToDictionary(x => U.Sv(x["cod"]), x => U.MaiusculoSemAcento(x["nome"]).Trim());
            var saida = new Dictionary<string, string>();
            foreach (var bruto in texto.Split(new[] { ';', '\n', '\r', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = bruto.Trim();
                if (t == "") continue;
                var mc = Regex.Match(t, @"^(\d+)\s*(-|$)");
                List<string> achou;
                if (mc.Success) achou = todas.Keys.Where(k => k == mc.Groups[1].Value).ToList();
                else
                {
                    string n = U.MaiusculoSemAcento(t).Trim();
                    achou = todas.Where(kv => kv.Value == n).Select(kv => kv.Key).ToList();
                    if (achou.Count == 0 && n.Length >= 4) achou = todas.Where(kv => kv.Value.Contains(n)).Select(kv => kv.Key).ToList();
                }
                if (achou.Count == 0) throw new Sair("Classe '" + t + "' não existe no banco (cfo).");
                foreach (var k in achou) saida[k] = todas[k];
            }
            if (saida.Count == 0) throw new Sair("Informe a classe a reclassificar: --classe \"COMPRAS NAO PADRONIZADOS\"");
            return saida;
        }

        // Compromissos gravados pelo programa: o registro desta máquina + a AUD com aud_modulo do programa
        static HashSet<string> FeitosPeloPrograma(Smart smart)
        {
            var feitos = Programa.FeitosPeloScript(Programa.CarregarRegistro());
            try
            {
                var ano = DateTime.Now.Year - 1900;
                var r = smart.Linhas("SELECT TOP 20000 aud_chave AS ch FROM aud WHERE aud_serie IN (?, ?) AND aud_tipo = 'I' AND aud_modulo = ?",
                                     ano - 1, ano, Config.AudModulo);
                foreach (var x in r)
                {
                    var p = (U.Sv(x["ch"]) ?? "").Split('.');
                    long a, b;
                    if (p.Length == 2 && long.TryParse(p[0], out a) && long.TryParse(p[1], out b)) feitos.Add(a + "." + b);
                }
            }
            catch (Exception) { smart.Rollback(); }
            return feitos;
        }

        // Notas baixadas do Mercado Livre (todas as pastas notas_ml), pela chave de acesso
        static Dictionary<string, Linha> NotasBaixadas()
        {
            var r = new Dictionary<string, Linha>();
            string pasta = Path.Combine(Programa.Pasta, "notas_ml");
            if (!Directory.Exists(pasta)) return r;
            foreach (var arq in Directory.GetFiles(pasta, "compras.json", SearchOption.AllDirectories))
            {
                try
                {
                    foreach (var c in U.L(Json.LerArquivo(arq)))
                        foreach (var n in U.L(U.G(c, "notas")))
                        {
                            string ch = U.Sv(U.G(n, "chave"));
                            if (!string.IsNullOrEmpty(ch)) r[ch] = U.D(n);
                        }
                }
                catch (Exception) { }
            }
            return r;
        }

        static string DescricaoDaObs(string obs)
        {
            var m = Regex.Match(U.MaiusculoSemAcento(obs ?? ""), @"-\s*COMPRA\s+DE\s+(.+)$");
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        static string ObsNova(Contexto ctx, string obsAtual, string cfo, int lim)
        {
            string desc = DescricaoDaObs(obsAtual);
            if (desc == null) return obsAtual;
            string o = RegrasCfo.Prefixo(ctx, cfo) + "-COMPRA DE " + desc;
            return lim > 0 && o.Length > lim ? o.Substring(0, lim) : o;
        }

        static Contexto NovoContexto(Smart smart, string usuario, Dictionary<string, string> classes)
        {
            // as classes que estão sendo corrigidas não podem ser a resposta
            foreach (var k in classes.Keys) if (!Config.CfosProibidas.Contains(k)) Config.CfosProibidas.Add(k);
            return new Contexto(smart, usuario, false, Programa.CarregarRegistro());
        }

        // Novos valores da classificação para a CFO escolhida (mesma lógica do lançamento)
        static Linha CamposMcc(Contexto ctx, Classe cl)
        {
            var m = ctx.Modelo;
            var molde = m.MccMolde;
            bool mesmaCfo = cl.Cfo == m.Cfo;
            var v = new Linha { { "mcc_cfo_cod", cl.Cfo }, { "mcc_str_cod", cl.Setor }, { "mcc_ccr", cl.Conta }, { "mcc_cct_cod", cl.Cct } };
            if (molde.ContainsKey("mcc_gcc_cod_ger")) v["mcc_gcc_cod_ger"] = mesmaCfo || cl.Tipo == "D" || cl.Tipo == "I" ? U.G(molde, "mcc_gcc_cod_ger") : null;
            if (molde.ContainsKey("mcc_reinf_tabela_01_codigo")) v["mcc_reinf_tabela_01_codigo"] = mesmaCfo ? U.G(molde, "mcc_reinf_tabela_01_codigo") : null;
            if (molde.ContainsKey("mcc_rcc_cod")) v["mcc_rcc_cod"] = mesmaCfo && cl.Setor == U.T(U.G(molde, "mcc_str_cod")) ? U.G(molde, "mcc_rcc_cod") : null;
            return v;
        }

        class Achado
        {
            public long Serie, Num;
            public string Doc, Credor, Obs, Chave, CfoAtual;
            public object Emissao;
            public decimal Valor;
            public int Pagas, Canceladas, Linhas;
        }

        static List<Achado> Buscar(Smart smart, DateTime de, DateTime ate, Dictionary<string, string> classes)
        {
            string colChave = smart.TemColuna("cpg", "cpg_chave_acesso_nf") ? "c.cpg_chave_acesso_nf" : "NULL";
            string em = string.Join(", ", classes.Keys.Select(k => "'" + k.Replace("'", "''") + "'"));
            var r = smart.Linhas(@"
                SELECT c.cpg_serie AS serie, c.cpg_num AS num, c.cpg_doc AS doc, c.cpg_credor AS credor, c.cpg_obs AS obs,
                       c.cpg_dt_doc_emiss AS emissao, " + colChave + @" AS chave, LTRIM(RTRIM(m.mcc_cfo_cod)) AS cfo, m.mcc_deb AS deb,
                       (SELECT COUNT(*) FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num AND p.ipg_status = 'P') AS pagas,
                       (SELECT COUNT(*) FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num AND p.ipg_status = 'C') AS canceladas
                  FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
                 WHERE c.cpg_dt_doc_emiss >= ? AND c.cpg_dt_doc_emiss < ? AND m.mcc_tipo = 'P' AND LTRIM(RTRIM(m.mcc_cfo_cod)) IN (" + em + @")
                 ORDER BY c.cpg_serie, c.cpg_num", de, ate.AddDays(1));
            var porCpg = new Dictionary<string, Achado>();
            var ordem = new List<string>();
            foreach (var x in r)
            {
                string k = U.Py(x["serie"]) + "." + U.Py(x["num"]);
                Achado a;
                if (!porCpg.TryGetValue(k, out a))
                {
                    a = new Achado { Serie = U.Int(x["serie"]), Num = U.Int(x["num"]), Doc = U.T(x["doc"]), Credor = U.T(x["credor"]), Obs = U.Sv(x["obs"]),
                                     Emissao = x["emissao"], Chave = U.T(x["chave"]), CfoAtual = U.Sv(x["cfo"]),
                                     Pagas = (int)U.Int(x["pagas"]), Canceladas = (int)U.Int(x["canceladas"]) };
                    porCpg[k] = a; ordem.Add(k);
                }
                a.Valor += U.Dec0(x["deb"]);
                a.Linhas++;
            }
            return ordem.Select(k => porCpg[k]).ToList();
        }

        // ------------------------------------------------------------ 1) simular
        public static void Simular(Args a)
        {
            if (a.De == null || a.Ate == null) throw new Sair("Informe o período: --de dd/mm/aaaa --ate dd/mm/aaaa");
            DateTime de = Programa.DataArgPublico(a.De), ate = Programa.DataArgPublico(a.Ate);
            var smart = Banco.Conectar();
            try
            {
                var classes = ResolverClasses(smart, a.Classe ?? "");
                Console.WriteLine("Reclassificar: classe(s) " + string.Join("; ", classes.Select(kv => kv.Key + " " + kv.Value)) +
                                  " | NF de " + U.Dma(de) + " a " + U.Dma(ate));
                var achados = Buscar(smart, de, ate, classes);
                var feitos = FeitosPeloPrograma(smart);
                smart.Rollback();
                var ctx = NovoContexto(smart, a.Usuario, classes);
                Classificador ia = null;
                if (Config.LlmAtivo && !a.SemIa)
                {
                    ia = new Classificador(ctx);
                    ia.Testar();
                    Console.WriteLine("   IA: " + (Config.LlmProvedor == "gemini" ? "Gemini (Google)" : Classificador.Url) + ", " + ia.Cfos.Count +
                                      " classes possíveis (sem " + string.Join(", ", classes.Keys) + ")");
                }
                smart.Rollback();
                int limObs = smart.Colunas("cpg").Where(c => c.Nome == "cpg_obs").Select(c => c.Limite).FirstOrDefault();
                var notas = NotasBaixadas();
                var saida = new List<object>();
                var cont = new Dictionary<string, int>();
                Console.WriteLine("\n== " + achados.Count + " compromisso(s) nessa classe no período ==");
                foreach (var x in achados)
                {
                    string comp = x.Serie + "." + x.Num;
                    var l = new Linha { { "compromisso", comp }, { "nf", x.Doc }, { "fornecedor", x.Credor }, { "emissao", U.IsoData(x.Emissao as DateTime? ?? DateTime.MinValue) },
                                        { "valor", x.Valor }, { "cfo_atual", x.CfoAtual }, { "cfo_atual_nome", classes.ContainsKey(x.CfoAtual) ? classes[x.CfoAtual] : "" },
                                        { "obs_atual", x.Obs } };
                    string situacao, motivo = "";
                    try
                    {
                        if (!feitos.Contains(comp)) throw new Pular("não foi lançado pelo programa (lance/altere pela tela)");
                        if (x.Canceladas > 0) throw new Pular("tem parcela cancelada");
                        Linha nota;
                        string origem;
                        if (!string.IsNullOrEmpty(x.Chave) && notas.TryGetValue(x.Chave, out nota)) origem = "itens da NF baixada";
                        else
                        {
                            string desc = DescricaoDaObs(x.Obs) ?? U.MaiusculoSemAcento(x.Obs ?? "");
                            if (desc.Trim() == "") throw new Pular("sem a NF baixada e sem descrição na Obs para a IA olhar");
                            nota = new Linha { { "chave", "reclass-" + comp }, { "numero", x.Doc }, { "emitente", new Linha { { "nome", x.Credor } } },
                                               { "itens", new List<object> { new Linha { { "descricao", desc }, { "valor_total", x.Valor } } } } };
                            origem = "descrição da Obs";
                        }
                        var c = ia != null ? ia.Classificar(nota) : RegrasCfo.Classificar(ctx, nota);
                        string cfo = U.Sv(c["cfo"]);
                        var avisos = new List<string>();
                        var d = ctx.Destino(cfo);
                        var cl = Checagens.ValidarClasse(ctx, cfo, U.T(d.Item1), U.T(d.Item2), avisos);
                        string obs = ObsNova(ctx, x.Obs, cfo, limObs);
                        l["nova_cfo"] = cfo; l["nova_cfo_nome"] = cl.Nome; l["setor"] = cl.Setor + " " + cl.SetorNome; l["conta"] = cl.Conta + " " + cl.ContaNome;
                        l["nova_obs"] = obs; l["fonte"] = U.Sv(c["fonte"]) + " / " + origem;
                        string conferir = U.Sv(U.G(c, "conferir_cfo"));
                        if (x.Pagas > 0) { situacao = "PAGA"; motivo = x.Pagas + " parcela(s) já paga(s): altere pela tela"; }
                        else if (!string.IsNullOrEmpty(conferir)) { situacao = "CONFERIR"; motivo = conferir; }
                        else situacao = "PRONTA";
                        if (avisos.Count > 0) motivo = (motivo + "; " + string.Join("; ", avisos)).Trim(' ', ';');
                    }
                    catch (Pular e) { situacao = "PULADA"; motivo = e.Message; }
                    catch (Erro e) { situacao = "ERRO"; motivo = e.Message; smart.Rollback(); }
                    l["situacao"] = situacao; l["motivo"] = motivo;
                    l["aplicar"] = situacao == "PRONTA";
                    saida.Add(l);
                    int n; cont.TryGetValue(situacao, out n); cont[situacao] = n + 1;
                    Console.WriteLine("   " + situacao + " " + comp + ": NF " + x.Doc + " " + x.Credor + " | " + x.CfoAtual +
                                      (l.ContainsKey("nova_cfo") ? " -> " + l["nova_cfo"] + " " + l["nova_cfo_nome"] : "") + (motivo != "" ? " | " + motivo : ""));
                }
                smart.Rollback();
                string arq = Arquivo(DateTime.Now.ToString("yyyyMMdd_HHmmss", U.Inv));
                Json.Gravar(arq, new Linha { { "classes", classes.Keys.Cast<object>().ToList() }, { "de", U.IsoData(de) }, { "ate", U.IsoData(ate) },
                                             { "banco", Config.BancoPermitido }, { "itens", saida } });
                Console.WriteLine("\nResumo da reclassificação: " + string.Join(", ", cont.Select(kv => kv.Key + " " + kv.Value)));
                Console.WriteLine("Arquivo para conferir: " + arq + "\nNada foi gravado. Para aplicar: --reclassificar-aplicar \"" + arq + "\"");
            }
            finally { smart.Fechar(); }
        }

        // ------------------------------------------------------------ 2) aplicar
        public static void Aplicar(Args a)
        {
            string arq = a.ReclassAplicar;
            if (!File.Exists(arq)) throw new Sair("Não achei " + arq);
            var dados = U.D(Json.LerArquivo(arq));
            var itens = U.L(U.G(dados, "itens")).Select(U.D).Where(x => U.G(x, "aplicar") is bool && (bool)U.G(x, "aplicar")).ToList();
            if (itens.Count == 0) { Console.WriteLine("Nenhum compromisso marcado para aplicar."); return; }
            var smart = Banco.Conectar();
            var reg = File.Exists(RegistroRe) ? U.D(Json.LerArquivo(RegistroRe)) : new Linha();
            try
            {
                var classes = new Dictionary<string, string>();
                foreach (var k in U.L(U.G(dados, "classes"))) classes[U.Sv(k)] = "";
                var ctx = NovoContexto(smart, a.Usuario, classes);
                var feitos = FeitosPeloPrograma(smart);
                smart.Rollback();
                int limObs = smart.Colunas("cpg").Where(c => c.Nome == "cpg_obs").Select(c => c.Limite).FirstOrDefault();
                var colsMcc = new HashSet<string>(smart.Nomes("mcc"));
                int ok = 0, falhas = 0;
                Console.WriteLine("== aplicando " + itens.Count + " reclassificação(ões) no banco " + Config.BancoPermitido + " ==");
                foreach (var it in itens)
                {
                    string comp = U.Sv(U.G(it, "compromisso"));
                    try
                    {
                        var p = comp.Split('.');
                        long serie = long.Parse(p[0], U.Inv), num = long.Parse(p[1], U.Inv);
                        string velha = U.Sv(U.G(it, "cfo_atual")), cfo = (U.Sv(U.G(it, "nova_cfo")) ?? "").Trim();
                        if (!feitos.Contains(comp)) throw new Pular("não foi lançado pelo programa");
                        if (cfo == "" || cfo == velha) throw new Pular("nova CFO vazia ou igual à atual");
                        var atual = smart.Linhas("SELECT c.cpg_obs AS obs, " +
                            "(SELECT COUNT(*) FROM ipg x WHERE x.ipg_cpg_serie = c.cpg_serie AND x.ipg_cpg_num = c.cpg_num AND x.ipg_status IN ('P', 'C')) AS travadas, " +
                            "(SELECT COUNT(*) FROM mcc m WHERE m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num AND m.mcc_tipo = 'P' AND LTRIM(RTRIM(m.mcc_cfo_cod)) = ?) AS linhas " +
                            "FROM cpg c WHERE c.cpg_serie = ? AND c.cpg_num = ?", velha, serie, num);
                        if (atual.Count == 0) throw new Pular("compromisso não existe mais");
                        if (U.Int(atual[0]["travadas"]) > 0) throw new Pular("tem parcela paga ou cancelada: altere pela tela");
                        if (U.Int(atual[0]["linhas"]) == 0) throw new Pular("a classificação já não está mais na CFO " + velha + " (alguém mudou?)");
                        var avisos = new List<string>();
                        var d = ctx.Destino(cfo);
                        var cl = Checagens.ValidarClasse(ctx, cfo, U.T(d.Item1), U.T(d.Item2), avisos);
                        string obsAtual = U.Sv(atual[0]["obs"]);
                        string obs = cfo == U.Sv(U.G(it, "nova_cfo_sugerida") ?? U.G(it, "nova_cfo")) && U.Sv(U.G(it, "nova_obs")) != null
                                     && U.Sv(U.G(it, "obs_atual")) == obsAtual ? U.Sv(U.G(it, "nova_obs")) : ObsNova(ctx, obsAtual, cfo, limObs);
                        var campos = CamposMcc(ctx, cl);
                        var sets = campos.Keys.Where(colsMcc.Contains).ToList();
                        var ps = sets.Select(k => campos[k]).ToList();
                        ps.Add(serie); ps.Add(num); ps.Add(velha);
                        smart.Executar("UPDATE mcc SET " + string.Join(", ", sets.Select(k => k + " = ?")) +
                                       " WHERE mcc_cpg_serie = ? AND mcc_cpg_num = ? AND mcc_tipo = 'P' AND LTRIM(RTRIM(mcc_cfo_cod)) = ?", ps.ToArray());
                        bool mudouObs = obs != obsAtual;
                        if (mudouObs) smart.Executar("UPDATE cpg SET cpg_obs = ? WHERE cpg_serie = ? AND cpg_num = ?", obs, serie, num);
                        var conf = smart.Linhas("SELECT COUNT(*) AS n FROM mcc WHERE mcc_cpg_serie = ? AND mcc_cpg_num = ? AND mcc_tipo = 'P' AND LTRIM(RTRIM(mcc_cfo_cod)) = ?",
                                                serie, num, cfo);
                        if (U.Int(conf[0]["n"]) != U.Int(atual[0]["linhas"])) throw new Erro("a troca não pegou todas as linhas da classificação; desfeito");
                        if (mudouObs)
                        {
                            var aud = ctx.Auditoria.LinhaAlteracao("cpg", comp, new Linha { { "cpg_obs", obs } },
                                                                   "cpg_serie = " + serie + " AND cpg_num = " + num, ctx.Usuario);
                            if (aud != null)
                            {
                                if (ctx.Auditoria.Contador != null)
                                {
                                    string sp = ctx.Auditoria.ColSeriePk;
                                    aud[ctx.Auditoria.Contador] = Banco.ProximoNumero(smart, ctx.RegraContador("aud"), "aud", ctx.Auditoria.Contador,
                                                                                      sp != null ? Banco.Filtros(sp, aud[sp]) : Banco.Filtros(), true);
                                }
                                smart.Inserir("aud", aud);
                            }
                        }
                        smart.Commit();
                        reg[comp + "@" + DateTime.Now.ToString("yyyyMMddHHmmss", U.Inv)] = new Linha {
                            { "compromisso", comp }, { "de", velha }, { "para", cfo }, { "obs_antes", obsAtual }, { "obs_depois", obs },
                            { "setor", cl.Setor }, { "conta", cl.Conta }, { "usuario_smart", ctx.Usuario }, { "banco", Config.BancoPermitido } };
                        Json.Gravar(RegistroRe, reg);
                        ok++;
                        Console.WriteLine("   ALTERADA " + comp + ": " + velha + " -> " + cfo + " " + cl.Nome + " | setor " + cl.Setor + " conta " + cl.Conta +
                                          (mudouObs ? " | Obs: " + obs : "") + (avisos.Count > 0 ? " | " + string.Join("; ", avisos) : ""));
                    }
                    catch (Pular e) { smart.Rollback(); falhas++; Console.WriteLine("   NÃO ALTERADA " + comp + ": " + e.Message); }
                    catch (Erro e) { smart.Rollback(); falhas++; Console.WriteLine("   ERRO " + comp + ": " + e.Message); }
                    catch (Exception e) { smart.Rollback(); falhas++; Console.WriteLine("   ERRO " + comp + ": " + e.Message); }
                }
                Console.WriteLine("\nReclassificadas: " + ok + " de " + itens.Count + (falhas > 0 ? " | não alteradas: " + falhas : ""));
            }
            finally { smart.Fechar(); }
        }
    }
}
﻿// ================================================================================================
// PARTE 2: download das notas do Mercado Livre (era o MlNotasCompras.exe; agora roda dentro do
// SmartCpg). Lê e grava o ml_tokens.json na pasta do .exe (ou na pasta Downloads).
// ================================================================================================
namespace MlNotasCompras
{
    // ================================================================ CONFIGURAÇÃO
    static class Config
    {
        // Credenciais do app do ML: NÃO ficam no código. Vêm das variáveis ML_CLIENT_ID,
        // ML_CLIENT_SECRET e ML_REDIRECT_URI ou do ml_app.json (aba Configuração > Mercado Livre).
        public const string ClientId = "";
        public const string ClientSecret = "";
        public const string RedirectUri = "";

        // Sem tokens no código: o ponto de partida é o ml_tokens.json (gerado ao autorizar).
        public const string TokensIniciais = "{}";

        public const string AuthUrl = "https://auth.mercadolivre.com.br/authorization";
        public const int HorasSemNota = 12;      // compra sem nota: pergunta de novo depois disso
        public const int EsperaMaxSeg = 30;      // espera máxima entre tentativas (429/5xx)
        public const int DiasPadrao = 30;
    }

    // ================================================================ JSON
    // Leitor e escritor próprios: funcionam igual no .NET Framework e no .NET 8/9.
    // Objeto -> Dictionary<string, object>; lista -> List<object>; número -> long ou double.
    static class Json
    {
        static readonly UTF8Encoding Utf8SemBom = new UTF8Encoding(false);

        public static object Ler(string texto)
        {
            string s = (texto ?? "").TrimStart('\uFEFF');
            int i = 0;
            Espaco(s, ref i);
            object v = Valor(s, ref i);
            Espaco(s, ref i);
            if (i != s.Length) throw new FormatException("JSON inválido (sobrou texto na posição " + i + ")");
            return v;
        }

        static void Espaco(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static bool Palavra(string s, int i, string p) { return string.CompareOrdinal(s, i, p, 0, p.Length) == 0; }

        static object Valor(string s, ref int i)
        {
            if (i >= s.Length) throw new FormatException("JSON inválido (terminou antes da hora)");
            char c = s[i];
            if (c == '{') return Objeto(s, ref i);
            if (c == '[') return Lista(s, ref i);
            if (c == '"') return LerTexto(s, ref i);
            if (c == 't' && Palavra(s, i, "true")) { i += 4; return true; }
            if (c == 'f' && Palavra(s, i, "false")) { i += 5; return false; }
            if (c == 'n' && Palavra(s, i, "null")) { i += 4; return null; }
            return Numero(s, ref i);
        }

        static Dictionary<string, object> Objeto(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++;
            Espaco(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Espaco(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("JSON inválido na posição " + i + " (esperava nome entre aspas)");
                string k = LerTexto(s, ref i);
                Espaco(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("JSON inválido na posição " + i + " (esperava :)");
                i++;
                Espaco(s, ref i);
                d[k] = Valor(s, ref i);
                Espaco(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new FormatException("JSON inválido na posição " + i + " (esperava , ou })");
            }
        }

        static List<object> Lista(string s, ref int i)
        {
            var l = new List<object>();
            i++;
            Espaco(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l; }
            while (true)
            {
                Espaco(s, ref i);
                l.Add(Valor(s, ref i));
                Espaco(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return l; }
                throw new FormatException("JSON inválido na posição " + i + " (esperava , ou ])");
            }
        }

        static string LerTexto(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("JSON inválido (\\u incompleto)");
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("JSON inválido (texto sem aspas no fim)");
        }

        static object Numero(string s, ref int i)
        {
            int ini = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            string t = s.Substring(ini, i - ini);
            if (t.Length == 0) throw new FormatException("JSON inválido na posição " + ini);
            long l;
            if (t.IndexOfAny(new[] { '.', 'e', 'E' }) < 0 && long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                return l;
            return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        public static object LerArquivo(string caminho) { return Ler(File.ReadAllText(caminho, Encoding.UTF8)); }

        public static void Gravar(string caminho, object o)
        {
            File.WriteAllText(caminho, Escrever(o), Utf8SemBom);   // sem BOM: o Python lê
        }

        public static string Escrever(object o)
        {
            var sb = new StringBuilder();
            Escrever(sb, o, 0);
            return sb.ToString();
        }

        static void Escrever(StringBuilder sb, object o, int nivel)
        {
            if (o == null) { sb.Append("null"); return; }
            if (o is string) { Texto(sb, (string)o); return; }
            if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
            if (o is int || o is long || o is short || o is byte || o is uint || o is ulong)
            {
                sb.Append(Convert.ToInt64(o).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (o is double || o is float || o is decimal)
            {
                double d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            string recuo = new string(' ', (nivel + 1) * 2), fim = new string(' ', nivel * 2);
            var dic = o as IDictionary;
            if (dic != null)
            {
                if (dic.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                bool primeiro = true;
                foreach (DictionaryEntry e in dic)
                {
                    if (!primeiro) sb.Append(",\n");
                    primeiro = false;
                    sb.Append(recuo);
                    Texto(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(": ");
                    Escrever(sb, e.Value, nivel + 1);
                }
                sb.Append("\n").Append(fim).Append("}");
                return;
            }
            var lista = o as IEnumerable;
            if (lista != null)
            {
                var itens = lista.Cast<object>().ToList();
                if (itens.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < itens.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    sb.Append(recuo);
                    Escrever(sb, itens[i], nivel + 1);
                }
                sb.Append("\n").Append(fim).Append("]");
                return;
            }
            Texto(sb, Convert.ToString(o, CultureInfo.InvariantCulture));
        }

        static void Texto(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // ================================================================ utilidades
    static class U
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static readonly CultureInfo Br = new CultureInfo("pt-BR");
        public static readonly TimeSpan Brt = TimeSpan.FromHours(-3);

        public static object G(object o, string k)
        {
            var d = o as IDictionary<string, object>;
            object v;
            if (d != null && d.TryGetValue(k, out v)) return v;
            return null;
        }

        public static string S(object o) { return o == null ? null : Convert.ToString(o, Inv); }

        public static string Sv(object o) { return S(o) ?? ""; }

        public static double N(object o)
        {
            if (o == null) return 0;
            var s = o as string;
            if (s != null)
            {
                double d;
                return double.TryParse(s, NumberStyles.Any, Inv, out d) ? d : 0;
            }
            try { return Convert.ToDouble(o, Inv); } catch { return 0; }
        }

        public static List<object> L(object o)
        {
            var r = new List<object>();
            if (o == null || o is string || o is IDictionary) return r;
            var e = o as IEnumerable;
            if (e != null) foreach (var x in e) r.Add(x);
            return r;
        }

        public static Dictionary<string, object> D(object o)
        {
            var d = o as Dictionary<string, object>;
            if (d != null) return d;
            var id = o as IDictionary<string, object>;
            return id != null ? new Dictionary<string, object>(id) : new Dictionary<string, object>();
        }

        public static string Digitos(string s) { return Regex.Replace(s ?? "", @"\D", ""); }

        public static string NomeArquivo(string texto)
        {
            var sb = new StringBuilder();
            foreach (char c in texto ?? "") sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            return sb.ToString();
        }

        public static string Moeda(double v) { return v.ToString("N2", Br); }

        public static string Qtd(double v) { return v.ToString("0.####", Br); }

        public static double Agora() { return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        public static DateTime AgoraBrt() { return DateTime.UtcNow + Brt; }

        public static string Sha256(byte[] b)
        {
            using (var h = SHA256.Create())
                return string.Concat(h.ComputeHash(b).Select(x => x.ToString("x2")));
        }

        public static string Html(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static bool ComecaCom(byte[] b, string prefixo)
        {
            int i = 0;
            while (i < b.Length && (b[i] == ' ' || b[i] == '\r' || b[i] == '\n' || b[i] == '\t' || b[i] == 0xEF || b[i] == 0xBB || b[i] == 0xBF)) i++;
            if (b.Length - i < prefixo.Length) return false;
            for (int k = 0; k < prefixo.Length; k++) if (b[i + k] != prefixo[k]) return false;
            return true;
        }

        public static void Diretorio(string caminho) { Directory.CreateDirectory(caminho); }
    }

    class FimComErro : Exception
    {
        public FimComErro(string msg) : base(msg) { }
    }

    // ================================================================ HTTP
    class Resposta
    {
        public int Status;
        public byte[] Corpo = new byte[0];
        public string Tipo;
        public string Texto { get { return Encoding.UTF8.GetString(Corpo); } }
        public object Json() { return MlNotasCompras.Json.Ler(Texto); }
    }

    static class Api
    {
        public static string Base = Environment.GetEnvironmentVariable("ML_API_BASE") ?? "https://api.mercadolibre.com";
        static HttpClient http;

        static HttpClient Cliente()
        {
            if (http == null)
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                http = new HttpClient();
                http.Timeout = TimeSpan.FromSeconds(60);
            }
            return http;
        }

        static string Query(IDictionary<string, string> qs)
        {
            if (qs == null || qs.Count == 0) return "";
            return "?" + string.Join("&", qs.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        }

        static Resposta Ler(HttpResponseMessage r)
        {
            var resp = new Resposta();
            resp.Status = (int)r.StatusCode;
            resp.Corpo = r.Content.ReadAsByteArrayAsync().Result;
            resp.Tipo = r.Content.Headers.ContentType != null ? r.Content.Headers.ContentType.ToString() : "";
            return resp;
        }

        static int Espera(HttpResponseMessage r, int tentativa)
        {
            int seg = 1 << tentativa;
            if (r != null && r.Headers.RetryAfter != null && r.Headers.RetryAfter.Delta.HasValue)
                seg = (int)r.Headers.RetryAfter.Delta.Value.TotalSeconds;
            return Math.Min(Config.EsperaMaxSeg, Math.Max(1, seg));
        }

        // GET com novas tentativas para 429, 5xx e queda de conexão. 4xx volta para quem chamou.
        public static Resposta Get(string url, string token, IDictionary<string, string> qs = null, int tentativas = 4)
        {
            Resposta ultima = null;
            for (int t = 0; t < tentativas; t++)
            {
                bool ultimaVez = t == tentativas - 1;
                HttpResponseMessage r = null;
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, url + Query(qs));
                    if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    r = Cliente().SendAsync(req).Result;
                }
                catch (Exception)
                {
                    if (!ultimaVez) Thread.Sleep(1000 * Espera(null, t));
                    continue;
                }
                ultima = Ler(r);
                int st = ultima.Status;
                if ((st == 429 || st >= 500) && !ultimaVez)
                {
                    Thread.Sleep(1000 * Espera(r, t));
                    continue;
                }
                return ultima;
            }
            if (ultima == null) throw new FimComErro("Sem conexão com " + url + " (internet ou o Mercado Livre fora do ar).");
            return ultima;
        }

        public static object GetJson(string url, string token)
        {
            var r = Get(url, token);
            if (r.Status != 200) throw new FimComErro("O Mercado Livre respondeu " + r.Status + " para " + url + ": " + Curto(r.Texto));
            return r.Json();
        }

        public static Resposta Post(string url, IDictionary<string, string> form)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Content = new FormUrlEncodedContent(form);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return Ler(Cliente().SendAsync(req).Result);
            }
            catch (Exception e)
            {
                throw new FimComErro("Sem conexão com o Mercado Livre (" + url + "): " + e.GetBaseException().Message);
            }
        }

        public static string Curto(string s) { s = s ?? ""; return s.Length > 300 ? s.Substring(0, 300) + "..." : s; }
    }

    // ================================================================ autenticação
    static class Autenticacao
    {
        public static string Pasta;
        public static string ArqTokensEscolhido;     // --tokens CAMINHO
        static string arqTokens;

        // ml_tokens.json: o do --tokens; senão o 1º que existir entre a pasta do .exe, a pasta
        // de onde o comando foi rodado (onde o script C# antigo grava) e a pasta Downloads.
        // Grava de volta no mesmo arquivo que leu, para os programas usarem o MESMO token
        // (o refresh token só vale uma vez).
        static string ArqTokens
        {
            get
            {
                if (arqTokens != null) return arqTokens;
                if (!string.IsNullOrEmpty(ArqTokensEscolhido)) return arqTokens = Path.GetFullPath(ArqTokensEscolhido);
                var lugares = new List<string> {
                    Path.Combine(Pasta, "ml_tokens.json"),
                    Path.Combine(Directory.GetCurrentDirectory(), "ml_tokens.json") };
                try { lugares.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "ml_tokens.json")); }
                catch { }
                arqTokens = lugares.FirstOrDefault(File.Exists) ?? lugares[0];
                return arqTokens;
            }
        }
        static string ArqApp { get { return Path.Combine(Pasta, "ml_app.json"); } }

        static void Credenciais(out string id, out string segredo, out string uri)
        {
            id = Environment.GetEnvironmentVariable("ML_CLIENT_ID");
            segredo = Environment.GetEnvironmentVariable("ML_CLIENT_SECRET");
            uri = Environment.GetEnvironmentVariable("ML_REDIRECT_URI");
            if ((string.IsNullOrEmpty(id) || string.IsNullOrEmpty(segredo)) && File.Exists(ArqApp))
            {
                var d = Json.LerArquivo(ArqApp);
                if (string.IsNullOrEmpty(id)) id = U.S(U.G(d, "client_id"));
                if (string.IsNullOrEmpty(segredo)) segredo = U.S(U.G(d, "client_secret"));
                if (string.IsNullOrEmpty(uri)) uri = U.S(U.G(d, "redirect_uri"));
            }
            if (string.IsNullOrEmpty(id)) id = Config.ClientId;
            if (string.IsNullOrEmpty(segredo)) segredo = Config.ClientSecret;
            if (string.IsNullOrEmpty(uri)) uri = Config.RedirectUri;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(segredo) || string.IsNullOrEmpty(uri))
                throw new FimComErro("Faltam as credenciais do app do Mercado Livre (Client ID, Secret e URL de redirecionamento): " +
                                     "preencha em Configuração > Mercado Livre (ml_app.json) ou nas variáveis ML_CLIENT_ID, " +
                                     "ML_CLIENT_SECRET e ML_REDIRECT_URI.");
        }

        static Dictionary<string, object> Salvar(Dictionary<string, object> dados)
        {
            double expira = U.N(U.G(dados, "expires_in"));
            if (expira <= 0) expira = 21600;
            dados["expires_at"] = (long)(U.Agora() + expira - 60);   // inteiro, como o script C# antigo grava
            Json.Gravar(ArqTokens, dados);
            return dados;
        }

        static Dictionary<string, object> Renovar(string refresh)
        {
            string id, segredo, uri;
            Credenciais(out id, out segredo, out uri);
            var r = Api.Post(Api.Base + "/oauth/token", new Dictionary<string, string> {
                { "grant_type", "refresh_token" }, { "client_id", id }, { "client_secret", segredo }, { "refresh_token", refresh } });
            if (r.Status != 200) return null;
            return Salvar(U.D(r.Json()));
        }

        public static string TrocarCodigo(string colado)
        {
            string codigo = ExtrairCodigo(colado);
            if (string.IsNullOrEmpty(codigo)) throw new FimComErro("Não achei o code na URL colada: " + colado);
            string id, segredo, uri;
            Credenciais(out id, out segredo, out uri);
            var r = Api.Post(Api.Base + "/oauth/token", new Dictionary<string, string> {
                { "grant_type", "authorization_code" }, { "client_id", id }, { "client_secret", segredo },
                { "code", codigo }, { "redirect_uri", uri } });
            if (r.Status != 200)
                throw new FimComErro("O Mercado Livre recusou o código (" + r.Status + "): " + Api.Curto(r.Texto) +
                    "\n   O código da URL vale UMA vez e por poucos minutos. Autorize de novo e use a URL nova logo em seguida.");
            return U.S(U.G(Salvar(U.D(r.Json())), "access_token"));
        }

        public static string ExtrairCodigo(string colado)
        {
            colado = (colado ?? "").Trim().Trim('"', '\'');
            var m = Regex.Match(colado, @"[?&]code=([^&#\s]+)");
            if (m.Success) return Uri.UnescapeDataString(m.Groups[1].Value);
            return colado.StartsWith("TG-") ? colado : null;
        }

        static string Autorizar()
        {
            string id, segredo, uri;
            Credenciais(out id, out segredo, out uri);
            string link = Config.AuthUrl + "?response_type=code&client_id=" + Uri.EscapeDataString(id) +
                          "&redirect_uri=" + Uri.EscapeDataString(uri);
            for (int tentativa = 1; tentativa <= 3; tentativa++)
            {
                Console.WriteLine();
                Console.WriteLine("Precisa autorizar o acesso ao Mercado Livre.");
                Console.WriteLine("1) Vou abrir o navegador neste link (se não abrir, copie e cole no navegador):");
                Console.WriteLine("   " + link);
                try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); } catch { }   // .NET 8/9 precisa do UseShellExecute
                Console.WriteLine("2) Entre na conta, autorize e espere o navegador ir para o site de redirecionamento.");
                Console.WriteLine("3) Copie a URL INTEIRA da barra de endereço (tem ?code=TG-...) e cole AQUI, nesta janela.");
                Console.Write("\nURL: ");
                string colado = Console.ReadLine();
                if (colado == null) throw new FimComErro("O Mercado Livre precisa ser autorizado: no aplicativo, aba Configuração > Mercado Livre > Autorizar " +
                                                         "(ou rode numa janela do Prompt de Comando).");
                try { return TrocarCodigo(colado); }
                catch (FimComErro e) { Console.WriteLine("\n" + e.Message); }
            }
            throw new FimComErro("Não consegui autorizar depois de 3 tentativas.");
        }

        public static string ObterToken(string codigoArg)
        {
            if (!string.IsNullOrEmpty(codigoArg)) return TrocarCodigo(codigoArg);
            var tentativas = new List<Dictionary<string, object>>();
            if (File.Exists(ArqTokens))
            {
                Console.WriteLine("Token do Mercado Livre: " + ArqTokens);
                try { tentativas.Add(U.D(Json.LerArquivo(ArqTokens))); }
                catch { Console.WriteLine("   ml_tokens.json ilegível; usando os tokens do código"); }
            }
            tentativas.Add(U.D(Json.Ler(Config.TokensIniciais)));
            var usados = new HashSet<string>();
            foreach (var t in tentativas)
            {
                if (U.Agora() < U.N(U.G(t, "expires_at")) && U.S(U.G(t, "access_token")) != null)
                    return U.S(U.G(t, "access_token"));
                string rt = U.S(U.G(t, "refresh_token"));
                if (!string.IsNullOrEmpty(rt) && usados.Add(rt))
                {
                    var novo = Renovar(rt);
                    if (novo != null) return U.S(U.G(novo, "access_token"));
                }
            }
            Console.WriteLine("O Mercado Livre recusou o refresh token (ele só vale uma vez e já foi usado).");
            return Autorizar();
        }
    }

    // ================================================================ NF-e
    class Assinatura
    {
        public bool? Ok;
        public string Motivo;
        public Assinatura(bool? ok, string motivo) { Ok = ok; Motivo = motivo; }
    }

    static class NFe
    {
        public const string NsNfe = "http://www.portalfiscal.inf.br/nfe";
        public const string NsDs = "http://www.w3.org/2000/09/xmldsig#";
        static readonly string[] CstatAutorizada = { "100", "150" };

        public static XmlDocument Carregar(byte[] conteudo)
        {
            var cfg = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var ms = new MemoryStream(conteudo))
            using (var rd = XmlReader.Create(ms, cfg))
                doc.Load(rd);
            return doc;
        }

        static XmlNamespaceManager Ns(XmlDocument doc)
        {
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("n", NsNfe);
            ns.AddNamespace("ds", NsDs);
            return ns;
        }

        static string T(XmlNode e, string xp, XmlNamespaceManager ns)
        {
            if (e == null) return "";
            var x = e.SelectSingleNode(xp, ns);
            return x == null ? "" : x.InnerText.Trim();
        }

        static double Num(string s)
        {
            double d;
            return double.TryParse(s, NumberStyles.Any, U.Inv, out d) ? d : 0;
        }

        // Extrai cabeçalho, itens, protocolo da SEFAZ e digest. null = não é NF-e.
        public static Dictionary<string, object> Ler(byte[] conteudo)
        {
            var doc = Carregar(conteudo);
            var ns = Ns(doc);
            var inf = doc.SelectSingleNode("//n:infNFe", ns) as XmlElement;
            if (inf == null) return null;
            var ide = inf.SelectSingleNode("n:ide", ns);
            var emit = inf.SelectSingleNode("n:emit", ns);
            var dest = inf.SelectSingleNode("n:dest", ns);
            var tot = inf.SelectSingleNode("n:total/n:ICMSTot", ns);
            var prot = doc.SelectSingleNode("//n:protNFe/n:infProt", ns);
            string idInf = (inf.GetAttribute("Id") ?? "").Trim();
            string chaveId = idInf.ToUpperInvariant().StartsWith("NFE") ? idInf.Substring(3) : idInf;
            string chaveProt = T(prot, "n:chNFe", ns);
            var dig = doc.SelectSingleNode("//ds:Signature/ds:SignedInfo/ds:Reference/ds:DigestValue", ns);

            var itens = new List<object>();
            foreach (XmlElement det in inf.SelectNodes("n:det", ns))
            {
                var p = det.SelectSingleNode("n:prod", ns);
                itens.Add(new Dictionary<string, object> {
                    { "item", det.GetAttribute("nItem") }, { "codigo", T(p, "n:cProd", ns) }, { "ean", T(p, "n:cEAN", ns) },
                    { "descricao", T(p, "n:xProd", ns) }, { "ncm", T(p, "n:NCM", ns) }, { "cfop", T(p, "n:CFOP", ns) },
                    { "unidade", T(p, "n:uCom", ns) }, { "quantidade", Num(T(p, "n:qCom", ns)) },
                    { "valor_unitario", Num(T(p, "n:vUnCom", ns)) }, { "desconto", Num(T(p, "n:vDesc", ns)) },
                    { "frete", Num(T(p, "n:vFrete", ns)) }, { "valor_total", Num(T(p, "n:vProd", ns)) } });
            }
            string emissao = T(ide, "n:dhEmi", ns);
            if (emissao == "") emissao = T(ide, "n:dEmi", ns);
            if (emissao.Length > 19) emissao = emissao.Substring(0, 19);
            emissao = emissao.Replace("T", " ");
            string cnpjEmit = T(emit, "n:CNPJ", ns);
            if (cnpjEmit == "") cnpjEmit = T(emit, "n:CPF", ns);
            string cnpjDest = T(dest, "n:CNPJ", ns);
            if (cnpjDest == "") cnpjDest = T(dest, "n:CPF", ns);

            return new Dictionary<string, object> {
                { "chave", chaveProt != "" ? chaveProt : chaveId }, { "chave_id", chaveId },
                { "numero", T(ide, "n:nNF", ns) }, { "serie", T(ide, "n:serie", ns) }, { "modelo", T(ide, "n:mod", ns) },
                { "tipo", T(ide, "n:tpNF", ns) }, { "finalidade", T(ide, "n:finNFe", ns) },
                { "emissao", emissao }, { "natureza_operacao", T(ide, "n:natOp", ns) },
                { "emitente", new Dictionary<string, object> { { "cnpj", cnpjEmit }, { "nome", T(emit, "n:xNome", ns) },
                    { "ie", T(emit, "n:IE", ns) }, { "uf", T(emit, "n:enderEmit/n:UF", ns) } } },
                { "destinatario", new Dictionary<string, object> { { "cnpj", cnpjDest }, { "nome", T(dest, "n:xNome", ns) } } },
                { "totais", new Dictionary<string, object> {
                    { "produtos", Num(T(tot, "n:vProd", ns)) }, { "frete", Num(T(tot, "n:vFrete", ns)) },
                    { "desconto", Num(T(tot, "n:vDesc", ns)) }, { "outras", Num(T(tot, "n:vOutro", ns)) },
                    { "ipi", Num(T(tot, "n:vIPI", ns)) }, { "nota", Num(T(tot, "n:vNF", ns)) } } },
                { "protocolo", prot == null ? null : new Dictionary<string, object> {
                    { "cstat", T(prot, "n:cStat", ns) }, { "motivo", T(prot, "n:xMotivo", ns) },
                    { "numero", T(prot, "n:nProt", ns) }, { "chave", chaveProt }, { "dig_val", T(prot, "n:digVal", ns) } } },
                { "digest", dig == null ? "" : dig.InnerText.Trim() },
                { "itens", itens } };
        }

        public static bool CfopDeVenda(string cfop)
        {
            string c = U.Digitos(cfop);
            return c.Length == 4 && (c[0] == '5' || c[0] == '6') && (c[1] == '1' || c[1] == '4');
        }

        // Motivos para a nota NÃO ser lançada como compra. Vazio = ok.
        public static List<string> Problemas(Dictionary<string, object> nfe)
        {
            var p = new List<string>();
            string mod = U.Sv(U.G(nfe, "modelo"));
            if (mod != "" && mod != "55") p.Add("modelo " + mod + " (não é NF-e modelo 55)");
            string tipo = U.Sv(U.G(nfe, "tipo"));
            if (tipo == "") p.Add("XML sem o campo tpNF (não dá para saber se é venda)");
            else if (tipo != "1") p.Add("nota de ENTRADA emitida pelo vendedor (tpNF=0: devolução/retorno), não é compra");
            string fin = U.Sv(U.G(nfe, "finalidade"));
            var nomes = new Dictionary<string, string> { { "2", "complementar" }, { "3", "de ajuste" }, { "4", "de devolução" } };
            if (fin == "") p.Add("XML sem o campo finNFe");
            else if (fin != "1") p.Add("NF-e " + (nomes.ContainsKey(fin) ? nomes[fin] : "finalidade " + fin) + ", não é nota normal de venda");
            var prot = U.G(nfe, "protocolo");
            if (prot == null) p.Add("XML sem o protocolo de autorização da SEFAZ (protNFe)");
            else
            {
                string cstat = U.Sv(U.G(prot, "cstat"));
                if (!CstatAutorizada.Contains(cstat))
                    p.Add(("SEFAZ não autorizou: cStat " + (cstat == "" ? "?" : cstat) + " " + U.Sv(U.G(prot, "motivo"))).Trim());
                string chId = U.Sv(U.G(nfe, "chave_id")), chProt = U.Sv(U.G(prot, "chave"));
                if (chId != "" && chProt != "" && chId != chProt) p.Add("protocolo da SEFAZ é de outra chave");
                string dv = U.Sv(U.G(prot, "dig_val")), dg = U.Sv(U.G(nfe, "digest"));
                if (dv != "" && dg != "" && dv != dg) p.Add("XML alterado depois de autorizado (digest diferente do protocolo da SEFAZ)");
            }
            var itens = U.L(U.G(nfe, "itens"));
            var fora = itens.Select(i => U.Sv(U.G(i, "cfop"))).Where(c => !CfopDeVenda(c))
                            .Select(c => c == "" ? "?" : c).Distinct().OrderBy(c => c).ToList();
            if (fora.Count > 0) p.Add("CFOP que não é de venda (remessa, bonificação, devolução...): " + string.Join(", ", fora));
            if (itens.Count == 0) p.Add("NF-e sem itens");
            return p;
        }

        // CNPJs do certificado: subject e o campo ICP-Brasil 2.16.76.1.3.3 (CNPJ do titular).
        static List<string> CnpjsDoCertificado(X509Certificate2 cert)
        {
            var achados = new HashSet<string>();
            foreach (Match m in Regex.Matches(cert.Subject ?? "", @"(?<!\d)\d{14}(?!\d)")) achados.Add(m.Value);
            byte[] oid = { 0x06, 0x05, 0x60, 0x4C, 0x01, 0x03, 0x03 };
            foreach (X509Extension ext in cert.Extensions)
            {
                if (ext.Oid == null || ext.Oid.Value != "2.5.29.17") continue;
                byte[] raw = ext.RawData;
                for (int i = 0; i + oid.Length <= raw.Length; i++)
                {
                    bool igual = true;
                    for (int k = 0; k < oid.Length && igual; k++) igual = raw[i + k] == oid[k];
                    if (!igual) continue;
                    int ini = i + oid.Length, tam = Math.Min(32, raw.Length - ini);
                    string trecho = Encoding.GetEncoding(28591).GetString(raw, ini, tam);
                    var m = Regex.Match(trecho, @"(?<!\d)\d{14}(?!\d)");
                    if (m.Success) achados.Add(m.Value);
                }
            }
            return achados.ToList();
        }

        // Confere que o XML não foi alterado depois de assinado e que o certificado é do
        // CNPJ (raiz) do emitente. NÃO confere cadeia ICP-Brasil nem cancelamento na SEFAZ.
        public static Assinatura VerificarAssinatura(byte[] conteudo, string cnpjEmitente)
        {
            XmlDocument doc;
            try { doc = Carregar(conteudo); }
            catch (Exception e) { return new Assinatura(false, "XML inválido: " + e.Message); }
            var ns = Ns(doc);
            var inf = doc.SelectSingleNode("//n:infNFe", ns) as XmlElement;
            if (inf == null || string.IsNullOrEmpty(inf.GetAttribute("Id"))) return new Assinatura(false, "XML sem infNFe/Id");
            string alvo = "#" + inf.GetAttribute("Id");
            XmlElement sig = null;
            foreach (XmlElement s in doc.GetElementsByTagName("Signature", NsDs))
            {
                var r = s.SelectSingleNode("ds:SignedInfo/ds:Reference", ns) as XmlElement;
                if (r != null && r.GetAttribute("URI") == alvo) { sig = s; break; }
            }
            if (sig == null) return new Assinatura(null, "XML sem assinatura digital da nota");
            var noCert = sig.SelectSingleNode(".//ds:X509Certificate", ns);
            if (noCert == null) return new Assinatura(false, "assinatura sem certificado");
            try
            {
                var cert = new X509Certificate2(Convert.FromBase64String(Regex.Replace(noCert.InnerText, @"\s+", "")));
                var sx = new SignedXml(doc);
                sx.LoadXml(sig);
                if (!sx.CheckSignature(cert, true))
                    return new Assinatura(false, "assinatura digital não confere (nota alterada depois de assinada ou assinatura inválida)");
                if (!string.IsNullOrEmpty(cnpjEmitente))
                {
                    string raiz = U.Digitos(cnpjEmitente);
                    raiz = raiz.Length >= 8 ? raiz.Substring(0, 8) : raiz;
                    var cnpjs = CnpjsDoCertificado(cert);
                    if (cnpjs.Count > 0 && !cnpjs.Any(c => c.StartsWith(raiz)))
                        return new Assinatura(false, "certificado é de outro CNPJ (" + string.Join(", ", cnpjs) + ")");
                    if (cnpjs.Count == 0) return new Assinatura(true, "assinatura confere (CNPJ não encontrado no certificado)");
                }
                return new Assinatura(true, "assinatura confere");
            }
            catch (Exception e)
            {
                return new Assinatura(false, "assinatura ilegível (" + e.GetType().Name + ": " + e.Message + ")");
            }
        }

        // Confere a nota e guarda o resultado nela. manual=true: assinatura tem que conferir.
        public static void Conferir(byte[] conteudo, Dictionary<string, object> nfe, bool manual)
        {
            var probs = Problemas(nfe);
            var a = VerificarAssinatura(conteudo, U.S(U.G(U.G(nfe, "emitente"), "cnpj")));
            nfe["assinatura"] = new Dictionary<string, object> { { "ok", a.Ok }, { "motivo", a.Motivo } };
            nfe["sha256_xml"] = U.Sha256(conteudo);
            if (a.Ok == false || (manual && a.Ok != true)) probs.Add(a.Motivo);
            nfe["problemas"] = probs;
        }

        // Qualquer XML em dicionário (para o json\ de cada nota). Sem a assinatura.
        public static object ParaDicionario(XmlElement e)
        {
            var d = new Dictionary<string, object>();
            foreach (XmlAttribute a in e.Attributes)
                if (!a.Name.StartsWith("xmlns")) d["@" + a.LocalName] = a.Value;
            var filhos = e.ChildNodes.OfType<XmlElement>().Where(f => f.LocalName != "Signature").ToList();
            if (filhos.Count == 0)
            {
                string texto = e.InnerText.Trim();
                if (d.Count == 0) return texto;
                if (texto != "") d["#text"] = texto;
                return d;
            }
            foreach (var f in filhos)
            {
                object v = ParaDicionario(f);
                object atual;
                if (d.TryGetValue(f.LocalName, out atual))
                {
                    var lista = atual as List<object>;
                    if (lista == null) { lista = new List<object> { atual }; d[f.LocalName] = lista; }
                    lista.Add(v);
                }
                else d[f.LocalName] = v;
            }
            return d;
        }
    }

    // ================================================================ documentos do ML
    class Doc
    {
        public Dictionary<string, object> Meta;
        public byte[] Conteudo;
        public Doc(Dictionary<string, object> meta, byte[] conteudo) { Meta = meta; Conteudo = conteudo; }

        public bool EhXml
        {
            get
            {
                string tipo = U.Sv(U.G(Meta, "file_type")).ToLowerInvariant();
                string nome = U.Sv(U.G(Meta, "filename")).ToLowerInvariant();
                return tipo.Contains("xml") || nome.EndsWith(".xml") || U.ComecaCom(Conteudo, "<");
            }
        }
    }

    class ResultadoNotas
    {
        public List<Doc> Docs = new List<Doc>();
        public string Aviso;
    }

    static class Programa
    {
        static string Pasta;
        static string Cache { get { return Path.Combine(Pasta, "notas_ml", "cache"); } }

        static readonly Dictionary<string, string> Formas = new Dictionary<string, string> {
            { "credit_card", "cartão de crédito" }, { "debit_card", "cartão de débito" },
            { "account_money", "saldo Mercado Pago" }, { "bank_transfer", "Pix/transferência" },
            { "ticket", "boleto" }, { "digital_currency", "Mercado Crédito" }, { "digital_wallet", "carteira digital" } };

        // ------------------------------------------------------------ pedidos
        static List<object> ListarCompras(string token, string userId, DateTime inicio, DateTime agora)
        {
            const string fmt = "yyyy-MM-dd'T'HH:mm:ss'.000-03:00'";
            var pedidos = new List<object>();
            int offset = 0;
            while (true)
            {
                var qs = new Dictionary<string, string> {
                    { "buyer", userId }, { "order.date_created.from", inicio.ToString(fmt, U.Inv) },
                    { "order.date_created.to", agora.ToString(fmt, U.Inv) }, { "sort", "date_desc" },
                    { "limit", "50" }, { "offset", offset.ToString(U.Inv) } };
                var r = Api.Get(Api.Base + "/orders/search", token, qs);
                if (r.Status == 403)
                    throw new FimComErro("O Mercado Livre negou a busca de compras (403) para este aplicativo. " +
                                         "Verifique as permissões do app no painel de desenvolvedores.");
                if (r.Status != 200) throw new FimComErro("Erro ao buscar compras: " + r.Status + " " + Api.Curto(r.Texto));
                var dados = r.Json();
                var resultados = U.L(U.G(dados, "results"));
                pedidos.AddRange(resultados);
                int total = (int)U.N(U.G(U.G(dados, "paging"), "total"));
                offset += resultados.Count;
                Console.Write("\r   ... " + pedidos.Count + "/" + total + " pedidos");
                if (resultados.Count == 0 || offset >= total) break;
            }
            Console.WriteLine();
            return pedidos;
        }

        static List<object> ParcelamentoDoPedido(object pedido)
        {
            var saida = new List<object>();
            foreach (var pg in U.L(U.G(pedido, "payments")))
            {
                int n = (int)U.N(U.G(pg, "installments"));
                if (n <= 0) n = 1;
                double total = U.N(U.G(pg, "total_paid_amount"));
                if (total == 0) total = U.N(U.G(pg, "transaction_amount"));
                double parcela = U.N(U.G(pg, "installment_amount"));
                if (parcela == 0) parcela = total / n;
                saida.Add(new Dictionary<string, object> {
                    { "pagamento_id", U.G(pg, "id") }, { "status", U.G(pg, "status") }, { "forma", U.G(pg, "payment_type") },
                    { "meio", U.G(pg, "payment_method_id") }, { "parcelas", n },
                    { "valor_parcela", Math.Round(parcela, 2) }, { "total_pago", Math.Round(total, 2) } });
            }
            return saida;
        }

        static string TextoParcelamento(List<object> parcelas)
        {
            if (parcelas.Count == 0) return "sem dados de pagamento";
            var partes = new List<string>();
            foreach (var p in parcelas)
            {
                string st = U.S(U.G(p, "status"));
                if (st != null && st != "approved") continue;
                string forma = U.Sv(U.G(p, "forma"));
                string nome = Formas.ContainsKey(forma) ? Formas[forma] : forma.Replace("_", " ");
                string meio = U.Sv(U.G(p, "meio"));
                string desc = nome + (meio != "" && meio != "account_money" ? " (" + meio + ")" : "");
                int n = (int)U.N(U.G(p, "parcelas"));
                if (n > 1)
                    partes.Add(n + "x de R$ " + U.Moeda(U.N(U.G(p, "valor_parcela"))) + " (total R$ " +
                               U.Moeda(U.N(U.G(p, "total_pago"))) + ") - " + desc);
                else
                    partes.Add("à vista R$ " + U.Moeda(U.N(U.G(p, "total_pago"))) + " - " + desc);
            }
            return partes.Count > 0 ? string.Join(" + ", partes) : "pagamento não aprovado";
        }

        public static string DataBrt(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";
            DateTimeOffset d;
            if (DateTimeOffset.TryParse(texto, U.Inv, DateTimeStyles.None, out d))
                return d.ToOffset(U.Brt).ToString("yyyy-MM-dd HH:mm", U.Inv);
            return (texto.Length > 16 ? texto.Substring(0, 16) : texto).Replace("T", " ");
        }

        // ------------------------------------------------------------ notas fiscais
        static List<Doc> AnexosDoPack(string token, string packId, List<string> log)
        {
            var r = Api.Get(Api.Base + "/packs/" + packId + "/fiscal_documents", token);
            log.Add("packs/" + packId + ": " + r.Status);
            var baixados = new List<Doc>();
            if (r.Status != 200) return baixados;
            object dados;
            try { dados = r.Json(); }
            catch { log.Add("packs/" + packId + ": resposta não é JSON"); return baixados; }
            foreach (var d in U.L(U.G(dados, "fiscal_documents")))
            {
                string url = Api.Base + "/packs/" + packId + "/fiscal_documents/" + U.S(U.G(d, "id"));
                for (int t = 0; t < 2; t++)          // 404 = arquivo ainda não disponível: tenta só mais 1 vez
                {
                    var rr = Api.Get(url, token);
                    if (rr.Status == 200) { baixados.Add(new Doc(U.D(d), rr.Corpo)); break; }
                    if (rr.Status != 404 || t > 0) { log.Add("documento " + U.S(U.G(d, "id")) + ": " + rr.Status); break; }
                    Thread.Sleep(2000);
                }
            }
            return baixados;
        }

        static byte[] XmlDeResposta(Resposta r)
        {
            if (r.Status != 200) return null;
            if (U.ComecaCom(r.Corpo, "<")) return r.Corpo;
            object dados;
            try { dados = r.Json(); } catch { return null; }
            var pilha = new Stack<object>();
            pilha.Push(dados);
            while (pilha.Count > 0)
            {
                var x = pilha.Pop();
                var s = x as string;
                if (s != null) { if (s.TrimStart().StartsWith("<") && s.Contains("infNFe")) return Encoding.UTF8.GetBytes(s); continue; }
                var d = x as IDictionary;
                if (d != null) { foreach (var v in d.Values) pilha.Push(v); continue; }
                foreach (var v in U.L(x)) pilha.Push(v);
            }
            return null;
        }

        static byte[] NotaFaturador(string token, object pedido, List<string> log)
        {
            string oid = U.S(U.G(pedido, "id"));
            string sid = U.S(U.G(U.G(pedido, "seller"), "id"));
            if (!string.IsNullOrEmpty(sid))
            {
                var r = Api.Get(Api.Base + "/users/" + sid + "/invoices/orders/" + oid, token);
                log.Add("faturador: " + r.Status);
                var xml = XmlDeResposta(r);
                if (xml != null) return xml;
                if (r.Status == 200)
                {
                    object dados = null;
                    try { dados = r.Json(); } catch { }
                    var lista = dados is IDictionary ? new List<object> { dados } : U.L(dados);
                    foreach (var inv in lista)
                    {
                        string invId = U.S(U.G(inv, "id"));
                        if (string.IsNullOrEmpty(invId)) continue;
                        var rr = Api.Get(Api.Base + "/users/" + sid + "/invoices/documents/xml/" + invId + "/authorized", token);
                        log.Add("faturador xml " + invId + ": " + rr.Status);
                        xml = XmlDeResposta(rr);
                        if (xml != null) return xml;
                    }
                }
            }
            var rs = Api.Get(Api.Base + "/invoices/io/documents/stream/order/" + oid + "/xml", token);
            log.Add("stream: " + rs.Status);
            return XmlDeResposta(rs);
        }

        static byte[] PdfFaturador(string token, string oid, List<string> log)
        {
            var r = Api.Get(Api.Base + "/invoices/io/documents/stream/order/" + oid + "/pdf", token);
            log.Add("stream pdf: " + r.Status);
            return r.Status == 200 && U.ComecaCom(r.Corpo, "%PDF") ? r.Corpo : null;
        }

        static ResultadoNotas NotasDoPack(string token, string packId, List<object> pedidos)
        {
            var log = new List<string>();
            var res = new ResultadoNotas();
            res.Docs = AnexosDoPack(token, packId, log);
            foreach (var p in pedidos)                    // pedido de carrinho: tenta o id do pedido também
                if (res.Docs.Count == 0 && U.S(U.G(p, "id")) != packId) res.Docs = AnexosDoPack(token, U.S(U.G(p, "id")), log);
            if (res.Docs.Count == 0)
            {
                foreach (var p in pedidos)
                {
                    string oid = U.S(U.G(p, "id"));
                    var xml = NotaFaturador(token, p, log);
                    if (xml == null) continue;
                    res.Docs.Add(new Doc(new Dictionary<string, object> { { "id", "fat_" + oid }, { "file_type", "application/xml" } }, xml));
                    var pdf = PdfFaturador(token, oid, log);
                    if (pdf != null)
                        res.Docs.Add(new Doc(new Dictionary<string, object> { { "id", "fatpdf_" + oid },
                            { "file_type", "application/pdf" }, { "xml_id", "fat_" + oid } }, pdf));
                }
            }
            if (res.Docs.Count == 0) res.Aviso = "nota não encontrada na API (" + string.Join(", ", log) + ")";
            return res;
        }

        // ------------------------------------------------------------ cache (mesmo formato do Python)
        static ResultadoNotas DocsEmCache(string packId, bool reverSemNota)
        {
            string arq = Path.Combine(Cache, U.NomeArquivo(packId) + ".json");
            if (!File.Exists(arq)) return null;
            try
            {
                var dados = Json.LerArquivo(arq);
                object completo = U.G(dados, "completo");
                if (completo is bool && !(bool)completo)
                {
                    double idade = U.Agora() - U.N(U.G(dados, "consultado_em"));
                    if (reverSemNota || idade > Config.HorasSemNota * 3600) return null;
                }
                var res = new ResultadoNotas { Aviso = U.S(U.G(dados, "aviso")) };
                foreach (var d in U.L(U.G(dados, "docs")))
                    res.Docs.Add(new Doc(U.D(U.G(d, "meta")), File.ReadAllBytes(Path.Combine(Cache, U.S(U.G(d, "arquivo")).Replace('/', Path.DirectorySeparatorChar)))));
                return res;
            }
            catch { return null; }
        }

        static void GuardarCache(string packId, ResultadoNotas r)
        {
            U.Diretorio(Path.Combine(Cache, "arquivos"));
            var lista = new List<object>();
            for (int k = 0; k < r.Docs.Count; k++)
            {
                var d = r.Docs[k];
                string nome = "arquivos/" + U.NomeArquivo(packId) + "_" + k + "." + (d.EhXml ? "xml" : "pdf");
                File.WriteAllBytes(Path.Combine(Cache, nome.Replace('/', Path.DirectorySeparatorChar)), d.Conteudo);
                lista.Add(new Dictionary<string, object> { { "meta", d.Meta }, { "arquivo", nome } });
            }
            bool completo = r.Docs.Any(d => d.EhXml);
            Json.Gravar(Path.Combine(Cache, U.NomeArquivo(packId) + ".json"), new Dictionary<string, object> {
                { "pack_id", packId }, { "completo", completo }, { "consultado_em", U.Agora() },
                { "aviso", completo ? null : r.Aviso }, { "docs", lista } });
        }

        static object Numero(string s)
        {
            long v;
            return long.TryParse(s, NumberStyles.Integer, U.Inv, out v) ? (object)v : s;
        }

        // ------------------------------------------------------------ montagem
        static List<Dictionary<string, object>> MontarCompras(string token, List<object> pedidos, string pasta, bool reverSemNota)
        {
            foreach (var sub in new[] { "xml", "json", "pdf", "pdf_vendedor" }) U.Diretorio(Path.Combine(pasta, sub));
            var packs = new Dictionary<string, List<object>>();
            var ordem = new List<string>();
            foreach (var p in pedidos)
            {
                if (U.S(U.G(p, "status")) == "cancelled") continue;
                string chave = U.S(U.G(p, "pack_id"));
                if (string.IsNullOrEmpty(chave)) chave = U.S(U.G(p, "id"));
                if (!packs.ContainsKey(chave)) { packs[chave] = new List<object>(); ordem.Add(chave); }
                packs[chave].Add(p);
            }
            var compras = new List<Dictionary<string, object>>();
            int k = 0;
            foreach (var packId in ordem)
            {
                Console.Write("\r   ... notas " + (++k) + "/" + ordem.Count);
                var peds = packs[packId];
                if (!peds.Any(p => U.L(U.G(p, "payments")).Count > 0))          // garante os pagamentos
                    peds = peds.Select(p => Api.GetJson(Api.Base + "/orders/" + U.S(U.G(p, "id")), token)).ToList();
                var parcelas = peds.SelectMany(ParcelamentoDoPedido).ToList();
                var itensPedido = new List<object>();
                foreach (var p in peds)
                    foreach (var i in U.L(U.G(p, "order_items")))
                    {
                        double q = U.N(U.G(i, "quantity")), pu = U.N(U.G(i, "unit_price"));
                        itensPedido.Add(new Dictionary<string, object> {
                            { "codigo", U.Sv(U.G(U.G(i, "item"), "id")) }, { "descricao", U.Sv(U.G(U.G(i, "item"), "title")) },
                            { "quantidade", q }, { "valor_unitario", pu }, { "valor_total", q * pu } });
                    }

                var r = DocsEmCache(packId, reverSemNota);
                if (r == null) { r = NotasDoPack(token, packId, peds); GuardarCache(packId, r); }
                string aviso = r.Aviso;

                var notas = new List<KeyValuePair<Dictionary<string, object>, Dictionary<string, object>>>();
                var pdfs = new List<Doc>();
                foreach (var d in r.Docs)
                {
                    string nomeBase = U.NomeArquivo(packId + "_" + U.Sv(U.G(d.Meta, "id")));
                    if (!d.EhXml) { pdfs.Add(d); continue; }
                    Dictionary<string, object> nfe = null;
                    try { nfe = NFe.Ler(d.Conteudo); } catch (XmlException) { }
                    File.WriteAllBytes(Path.Combine(pasta, "xml", nomeBase + ".xml"), d.Conteudo);
                    if (nfe == null) continue;
                    NFe.Conferir(d.Conteudo, nfe, false);
                    nfe["origem_xml"] = "mercado_livre";
                    nfe["xml"] = "xml/" + nomeBase + ".xml";
                    string nome = U.NomeArquivo(U.Sv(nfe["chave"]) != "" ? U.Sv(nfe["chave"]) : nomeBase);
                    try { Json.Gravar(Path.Combine(pasta, "json", nome + ".json"), NFe.ParaDicionario(NFe.Carregar(d.Conteudo).DocumentElement)); }
                    catch { }
                    notas.Add(new KeyValuePair<Dictionary<string, object>, Dictionary<string, object>>(d.Meta, nfe));
                }
                // liga cada PDF à sua nota: pela ligação do faturador, pela chave dentro do PDF
                // ou, se for uma nota e um PDF, um com o outro
                var ligados = new Dictionary<int, byte[]>();
                var sobra = new List<Doc>();
                foreach (var pdf in pdfs)
                {
                    int alvo = -1;
                    string xmlId = U.S(U.G(pdf.Meta, "xml_id"));
                    if (xmlId != null) alvo = notas.FindIndex(n => U.S(U.G(n.Key, "id")) == xmlId);
                    if (alvo < 0)
                    {
                        string texto = Encoding.GetEncoding(28591).GetString(pdf.Conteudo);
                        alvo = notas.FindIndex(n => U.Sv(n.Value["chave"]).Length == 44 && texto.Contains(U.Sv(n.Value["chave"])));
                    }
                    if (alvo >= 0 && !ligados.ContainsKey(alvo)) ligados[alvo] = pdf.Conteudo;
                    else sobra.Add(pdf);
                }
                if (notas.Count == 1 && !ligados.ContainsKey(0) && sobra.Count == 1) { ligados[0] = sobra[0].Conteudo; sobra.Clear(); }
                foreach (var kv in ligados)
                {
                    var nfe = notas[kv.Key].Value;
                    string nome = U.NomeArquivo(U.Sv(nfe["chave"]) != "" ? U.Sv(nfe["chave"]) : packId + "_" + kv.Key);
                    File.WriteAllBytes(Path.Combine(pasta, "pdf", nome + ".pdf"), kv.Value);
                    nfe["pdf"] = "pdf/" + nome + ".pdf";
                }
                foreach (var s in sobra)
                    File.WriteAllBytes(Path.Combine(pasta, "pdf_vendedor", U.NomeArquivo(packId + "_" + U.Sv(U.G(s.Meta, "id"))) + ".pdf"), s.Conteudo);
                if (notas.Count == 0 && r.Docs.Count > 0) aviso = "vendedor enviou só PDF (salvo em pdf_vendedor)";
                else if (notas.Count > 0) aviso = null;

                var primeiro = peds[0];
                compras.Add(new Dictionary<string, object> {
                    { "pack_id", Numero(packId) },
                    { "pedidos", peds.Select(p => U.G(p, "id")).ToList() },
                    { "data", DataBrt(U.S(U.G(primeiro, "date_created"))) },
                    { "vendedor", U.Sv(U.G(U.G(primeiro, "seller"), "nickname")) },
                    { "status", peds.Select(p => U.G(p, "status")).ToList() },
                    { "valor_pedidos", peds.Sum(p => U.N(U.G(p, "paid_amount")) != 0 ? U.N(U.G(p, "paid_amount")) : U.N(U.G(p, "total_amount"))) },
                    { "parcelamento", parcelas },
                    { "parcelamento_texto", TextoParcelamento(parcelas) },
                    { "notas", notas.Select(n => (object)n.Value).ToList() },
                    { "itens_pedido", itensPedido },
                    { "aviso", aviso } });
            }
            Console.WriteLine();
            return compras.OrderByDescending(c => U.Sv(c["data"])).ToList();
        }

        // XMLs baixados à mão: só entram com assinatura válida e se forem nota de venda.
        static void ImportarXmlsManuais(List<Dictionary<string, object>> compras, string pastaXmls, string pasta)
        {
            var arquivos = Directory.GetFiles(pastaXmls, "*.xml").OrderBy(a => a).ToList();
            if (arquivos.Count == 0) { Console.WriteLine("Nenhum .xml em " + pastaXmls); return; }
            var semNota = compras.Where(c => U.L(c["notas"]).Count == 0).ToList();
            int usados = 0;
            foreach (var arq in arquivos)
            {
                byte[] conteudo = File.ReadAllBytes(arq);
                string nomeArq = Path.GetFileName(arq);
                Dictionary<string, object> nfe = null;
                try { nfe = NFe.Ler(conteudo); } catch (XmlException) { }
                if (nfe == null) { Console.WriteLine("   ignorado (não é NF-e): " + nomeArq); continue; }
                NFe.Conferir(conteudo, nfe, true);
                var probs = (List<string>)nfe["problemas"];
                if (probs.Count > 0) { Console.WriteLine("   ignorado " + nomeArq + " (NF " + nfe["numero"] + "): " + string.Join("; ", probs)); continue; }
                string texto = Encoding.UTF8.GetString(conteudo);
                Dictionary<string, object> alvo = semNota.FirstOrDefault(c =>
                    U.L(c["pedidos"]).Select(U.S).Concat(new[] { U.S(c["pack_id"]) }).Any(o => !string.IsNullOrEmpty(o) && texto.Contains(o)));
                if (alvo == null)
                {
                    double vnf = U.N(U.G(nfe["totais"], "nota"));
                    var cands = semNota.Where(c =>
                    {
                        if (Math.Abs(U.N(c["valor_pedidos"]) - vnf) > 0.05) return false;
                        DateTime de, dc;
                        string em = U.Sv(nfe["emissao"]), dt = U.Sv(c["data"]);
                        if (em.Length < 10 || dt.Length < 10 ||
                            !DateTime.TryParseExact(em.Substring(0, 10), "yyyy-MM-dd", U.Inv, DateTimeStyles.None, out de) ||
                            !DateTime.TryParseExact(dt.Substring(0, 10), "yyyy-MM-dd", U.Inv, DateTimeStyles.None, out dc)) return true;
                        double dias = (de - dc).TotalDays;
                        return dias >= -1 && dias <= 45;
                    }).ToList();
                    alvo = cands.Count == 1 ? cands[0] : null;
                }
                if (alvo == null)
                {
                    Console.WriteLine("   não consegui ligar a uma compra: " + nomeArq + " (NF " + nfe["numero"] + ", R$ " +
                                      U.Moeda(U.N(U.G(nfe["totais"], "nota"))) + ")");
                    continue;
                }
                nfe["xml"] = "xml/" + nomeArq;
                nfe["origem_xml"] = "manual";
                string pdfIrmao = Path.ChangeExtension(arq, ".pdf");
                if (File.Exists(pdfIrmao))
                {
                    File.Copy(pdfIrmao, Path.Combine(pasta, "pdf", Path.GetFileName(pdfIrmao)), true);
                    nfe["pdf"] = "pdf/" + Path.GetFileName(pdfIrmao);
                }
                ((List<object>)alvo["notas"]).Add(nfe);
                alvo["aviso"] = null;
                semNota.Remove(alvo);
                File.WriteAllBytes(Path.Combine(pasta, "xml", nomeArq), conteudo);
                usados++;
            }
            Console.WriteLine("XMLs manuais encaixados: " + usados + "/" + arquivos.Count);
        }

        // ------------------------------------------------------------ saídas
        static void SalvarSaidas(List<Dictionary<string, object>> compras, string pasta, string periodo)
        {
            Json.Gravar(Path.Combine(pasta, "compras.json"), compras);

            var csv = new StringBuilder();
            string[] campos = { "data", "pedidos", "nf_numero", "nf_chave", "fornecedor_cnpj", "fornecedor_nome", "item", "codigo",
                                "ean", "descricao", "ncm", "cfop", "unidade", "quantidade", "valor_unitario", "desconto",
                                "valor_total", "parcelamento", "origem", "problemas_da_nota" };
            csv.AppendLine(string.Join(";", campos));
            Func<string, string> c = s => { s = s ?? ""; return s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; };
            foreach (var cp in compras)
            {
                string data = U.Sv(cp["data"]), peds = string.Join(",", U.L(cp["pedidos"]).Select(U.S)), parc = U.Sv(cp["parcelamento_texto"]);
                var notas = U.L(cp["notas"]);
                if (notas.Count > 0)
                    foreach (var n in notas)
                        foreach (var i in U.L(U.G(n, "itens")))
                            csv.AppendLine(string.Join(";", new[] { data, peds, U.Sv(U.G(n, "numero")), U.Sv(U.G(n, "chave")),
                                U.Sv(U.G(U.G(n, "emitente"), "cnpj")), U.Sv(U.G(U.G(n, "emitente"), "nome")), U.Sv(U.G(i, "item")),
                                U.Sv(U.G(i, "codigo")), U.Sv(U.G(i, "ean")), U.Sv(U.G(i, "descricao")), U.Sv(U.G(i, "ncm")),
                                U.Sv(U.G(i, "cfop")), U.Sv(U.G(i, "unidade")), U.Qtd(U.N(U.G(i, "quantidade"))),
                                U.Moeda(U.N(U.G(i, "valor_unitario"))), U.Moeda(U.N(U.G(i, "desconto"))),
                                U.Moeda(U.N(U.G(i, "valor_total"))), parc, "XML NF-e",
                                string.Join("; ", U.L(U.G(n, "problemas")).Select(U.S)) }.Select(c)));
                else
                {
                    int k = 0;
                    foreach (var i in U.L(cp["itens_pedido"]))
                        csv.AppendLine(string.Join(";", new[] { data, peds, "", "", "", U.Sv(cp["vendedor"]), (++k).ToString(),
                            U.Sv(U.G(i, "codigo")), "", U.Sv(U.G(i, "descricao")), "", "", "un", U.Qtd(U.N(U.G(i, "quantidade"))),
                            U.Moeda(U.N(U.G(i, "valor_unitario"))), "", U.Moeda(U.N(U.G(i, "valor_total"))), parc,
                            "pedido ML (" + U.Sv(cp["aviso"]) + ")", "" }.Select(c)));
                }
            }
            File.WriteAllText(Path.Combine(pasta, "itens.csv"), csv.ToString(), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(pasta, "relatorio_compras.html"), Relatorio(compras, periodo), new UTF8Encoding(false));
        }

        static string Relatorio(List<Dictionary<string, object>> compras, string periodo)
        {
            var h = new StringBuilder();
            h.Append("<!DOCTYPE html><html lang='pt-BR'><head><meta charset='utf-8'><title>Compras Mercado Livre</title><style>")
             .Append("body{font-family:Segoe UI,Arial,sans-serif;font-size:12px;margin:16px}table{border-collapse:collapse;width:100%;margin:6px 0 14px}")
             .Append("th,td{border:1px solid #999;padding:3px 5px;vertical-align:top}th{background:#e8e8e8}td.n{text-align:right}")
             .Append(".ruim{color:#b00020;font-weight:bold}h3{margin:14px 0 2px}@media print{h3{page-break-after:avoid}}</style></head><body>");
            double total = compras.Sum(c => U.N(c["valor_pedidos"]));
            h.Append("<h1>Compras no Mercado Livre — notas fiscais e produtos</h1><p>Período: ").Append(U.Html(periodo))
             .Append(" | Compras: ").Append(compras.Count).Append(" | Valor total: R$ ").Append(U.Moeda(total))
             .Append(" | Gerado em ").Append(U.AgoraBrt().ToString("dd/MM/yyyy HH:mm", U.Inv)).Append("</p>");
            h.Append("<h2>Resumo</h2><table><tr><th>Data</th><th>Pedido(s)</th><th>Vendedor / Emitente</th><th>NF</th><th>Parcelamento</th><th>Valor (R$)</th><th>Nota</th></tr>");
            foreach (var c in compras)
            {
                var notas = U.L(c["notas"]);
                string nf = notas.Count > 0 ? string.Join(", ", notas.Select(n => U.Sv(U.G(n, "numero")))) : "-";
                string emit = notas.Count > 0 ? U.Sv(U.G(U.G(notas[0], "emitente"), "nome")) : U.Sv(c["vendedor"]);
                bool ruim = notas.Any(n => U.L(U.G(n, "problemas")).Count > 0);
                string st = notas.Count > 0 ? (ruim ? "<span class='ruim'>XML COM PROBLEMA</span>" : "XML") : U.Html(U.Sv(c["aviso"]));
                string dt = U.Sv(c["data"]);
                h.Append("<tr><td>").Append(U.Html(dt.Length >= 10 ? dt.Substring(0, 10) : dt)).Append("</td><td>")
                 .Append(U.Html(string.Join(", ", U.L(c["pedidos"]).Select(U.S)))).Append("</td><td>").Append(U.Html(emit))
                 .Append("</td><td>").Append(U.Html(nf)).Append("</td><td>").Append(U.Html(U.Sv(c["parcelamento_texto"])))
                 .Append("</td><td class='n'>").Append(U.Moeda(U.N(c["valor_pedidos"]))).Append("</td><td>").Append(st).Append("</td></tr>");
            }
            h.Append("</table><h2>Produtos por compra</h2>");
            foreach (var c in compras)
            {
                h.Append("<h3>Pedido(s) ").Append(U.Html(string.Join(", ", U.L(c["pedidos"]).Select(U.S)))).Append(" — ")
                 .Append(U.Html(U.Sv(c["data"]))).Append("</h3><div><b>Parcelamento:</b> ").Append(U.Html(U.Sv(c["parcelamento_texto"]))).Append("</div>");
                var notas = U.L(c["notas"]);
                foreach (var n in notas)
                {
                    var e = U.G(n, "emitente");
                    h.Append("<div><b>NF-e ").Append(U.Html(U.Sv(U.G(n, "numero")))).Append("</b> série ").Append(U.Html(U.Sv(U.G(n, "serie"))))
                     .Append(" — emissão ").Append(U.Html(U.Sv(U.G(n, "emissao")))).Append(" — <b>").Append(U.Html(U.Sv(U.G(e, "nome"))))
                     .Append("</b> CNPJ ").Append(U.Html(U.Sv(U.G(e, "cnpj")))).Append(" ").Append(U.Html(U.Sv(U.G(e, "uf"))))
                     .Append("<br><small>Chave: ").Append(U.Html(U.Sv(U.G(n, "chave")))).Append("</small></div>");
                    var probs = U.L(U.G(n, "problemas"));
                    if (probs.Count > 0)
                        h.Append("<div class='ruim'>Não lançar como compra: ").Append(U.Html(string.Join("; ", probs.Select(U.S)))).Append("</div>");
                    h.Append("<table><tr><th>#</th><th>Código</th><th>EAN</th><th>Descrição do produto</th><th>NCM</th><th>CFOP</th><th>Un</th><th>Qtd</th><th>V. unit</th><th>Desc.</th><th>V. total</th></tr>");
                    foreach (var i in U.L(U.G(n, "itens")))
                    {
                        string ean = U.Sv(U.G(i, "ean"));
                        h.Append("<tr><td>").Append(U.Html(U.Sv(U.G(i, "item")))).Append("</td><td>").Append(U.Html(U.Sv(U.G(i, "codigo"))))
                         .Append("</td><td>").Append(U.Html(ean == "" || ean == "SEM GTIN" ? "-" : ean)).Append("</td><td>")
                         .Append(U.Html(U.Sv(U.G(i, "descricao")))).Append("</td><td>").Append(U.Html(U.Sv(U.G(i, "ncm"))))
                         .Append("</td><td>").Append(U.Html(U.Sv(U.G(i, "cfop")))).Append("</td><td>").Append(U.Html(U.Sv(U.G(i, "unidade"))))
                         .Append("</td><td class='n'>").Append(U.Qtd(U.N(U.G(i, "quantidade")))).Append("</td><td class='n'>")
                         .Append(U.Moeda(U.N(U.G(i, "valor_unitario")))).Append("</td><td class='n'>").Append(U.Moeda(U.N(U.G(i, "desconto"))))
                         .Append("</td><td class='n'>").Append(U.Moeda(U.N(U.G(i, "valor_total")))).Append("</td></tr>");
                    }
                    var t = U.G(n, "totais");
                    h.Append("<tr><td colspan='10'><b>Totais da nota</b> — produtos R$ ").Append(U.Moeda(U.N(U.G(t, "produtos"))))
                     .Append(" | frete R$ ").Append(U.Moeda(U.N(U.G(t, "frete")))).Append(" | desconto R$ ").Append(U.Moeda(U.N(U.G(t, "desconto"))))
                     .Append(" | outras R$ ").Append(U.Moeda(U.N(U.G(t, "outras")))).Append(" | IPI R$ ").Append(U.Moeda(U.N(U.G(t, "ipi"))))
                     .Append("</td><td class='n'><b>").Append(U.Moeda(U.N(U.G(t, "nota")))).Append("</b></td></tr></table>");
                }
                if (notas.Count == 0)
                {
                    h.Append("<div class='ruim'>Sem XML da nota (").Append(U.Html(U.Sv(c["aviso"]))).Append("). Itens do pedido no Mercado Livre:</div>")
                     .Append("<table><tr><th>#</th><th>Código ML</th><th>Descrição do produto</th><th>Qtd</th><th>V. unit</th><th>V. total</th></tr>");
                    int k = 0;
                    foreach (var i in U.L(c["itens_pedido"]))
                        h.Append("<tr><td>").Append(++k).Append("</td><td>").Append(U.Html(U.Sv(U.G(i, "codigo")))).Append("</td><td>")
                         .Append(U.Html(U.Sv(U.G(i, "descricao")))).Append("</td><td class='n'>").Append(U.Qtd(U.N(U.G(i, "quantidade"))))
                         .Append("</td><td class='n'>").Append(U.Moeda(U.N(U.G(i, "valor_unitario")))).Append("</td><td class='n'>")
                         .Append(U.Moeda(U.N(U.G(i, "valor_total")))).Append("</td></tr>");
                    h.Append("</table>");
                }
            }
            return h.Append("</body></html>").ToString();
        }

        static void Diagnostico(string token, string pedido)
        {
            var p = Api.GetJson(Api.Base + "/orders/" + pedido, token);
            string oid = U.S(U.G(p, "id")), pack = U.S(U.G(p, "pack_id")) ?? oid, sid = U.S(U.G(U.G(p, "seller"), "id"));
            Console.WriteLine("pedido " + oid + " | pack " + pack + " | vendedor " + sid + " | envio " + U.S(U.G(U.G(p, "shipping"), "id")));
            foreach (var rota in new[] { "/packs/" + pack + "/fiscal_documents", "/packs/" + oid + "/fiscal_documents",
                                         "/users/" + sid + "/invoices/orders/" + oid,
                                         "/invoices/io/documents/stream/order/" + oid + "/xml",
                                         "/invoices/io/documents/stream/order/" + oid + "/pdf" })
            {
                var r = Api.Get(Api.Base + rota, token, null, 1);
                Console.WriteLine("\n" + r.Status + " " + rota + "\n   " + r.Tipo + "\n   " + Api.Curto(r.Texto).Replace("\n", " "));
            }
        }

        // ------------------------------------------------------------ main
        // Chamado pelo SmartCpg (o programa é um só): baixa as notas na pasta indicada.
        public static int Rodar(string[] args, string pastaBase)
        {
            Pasta = pastaBase;
            Autenticacao.Pasta = Pasta;
            bool pausa = !args.Contains("--sem-pausa");
            int codigoSaida = 0;
            try
            {
                int dias = Config.DiasPadrao;
                DateTime? de = null, ate = null;
                string xmls = null, diagnostico = null, codigo = null;
                bool rever = false;
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    Func<string> prox = () =>
                    {
                        if (i + 1 >= args.Length) throw new FimComErro("Falta o valor depois de " + a);
                        return args[++i];
                    };
                    if (a == "--dias") { if (!int.TryParse(prox(), out dias) || dias < 1) throw new FimComErro("--dias precisa de um número"); }
                    else if (a == "--de" || a == "--ate")
                    {
                        DateTime d;
                        string t = prox();
                        if (!DateTime.TryParseExact(t, new[] { "dd/MM/yyyy", "yyyy-MM-dd", "d/M/yyyy" }, U.Inv, System.Globalization.DateTimeStyles.None, out d))
                            throw new FimComErro(a + " precisa de uma data dd/mm/aaaa (veio '" + t + "')");
                        if (a == "--de") de = d; else ate = d;
                    }
                    else if (a == "--xmls") xmls = prox();
                    else if (a == "--diagnostico") diagnostico = prox();
                    else if (a == "--codigo") codigo = prox();
                    else if (a == "--tokens") Autenticacao.ArqTokensEscolhido = prox();
                    else if (a == "--rever-sem-nota") rever = true;
                    else if (a == "--sem-pausa") { }
                    else if (a == "--ajuda" || a == "-h" || a == "/?")
                    {
                        Console.WriteLine("MlNotasCompras.exe [--dias N] [--codigo URL] [--tokens ARQUIVO] [--xmls PASTA] [--diagnostico PEDIDO] [--rever-sem-nota] [--sem-pausa]");
                        return 0;
                    }
                    else throw new FimComErro("Opção desconhecida: " + a + " (use --ajuda)");
                }

                string token = Autenticacao.ObterToken(codigo);
                if (diagnostico != null) { Diagnostico(token, diagnostico); return 0; }
                var eu = Api.GetJson(Api.Base + "/users/me", token);
                Console.WriteLine("Conta: " + U.S(U.G(eu, "nickname")) + " (id " + U.S(U.G(eu, "id")) + ")");
                DateTime fim = ate.HasValue ? ate.Value.Date.AddDays(1).AddSeconds(-1) : U.AgoraBrt();
                if (fim > U.AgoraBrt()) fim = U.AgoraBrt();
                DateTime ini = de.HasValue ? de.Value.Date : fim.Date.AddDays(-dias);
                if (ini > fim) throw new FimComErro("A data inicial (" + ini.ToString("dd/MM/yyyy", U.Inv) + ") é depois da final.");
                Console.WriteLine("Buscando compras de " + ini.ToString("dd/MM/yyyy", U.Inv) + " a " + fim.ToString("dd/MM/yyyy", U.Inv) + "...");
                var pedidos = ListarCompras(token, U.S(U.G(eu, "id")), ini, fim);
                if (pedidos.Count == 0) { Console.WriteLine("Nenhuma compra encontrada no período."); return 0; }

                string pasta = Path.Combine(Pasta, "notas_ml", U.AgoraBrt().ToString("yyyyMMdd", U.Inv));
                Console.WriteLine("Baixando notas fiscais...");
                var compras = MontarCompras(token, pedidos, pasta, rever);
                if (xmls != null) ImportarXmlsManuais(compras, xmls, pasta);
                string periodo = ini.ToString("dd/MM/yyyy", U.Inv) + " a " + fim.ToString("dd/MM/yyyy", U.Inv);
                SalvarSaidas(compras, pasta, periodo);

                int comXml = compras.Count(c => U.L(c["notas"]).Count > 0);
                Console.WriteLine("\nCompras: " + compras.Count + " | com XML: " + comXml + " | sem XML: " + (compras.Count - comXml));
                foreach (var c in compras)
                {
                    var notas = U.L(c["notas"]);
                    if (notas.Count == 0) Console.WriteLine("   sem XML: pedido " + U.S(U.L(c["pedidos"]).FirstOrDefault()) + " - " + U.S(c["aviso"]));
                    foreach (var n in notas)
                    {
                        var probs = U.L(U.G(n, "problemas"));
                        if (probs.Count > 0)
                            Console.WriteLine("   NF " + U.S(U.G(n, "numero")) + " (pedido " + U.S(U.L(c["pedidos"]).FirstOrDefault()) +
                                              ") NÃO é compra comum: " + string.Join("; ", probs.Select(U.S)));
                    }
                }
                Console.WriteLine("Arquivos em: " + pasta);
            }
            catch (FimComErro e) { Console.WriteLine("\nERRO: " + e.Message); codigoSaida = 1; }
            catch (Exception e) { Console.WriteLine("\nERRO inesperado: " + e); codigoSaida = 2; }
            finally
            {
                if (pausa)
                {
                    Console.WriteLine("\nAperte Enter para fechar.");
                    try { Console.ReadLine(); } catch { }
                }
            }
            return codigoSaida;
        }
    }
}
