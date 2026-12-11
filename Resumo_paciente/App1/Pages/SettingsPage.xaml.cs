// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using App1.Models;
using App1.Services;
using App1.Services.Ai;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace App1.Pages
{
    /// <summary>
    /// Página de configurações (estilo Configurações do Windows 11).
    /// Trabalha numa cópia: só vale depois de "Salvar".
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        private readonly AppSettings _s;
        private readonly Dictionary<string, string> _keys = new();
        private readonly Dictionary<string, string> _models = new();
        private string _currentProvider;
        private bool _loading = true;

        public SettingsPage()
        {
            InitializeComponent();
            _s = App.Settings.Clone();

            foreach (var p in AiProviderIds.All)
            {
                _keys[p.Id] = _s.GetApiKey(p.Id);
                _models[p.Id] = _s.GetModel(p.Id);
            }

            // Banco
            ServerBox.Text = _s.Server;
            DatabaseBox.Text = _s.Database;
            WindowsAuthToggle.IsOn = _s.WindowsAuth;
            UserBox.Text = _s.User;
            DbPasswordBox.Password = _s.Password;
            ReadUncommittedToggle.IsOn = _s.ReadWithoutLocks;
            TimeoutBox.Value = _s.CommandTimeoutSeconds;
            EncryptToggle.IsOn = _s.RequireEncryption;
            TrustCertToggle.IsOn = _s.TrustServerCertificate;
            UpdateAuthFields();

            // IA
            _currentProvider = AiProviderIds.All.Any(p => p.Id == _s.Provider) ? _s.Provider : AiProviderIds.OpenAI;
            ProviderCombo.ItemsSource = AiProviderIds.All;
            ProviderCombo.SelectedItem = AiProviderIds.All.First(p => p.Id == _currentProvider);
            LoadProviderFields(_currentProvider);
            MaxTokensBox.Value = _s.MaxOutputTokens;

            // Relatório
            PrescriptionsToggle.IsOn = _s.IncludePrescriptions;
            MaxCharsBox.Value = _s.MaxCharsToAi;
            MaxItemBox.Value = _s.MaxCharsPerItem;
            MaxRtfBox.Value = _s.MaxRtfBytes / 1024.0;
            PdfQueryBox.Text = _s.PdfQuery ?? "";

            // Privacidade
            AnonymizeToggle.IsOn = _s.Anonymize;
            ConfidentialToggle.IsOn = _s.IncludeConfidentialExams;
            FolderCard.Description = SettingsStore.Folder;

            // Prompt e aparência
            PromptBox.Text = _s.EffectivePrompt;
            HistoryPromptBox.Text = _s.EffectiveHistoryPrompt;

            // Exames sugeridos
            ExamQueryBox.Text = _s.EffectiveExamQuery;
            ExamNotesBox.Text = _s.EffectiveExamNotes;
            ExamPromptBox.Text = _s.EffectiveExamPrompt;
            ThemeCombo.SelectedIndex = _s.Theme == "Dark" ? 1 : 0;
            VersionText.Text = $"Versão {AppInfo.Version}  |  {AppInfo.Copyright}";
            LicenseText.Text = AppInfo.LicenseSummary;

            Nav.SelectedItem = Nav.MenuItems[0];
            _loading = false;
        }

        // ---------------- navegação entre seções ----------------
        private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "db";
            DbSection.Visibility = tag == "db" ? Visibility.Visible : Visibility.Collapsed;
            AiSection.Visibility = tag == "ai" ? Visibility.Visible : Visibility.Collapsed;
            ReportSection.Visibility = tag == "report" ? Visibility.Visible : Visibility.Collapsed;
            PrivacySection.Visibility = tag == "privacy" ? Visibility.Visible : Visibility.Collapsed;
            PromptSection.Visibility = tag == "prompt" ? Visibility.Visible : Visibility.Collapsed;
            ExamSection.Visibility = tag == "exams" ? Visibility.Visible : Visibility.Collapsed;
            LookSection.Visibility = tag == "look" ? Visibility.Visible : Visibility.Collapsed;
            AboutSection.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;
            ContentScroll.ChangeView(null, 0, null, true);
        }

        private void BackButton_Click(object sender, RoutedEventArgs e) => App.Main?.CloseSettings(saved: false);

        // ---------------- Banco ----------------
        private void WindowsAuthToggle_Toggled(object sender, RoutedEventArgs e) => UpdateAuthFields();

        private void UpdateAuthFields()
        {
            bool sql = !WindowsAuthToggle.IsOn;
            UserCard.Visibility = sql ? Visibility.Visible : Visibility.Collapsed;
            PasswordCard.Visibility = sql ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplyDbFields(AppSettings s)
        {
            s.Server = ServerBox.Text.Trim();
            s.Database = DatabaseBox.Text.Trim();
            s.WindowsAuth = WindowsAuthToggle.IsOn;
            s.User = UserBox.Text.Trim();
            s.Password = DbPasswordBox.Password;
            s.ReadWithoutLocks = ReadUncommittedToggle.IsOn;
            s.RequireEncryption = EncryptToggle.IsOn;
            s.TrustServerCertificate = TrustCertToggle.IsOn;
            s.CommandTimeoutSeconds = IntOr(TimeoutBox.Value, 90);
        }

        private async void TestDbButton_Click(object sender, RoutedEventArgs e)
        {
            var temp = _s.Clone();
            ApplyDbFields(temp);
            if (!temp.DatabaseConfigured)
            {
                ShowBar(DbInfo, InfoBarSeverity.Warning, "Informe servidor e banco.", "");
                return;
            }
            TestDbButton.IsEnabled = false;
            ShowBar(DbInfo, InfoBarSeverity.Informational, "Conectando...", "");
            try
            {
                await Task.Run(() => new PatientRepository(temp).TestAsync(CancellationToken.None));
                ShowBar(DbInfo, InfoBarSeverity.Success, "Conexão OK", "A tabela de pacientes foi encontrada.");
            }
            catch (Exception ex)
            {
                ShowBar(DbInfo, InfoBarSeverity.Error, "Não conectou", ex.Message);
            }
            finally
            {
                TestDbButton.IsEnabled = true;
            }
        }

        // ---------------- IA ----------------
        private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ProviderCombo.SelectedItem is not ProviderOption p || p.Id == _currentProvider) return;
            StoreProviderFields(_currentProvider);
            _currentProvider = p.Id;
            LoadProviderFields(p.Id);
        }

        private string CurrentModelText()
        {
            var typed = ModelCombo.Text?.Trim();
            if (!string.IsNullOrEmpty(typed)) return typed;
            return (ModelCombo.SelectedItem as string)?.Trim() ?? "";
        }

        private void StoreProviderFields(string id)
        {
            _keys[id] = ApiKeyBox.Password.Trim();
            _models[id] = CurrentModelText();
            if (id == AiProviderIds.Compatible) _s.CustomBaseUrl = BaseUrlBox.Text.Trim();
        }

        private void LoadProviderFields(string id)
        {
            ApiKeyBox.Password = _keys.TryGetValue(id, out var k) ? k : "";
            var m = _models.TryGetValue(id, out var mm) ? mm : "";
            ModelCombo.ItemsSource = string.IsNullOrEmpty(m) ? new List<string>() : new List<string> { m };
            ModelCombo.SelectedItem = string.IsNullOrEmpty(m) ? null : m;
            ModelCombo.Text = m;

            bool compat = id == AiProviderIds.Compatible;
            BaseUrlCard.Visibility = compat ? Visibility.Visible : Visibility.Collapsed;
            BaseUrlBox.Text = _s.CustomBaseUrl;
            KeyCard.Description = id switch
            {
                AiProviderIds.OpenAI => "Crie em platform.openai.com, em API keys",
                AiProviderIds.Anthropic => "Crie em console.anthropic.com, em API Keys",
                AiProviderIds.Gemini => "Crie em aistudio.google.com, em Get API key",
                _ => "Ollama e LM Studio rodando no hospital não precisam de chave (e nenhum dado sai da rede)",
            };
            ModelInfo.IsOpen = false;
        }

        private async void LoadModelsButton_Click(object sender, RoutedEventArgs e)
        {
            var id = _currentProvider;
            var key = ApiKeyBox.Password.Trim();
            if (id != AiProviderIds.Compatible && key.Length == 0)
            {
                ShowBar(ModelInfo, InfoBarSeverity.Warning, "Cole a chave da API primeiro.", "");
                return;
            }

            LoadModelsButton.IsEnabled = false;
            ShowBar(ModelInfo, InfoBarSeverity.Informational, "Consultando os modelos liberados para esta chave...", "");
            try
            {
                var provider = AiProviderFactory.Create(id, key, BaseUrlBox.Text.Trim());
                var models = await Task.Run(() => provider.ListModelsAsync(CancellationToken.None));
                var ids = models.Select(m => m.Id).Distinct().ToList();
                var previous = CurrentModelText();

                ModelCombo.ItemsSource = ids;
                var pick = ids.Contains(previous) ? previous : ids.FirstOrDefault();
                ModelCombo.SelectedItem = pick;
                ModelCombo.Text = pick ?? "";

                if (ids.Count == 0)
                    ShowBar(ModelInfo, InfoBarSeverity.Warning, "Nenhum modelo de texto liberado para esta chave.", "");
                else
                    ShowBar(ModelInfo, InfoBarSeverity.Success, $"{ids.Count} modelo(s) disponível(is)",
                        "O mais recente já ficou selecionado. Troque na lista se quiser.");
            }
            catch (Exception ex)
            {
                ShowBar(ModelInfo, InfoBarSeverity.Error, "Não foi possível listar os modelos", ex.Message);
            }
            finally
            {
                LoadModelsButton.IsEnabled = true;
            }
        }

        // ---------------- Privacidade / prompt ----------------
        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SettingsStore.EnsureFieldLabelsFile();
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + SettingsStore.Folder + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Write("Abrir pasta", ex); }
        }

        private void RestorePromptButton_Click(object sender, RoutedEventArgs e) => PromptBox.Text = DefaultPrompt.Text;
        private void RestoreHistoryPromptButton_Click(object sender, RoutedEventArgs e) => HistoryPromptBox.Text = DefaultHistoryPrompt.Text;

        // ---------------- Exames sugeridos ----------------
        private void RestoreExamQueryButton_Click(object sender, RoutedEventArgs e) => ExamQueryBox.Text = DefaultExamPrompt.Query;
        private void RestoreExamNotesButton_Click(object sender, RoutedEventArgs e) => ExamNotesBox.Text = DefaultExamPrompt.Notes;
        private void RestoreExamPromptButton_Click(object sender, RoutedEventArgs e) => ExamPromptBox.Text = DefaultExamPrompt.Text;

        private async void TestExamQueryButton_Click(object sender, RoutedEventArgs e)
        {
            var sql = NormalizeNewlines(ExamQueryBox.Text);
            if (!PatientRepository.IsSafeSelect(sql))
            {
                ExamQueryStatus.Visibility = Visibility.Visible;
                return;
            }
            ExamQueryStatus.Visibility = Visibility.Collapsed;

            var temp = _s.Clone();
            ApplyDbFields(temp);
            if (!temp.DatabaseConfigured)
            {
                ShowBar(ExamQueryInfo, InfoBarSeverity.Warning, "Configure o banco primeiro.", "");
                return;
            }

            TestExamQueryButton.IsEnabled = false;
            ShowBar(ExamQueryInfo, InfoBarSeverity.Informational, "Consultando...", "");
            try
            {
                var list = await Task.Run(() => new PatientRepository(temp).GetExamCatalogAsync(sql, CancellationToken.None));
                if (list.Count == 0)
                {
                    ShowBar(ExamQueryInfo, InfoBarSeverity.Warning, "A consulta rodou, mas não devolveu nenhum exame.", "");
                    return;
                }
                var groups = list.Where(x => x.Grupo != null).Select(x => x.Grupo!).Distinct().ToList();
                var sample = string.Join(", ", list.Take(8).Select(x => $"{x.Codigo} | {x.Nome}"));
                ShowBar(ExamQueryInfo, InfoBarSeverity.Success, $"{list.Count} exame(s) na lista",
                    (groups.Count > 0 ? $"Grupos: {string.Join(", ", groups)}. " : "Sem coluna de grupo (lista única). ")
                    + "Primeiros: " + sample + (list.Count > 8 ? "..." : ""));
            }
            catch (Exception ex)
            {
                ShowBar(ExamQueryInfo, InfoBarSeverity.Error, "A consulta falhou", ex.Message);
            }
            finally
            {
                TestExamQueryButton.IsEnabled = true;
            }
        }

        // ---------------- Salvar ----------------
        private static int IntOr(double v, int fallback) =>
            double.IsNaN(v) || double.IsInfinity(v) ? fallback : (int)Math.Round(v);

        private static string NormalizeNewlines(string? s) =>
            (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        private static void ShowBar(InfoBar bar, InfoBarSeverity sev, string title, string msg)
        {
            bar.Severity = sev;
            bar.Title = title;
            bar.Message = msg;
            bar.IsOpen = true;
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            var pdfQuery = PdfQueryBox.Text.Trim();
            if (pdfQuery.Length > 0 && !PatientRepository.IsSafeSelect(pdfQuery))
            {
                PdfQueryStatus.Visibility = Visibility.Visible;
                Nav.SelectedItem = Nav.MenuItems[2]; // seção Relatório
                return;
            }
            PdfQueryStatus.Visibility = Visibility.Collapsed;
            _s.PdfQuery = pdfQuery.Length == 0 ? null : pdfQuery;

            var examQuery = NormalizeNewlines(ExamQueryBox.Text);
            if (examQuery.Length > 0 && !PatientRepository.IsSafeSelect(examQuery))
            {
                ExamQueryStatus.Visibility = Visibility.Visible;
                Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().First(x => (x.Tag as string) == "exams");
                return;
            }
            ExamQueryStatus.Visibility = Visibility.Collapsed;
            // igual ao padrão (ou vazio) = null: assim quem não mexeu recebe as melhorias futuras do padrão
            _s.ExamQuery = examQuery.Length == 0 || examQuery == NormalizeNewlines(DefaultExamPrompt.Query) ? null : examQuery;
            var examNotes = NormalizeNewlines(ExamNotesBox.Text);
            _s.ExamNotes = examNotes == NormalizeNewlines(DefaultExamPrompt.Notes) ? null : examNotes;
            var examPrompt = NormalizeNewlines(ExamPromptBox.Text);
            _s.ExamPrompt = examPrompt.Length == 0 || examPrompt == NormalizeNewlines(DefaultExamPrompt.Text) ? null : examPrompt;

            StoreProviderFields(_currentProvider);
            _s.Provider = _currentProvider;
            foreach (var kv in _keys) _s.SetApiKey(kv.Key, kv.Value);
            _s.Models = _models.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
            _s.MaxOutputTokens = IntOr(MaxTokensBox.Value, 8000);

            ApplyDbFields(_s);

            _s.IncludePrescriptions = PrescriptionsToggle.IsOn;
            _s.MaxCharsToAi = IntOr(MaxCharsBox.Value, 150_000);
            _s.MaxCharsPerItem = IntOr(MaxItemBox.Value, 8_000);
            _s.MaxRtfBytes = IntOr(MaxRtfBox.Value, 3000) * 1024;

            _s.Anonymize = AnonymizeToggle.IsOn;
            _s.IncludeConfidentialExams = ConfidentialToggle.IsOn;

            var prompt = NormalizeNewlines(PromptBox.Text);
            _s.CustomPrompt = prompt.Length == 0 || prompt == NormalizeNewlines(DefaultPrompt.Text) ? null : prompt;
            var historyPrompt = NormalizeNewlines(HistoryPromptBox.Text);
            _s.CustomHistoryPrompt = historyPrompt.Length == 0 || historyPrompt == NormalizeNewlines(DefaultHistoryPrompt.Text) ? null : historyPrompt;
            _s.Theme = ThemeCombo.SelectedIndex == 1 ? "Dark" : "Light";

            try
            {
                SettingsStore.Save(_s);
            }
            catch (Exception ex)
            {
                App.Main?.ShowError("Não foi possível salvar as configurações", ex);
                return;
            }

            App.Settings = _s;
            PatientRepository.ResetCache();
            App.Main?.CloseSettings(saved: true);
        }
    }
}
