using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SmartCpgApp
{
    // ---------------------------------------------------------------- pasta de dados
    public static class Pastas
    {
        // Opções de gravação do JSON com o "resolver" explícito: no programa publicado o .NET pode vir
        // com a serialização por reflexão desligada e aí dá "must specify a TypeInfoResolver".
        public static readonly System.Text.Json.JsonSerializerOptions JsonBonito = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
        };

        // Tudo do programa fica aqui: configuração, tokens do Mercado Livre, notas baixadas,
        // conferências (cache da revisão), relatórios e o registro do que já foi lançado.
        public static string Dados
        {
            get
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SmartCpg");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public static string Config { get { return Path.Combine(Dados, "SmartCpg.config.json"); } }
        public static string MlApp { get { return Path.Combine(Dados, "ml_app.json"); } }
        public static string MlTokens { get { return Path.Combine(Dados, "ml_tokens.json"); } }
    }

    // ---------------------------------------------------------------- ajustes (SmartCpg.config.json + ml_app.json)
    public class Ajustes
    {
        public string SqlServidor = "", SqlBanco = "smart_hml", SqlUsuario = "", SqlSenha = "";
        public string Usuario = "";
        public bool IaAtiva = true;
        public string IaProvedor = "lmstudio", IaChave = "";
        public string IaUrl = "http://localhost:1234/v1", IaModelo = "google/gemma-4-e4b";
        public const string UrlGemini = "https://generativelanguage.googleapis.com/v1beta/openai";
        public int IaTimeout = 120;
        public string MlClientId = "", MlSecret = "", MlRedirect = "";   // preenchidos na aba Configuração (ml_app.json)
        public string BancoProducaoLiberado = "";      // nome digitado para liberar um banco diferente do smart_hml
        public bool TudoBaixar = true, TudoCadastrar = true, TudoLancar = true, ReverSemNota;
        // Hospital: o que muda de um hospital para outro (vai no SmartCpg.config.json)
        public string CartaoId = "COMPRAS CARTAO BB", FormaPagamento = "TRANSFERENCIA", Pagamento = "1", ContaBancaria = "107";
        public string CnpjHospital = "", Modelo = "", ModeloCfo = "161", SetorPadrao = "999", ContaPadrao = "12";
        public int DiaVencimento = 10;
        public List<string> CfosProibidas = new List<string>();     // classes que a IA/regras não podem usar

        public bool Configurado
        {
            get { return !string.IsNullOrWhiteSpace(SqlServidor) && !string.IsNullOrWhiteSpace(SqlUsuario) && !string.IsNullOrWhiteSpace(Usuario); }
        }

        static JsonObject LerObj(string arq)
        {
            try
            {
                if (File.Exists(arq)) return JsonNode.Parse(File.ReadAllText(arq, Encoding.UTF8)) as JsonObject ?? new JsonObject();
            }
            catch { }
            return new JsonObject();
        }

        static string S(JsonNode n, string padrao)
        {
            try { return n == null ? padrao : n.GetValue<string>() ?? padrao; } catch { return n == null ? padrao : n.ToString(); }
        }

        public static Ajustes Carregar()
        {
            var a = new Ajustes();
            var c = LerObj(Pastas.Config);
            var sql = c["sql"] as JsonObject;
            if (sql != null)
            {
                a.SqlServidor = S(sql["servidor"], a.SqlServidor); a.SqlBanco = S(sql["banco"], a.SqlBanco);
                a.SqlUsuario = S(sql["usuario"], a.SqlUsuario); a.SqlSenha = S(sql["senha"], a.SqlSenha);
            }
            a.Usuario = S(c["usuario_padrao"], a.Usuario);
            var llm = c["llm"] as JsonObject;
            if (llm != null)
            {
                try { if (llm["ativo"] != null) a.IaAtiva = llm["ativo"].GetValue<bool>(); } catch { }
                a.IaUrl = S(llm["url"], a.IaUrl); a.IaModelo = S(llm["nome_modelo"], a.IaModelo);
                a.IaProvedor = S(llm["provedor"], a.IaProvedor); a.IaChave = S(llm["chave"], "");
                try { if (llm["timeout"] != null) a.IaTimeout = llm["timeout"].GetValue<int>(); } catch { }
            }
            var app = c["app"] as JsonObject;
            if (app != null)
            {
                a.BancoProducaoLiberado = S(app["banco_liberado"], "");
                Func<string, bool, bool> b = (k, p) => { try { return app[k] == null ? p : app[k].GetValue<bool>(); } catch { return p; } };
                a.TudoBaixar = b("baixar", true); a.TudoCadastrar = b("cadastrar", true); a.TudoLancar = b("lancar", true);
                a.ReverSemNota = b("rever_sem_nota", false);
            }
            a.CartaoId = S(c["cartao_id"], a.CartaoId); a.FormaPagamento = S(c["forma_pagamento"], a.FormaPagamento);
            a.Pagamento = S(c["pagamento"], a.Pagamento); a.ContaBancaria = S(c["conta_bancaria"], a.ContaBancaria);
            a.CnpjHospital = S(c["cnpj_hospital"], a.CnpjHospital); a.Modelo = S(c["modelo"], a.Modelo);
            a.ModeloCfo = S(c["modelo_cfo"], a.ModeloCfo); a.SetorPadrao = S(c["setor_padrao"], a.SetorPadrao);
            a.ContaPadrao = S(c["conta_padrao"], a.ContaPadrao);
            int dia;
            if (int.TryParse(S(c["cartao_dia_vencimento"], ""), out dia) && dia >= 1 && dia <= 31) a.DiaVencimento = dia;
            var proib = c["cfos_proibidas"] as JsonArray;
            if (proib != null) a.CfosProibidas = proib.Select(x => S(x, "").Trim()).Where(x => x != "").ToList();
            var ml = LerObj(Pastas.MlApp);
            a.MlClientId = S(ml["client_id"], a.MlClientId);
            a.MlSecret = S(ml["client_secret"], a.MlSecret);
            a.MlRedirect = S(ml["redirect_uri"], a.MlRedirect);
            return a;
        }

        public void Salvar()
        {
            // preserva as outras chaves do arquivo (colunas_regra, contadores...)
            var c = LerObj(Pastas.Config);
            c["sql"] = new JsonObject { ["servidor"] = SqlServidor, ["banco"] = SqlBanco, ["usuario"] = SqlUsuario, ["senha"] = SqlSenha };
            c["usuario_padrao"] = Usuario;
            var llm = c["llm"] as JsonObject ?? new JsonObject();
            llm["ativo"] = IaAtiva; llm["url"] = IaUrl; llm["nome_modelo"] = IaModelo; llm["timeout"] = IaTimeout;
            llm["provedor"] = IaProvedor; llm["chave"] = IaChave;
            c["llm"] = llm;
            c["app"] = new JsonObject { ["banco_liberado"] = BancoProducaoLiberado, ["baixar"] = TudoBaixar, ["cadastrar"] = TudoCadastrar,
                                        ["lancar"] = TudoLancar, ["rever_sem_nota"] = ReverSemNota };
            c["cartao_id"] = CartaoId; c["forma_pagamento"] = FormaPagamento; c["pagamento"] = Pagamento;
            c["conta_bancaria"] = ContaBancaria; c["cnpj_hospital"] = CnpjHospital; c["modelo"] = Modelo; c["modelo_cfo"] = ModeloCfo;
            var arr = new JsonArray();
            foreach (var x in CfosProibidas) arr.Add(JsonValue.Create(x));
            c["cfos_proibidas"] = arr;
            c["setor_padrao"] = SetorPadrao; c["conta_padrao"] = ContaPadrao; c["cartao_dia_vencimento"] = DiaVencimento;
            File.WriteAllText(Pastas.Config, c.ToJsonString(Pastas.JsonBonito), new UTF8Encoding(false));
            var ml = LerObj(Pastas.MlApp);
            ml["client_id"] = MlClientId; ml["client_secret"] = MlSecret; ml["redirect_uri"] = MlRedirect;
            File.WriteAllText(Pastas.MlApp, ml.ToJsonString(Pastas.JsonBonito), new UTF8Encoding(false));
        }

        public bool BancoEhTeste { get { return string.Equals(SqlBanco.Trim(), "smart_hml", StringComparison.OrdinalIgnoreCase); } }

        // argumentos que valem para toda execução do lançador
        public List<string> ArgsComuns()
        {
            var r = new List<string>();
            if (!BancoEhTeste && string.Equals(BancoProducaoLiberado.Trim(), SqlBanco.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                r.Add("--liberar-banco"); r.Add(SqlBanco.Trim());
            }
            r.Add("--sem-pausa");
            return r;
        }

        public string LinkAutorizacao()
        {
            return "https://auth.mercadolivre.com.br/authorization?response_type=code&client_id=" + Uri.EscapeDataString(MlClientId) +
                   "&redirect_uri=" + Uri.EscapeDataString(MlRedirect);
        }
    }

    // ---------------------------------------------------------------- importação de JSON do Mercado Livre
    public static class ImportarJson
    {
        // Devolve o tipo do arquivo: "app" (client_id/secret), "tokens", "compras" ou null.
        public static string Tipo(string arq, out JsonNode lido)
        {
            lido = null;
            try { lido = JsonNode.Parse(File.ReadAllText(arq, Encoding.UTF8)); } catch { return null; }
            var o = lido as JsonObject;
            if (o != null)
            {
                if (o["client_id"] != null || o["client_secret"] != null || o["app_id"] != null) return "app";
                if (o["access_token"] != null || o["refresh_token"] != null) return "tokens";
            }
            var arr = lido as JsonArray;
            if (arr != null && arr.Count > 0 && arr[0] is JsonObject && ((JsonObject)arr[0])["notas"] != null) return "compras";
            return null;
        }
    }

    // ---------------------------------------------------------------- Smart.ini
    public static class SmartIni
    {
        public static Dictionary<string, string> Ler(string arq)
        {
            var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string texto;
            byte[] b = File.ReadAllBytes(arq);
            try { texto = new UTF8Encoding(false, true).GetString(b); }
            catch { texto = Encoding.Latin1.GetString(b); }
            string secao = "";
            foreach (var bruta in texto.Split('\n'))
            {
                string l = bruta.Trim().TrimStart('﻿');
                if (l == "" || l.StartsWith(";")) continue;
                if (l.StartsWith("[") && l.EndsWith("]")) { secao = l.Trim('[', ']').Trim().ToUpperInvariant(); continue; }
                int eq = l.IndexOf('=');
                if (secao == "SMART" && eq > 0)
                {
                    string k = l.Substring(0, eq).Trim();
                    if (!r.ContainsKey(k)) r[k] = l.Substring(eq + 1).Trim();
                }
            }
            return r;
        }
    }

    // ---------------------------------------------------------------- testes rápidos (banco e IA)
    public static class Testes
    {
        public static string Banco(Ajustes a)
        {
            Exception erro = null;
            foreach (bool cripto in new[] { true, false })
            {
                var csb = new SqlConnectionStringBuilder
                {
                    DataSource = a.SqlServidor, InitialCatalog = a.SqlBanco, UserID = a.SqlUsuario, Password = a.SqlSenha,
                    ConnectTimeout = 10, ApplicationName = "smart_cpg_app"
                };
                csb["Encrypt"] = cripto ? "True" : "False";
                csb["TrustServerCertificate"] = "True";
                try
                {
                    using (var c = new SqlConnection(csb.ConnectionString))
                    {
                        c.Open();
                        string banco;
                        using (var cmd = new SqlCommand("SELECT DB_NAME()", c)) banco = Convert.ToString(cmd.ExecuteScalar());
                        string usr = "";
                        try
                        {
                            using (var cmd = new SqlCommand("SELECT COUNT(*) FROM usr WHERE usr_login = @u", c))
                            {
                                cmd.Parameters.Add(new SqlParameter { ParameterName = "@u", Value = a.Usuario.Trim() });
                                usr = Convert.ToInt32(cmd.ExecuteScalar()) > 0 ? "usuário " + a.Usuario + " existe no Smart" : "ATENÇÃO: usuário " + a.Usuario + " NÃO existe na tabela USR";
                            }
                        }
                        catch (Exception e) { usr = "não consegui conferir o usuário (" + e.Message + ")"; }
                        return "Conectado em " + banco + (cripto ? "" : " (sem criptografia)") + "; " + usr;
                    }
                }
                catch (Exception e) { erro = e; }
            }
            throw new Exception("Não conectou: " + (erro == null ? "?" : erro.Message));
        }

        // Descrições de uma tabela do Smart (cpi = Id do cartão, tpg = forma de pagamento), para escolher na lista
        public static List<string> Descricoes(Ajustes a, string tabela)
        {
            string sql = "SELECT LTRIM(RTRIM(CAST([" + tabela + "_descr] AS varchar(200)))) FROM [" + tabela + "] " +
                         "WHERE [" + tabela + "_descr] IS NOT NULL ORDER BY 1";
            return Consulta(a, sql).Select(r => r[0]).Where(x => x != null).Distinct().ToList();
        }

        // CFOs que podem ir num compromisso (despesa/investimento/outros), "código - nome"
        public static List<string> Classes(Ajustes a)
        {
            const string sql = "SELECT LTRIM(RTRIM(CAST(cfo_cod AS varchar(20)))), LTRIM(RTRIM(CAST(cfo_nome AS varchar(200)))) " +
                               "FROM cfo WHERE cfo_tipo IN ('D', 'I', 'O') ORDER BY 2";
            return Consulta(a, sql).Where(r => r[0] != null).Select(r => r[0] + " - " + (r[1] ?? "")).Distinct().ToList();
        }

        public static List<string[]> Consulta(Ajustes a, string sql)
        {
            Exception erro = null;
            foreach (bool cripto in new[] { true, false })
            {
                var csb = new SqlConnectionStringBuilder
                {
                    DataSource = a.SqlServidor, InitialCatalog = a.SqlBanco, UserID = a.SqlUsuario, Password = a.SqlSenha,
                    ConnectTimeout = 10, ApplicationName = "smart_cpg_app"
                };
                csb["Encrypt"] = cripto ? "True" : "False";
                csb["TrustServerCertificate"] = "True";
                try
                {
                    var lista = new List<string[]>();
                    using (var c = new SqlConnection(csb.ConnectionString))
                    {
                        c.Open();
                        using (var cmd = new SqlCommand(sql, c))
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                            {
                                var linha = new string[r.FieldCount];
                                for (int i = 0; i < r.FieldCount; i++) linha[i] = r.IsDBNull(i) ? null : r.GetString(i);
                                lista.Add(linha);
                            }
                    }
                    return lista;
                }
                catch (Exception e) { erro = e; }
            }
            throw new Exception("Não consegui ler o banco: " + (erro == null ? "?" : erro.Message));
        }

        public static async Task<List<string>> ModelosIa(string url, string chave = null)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
            {
                if (!string.IsNullOrWhiteSpace(chave))
                    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", chave.Trim());
                string t = await http.GetStringAsync(url.TrimEnd('/') + "/models");
                var o = JsonNode.Parse(t);
                var lista = new List<string>();
                var data = o == null ? null : o["data"] as JsonArray;
                if (data != null)
                    foreach (var m in data)
                    {
                        string id = m == null || m["id"] == null ? null : m["id"].ToString();
                        if (id != null && id.StartsWith("models/")) id = id.Substring(7);
                        if (!string.IsNullOrEmpty(id)) lista.Add(id);
                    }
                return lista;
            }
        }
    }

    // ---------------------------------------------------------------- execução do lançador (o próprio .exe com --cli)
    public class Execucao
    {
        Process proc;
        public bool Rodando { get { return proc != null && !proc.HasExited; } }

        public Task<int> Rodar(IEnumerable<string> args, Action<string> linha, CancellationToken cancelar)
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Pastas.Dados
            };
            psi.ArgumentList.Add("--cli");
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["SMARTCPG_PASTA"] = Pastas.Dados;
            var fim = new TaskCompletionSource<int>();
            proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (s, e) => { if (e.Data != null) linha(e.Data); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) linha(e.Data); };
            proc.Exited += (s, e) =>
            {
                try { proc.WaitForExit(); } catch { }
                fim.TrySetResult(proc.ExitCode);
            };
            linha("> SmartCpgApp --cli " + string.Join(" ", args.Select(x => x.Contains(' ') ? "\"" + x + "\"" : x)));
            proc.Start();
            proc.StandardInput.Close();         // nada de perguntas no console: sem entrada
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            cancelar.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });
            return fim.Task;
        }
    }

    // ---------------------------------------------------------------- conferência (cache da revisão)
    public class Conferencia
    {
        public string Xlsx, Json, Usuario, Banco, GeradoEm;
        public List<ItemConf> Itens = new List<ItemConf>();
        public Dictionary<string, string> Cfos = new Dictionary<string, string>();

        public static List<string> Listar()
        {
            return Directory.GetFiles(Pastas.Dados, "conferencia_*.json")
                            .Where(f => !f.EndsWith(".edicoes.json", StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        }

        static string T(JsonNode n)
        {
            if (n == null) return "";
            try
            {
                var v = n as JsonValue;
                if (v != null)
                {
                    string s;
                    if (v.TryGetValue(out s)) return s;
                    double d;
                    if (v.TryGetValue(out d)) return d.ToString(CultureInfo.InvariantCulture);
                    bool b;
                    if (v.TryGetValue(out b)) return b ? "S" : "N";
                }
            }
            catch { }
            return n.ToString();
        }

        static string Data(string iso)
        {
            DateTime d;
            if (DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d.ToString("dd/MM/yyyy");
            return iso;
        }

        static decimal Num(string s)
        {
            decimal d;
            return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out d) ? d : 0m;
        }

        public static Conferencia Abrir(string json)
        {
            var c = new Conferencia { Json = json, Xlsx = Path.ChangeExtension(json, ".xlsx") };
            var raiz = JsonNode.Parse(File.ReadAllText(json, Encoding.UTF8)) as JsonObject;
            if (raiz == null) throw new Exception("arquivo inválido: " + json);
            c.Usuario = T(raiz["usuario"]).Trim(); c.Banco = T(raiz["banco"]); c.GeradoEm = T(raiz["gerado_em"]);
            var cfos = raiz["cfos"] as JsonArray;
            if (cfos != null) foreach (var x in cfos) if (x != null) c.Cfos[T(x["cod"]).Trim()] = T(x["nome"]).Trim();
            var editados = new Dictionary<string, JsonObject>();
            string arqEd = Path.ChangeExtension(json, ".edicoes.json");
            if (File.Exists(arqEd))
                try
                {
                    var ed = JsonNode.Parse(File.ReadAllText(arqEd, Encoding.UTF8)) as JsonObject;
                    if (ed != null) foreach (var kv in ed) if (kv.Value is JsonObject) editados[kv.Key] = (JsonObject)kv.Value;
                }
                catch { }
            var itens = raiz["itens"] as JsonObject;
            if (itens == null) return c;
            foreach (var kv in itens)
            {
                var it = kv.Value as JsonObject;
                if (it == null) continue;
                var nota = it["item"] == null ? null : it["item"]["nota"];
                var emit = nota == null ? null : nota["emitente"];
                var l = it["linha"] as JsonObject ?? new JsonObject();
                var i = new ItemConf
                {
                    Id = kv.Key, Situacao = T(it["situacao"]),
                    Nf = T(nota == null ? null : nota["numero"]), Emissao = Data(T(nota == null ? null : nota["emissao"])),
                    Fornecedor = T(emit == null ? null : emit["nome"]), Cnpj = T(emit == null ? null : emit["cnpj"]),
                    Uf = T(emit == null ? null : emit["uf"]),
                    Valor = Num(T(nota == null || nota["totais"] == null ? null : nota["totais"]["nota"])),
                    DataCompra = Data(T(it["item"] == null ? null : it["item"]["data_compra"])),
                    Credor = T(l["credor"]), Venc1 = Data(T(l["venc1"])), Competencia = T(l["competencia"]),
                    Cfo = T(l["cfo"]), Setor = T(l["setor"]), Conta = T(l["conta"]), Obs = T(l["obs"]),
                    Motivo = T(l["motivo"]), Produtos = T(l["produtos"]), Fonte = T(l["fonte"]), Pdf = T(l["pdf"]),
                    Parcelas = T(l["parcelas"]), ConferirCfo = T(l["conferir_cfo"]),
                    ExigeOrcamento = T(it["exige_orcamento"]) == "S"
                };
                JsonObject e;
                if (editados.TryGetValue(kv.Key, out e))
                {
                    if (e["venc1"] != null) i.Venc1 = T(e["venc1"]);
                    if (e["competencia"] != null) i.Competencia = T(e["competencia"]);
                    if (e["cfo"] != null) i.Cfo = T(e["cfo"]);
                    if (e["setor"] != null) i.Setor = T(e["setor"]);
                    if (e["conta"] != null) i.Conta = T(e["conta"]);
                    if (e["obs"] != null) i.Obs = T(e["obs"]);
                    i.OrcamentoOk = T(e["orcamento"]) == "S";
                }
                c.Itens.Add(i);
            }
            return c;
        }

        public void SalvarEdicoes(IEnumerable<ItemConf> confirmados)
        {
            var o = new JsonObject();
            foreach (var i in confirmados)
                o[i.Id] = new JsonObject
                {
                    ["confirma"] = "S", ["venc1"] = (i.Venc1 ?? "").Trim(), ["competencia"] = (i.Competencia ?? "").Trim(),
                    ["cfo"] = (i.Cfo ?? "").Trim(), ["setor"] = (i.Setor ?? "").Trim(), ["conta"] = (i.Conta ?? "").Trim(),
                    ["obs"] = (i.Obs ?? "").Trim(), ["orcamento"] = i.OrcamentoOk ? "S" : "N"
                };
            File.WriteAllText(Path.ChangeExtension(Json, ".edicoes.json"), o.ToJsonString(Pastas.JsonBonito), new UTF8Encoding(false));
        }
    }

    public class ItemConf
    {
        public string Id, Situacao, Nf, Emissao, Fornecedor, Cnpj, Uf, Credor, Venc1, Competencia, Cfo, Setor, Conta, Obs, Motivo,
                      Produtos, Fonte, Pdf, Parcelas, DataCompra, ConferirCfo;
        public decimal Valor;
        public bool ExigeOrcamento, OrcamentoOk;

        public bool Pronta { get { return Situacao == "PRONTA"; } }
        public bool SemCadastro { get { return (Motivo ?? "").Contains("não cadastrado no Smart"); } }
        public bool JaLancada { get { return (Motivo ?? "").StartsWith("NF já lançada") || (Motivo ?? "").StartsWith("já lançada pelo script"); } }

        public static string CnpjFormatado(string c)
        {
            c = new string((c ?? "").Where(char.IsDigit).ToArray());
            return c.Length == 14 ? Convert.ToUInt64(c).ToString(@"00\.000\.000\/0000\-00") : c;
        }
    }
}
