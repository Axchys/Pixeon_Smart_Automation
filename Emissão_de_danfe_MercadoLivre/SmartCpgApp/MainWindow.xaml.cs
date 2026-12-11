using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace SmartCpgApp
{
    public sealed partial class MainWindow : Window
    {
        Ajustes ajustes;
        Conferencia conf;
        List<LinhaRevisao> linhas = new List<LinhaRevisao>();
        readonly Execucao exec = new Execucao();
        CancellationTokenSource cancelar;
        readonly StringBuilder log = new StringBuilder();
        readonly DispatcherQueue ui;
        bool carregandoConfs, carregandoIa;
        string ultimaCompras;           // compras.json da última conferência (null = baixou do Mercado Livre)

        public MainWindow()
        {
            InitializeComponent();
            ui = DispatcherQueue.GetForCurrentThread();
            // Windows 11: fundo Mica; Windows 10 não tem Mica, fica o fundo normal do tema
            try
            {
                if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
                {
                    SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
                    Raiz.Background = null;
                }
            }
            catch { }
            try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1500, 900)); } catch { }
            ajustes = Ajustes.Carregar();
            MostrarAjustes();
            IniciarReclass();
            var hoje = DateTime.Today;
            DataDe.Date = new DateTimeOffset(hoje.AddDays(-30));
            DataAte.Date = new DateTimeOffset(hoje);
            CmbFiltro.SelectedIndex = 0;
            CarregarListaConferencias(null);
            ChkBaixar.IsChecked = ajustes.TudoBaixar; ChkCadastrar.IsChecked = ajustes.TudoCadastrar;
            ChkLancar.IsChecked = ajustes.TudoLancar; ChkIaRodar.IsChecked = ajustes.IaAtiva; ChkReverSemNota.IsChecked = ajustes.ReverSemNota;
            AtualizarInfoRodar();
            if (ajustes.Configurado) { Abas.SelectedItem = AbaRodar; Status("Pronto. Pasta de dados: " + Pastas.Dados); }
            else { Abas.SelectedItem = AbaConfig; Status("Primeira vez: preencha a configuração (banco, usuário, Mercado Livre) e clique em Salvar."); }
        }

        // ================================================================ utilidades
        void Status(string t) { TxtStatus.Text = t; }

        void Log(string linha)
        {
            ui.TryEnqueue(() =>
            {
                log.AppendLine(linha);
                if (log.Length > 400000) log.Remove(0, log.Length - 300000);
                TxtLog.Text = log.ToString();
                TxtLog.SelectionStart = TxtLog.Text.Length;
                TxtLogRodar.Text = TxtLog.Text;
                TxtLogRodar.SelectionStart = TxtLogRodar.Text.Length;
                if (!string.IsNullOrWhiteSpace(linha)) Status(linha.Trim());
            });
        }

        async Task Avisar(string titulo, string texto)
        {
            var d = new ContentDialog { Title = titulo, Content = new TextBlock { Text = texto, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "OK", XamlRoot = Raiz.XamlRoot };
            await d.ShowAsync();
        }

        async Task<bool> Perguntar(string titulo, string texto, string sim)
        {
            var d = new ContentDialog
            {
                Title = titulo, Content = new ScrollViewer { Content = new TextBlock { Text = texto, TextWrapping = TextWrapping.Wrap }, MaxHeight = 420 },
                PrimaryButtonText = sim, CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Close, XamlRoot = Raiz.XamlRoot
            };
            return await d.ShowAsync() == ContentDialogResult.Primary;
        }

        IntPtr Janela() { return WinRT.Interop.WindowNative.GetWindowHandle(this); }

        async Task<string> EscolherArquivo(params string[] extensoes)
        {
            var p = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(p, Janela());
            foreach (var e in extensoes) p.FileTypeFilter.Add(e);
            var f = await p.PickSingleFileAsync();
            return f == null ? null : f.Path;
        }

        static void Copiar(string texto)
        {
            var dp = new DataPackage();
            dp.SetText(texto);
            Clipboard.SetContent(dp);
        }

        static void Abrir(string caminho)
        {
            try { Process.Start(new ProcessStartInfo(caminho) { UseShellExecute = true }); } catch { }
        }

        // ================================================================ configuração
        void MostrarAjustes()
        {
            TxtServidor.Text = ajustes.SqlServidor; TxtBanco.Text = ajustes.SqlBanco; TxtSqlUsuario.Text = ajustes.SqlUsuario;
            TxtSqlSenha.Password = ajustes.SqlSenha; TxtUsuario.Text = ajustes.Usuario;
            TxtMlId.Text = ajustes.MlClientId; TxtMlSecret.Password = ajustes.MlSecret; TxtMlRedirect.Text = ajustes.MlRedirect;
            carregandoIa = true;
            CmbIaProvedor.SelectedIndex = ajustes.IaProvedor == "gemini" ? 0 : ajustes.IaProvedor == "openai" ? 2 : 1;
            carregandoIa = false;
            TxtIaChave.Password = ajustes.IaChave;
            TglIa.IsOn = ajustes.IaAtiva; TxtIaUrl.Text = ajustes.IaUrl; CmbIaModelo.Text = ajustes.IaModelo; NumIaTimeout.Value = ajustes.IaTimeout;
            TxtLiberarBanco.Text = ajustes.BancoProducaoLiberado;
            CmbCartao.Text = ajustes.CartaoId; CmbFormaPgto.Text = ajustes.FormaPagamento;
            TxtPagamento.Text = ajustes.Pagamento; TxtContaBancaria.Text = ajustes.ContaBancaria;
            TxtCnpjHospital.Text = ajustes.CnpjHospital; NumDiaVenc.Value = ajustes.DiaVencimento;
            TxtModelo.Text = ajustes.Modelo; TxtModeloCfo.Text = ajustes.ModeloCfo;
            TxtSetorPadrao.Text = ajustes.SetorPadrao; TxtContaPadrao.Text = ajustes.ContaPadrao;
            TxtCfosProibidas.Text = string.Join("\r", ajustes.CfosProibidas);
            AtualizarAvisoProducao();
        }

        static string TextoCombo(ComboBox c)
        {
            string t = c.Text;
            if (string.IsNullOrWhiteSpace(t) && c.SelectedItem != null) t = c.SelectedItem.ToString();
            return (t ?? "").Trim();
        }

        // ================================================================ reclassificar
        string arqReclass;
        List<LinhaReclass> linhasRe = new List<LinhaReclass>();

        void IniciarReclass()
        {
            var hoje = DateTime.Today;
            var ini = new DateTime(hoje.Year, hoje.Month, 1).AddMonths(-1);
            ReDe.Date = new DateTimeOffset(ini);
            ReAte.Date = new DateTimeOffset(ini.AddMonths(1).AddDays(-1));
            CmbReClasse.Text = "COMPRAS NAO PADRONIZADOS";
            ChkReIa.IsChecked = ajustes.IaAtiva;
        }

        async void BtnReClasses_Click(object sender, RoutedEventArgs e)
        {
            LerTela();
            var a = ajustes;
            string atual = CmbReClasse.Text;
            try
            {
                if (todasClasses.Count == 0) todasClasses = await Task.Run(() => Testes.Classes(a));
                CmbReClasse.ItemsSource = todasClasses;
                CmbReClasse.Text = atual;
                CmbReClasse.IsDropDownOpen = true;
            }
            catch (Exception ex) { await Avisar("Classes", ex.Message); }
        }

        async void BtnReBuscar_Click(object sender, RoutedEventArgs e)
        {
            string classe = TextoCombo(CmbReClasse);
            string de = Dia(ReDe), ate = Dia(ReAte);
            if (classe == "" || de == null || ate == null) { await Avisar("Reclassificar", "Escolha o período (NF de / até) e a classe errada."); return; }
            if (!SalvarAjustes() || !await ChecarBanco()) return;
            var args = new List<string> { "--reclassificar", "--classe", classe, "--de", de, "--ate", ate, "--usuario", ajustes.Usuario };
            if (ChkReIa.IsChecked != true) args.Add("--sem-ia");
            var inicio = DateTime.Now.AddSeconds(-2);
            var saida = new System.Collections.Concurrent.ConcurrentQueue<string>();
            BarRe.IsOpen = false;
            BtnReBuscar.IsEnabled = false;
            int r;
            try { r = await Executar(args, "Reavaliando " + classe + " (" + de + " a " + ate + ")", saida.Enqueue); }
            finally { BtnReBuscar.IsEnabled = true; }
            var arq = Directory.GetFiles(Pastas.Dados, "reclassificar_*.json").Select(f => new FileInfo(f))
                               .Where(f => f.LastWriteTime >= inicio).OrderBy(f => f.LastWriteTime).LastOrDefault();
            if (r != 0 || arq == null)
            {
                BarRe.Severity = InfoBarSeverity.Error; BarRe.Title = "Não terminou";
                BarRe.Message = (saida.LastOrDefault(x => !string.IsNullOrWhiteSpace(x) && !x.StartsWith("====")) ?? "veja a aba Registro").Trim();
                BarRe.IsOpen = true;
                return;
            }
            CarregarReclass(arq.FullName);
            string resumo = saida.LastOrDefault(x => x.Contains("Resumo da reclassificação")) ?? "";
            BarRe.Severity = InfoBarSeverity.Informational; BarRe.Title = "Nada foi gravado ainda";
            BarRe.Message = resumo.Replace("Resumo da reclassificação:", "").Trim() +
                            "\nConfira a nova CFO de cada um (dá para trocar o código), marque e clique em Aplicar.";
            BarRe.IsOpen = true;
        }

        void CarregarReclass(string arq)
        {
            arqReclass = arq;
            var raiz = JsonNode.Parse(File.ReadAllText(arq, Encoding.UTF8)) as JsonObject;
            var itens = raiz == null ? null : raiz["itens"] as JsonArray;
            linhasRe = itens == null ? new List<LinhaReclass>() : itens.OfType<JsonObject>().Select(x => new LinhaReclass(x)).ToList();
            foreach (var l in linhasRe) l.PropertyChanged += (o, ev) => { if (ev.PropertyName == "Aplicar") AtualizarInfoRe(); };
            LstRe.ItemsSource = linhasRe;
            AtualizarInfoRe();
        }

        void AtualizarInfoRe()
        {
            TxtReInfo.Text = linhasRe.Count + " compromisso(s) | marcados: " + linhasRe.Count(x => x.Aplicar == true) +
                             (arqReclass != null ? " | " + Path.GetFileName(arqReclass) : "");
        }

        void BtnReMarcar_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in linhasRe) if (l.Situacao == "PRONTA") l.Aplicar = true;
            AtualizarInfoRe();
        }

        void BtnReDesmarcar_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in linhasRe) l.Aplicar = false;
            AtualizarInfoRe();
        }

        async void BtnReAplicar_Click(object sender, RoutedEventArgs e)
        {
            var marcadas = linhasRe.Where(x => x.Aplicar == true).ToList();
            if (arqReclass == null || marcadas.Count == 0) { await Avisar("Reclassificar", "Nenhum compromisso marcado."); return; }
            if (marcadas.Any(x => string.IsNullOrWhiteSpace(x.NovaCfo))) { await Avisar("Reclassificar", "Tem compromisso marcado sem a nova CFO."); return; }
            if (!SalvarAjustes() || !await ChecarBanco()) return;
            string lista = string.Join("\n", marcadas.Take(15).Select(x => x.Compromisso + "  " + x.Atual.Split(' ')[0] + " -> " + x.NovaCfo + "  " + x.Fornecedor)) +
                           (marcadas.Count > 15 ? "\n... e mais " + (marcadas.Count - 15) : "");
            if (!await Perguntar("Alterar no Smart", "Vai trocar a classe (CFO, setor, conta e Obs) de " + marcadas.Count + " compromisso(s) no banco " +
                                 ajustes.SqlBanco + ":\n\n" + lista, "Alterar")) return;
            var raiz = JsonNode.Parse(File.ReadAllText(arqReclass, Encoding.UTF8)) as JsonObject;
            raiz["itens"] = new JsonArray(linhasRe.Select(x => (JsonNode)JsonNode.Parse(x.Item.ToJsonString())).ToArray());
            File.WriteAllText(arqReclass, raiz.ToJsonString(Pastas.JsonBonito), new UTF8Encoding(false));
            var saida = new System.Collections.Concurrent.ConcurrentQueue<string>();
            BtnReAplicar.IsEnabled = false;
            int r;
            try { r = await Executar(new List<string> { "--reclassificar-aplicar", arqReclass, "--usuario", ajustes.Usuario }, "Aplicando reclassificação", saida.Enqueue); }
            finally { BtnReAplicar.IsEnabled = true; }
            var todas = saida.ToList();
            int alteradas = todas.Count(x => x.TrimStart().StartsWith("ALTERADA "));
            var nao = todas.Where(x => x.TrimStart().StartsWith("NÃO ALTERADA ") || x.TrimStart().StartsWith("ERRO ")).Select(x => x.Trim()).ToList();
            BarRe.Severity = r != 0 ? InfoBarSeverity.Error : nao.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
            BarRe.Title = r != 0 ? "Parou com erro" : "Terminou";
            BarRe.Message = "Alterados: " + alteradas + " de " + marcadas.Count + (nao.Count > 0 ? "\n" + string.Join("\n", nao.Take(10)) : "") +
                            "\nClique em Buscar de novo para ver o que ainda está na classe.";
            BarRe.IsOpen = true;
            foreach (var l in linhasRe) l.Aplicar = false;
            AtualizarInfoRe();
        }

        // ---------------------------------------------------------------- classes não autorizadas
        List<string> todasClasses = new List<string>();
        bool mexendoLista;

        List<string> LinhasProibidas()
        {
            return (TxtCfosProibidas.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                               .Select(x => x.Trim()).Where(x => x != "").Distinct().ToList();
        }

        static string CodigoDe(string linha)
        {
            var m = System.Text.RegularExpressions.Regex.Match(linha ?? "", @"^\s*(\d+)\s*(-|$)");
            return m.Success ? m.Groups[1].Value : null;
        }

        static string SemAcento(string s)
        {
            var d = (s ?? "").Normalize(NormalizationForm.FormD);
            return new string(d.Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) !=
                                            System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToUpperInvariant().Trim();
        }

        bool EstaProibida(string classe, List<string> linhas)
        {
            string cod = CodigoDe(classe);
            string nome = SemAcento(classe.Contains(" - ") ? classe.Substring(classe.IndexOf(" - ") + 3) : classe);
            return linhas.Any(l => (CodigoDe(l) != null && CodigoDe(l) == cod) || (CodigoDe(l) == null && SemAcento(l) == nome));
        }

        void MostrarClasses()
        {
            mexendoLista = true;
            string f = SemAcento(TxtFiltroCfo.Text);
            var visiveis = todasClasses.Where(c => f == "" || SemAcento(c).Contains(f)).ToList();
            LstCfos.ItemsSource = visiveis;
            var linhas = LinhasProibidas();
            LstCfos.SelectedItems.Clear();
            foreach (var c in visiveis) if (EstaProibida(c, linhas)) LstCfos.SelectedItems.Add(c);
            mexendoLista = false;
        }

        async void BtnBuscarCfos_Click(object sender, RoutedEventArgs e)
        {
            LerTela();
            var a = ajustes;
            ResIa.Text = "Lendo as classes (CFO) do banco " + a.SqlBanco + "...";
            try
            {
                todasClasses = await Task.Run(() => Testes.Classes(a));
                MostrarClasses();
                ResIa.Text = todasClasses.Count + " classes no banco. Marque as que a IA não pode usar e clique em Salvar configuração.";
            }
            catch (Exception ex) { ResIa.Text = ex.Message; }
        }

        void TxtFiltroCfo_TextChanged(object sender, TextChangedEventArgs e) { MostrarClasses(); }

        void LstCfos_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (mexendoLista) return;
            var linhas = LinhasProibidas();
            foreach (string c in e.AddedItems)
                if (!EstaProibida(c, linhas)) linhas.Add(c);
            foreach (string c in e.RemovedItems)
                linhas.RemoveAll(l => EstaProibida(c, new List<string> { l }));
            TxtCfosProibidas.Text = string.Join("\r", linhas);
        }

        async void BtnBuscarHospital_Click(object sender, RoutedEventArgs e)
        {
            LerTela();
            var a = ajustes;
            ResHospital.Text = "Lendo as tabelas de cartão (CPI) e forma de pagamento (TPG)...";
            string cartao = TextoCombo(CmbCartao), forma = TextoCombo(CmbFormaPgto);
            try
            {
                var cartoes = await Task.Run(() => Testes.Descricoes(a, "cpi"));
                var formas = await Task.Run(() => Testes.Descricoes(a, "tpg"));
                CmbCartao.ItemsSource = cartoes; CmbFormaPgto.ItemsSource = formas;
                CmbCartao.Text = cartao; CmbFormaPgto.Text = forma;
                ResHospital.Text = cartoes.Count + " Id(s) de cartão e " + formas.Count + " forma(s) de pagamento no banco " + a.SqlBanco +
                                   ". Escolha na lista e clique em Salvar configuração.";
            }
            catch (Exception ex) { ResHospital.Text = ex.Message; }
        }

        void LerTela()
        {
            ajustes.SqlServidor = TxtServidor.Text.Trim(); ajustes.SqlBanco = TxtBanco.Text.Trim(); ajustes.SqlUsuario = TxtSqlUsuario.Text.Trim();
            ajustes.SqlSenha = TxtSqlSenha.Password; ajustes.Usuario = TxtUsuario.Text.Trim().ToUpperInvariant();
            ajustes.MlClientId = TxtMlId.Text.Trim(); ajustes.MlSecret = TxtMlSecret.Password.Trim(); ajustes.MlRedirect = TxtMlRedirect.Text.Trim();
            ajustes.IaAtiva = TglIa.IsOn; ajustes.IaUrl = TxtIaUrl.Text.Trim();
            ajustes.IaProvedor = CmbIaProvedor.SelectedIndex == 0 ? "gemini" : CmbIaProvedor.SelectedIndex == 2 ? "openai" : "lmstudio";
            ajustes.IaChave = TxtIaChave.Password.Trim();
            string modelo = CmbIaModelo.Text;
            if (string.IsNullOrWhiteSpace(modelo) && CmbIaModelo.SelectedItem != null) modelo = CmbIaModelo.SelectedItem.ToString();
            ajustes.IaModelo = (modelo ?? "").Trim();
            ajustes.IaTimeout = double.IsNaN(NumIaTimeout.Value) ? 120 : (int)NumIaTimeout.Value;
            ajustes.BancoProducaoLiberado = ajustes.BancoEhTeste ? "" : TxtLiberarBanco.Text.Trim();
            ajustes.CartaoId = TextoCombo(CmbCartao); ajustes.FormaPagamento = TextoCombo(CmbFormaPgto);
            ajustes.Pagamento = TxtPagamento.Text.Trim(); ajustes.ContaBancaria = TxtContaBancaria.Text.Trim();
            ajustes.CnpjHospital = new string(TxtCnpjHospital.Text.Where(char.IsDigit).ToArray());
            ajustes.DiaVencimento = double.IsNaN(NumDiaVenc.Value) ? 10 : (int)NumDiaVenc.Value;
            ajustes.Modelo = TxtModelo.Text.Trim(); ajustes.ModeloCfo = TxtModeloCfo.Text.Trim();
            ajustes.SetorPadrao = TxtSetorPadrao.Text.Trim(); ajustes.ContaPadrao = TxtContaPadrao.Text.Trim();
            ajustes.CfosProibidas = LinhasProibidas();
            ajustes.TudoBaixar = ChkBaixar.IsChecked == true; ajustes.TudoCadastrar = ChkCadastrar.IsChecked == true;
            ajustes.TudoLancar = ChkLancar.IsChecked == true; ajustes.ReverSemNota = ChkReverSemNota.IsChecked == true;
        }

        bool SalvarAjustes()
        {
            LerTela();
            try { ajustes.Salvar(); return true; }
            catch (Exception e) { Status("Não consegui salvar a configuração: " + e.Message); return false; }
        }

        void AtualizarAvisoProducao()
        {
            if (AvisoProducao == null) return;
            AvisoProducao.IsOpen = !string.Equals(TxtBanco.Text.Trim(), "smart_hml", StringComparison.OrdinalIgnoreCase);
        }

        void TxtBanco_TextChanged(object sender, TextChangedEventArgs e) { AtualizarAvisoProducao(); }

        async void BtnLerIni_Click(object sender, RoutedEventArgs e)
        {
            string arq = await EscolherArquivo(".ini");
            if (arq == null) return;
            try
            {
                var ini = SmartIni.Ler(arq);
                string v;
                if (ini.TryGetValue("ServerName", out v)) TxtServidor.Text = v;
                if (ini.TryGetValue("DataBase", out v)) TxtBanco.Text = v;
                if (ini.TryGetValue("LogId", out v) || ini.TryGetValue("UserId", out v)) TxtSqlUsuario.Text = v;
                if (ini.TryGetValue("LogPass", out v)) TxtSqlSenha.Password = v;
                ResBanco.Text = "Lido de " + arq + ". Confira o banco: o de teste é smart_hml.";
            }
            catch (Exception ex) { ResBanco.Text = "Não consegui ler: " + ex.Message; }
        }

        async void BtnTestarBanco_Click(object sender, RoutedEventArgs e)
        {
            LerTela();
            ResBanco.Text = "Conectando...";
            var a = ajustes;
            try { ResBanco.Text = await Task.Run(() => Testes.Banco(a)); }
            catch (Exception ex) { ResBanco.Text = ex.Message; }
        }

        async void BtnImportarMl_Click(object sender, RoutedEventArgs e)
        {
            string arq = await EscolherArquivo(".json");
            if (arq == null) return;
            JsonNode lido;
            string tipo = ImportarJson.Tipo(arq, out lido);
            try
            {
                if (tipo == "app")
                {
                    var o = (JsonObject)lido;
                    Func<string, string> s = k => o[k] == null ? null : o[k].ToString();
                    if (s("client_id") != null) TxtMlId.Text = s("client_id");
                    else if (s("app_id") != null) TxtMlId.Text = s("app_id");
                    if (s("client_secret") != null) TxtMlSecret.Password = s("client_secret");
                    if (s("redirect_uri") != null) TxtMlRedirect.Text = s("redirect_uri");
                    if (o["access_token"] != null || o["refresh_token"] != null) File.Copy(arq, Pastas.MlTokens, true);
                    SalvarAjustes();
                    ResMl.Text = "Dados do aplicativo do Mercado Livre importados e salvos.";
                }
                else if (tipo == "tokens")
                {
                    File.Copy(arq, Pastas.MlTokens, true);
                    ResMl.Text = "Tokens importados para " + Pastas.MlTokens + ". Já dá para baixar as notas.";
                }
                else if (tipo == "compras")
                {
                    ResMl.Text = "Esse é um compras.json (notas já baixadas): vou conferir na aba 2.";
                    Abas.SelectedItem = AbaRodar;
                    await Conferir(arq);
                }
                else ResMl.Text = "Não reconheci esse JSON (esperava client_id/client_secret, access_token/refresh_token ou um compras.json).";
            }
            catch (Exception ex) { ResMl.Text = "Erro ao importar: " + ex.Message; }
        }

        void BtnAutorizar_Click(object sender, RoutedEventArgs e)
        {
            if (!SalvarAjustes()) return;
            if (string.IsNullOrWhiteSpace(ajustes.MlClientId) || string.IsNullOrWhiteSpace(ajustes.MlSecret) || string.IsNullOrWhiteSpace(ajustes.MlRedirect))
            {
                ResMl.Text = "Preencha o Client ID, o Secret e a URL de redirecionamento do app do Mercado Livre antes de autorizar.";
                return;
            }
            Abrir(ajustes.LinkAutorizacao());
            ResMl.Text = "Entre na conta no navegador e autorize. Quando a página for para " + ajustes.MlRedirect +
                         ", copie a URL inteira da barra de endereço, cole acima e clique em Salvar autorização (o código vale poucos minutos).";
        }

        async void BtnTrocarCodigo_Click(object sender, RoutedEventArgs e)
        {
            string url = TxtUrlCodigo.Text.Trim();
            if (url == "") { ResMl.Text = "Cole a URL com ?code=TG-..."; return; }
            if (!SalvarAjustes()) return;
            int r = await Executar(new List<string> { "--ml-autorizar", url }, "Autorizando o Mercado Livre");
            ResMl.Text = r == 0 ? "Mercado Livre autorizado. Token salvo." : "Não autorizou (veja o Registro). Autorize de novo e cole a URL nova logo em seguida.";
            if (r == 0) TxtUrlCodigo.Text = "";
        }

        // Trocar de IA preenche o endereço e um modelo padrão.
        void CmbIaProvedor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (carregandoIa || TxtIaUrl == null) return;
            if (CmbIaProvedor.SelectedIndex == 0)
            {
                TxtIaUrl.Text = Ajustes.UrlGemini;
                if (!(CmbIaModelo.Text ?? "").StartsWith("gemini")) CmbIaModelo.Text = "gemini-flash-latest";
                NumIaTimeout.Value = 60;
            }
            else if (CmbIaProvedor.SelectedIndex == 1)
            {
                if ((TxtIaUrl.Text ?? "").Contains("googleapis.com")) TxtIaUrl.Text = "http://localhost:1234/v1";
                if ((CmbIaModelo.Text ?? "").StartsWith("gemini")) CmbIaModelo.Text = "";
            }
        }

        async void BtnTestarIa_Click(object sender, RoutedEventArgs e)
        {
            LerTela();
            ResIa.Text = "Consultando " + ajustes.IaUrl + "...";
            try
            {
                if (ajustes.IaProvedor == "gemini" && ajustes.IaChave == "") { ResIa.Text = "Falta a chave da API do Gemini (aistudio.google.com > Get API key)."; return; }
                var modelos = await Testes.ModelosIa(ajustes.IaUrl, ajustes.IaChave);
                string atual = ajustes.IaModelo;
                CmbIaModelo.Items.Clear();
                foreach (var m in modelos) CmbIaModelo.Items.Add(m);
                CmbIaModelo.Text = atual;
                ResIa.Text = modelos.Count == 0 ? "Respondeu, mas sem modelos carregados no LM Studio."
                           : "OK: " + modelos.Count + " modelo(s). " + (modelos.Contains(atual) ? "O modelo escolhido está carregado." : "ATENÇÃO: o modelo '" + atual + "' não está na lista.");
            }
            catch (Exception ex)
            {
                ResIa.Text = "Não respondeu: " + ex.Message + (ajustes.IaProvedor == "gemini"
                    ? ". Confira a chave da API e a internet."
                    : ". Confira o IP/porta e se o servidor do LM Studio está ligado (Developer > Start Server).");
            }
        }

        void BtnSalvar_Click(object sender, RoutedEventArgs e)
        {
            if (SalvarAjustes())
            {
                ChkIaRodar.IsChecked = ajustes.IaAtiva;
                AtualizarInfoRodar();
                Status("Configuração salva em " + Pastas.Config);
                if (ajustes.Configurado) Abas.SelectedItem = AbaRodar;
            }
        }

        void AtualizarInfoRodar()
        {
            TxtRodarInfo.Text = ajustes.Configurado
                ? "Banco " + ajustes.SqlBanco + " em " + ajustes.SqlServidor + " | usuário " + ajustes.Usuario +
                  (ajustes.BancoEhTeste ? " | banco de TESTE" : " | ATENÇÃO: banco de produção")
                : "Falta configurar o banco e o usuário (aba Configuração).";
        }

        // ================================================================ RODAR (tudo de uma vez)
        async void BtnRodar_Click(object sender, RoutedEventArgs e)
        {
            ajustes.IaAtiva = ChkIaRodar.IsChecked == true;
            TglIa.IsOn = ajustes.IaAtiva;
            if (!SalvarAjustes() || !await ChecarBanco()) return;
            AtualizarInfoRodar();
            if (!ajustes.BancoEhTeste && ajustes.TudoLancar &&
                !await Perguntar("Banco de produção", "Vai lançar automaticamente no banco " + ajustes.SqlBanco + " como " + ajustes.Usuario + ". Continuar?", "Rodar"))
                return;
            var args = new List<string> { "--rodar-tudo", "--usuario", ajustes.Usuario };
            args.AddRange(ArgsPeriodo());
            if (!ajustes.TudoBaixar) args.Add("--sem-baixar");
            if (!ajustes.TudoCadastrar) args.Add("--sem-cadastrar");
            if (!ajustes.TudoLancar) args.Add("--sem-lancar");
            if (!ajustes.IaAtiva) args.Add("--sem-ia");
            if (ajustes.ReverSemNota && ajustes.TudoBaixar) args.Add("--rever-sem-nota");
            var linhasRun = new System.Collections.Concurrent.ConcurrentQueue<string>();
            BarResultado.IsOpen = false;
            BtnRodar.IsEnabled = false;
            int r;
            try { r = await Executar(args, "Rodando (" + Dia(DataDe) + " a " + Dia(DataAte) + ")", linhasRun.Enqueue); }
            finally { BtnRodar.IsEnabled = true; }
            var todas = linhasRun.ToList();
            string resumo = todas.LastOrDefault(x => x.Contains("notas no período:"));
            int gravadas = todas.Count(x => x.TrimStart().StartsWith("GRAVADA "));
            int erros = todas.Count(x => x.TrimStart().StartsWith("ERRO"));
            int cadastrados = todas.Count(x => x.TrimStart().StartsWith("CADASTRADO "));
            string ultimaMsg = todas.LastOrDefault(x => !string.IsNullOrWhiteSpace(x) && !x.StartsWith("===="));
            BarResultado.Severity = r != 0 ? InfoBarSeverity.Error : erros > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
            BarResultado.Title = r != 0 ? "Parou com erro" : "Terminou";
            BarResultado.Message = r != 0
                ? (ultimaMsg ?? "veja o registro abaixo").Trim()
                : (resumo ?? "").Trim().Replace(" | ", "   •   ") + (gravadas + cadastrados > 0
                    ? "\nLançados agora: " + gravadas + " compromisso(s) (NÃO AUTORIZADOS: autorize no Smart)" + (cadastrados > 0 ? "; fornecedores cadastrados: " + cadastrados : "") + "."
                    : "") + (erros > 0 ? "\nCom erro: " + erros + " (veja o registro)." : "") +
                  "\nAs que não foram lançadas estão na aba \"Conferir e lançar à mão\" com o motivo.";
            BarResultado.IsOpen = true;
            CarregarListaConferencias(null);
        }

        void BtnAbrirPasta_Click(object sender, RoutedEventArgs e) { Abrir(Pastas.Dados); }

        async void BtnInspecionar_Click(object sender, RoutedEventArgs e)
        {
            if (!SalvarAjustes() || !await ChecarBanco()) return;
            await Executar(new List<string> { "--inspecionar", "--usuario", ajustes.Usuario }, "Inspecionando o Smart");
        }

        async Task<bool> ChecarBanco()
        {
            if (string.IsNullOrWhiteSpace(ajustes.SqlServidor) || string.IsNullOrWhiteSpace(ajustes.SqlUsuario))
            {
                await Avisar("Falta o banco", "Preencha o servidor, o login e a senha do SQL na aba Configuração (ou use Ler do Smart.ini).");
                Abas.SelectedItem = AbaConfig;
                return false;
            }
            if (string.IsNullOrWhiteSpace(ajustes.Usuario))
            {
                await Avisar("Falta o usuário", "Informe o login do Smart na aba Configuração.");
                Abas.SelectedItem = AbaConfig;
                return false;
            }
            if (!ajustes.BancoEhTeste && !string.Equals(ajustes.BancoProducaoLiberado, ajustes.SqlBanco, StringComparison.OrdinalIgnoreCase))
            {
                await Avisar("Banco não liberado", "O banco '" + ajustes.SqlBanco + "' não é o de teste (smart_hml). Para usar, digite o nome dele no campo de liberação da aba Configuração.");
                Abas.SelectedItem = AbaConfig;
                return false;
            }
            return true;
        }

        // ================================================================ execução
        async Task<int> Executar(List<string> args, string titulo, Action<string> tambem = null)
        {
            if (exec.Rodando) { await Avisar("Aguarde", "Já tem uma etapa rodando."); return -1; }
            args.AddRange(ajustes.ArgsComuns());
            cancelar = new CancellationTokenSource();
            Girando.IsActive = true;
            BtnCancelar.IsEnabled = true;
            Status(titulo + "...");
            Log("");
            Log("==== " + DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss") + " - " + titulo + " ====");
            int r;
            Action<string> saida = tambem == null ? (Action<string>)Log : l => { tambem(l); Log(l); };
            try { r = await exec.Rodar(args, saida, cancelar.Token); }
            catch (Exception e) { Log("ERRO ao iniciar: " + e.Message); r = -1; }
            Girando.IsActive = false;
            BtnCancelar.IsEnabled = false;
            if (cancelar.IsCancellationRequested) { Log("(cancelado)"); r = -2; }
            Log("==== fim (" + (r == 0 ? "ok" : "código " + r) + ") ====");
            return r;
        }

        void BtnCancelar_Click(object sender, RoutedEventArgs e) { if (cancelar != null) cancelar.Cancel(); }

        // ================================================================ notas
        string Dia(CalendarDatePicker p) { return p.Date.HasValue ? p.Date.Value.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) : null; }

        List<string> ArgsPeriodo()
        {
            var r = new List<string>();
            string de = Dia(DataDe), ate = Dia(DataAte);
            if (de != null) { r.Add("--de"); r.Add(de); }
            if (ate != null) { r.Add("--ate"); r.Add(ate); }
            return r;
        }

        void BtnMesPassado_Click(object sender, RoutedEventArgs e)
        {
            var ini = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
            DataDe.Date = new DateTimeOffset(ini); DataAte.Date = new DateTimeOffset(ini.AddMonths(1).AddDays(-1));
        }

        void BtnEsteMes_Click(object sender, RoutedEventArgs e)
        {
            DataDe.Date = new DateTimeOffset(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)); DataAte.Date = new DateTimeOffset(DateTime.Today);
        }

        void Btn30Dias_Click(object sender, RoutedEventArgs e)
        {
            DataDe.Date = new DateTimeOffset(DateTime.Today.AddDays(-30)); DataAte.Date = new DateTimeOffset(DateTime.Today);
        }

        async void BtnBaixar_Click(object sender, RoutedEventArgs e) { await Conferir(null); }

        async void BtnImportarCompras_Click(object sender, RoutedEventArgs e)
        {
            string arq = await EscolherArquivo(".json");
            if (arq == null) return;
            JsonNode lido;
            if (ImportarJson.Tipo(arq, out lido) != "compras")
            {
                await Avisar("Arquivo errado", "Esse arquivo não é um compras.json (fica em notas_ml\\AAAAMMDD\\compras.json). Tokens e chaves do Mercado Livre se importam na aba Configuração.");
                return;
            }
            await Conferir(arq);
        }

        async void BtnSoBaixar_Click(object sender, RoutedEventArgs e)
        {
            if (!SalvarAjustes()) return;
            var args = new List<string> { "--so-baixar" };
            args.AddRange(ArgsPeriodo());
            if (ChkReverSemNota.IsChecked == true) args.Add("--rever-sem-nota");
            Abas.SelectedItem = AbaRegistro;
            await Executar(args, "Baixando as notas do Mercado Livre");
        }

        // Simulação: baixa (ou usa o compras.json), confere no Smart e gera a conferência (cache).
        async Task Conferir(string compras)
        {
            if (!SalvarAjustes() || !await ChecarBanco()) return;
            ultimaCompras = compras;
            var antes = new HashSet<string>(Conferencia.Listar());
            var args = new List<string> { "--usuario", ajustes.Usuario };
            if (compras != null) { args.Add("--compras"); args.Add(compras); }
            args.AddRange(ArgsPeriodo());
            if (!ajustes.IaAtiva) args.Add("--sem-ia");
            if (ChkReverSemNota.IsChecked == true && compras == null) args.Add("--rever-sem-nota");
            Abas.SelectedItem = AbaRegistro;
            int r = await Executar(args, compras == null ? "Baixando e conferindo as notas" : "Conferindo " + Path.GetFileName(compras));
            string nova = Conferencia.Listar().FirstOrDefault(f => !antes.Contains(f));
            if (nova != null)
            {
                CarregarListaConferencias(nova);
                Abas.SelectedItem = AbaRevisao;
            }
            else if (r != 0) await Avisar("Não terminou", "A conferência não foi gerada. Veja o motivo no Registro.");
        }

        // ================================================================ revisão
        void CarregarListaConferencias(string escolher)
        {
            carregandoConfs = true;
            CmbConferencias.Items.Clear();
            var lista = Conferencia.Listar();
            foreach (var f in lista) CmbConferencias.Items.Add(new ComboBoxItem { Content = Rotulo(f), Tag = f });
            carregandoConfs = false;
            int i = escolher == null ? 0 : lista.IndexOf(escolher);
            if (lista.Count > 0) CmbConferencias.SelectedIndex = Math.Max(0, i);
            else MostrarConferencia(null);
        }

        static string Rotulo(string arq)
        {
            string n = Path.GetFileNameWithoutExtension(arq).Replace("conferencia_", "");
            DateTime d;
            if (DateTime.TryParseExact(n, "yyyyMMdd_HHmmss", null, System.Globalization.DateTimeStyles.None, out d)) return d.ToString("dd/MM/yyyy HH:mm:ss");
            return n;
        }

        void CmbConferencias_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (carregandoConfs) return;
            var it = CmbConferencias.SelectedItem as ComboBoxItem;
            MostrarConferencia(it == null ? null : it.Tag as string);
        }

        void MostrarConferencia(string json)
        {
            conf = null;
            linhas = new List<LinhaRevisao>();
            if (json != null)
            {
                try
                {
                    conf = Conferencia.Abrir(json);
                    linhas = conf.Itens.Select(i => new LinhaRevisao(i, conf.Cfos)).ToList();
                }
                catch (Exception e) { Status("Não consegui abrir a conferência: " + e.Message); }
            }
            var sem = linhas.Where(l => l.Item.SemCadastro).GroupBy(l => l.Item.Cnpj)
                            .Select(g => new SemCadastro { Cnpj = g.Key, Nome = g.First().Item.Fornecedor, Notas = "NF " + string.Join(", ", g.Select(x => x.Item.Nf)) })
                            .OrderBy(s => s.Nome).ToList();
            LstSemCadastro.ItemsSource = sem;
            ExpSemCadastro.Header = "Fornecedores sem cadastro no Smart: " + sem.Count;
            ExpSemCadastro.IsExpanded = sem.Count > 0;
            int prontas = linhas.Count(l => l.Item.Pronta), ja = linhas.Count(l => l.Item.JaLancada);
            TxtResumo.Text = conf == null ? "Nenhuma conferência. Busque as notas na aba 2."
                : linhas.Count + " nota(s): " + prontas + " pronta(s), " + ja + " já no Smart, " + sem.Count + " CNPJ(s) sem cadastro, " +
                  (linhas.Count - prontas - ja - linhas.Count(l => l.Item.SemCadastro)) + " outra(s). Usuário " + conf.Usuario + ", banco " + conf.Banco + ".";
            ChkTodas.IsChecked = false;
            Filtrar();
        }

        void CmbFiltro_SelectionChanged(object sender, SelectionChangedEventArgs e) { Filtrar(); }

        void Filtrar()
        {
            if (LstNotas == null) return;
            IEnumerable<LinhaRevisao> v = linhas;
            switch (CmbFiltro.SelectedIndex)
            {
                case 1: v = linhas.Where(l => l.Item.Pronta); break;
                case 2: v = linhas.Where(l => l.Item.SemCadastro); break;
                case 3: v = linhas.Where(l => l.Item.JaLancada); break;
                case 4: v = linhas.Where(l => !l.Item.Pronta && !l.Item.SemCadastro && !l.Item.JaLancada); break;
            }
            LstNotas.ItemsSource = v.ToList();
            AtualizarInfoLancar();
        }

        void AtualizarInfoLancar()
        {
            TxtLancarInfo.Text = conf == null ? "" : "Lança como " + conf.Usuario + " no banco " + conf.Banco + ". Marque as notas conferidas.";
        }

        void ChkTodas_Click(object sender, RoutedEventArgs e)
        {
            bool marcar = ChkTodas.IsChecked == true;
            var visiveis = LstNotas.ItemsSource as List<LinhaRevisao> ?? linhas;
            foreach (var l in visiveis) if (l.PodeConfirmar) l.Confirmar = marcar;
        }

        void BtnRecarregar_Click(object sender, RoutedEventArgs e)
        {
            CarregarListaConferencias(conf == null ? null : conf.Json);
        }

        void BtnAbrirPlanilha_Click(object sender, RoutedEventArgs e)
        {
            if (conf != null && File.Exists(conf.Xlsx)) Abrir(conf.Xlsx);
        }

        void BtnCopiarSemCadastro_Click(object sender, RoutedEventArgs e)
        {
            var l = LstSemCadastro.ItemsSource as List<SemCadastro>;
            if (l == null || l.Count == 0) return;
            Copiar(string.Join("\r\n", l.Select(s => ItemConf.CnpjFormatado(s.Cnpj) + "\t" + s.Nome + "\t" + s.Notas)));
            Status("Lista copiada.");
        }

        // Fornecedores sem cadastro: consulta na Receita (simulação), confirma e cadastra na EMP.
        async void BtnCadastrarEmp_Click(object sender, RoutedEventArgs e)
        {
            var l = LstSemCadastro.ItemsSource as List<SemCadastro>;
            if (l == null || l.Count == 0) return;
            if (!SalvarAjustes() || !await ChecarBanco()) return;
            string cnpjs = string.Join(",", l.Select(s => s.Cnpj));
            var linhasSim = new System.Collections.Concurrent.ConcurrentQueue<string>();
            Abas.SelectedItem = AbaRegistro;
            int r = await Executar(new List<string> { "--cadastrar-cnpj", cnpjs, "--usuario", ajustes.Usuario },
                                   "Consultando " + l.Count + " CNPJ(s) na Receita (cerca de 20 s cada)", linhasSim.Enqueue);
            if (r != 0) { await Avisar("Não consultou", "Veja o motivo no Registro."); return; }
            var ok = linhasSim.Where(x => x.Contains("seria cadastrado")).Select(x => x.Trim().Replace("OK     ", "")).ToList();
            var nao = linhasSim.Where(x => x.TrimStart().StartsWith("PULADO") || x.TrimStart().StartsWith("ERRO")).Select(x => x.Trim()).ToList();
            if (ok.Count == 0) { await Avisar("Nada para cadastrar", string.Join("\n", nao)); return; }
            if (!await Perguntar("Cadastrar " + ok.Count + " fornecedor(es) no Smart?",
                                 "Banco: " + ajustes.SqlBanco + "   Usuário: " + ajustes.Usuario + "\n\n" + string.Join("\n", ok) +
                                 (nao.Count > 0 ? "\n\nNão serão cadastrados:\n" + string.Join("\n", nao) : ""), "Cadastrar"))
                return;
            var cadastrar = string.Join(",", ok.Select(x => new string(x.Split(new[] { " -> " }, StringSplitOptions.None)[0].Where(char.IsDigit).ToArray())));
            r = await Executar(new List<string> { "--cadastrar-cnpj", cadastrar, "--usuario", ajustes.Usuario, "--gravar" }, "Cadastrando fornecedores");
            if (r != 0) { await Avisar("Terminou com erro", "Veja o Registro."); return; }
            if (await Perguntar("Fornecedores cadastrados", "Buscar as notas de novo agora, para lançar as destes fornecedores?", "Buscar de novo"))
                await Conferir(ultimaCompras);
        }

        void BtnSalvarRevisao_Click(object sender, RoutedEventArgs e)
        {
            if (conf == null) return;
            var marcadas = linhas.Where(l => l.Confirmar == true).Select(l => l.Item).ToList();
            conf.SalvarEdicoes(marcadas);
            Status("Revisão salva (" + marcadas.Count + " marcada(s)); fica no cache junto da conferência.");
        }

        async void BtnLancar_Click(object sender, RoutedEventArgs e)
        {
            if (conf == null) return;
            var marcadas = linhas.Where(l => l.Confirmar == true).ToList();
            if (marcadas.Count == 0) { await Avisar("Nada marcado", "Marque as notas conferidas (só as PRONTAS podem ser lançadas)."); return; }
            foreach (var l in marcadas)
                if (l.Item.ExigeOrcamento && !l.Item.OrcamentoOk)
                {
                    await Avisar("Orçamento", "A nota " + l.Nf + " (" + l.Id + ") exige marcar Orç. OK (limite orçamentário ligado).");
                    return;
                }
            if (!SalvarAjustes()) return;
            if (!string.Equals(conf.Usuario, ajustes.Usuario, StringComparison.OrdinalIgnoreCase))
            {
                await Avisar("Usuário diferente", "Esta conferência foi feita com o usuário " + conf.Usuario + " e a configuração está com " + ajustes.Usuario +
                                                  ". O lançamento vai com o usuário da conferência (" + conf.Usuario + "). Para lançar com outro, busque as notas de novo.");
            }
            if (!ajustes.BancoEhTeste && !string.Equals(ajustes.BancoProducaoLiberado, ajustes.SqlBanco, StringComparison.OrdinalIgnoreCase))
            {
                await Avisar("Banco não liberado", "Libere o banco na aba Configuração antes de lançar.");
                return;
            }
            var total = marcadas.Sum(l => l.Item.Valor);
            string lista = string.Join("\n", marcadas.Select(l => l.Id + "  NF " + l.Nf + "  " + l.Fornecedor + "  R$ " + l.ValorTexto + "  venc. " + l.Venc1 + "  CFO " + l.Cfo));
            if (!await Perguntar("Lançar no Smart?", "Banco: " + ajustes.SqlBanco + "\nUsuário: " + conf.Usuario + "\n" + marcadas.Count + " nota(s), total R$ " +
                                 total.ToString("N2", new System.Globalization.CultureInfo("pt-BR")) + "\n\n" + lista, "Lançar"))
                return;
            conf.SalvarEdicoes(marcadas.Select(l => l.Item));
            Abas.SelectedItem = AbaRegistro;
            int r = await Executar(new List<string> { "--gravar", "--conferencia", conf.Xlsx, "--usuario", conf.Usuario }, "Lançando " + marcadas.Count + " nota(s) no Smart");
            await Avisar(r == 0 ? "Terminou" : "Terminou com erro",
                         (r == 0 ? "Lançamento concluído. " : "") + "Veja no Registro o número de cada compromisso (GRAVADA ... -> 126.N) e o que foi pulado. " +
                         "Os compromissos ficam NÃO AUTORIZADOS: autorize no Smart. Para conferir de novo o que falta, busque as notas outra vez.");
        }

        // ================================================================ registro
        void BtnLimparLog_Click(object sender, RoutedEventArgs e) { log.Clear(); TxtLog.Text = ""; }
        void BtnCopiarLog_Click(object sender, RoutedEventArgs e) { Copiar(log.ToString()); Status("Registro copiado."); }
    }
}
