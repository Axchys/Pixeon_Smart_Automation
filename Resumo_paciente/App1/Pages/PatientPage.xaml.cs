// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using App1.Models;
using App1.Services;
using App1.Services.Ai;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace App1.Pages
{
    public sealed partial class PatientPage : Page
    {
        private PatientDetails? _patient;
        private Admission? _admission;
        private CancellationTokenSource? _cts;
        private (string Key, DateTime At, Payload Payload)? _cache;
        private Payload? _lastSent;
        /// <summary>Último + penúltimo atendimento do relatório que está na tela (null no histórico).</summary>
        private AttendanceScope? _attendances;
        private ReportMode _reportMode = ReportMode.LastAttendance;
        /// <summary>Penúltimo atendimento em forma bruta, já lido (o botão de sugerir de novo não vai ao banco outra vez).</summary>
        private (string Key, DateTime At, string Text)? _previousCache;
        private readonly DispatcherQueueTimer _timer;
        private DateTime _busySince;
        private string _busyLabel = "";

        // exames sugeridos
        private CancellationTokenSource? _examCts;
        private readonly List<(CheckBox Box, ExamOption Exam)> _examChecks = new();

        private static MainWindow Shell => App.Main!;

        public PatientPage()
        {
            InitializeComponent();
            _timer = DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (_, _) => UpdateGeneratingText();
            Loaded += (_, _) => SearchBox.Focus(FocusState.Programmatic);
        }

        // =============================================================
        // Busca (registro, prontuário, CPF, CNS ou nome)
        // =============================================================
        private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            // digitou de novo: some a lista de homônimos anterior
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) sender.ItemsSource = null;
        }

        private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            if (args.ChosenSuggestion is PatientSummary chosen)
            {
                await RunSearchStepAsync(() => LoadPatientAsync(chosen.PacReg));
                return;
            }

            var term = args.QueryText?.Trim() ?? "";
            if (term.Length == 0) return;
            if (!App.Settings.DatabaseConfigured)
            {
                Shell.ShowInfo(InfoBarSeverity.Warning, "Banco não configurado", "Informe o servidor e o banco do SMART.");
                Shell.OpenSettings();
                return;
            }

            await RunSearchStepAsync(async () =>
            {
                var repo = new PatientRepository(App.Settings);
                var list = await Task.Run(() => repo.SearchAsync(term, CancellationToken.None));

                if (list.Count == 0)
                {
                    Shell.ShowInfo(InfoBarSeverity.Informational, "Nenhum paciente encontrado", $"Nada encontrado para \"{term}\".");
                    return;
                }
                if (list.Count == 1)
                {
                    await LoadPatientAsync(list[0].PacReg);
                    return;
                }

                // homônimos: aparecem na própria caixa de busca para escolher
                SearchBox.ItemsSource = list;
                SearchBox.IsSuggestionListOpen = true;
                Shell.ShowInfo(InfoBarSeverity.Warning, $"{list.Count} pacientes encontrados",
                    "Escolha na lista conferindo nascimento e nome da mãe. Para ir direto, busque pelo registro ou CPF.");
            });
        }

        private async Task RunSearchStepAsync(Func<Task> step)
        {
            SearchProgress.Visibility = Visibility.Visible;
            SearchBox.IsEnabled = false;
            GenerateButton.IsEnabled = HistoryButton.IsEnabled = false;
            try
            {
                await step();
            }
            catch (InvalidOperationException ex) { Shell.ShowInfo(InfoBarSeverity.Warning, "Busca", ex.Message); }
            catch (Exception ex) { Shell.ShowError("Erro na busca", ex); }
            finally
            {
                SearchProgress.Visibility = Visibility.Collapsed;
                SearchBox.IsEnabled = true;
                GenerateButton.IsEnabled = HistoryButton.IsEnabled = _patient != null && _cts == null;
            }
        }

        private async Task LoadPatientAsync(int pacReg)
        {
            var repo = new PatientRepository(App.Settings);
            var (patient, admission) = await Task.Run(() => repo.GetPatientAsync(pacReg, CancellationToken.None));

            if (_patient?.PacReg != patient.PacReg) CloseReport(); // outro paciente: limpa o relatório anterior

            _patient = patient;
            _admission = admission;
            _cache = null;
            _previousCache = null;
            SearchBox.ItemsSource = null;
            Shell.HideInfo();
            FillForm(patient, admission);
        }

        // =============================================================
        // Ficha (mesmo formato da tela do SMART)
        // =============================================================
        // Campo compacto: texto + dica com o valor inteiro (caso não caiba e apareça "...")
        private static void S(TextBlock field, string? value)
        {
            field.Text = value ?? "";
            ToolTipService.SetToolTip(field, string.IsNullOrWhiteSpace(value) ? null : value);
        }
        private static string? D(DateTime? d) => d?.ToString("dd/MM/yyyy");

        private void FillForm(PatientDetails p, Admission? a)
        {
            var now = DateTime.Now;
            int? age = Fmt.Age(p.Nascimento, now);

            // faixa de cima
            S(RegBox, p.PacReg.ToString());
            S(NomeBox, p.Nome);
            S(SexoBox, p.Sexo);
            S(NascBox, D(p.Nascimento));
            S(IdadeBox, p.Nascimento == null ? null : Fmt.AgeText(p.Nascimento, now));
            S(DtRegBox, D(p.DataRegistro));
            S(ConvBox, p.Convenio);
            S(FoneBox, p.Telefone);
            VipCheck.IsChecked = p.Vip;
            ProdRuralCheck.IsChecked = p.ProdutorRural;

            if (a?.Entrada is DateTime ent)
            {
                int dia = (now.Date - ent.Date).Days + 1;
                AdmissionText.Text = (a.EhInternacao ? "Internado desde" : "Em atendimento (PS/tratamento, ainda não internado) desde")
                    + $" {ent:dd/MM/yyyy HH:mm} (dia {dia})"
                    + (string.IsNullOrWhiteSpace(a.Setor) ? "" : $"   |   Setor: {a.Setor}")
                    + (string.IsNullOrWhiteSpace(a.Leito) ? "" : $"   |   Leito: {a.Leito}")
                    + (string.IsNullOrWhiteSpace(a.Numero) ? "" : $"   |   Internação nº {a.Numero}");
            }
            else AdmissionText.Text = "Sem internação aberta no sistema."
                + (p.UltimoRegistro is DateTime ult ? $" Último registro em {ult:dd/MM/yyyy} (há {(now.Date - ult.Date).Days} dias)." : "");

            // corpo
            S(ProntBox, p.Prontuario);
            S(StatusBox, p.StatusProntuario + (p.DataObito is DateTime ob ? $" em {ob:dd/MM/yyyy}" : ""));
            S(ArqBox, p.Arquivo);
            S(TitularBox, p.Titular);
            S(MatricBox, p.Matricula);
            S(DepBox, p.Dependente);
            S(AcomodBox, p.Acomodacao);
            S(MaeBox, p.Mae);
            S(PlanoBox, p.Plano);
            S(LotacaoBox, p.Lotacao);

            bool crianca = age is int ag && ag <= 12; // igual ao SMART: até 12 anos mostra a DNV
            MatrEmpLabel.Text = crianca ? "DNV" : "Matríc. emp.";
            S(MatrEmpBox, crianca ? p.Dnv : p.MatriculaEmpresa);

            S(ValidBox, p.Validacao);
            S(DtValBox, D(p.DataValidade));
            S(ProfBox, p.Profissao);
            S(GSangBox, p.TipoSanguineo);
            S(AltBox, Fmt.Num(p.Altura, "0.00") is string alt ? alt + " m" : null);
            S(PesoBox, Fmt.Num(p.Peso, "0.###") is string kg ? kg + " kg" : null);
            S(EcBox, p.EstadoCivil);
            S(OcBox, p.Ocupacao);
            S(VincBox, p.VinculoPrevidencia);
            S(CnsBox, p.Cns);
            S(CnsPropBox, p.CnsProprio);
            S(RgBox, p.Rg);
            if (p.RgExpedicao is DateTime exp && !string.IsNullOrWhiteSpace(p.Rg))
                ToolTipService.SetToolTip(RgBox, $"{p.Rg}, expedido em {exp:dd/MM/yyyy}");
            S(OrgBox, p.RgOrgao);
            S(RgUfBox, p.RgUf);
            S(CpfBox, string.IsNullOrWhiteSpace(p.Cpf) ? null : Fmt.Cpf(p.Cpf));
            S(CpfPropBox, p.CpfProprio);
            S(NitBox, p.Nit);
            S(NaturalBox, p.NaturalidadeExisteNoCadastro ? p.Naturalidade : "não existe no cadastro");
            NaturalBox.Opacity = p.NaturalidadeExisteNoCadastro ? 1 : 0.55;
            S(MedicoBox, p.Medico);
            S(EmailBox, p.Email);
            S(CidTipoBox, p.CidTipo);
            S(CidBox, p.CidCodigo);
            S(CelBox, p.Celular);
            WhatsCheck.IsChecked = p.Whatsapp;
            S(CepBox, p.Cep);
            S(Tel2Box, p.Telefone2);
            S(RamalBox, p.Ramal);
            S(TratBox, p.Tratamento);
            S(LgrBox, p.TipoLogradouro);
            S(EndBox, p.Endereco);
            S(NumBox, p.Numero);
            S(CompBox, p.Complemento);
            S(BairroBox, p.Bairro);
            S(ZonaBox, p.Zona);
            S(CidadeBox, p.Cidade);
            S(UfBox, p.Uf);
            NomeSocialCheck.IsChecked = p.UsaNomeSocial;
            S(NomeSocialBox, p.NomeSocial);
            S(ObsBox, p.Obs);
            S(ObsRecepBox, p.ObsRecepcao);

            AlertBox.Visibility = string.IsNullOrWhiteSpace(p.Alerta) ? Visibility.Collapsed : Visibility.Visible;
            AlertText.Text = string.IsNullOrWhiteSpace(p.Alerta) ? ""
                : "Alerta" + (p.AlertaData is DateTime ad ? $" ({ad:dd/MM/yyyy})" : "") + ": " + p.Alerta;
            ToolTipService.SetToolTip(AlertText, string.IsNullOrWhiteSpace(p.Alerta) ? null : p.Alerta);

            EmptyState.Visibility = Visibility.Collapsed;
            FormCard.Visibility = Visibility.Visible;
        }

        // =============================================================
        // Os dois botões: "Gerar relatório" (último atendimento) e "Histórico completo"
        // =============================================================
        private void GenerateButton_Click(object sender, RoutedEventArgs e) => _ = RunReportAsync(ReportMode.LastAttendance);

        private async void HistoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_patient == null || _cts != null) return;
            if (!await ConfirmHistoryAsync()) return;
            await RunReportAsync(ReportMode.History);
        }

        private string SettingsKey(AppSettings s) =>
            $"{s.IncludePrescriptions}|{s.Anonymize}|{s.MaxCharsToAi}|sig={s.IncludeConfidentialExams}|item={s.MaxCharsPerItem}|rtf={s.MaxRtfBytes}|pdf={s.PdfQuery}";

        private async Task<Payload> GetPayloadAsync(ReportMode mode, AttendanceScope? scope, CancellationToken ct)
        {
            var patient = _patient ?? throw new InvalidOperationException("Nenhum paciente aberto.");
            var settings = App.Settings;
            var admission = _admission;
            var attendance = mode == ReportMode.History ? null : scope?.Last;

            // Toda configuração que muda o que é lido/enviado entra na chave do cache.
            var key = $"{patient.PacReg}|{mode}|{attendance?.Key}|{SettingsKey(settings)}";
            if (_cache is { } c && c.Key == key && DateTime.Now - c.At < TimeSpan.FromMinutes(3))
                return c.Payload;

            SetBusyLabel(mode == ReportMode.History ? "Lendo o histórico completo" : "Lendo o último atendimento");
            var repo = new PatientRepository(settings);
            var request = new PatientRepository.ClinicalReadRequest
            {
                Mode = mode,
                Attendance = attendance,
                Prescriptions = settings.IncludePrescriptions,
            };
            var raw = await Task.Run(() => repo.GetClinicalDataAsync(patient.PacReg, request, ct), ct);
            if (scope != null && mode == ReportMode.LastAttendance) raw.Warnings.InsertRange(0, scope.Warnings);

            var descricao = mode == ReportMode.History ? "todos os atendimentos" : attendance!.Description;

            SetBusyLabel("Organizando os dados");
            var payload = await Task.Run(() =>
            {
                var labels = SettingsStore.LoadFieldLabels();
                var unknown = new SortedSet<string>(StringComparer.Ordinal);
                var entries = ClinicalProcessor.Build(raw, labels, settings, unknown);
                var p = ReportDataBuilder.Build(patient, admission, entries, settings, mode, descricao, DateTime.Now);
                p.Warnings.InsertRange(0, raw.Warnings);
                if (mode == ReportMode.LastAttendance) p.PendingExams.AddRange(ExamSuggester.ExtractPending(entries, DateTime.Now));
                if (unknown.Count > 0)
                    p.Warnings.Add($"{unknown.Count} campo(s) de ficha sem nome (ex.: {string.Join(", ", unknown.Take(6))}). " +
                                   "Dê nome a eles em campos_formulario.json (Configurações > Privacidade).");
                return p;
            }, ct);

            _cache = (key, DateTime.Now, payload);
            return payload;
        }

        private async Task RunReportAsync(ReportMode mode)
        {
            if (_patient is not PatientDetails patient || _cts != null) return;
            var s = App.Settings;
            var model = s.GetModel(s.Provider);
            if (string.IsNullOrWhiteSpace(model))
            {
                Shell.ShowInfo(InfoBarSeverity.Warning, "IA não configurada", "Escolha o provedor, a chave e o modelo nas configurações.");
                Shell.OpenSettings();
                return;
            }

            OpenReport();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            SetGenerating(true, mode == ReportMode.History ? "Preparando o histórico completo" : "Localizando o último atendimento");
            ReportTitleText.Text = mode == ReportMode.History ? "Histórico completo" : "Relatório do último atendimento";
            var started = DateTime.Now;
            try
            {
                AttendanceScope? scope = null;
                if (mode == ReportMode.LastAttendance)
                {
                    var repo = new PatientRepository(s);
                    scope = await Task.Run(() => repo.GetLastAttendancesAsync(patient.PacReg, ct), ct);
                    if (scope.Last == null)
                    {
                        ReportInfoText.Text = "";
                        Shell.ShowInfo(InfoBarSeverity.Warning, "Nenhum atendimento encontrado",
                            "Este paciente não tem internação, PS nem atendimento ambulatorial registrado no SMART.");
                        return;
                    }
                    // Avisa quando não há nada aberto e o último atendimento já é de outro dia
                    if (_admission == null && !scope.Last.IsOpen
                        && (DateTime.Today - (scope.Last.End ?? scope.Last.Start).Date).Days >= 1
                        && !await ConfirmNoAdmissionAsync(scope.Last))
                    {
                        ReportInfoText.Text = "";
                        return;
                    }
                }

                var payload = await GetPayloadAsync(mode, scope, ct);
                _lastSent = payload;

                SetBusyLabel($"Gerando com {model}");
                var provider = AiProviderFactory.Create(s);
                var system = mode == ReportMode.History ? s.EffectiveHistoryPrompt : s.EffectivePrompt;
                var user = ReportDataBuilder.UserMessage(payload.Text, mode);
                int maxTokens = s.MaxOutputTokens;
                var result = await Task.Run(() => provider.GenerateAsync(model, system, user, maxTokens, ct), ct);

                ReportBox.Text = TextUtil.Normalize(result.Text);
                _reportMode = mode;
                _attendances = scope;
                var secs = (int)(DateTime.Now - started).TotalSeconds;
                ReportInfoText.Text = $"{model}  |  {DateTime.Now:HH:mm}  |  {secs}s  |  {payload.PeriodDescription}. Revise antes de usar.";

                var warnings = payload.Warnings.ToList();
                if (result.Truncated)
                    warnings.Insert(0, "A resposta foi CORTADA pelo limite de tokens. Aumente \"Tamanho máximo da resposta\" nas configurações.");
                if (warnings.Count > 0)
                    Shell.ShowInfo(result.Truncated ? InfoBarSeverity.Error : InfoBarSeverity.Warning, "Atenção", string.Join("\n", warnings));
                else
                    Shell.HideInfo();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                ReportInfoText.Text = "Geração cancelada.";
            }
            catch (OperationCanceledException)
            {
                ReportInfoText.Text = "";
                Shell.ShowInfo(InfoBarSeverity.Error, "Tempo esgotado", "A IA demorou demais. Tente de novo ou use um modelo mais rápido.");
            }
            catch (AiException ex)
            {
                ReportInfoText.Text = "";
                Shell.ShowInfo(InfoBarSeverity.Error, "Erro da IA", ex.Message);
            }
            catch (Exception ex)
            {
                ReportInfoText.Text = "";
                Shell.ShowError(mode == ReportMode.History ? "Erro ao gerar o histórico" : "Erro ao gerar o relatório", ex);
            }
            finally
            {
                SetGenerating(false);
                _cts?.Dispose();
                _cts = null;
                GenerateButton.IsEnabled = HistoryButton.IsEnabled = _patient != null;
                DataButton.IsEnabled = _lastSent != null;
                UpdateExamButtons();
                if (string.IsNullOrWhiteSpace(ReportBox.Text) && ReportInfoText.Text.Length == 0) CloseReport();
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

        private static TextBlock Para(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

        private async Task<bool> ConfirmNoAdmissionAsync(Attendance last)
        {
            var when = (last.End ?? last.Start).Date;
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Para("Este paciente não tem internação nem atendimento aberto no SMART."));
            panel.Children.Add(Para($"O último atendimento é: {last.Description} (há {(DateTime.Today - when).Days} dia(s)). O relatório vai ser desse atendimento."));
            panel.Children.Add(Para("Se o paciente está chegando agora, registre o atendimento no SMART antes de gerar."));
            var dlg = new ContentDialog
            {
                Title = "Paciente sem atendimento aberto",
                Content = panel,
                PrimaryButtonText = "Gerar mesmo assim",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
                RequestedTheme = Shell.CurrentTheme,
            };
            return await dlg.ShowAsync() == ContentDialogResult.Primary;
        }

        /// <summary>Confirmação do "Histórico completo" (sim/não), com a explicação do que ele faz.</summary>
        private async Task<bool> ConfirmHistoryAsync()
        {
            var s = App.Settings;
            var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
            panel.Children.Add(Para("Gera um relatório único com tudo o que o paciente já passou no hospital: todas as internações, idas ao PS e consultas. "
                                  + "Ele traz os problemas, o HPP, as medicações de uso contínuo, a linha do tempo dos atendimentos, os exames que mudaram o caso e os pontos de atenção."));
            panel.Children.Add(Para("Serve para o médico ter uma base do caso. Não é a evolução do dia e não traz conduta."));

            var notes = new StackPanel { Spacing = 4 };
            foreach (var line in new[]
            {
                $"Demora e custa mais que o relatório normal: lê o histórico inteiro no banco e manda até {s.MaxCharsToAi.ToString("N0", Fmt.PtBr)} caracteres para a IA.",
                $"Os {PatientRepository.HistoryMaxRecords(s).ToString("N0", Fmt.PtBr)} registros mais recentes vêm em detalhe, com laudo só dos {PatientRepository.HistoryMaxLaudos} exames mais recentes. O resto entra resumido.",
                "Os exames sugeridos ficam só no relatório do último atendimento.",
            })
            {
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = "•" });
                var t = Para(line);
                Grid.SetColumn(t, 1);
                row.Children.Add(t);
                notes.Children.Add(row);
            }
            panel.Children.Add(notes);
            panel.Children.Add(new TextBlock { Text = "Gerar o histórico completo agora?", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

            var dlg = new ContentDialog
            {
                Title = "Gerar histórico completo?",
                Content = panel,
                PrimaryButtonText = "Sim, gerar",
                CloseButtonText = "Não",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
                RequestedTheme = Shell.CurrentTheme,
            };
            return await dlg.ShowAsync() == ContentDialogResult.Primary;
        }

        // =============================================================
        // Painel lateral do relatório
        // =============================================================
        // O painel ocupa o espaço livre à direita da ficha
        private void OpenReport() => ReportPanel.Visibility = Visibility.Visible;

        private void CloseReport()
        {
            _cts?.Cancel();
            HideExamPanel();
            ReportPanel.Visibility = Visibility.Collapsed;
            ReportBox.Text = "";
            ReportInfoText.Text = "";
            _lastSent = null;
            _attendances = null;
            DataButton.IsEnabled = false;
        }

        private void CloseReportButton_Click(object sender, RoutedEventArgs e) => CloseReport();

        private void SetGenerating(bool on, string? label = null)
        {
            GeneratingPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ReportBox.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            GenerateButton.IsEnabled = HistoryButton.IsEnabled = !on && _patient != null;
            SearchBox.IsEnabled = !on;
            if (on)
            {
                HideExamPanel(); // relatório novo: sugestões antigas não valem mais
                ReportBox.Text = "";
                ReportInfoText.Text = "";
                _attendances = null;
                _busySince = DateTime.Now;
                _busyLabel = label ?? "";
                UpdateGeneratingText();
                _timer.Start();
            }
            else _timer.Stop();
        }

        private void SetBusyLabel(string label) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                _busyLabel = label;
                UpdateGeneratingText();
            });

        private void UpdateGeneratingText() =>
            GeneratingText.Text = $"{_busyLabel}...\n{(int)(DateTime.Now - _busySince).TotalSeconds}s";

        private void ReportBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            CopyButton.IsEnabled = !string.IsNullOrWhiteSpace(ReportBox.Text);
            UpdateExamButtons();
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            var dp = new DataPackage();
            dp.SetText(TextUtil.ToCrLf(ReportBox.Text));
            Clipboard.SetContent(dp);
            Clipboard.Flush();
            Shell.ShowInfo(InfoBarSeverity.Success, "Copiado", "Cole no prontuário e revise antes de assinar.");
        }

        // =============================================================
        // Exames sugeridos (aparece depois de gerar o relatório do último atendimento)
        // =============================================================
        private void UpdateExamButtons()
        {
            bool lastMode = _reportMode == ReportMode.LastAttendance && _attendances != null;
            bool ready = lastMode && !string.IsNullOrWhiteSpace(ReportBox.Text) && _cts == null && _examCts == null;
            ExamButton.IsEnabled = ready;
            ExamRefreshButton.IsEnabled = ready;
            // no histórico completo não há "exames sugeridos": o botão some
            ExamButton.Visibility = _reportMode == ReportMode.History && !string.IsNullOrWhiteSpace(ReportBox.Text)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private void HideExamPanel()
        {
            _examCts?.Cancel();
            ExamPanel.Visibility = Visibility.Collapsed;
            ExamBusyPanel.Visibility = Visibility.Collapsed;
            ExamSummaryText.Visibility = Visibility.Collapsed;
            ExamList.Children.Clear();
            _examChecks.Clear();
            UpdateExamCopy();
        }

        private void ExamCloseButton_Click(object sender, RoutedEventArgs e) => HideExamPanel();

        private void ExamCancelButton_Click(object sender, RoutedEventArgs e) => _examCts?.Cancel();

        /// <summary>
        /// Penúltimo atendimento "na forma bruta do SQL": as linhas daquele atendimento como vêm do banco
        /// (fichas traduzidas, sem laudo RTF/PDF e sem contexto), anonimizadas. Lido só quando o médico clica.
        /// </summary>
        private async Task<string> GetPreviousRawAsync(PatientDetails patient, Attendance previous, CancellationToken ct)
        {
            var s = App.Settings;
            var key = $"{patient.PacReg}|{previous.Key}|{SettingsKey(s)}";
            if (_previousCache is { } c && c.Key == key && DateTime.Now - c.At < TimeSpan.FromMinutes(10))
                return c.Text;

            var repo = new PatientRepository(s);
            var request = new PatientRepository.ClinicalReadRequest
            {
                Mode = ReportMode.LastAttendance,
                Attendance = previous,
                Prescriptions = s.IncludePrescriptions,
                Lite = true,
            };
            var raw = await Task.Run(() => repo.GetClinicalDataAsync(patient.PacReg, request, ct), ct);
            var text = await Task.Run(() =>
            {
                var entries = ClinicalProcessor.Build(raw, SettingsStore.LoadFieldLabels(), s, new SortedSet<string>(StringComparer.Ordinal));
                return ReportDataBuilder.BuildRaw(patient, entries, s, Math.Clamp(s.MaxCharsToAi / 3, 20_000, 60_000));
            }, ct);

            _previousCache = (key, DateTime.Now, text);
            return text;
        }

        private async void ExamButton_Click(object sender, RoutedEventArgs e)
        {
            if (_examCts != null || _cts != null || _patient is not PatientDetails patient || _attendances is not AttendanceScope scope) return;
            var report = ReportBox.Text; // como está agora (o médico pode ter editado)
            if (string.IsNullOrWhiteSpace(report)) return;

            var s = App.Settings;
            var model = s.GetModel(s.Provider);
            if (string.IsNullOrWhiteSpace(model))
            {
                Shell.ShowInfo(InfoBarSeverity.Warning, "IA não configurada", "Escolha o provedor, a chave e o modelo nas configurações.");
                return;
            }
            // pendentes já lidos junto com o relatório (nenhuma consulta nova ao prontuário)
            var pending = _lastSent?.PendingExams.ToList() ?? new List<PendingExam>();
            var previous = scope.Previous;

            ExamPanel.Visibility = Visibility.Visible;
            ExamList.Children.Clear();
            _examChecks.Clear();
            UpdateExamCopy();
            ExamSummaryText.Visibility = Visibility.Collapsed;
            ExamInfoText.Text = "Sugestão da IA a partir da lista do hospital. O médico revisa e decide.";
            ExamBusyText.Text = previous == null
                ? "Lendo a lista de exames do banco..."
                : "Lendo a lista de exames e o penúltimo atendimento do banco...";
            ExamBusyPanel.Visibility = Visibility.Visible;

            var cts = new CancellationTokenSource();
            _examCts = cts;
            var ct = cts.Token;
            UpdateExamButtons();
            var started = DateTime.Now;
            try
            {
                // a lista é lida a cada clique (exame incluído/removido no SMART já vale);
                // o penúltimo atendimento é lido junto, em paralelo, e fica guardado por 10 min
                var repo = new PatientRepository(s);
                var catalogTask = Task.Run(() => repo.GetExamCatalogAsync(s.EffectiveExamQuery, ct), ct);
                async Task<string?> LoadPrevious() => previous == null ? null : await GetPreviousRawAsync(patient, previous, ct);
                var previousTask = LoadPrevious();

                string? previousRaw = null;
                bool previousFailed = false;
                try { previousRaw = await previousTask; }
                catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
                {
                    // o penúltimo é complemento: se falhar, sugere só pelo atual e avisa
                    AppLog.Write("Penúltimo atendimento (exames sugeridos)", ex);
                    previousFailed = true;
                }
                if (previousFailed) previous = null;
                var catalog = await catalogTask;
                if (catalog.Count == 0)
                {
                    ShowExamMessage("A consulta da lista de exames não devolveu nenhum exame. Confira em Configurações > Exames sugeridos.");
                    return;
                }

                ExamBusyText.Text = $"Analisando com {model} ({catalog.Count} exames na lista" + (previous != null ? ", com o penúltimo atendimento" : "") + ")...";
                var text = s.Anonymize ? Anonymizer.Apply(report, patient) : report;
                var patientLine = $"{ReportDataBuilder.SexText(patient)}, {Fmt.AgeText(patient.Nascimento, DateTime.Now).ToUpperInvariant()}";
                var user = ExamSuggester.BuildUserMessage(catalog, s.EffectiveExamNotes, pending, text, patientLine, previous?.Description, previousRaw);
                var system = s.EffectiveExamPrompt;
                var provider = AiProviderFactory.Create(s);
                int maxTokens = Math.Clamp(s.MaxOutputTokens, 3000, 6000); // a resposta é um JSON curto, agora com duas listas
                var ai = await Task.Run(() => provider.GenerateAsync(model, system, user, maxTokens, ct), ct);
                ct.ThrowIfCancellationRequested();

                ExamSuggestionResult result;
                try { result = ExamSuggester.Parse(ai.Text, catalog, text, pending); }
                catch (AiException) when (ai.Truncated)
                {
                    throw new AiException("A resposta foi cortada pelo limite de tokens. Aumente \"Tamanho máximo da resposta\" nas configurações.");
                }

                ShowExamResult(result, catalog, previous, previousFailed);
                ExamInfoText.Text = $"{model}  |  {DateTime.Now:HH:mm}  |  {(int)(DateTime.Now - started).TotalSeconds}s  |  "
                                  + $"{catalog.Count} exames na lista, {pending.Count} pendente(s) informados. Sugestão: o médico revisa e decide.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                ShowExamMessage("Cancelado.");
            }
            catch (OperationCanceledException)
            {
                ShowExamMessage("A IA demorou demais. Tente de novo ou use um modelo mais rápido.");
            }
            catch (InvalidOperationException ex)
            {
                ShowExamMessage(ex.Message);
            }
            catch (AiException ex)
            {
                ShowExamMessage("Erro da IA: " + ex.Message);
            }
            catch (Exception ex)
            {
                AppLog.Write("Exames sugeridos", ex);
                ShowExamMessage((ex is Microsoft.Data.SqlClient.SqlException ? "Erro no banco ao ler a lista de exames: " : "Erro: ") + ex.Message);
            }
            finally
            {
                ExamBusyPanel.Visibility = Visibility.Collapsed;
                if (ReferenceEquals(_examCts, cts)) _examCts = null;
                cts.Dispose();
                UpdateExamButtons();
            }
        }

        private void ShowExamMessage(string message)
        {
            ExamList.Children.Clear();
            _examChecks.Clear();
            ExamList.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, IsTextSelectionEnabled = true });
            UpdateExamCopy();
        }

        private void ShowExamResult(ExamSuggestionResult result, IReadOnlyList<ExamOption> catalog, Attendance? previous, bool previousFailed)
        {
            ExamList.Children.Clear();
            _examChecks.Clear();

            // situação + o que a IA concluiu sobre o atendimento anterior
            var summary = new List<string>();
            if (!string.IsNullOrWhiteSpace(result.Resumo)) summary.Add("Situação: " + result.Resumo);
            if (previousFailed)
                summary.Add("Penúltimo atendimento: não foi possível ler do banco; sugestão só pelo atendimento atual.");
            else if (previous == null)
                summary.Add("Penúltimo atendimento: não há; sugestão só pelo atendimento atual.");
            else
            {
                var rel = result.AnteriorRelacionado ? "tem relação com o atual, entrou na sugestão"
                        : result.RelacaoAnterior.StartsWith("SEM REL", StringComparison.OrdinalIgnoreCase) ? "sem relação com o atual, sugestão só pelo atendimento atual"
                        : "a IA não informou a relação";
                summary.Add($"Penúltimo atendimento ({previous.Description}): {rel}"
                            + (string.IsNullOrWhiteSpace(result.RelacaoMotivo) ? "." : $" ({result.RelacaoMotivo})."));
            }
            ExamSummaryText.Text = string.Join("\n", summary);
            ExamSummaryText.Visibility = summary.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            bool grouped = catalog.Any(x => x.Grupo != null);
            var groups = catalog.Select(x => x.Grupo ?? "OUTROS").Distinct().ToList();

            void AddGrouped(IReadOnlyList<ExamSuggestion> list, bool isChecked, IReadOnlyDictionary<string, string> problems)
            {
                foreach (var g in groups)
                {
                    var items = list.Where(x => (x.Exame.Grupo ?? "OUTROS") == g).ToList();
                    if (items.Count == 0) continue;
                    if (grouped) ExamList.Children.Add(GroupHeader(g));
                    foreach (var sug in items) ExamList.Children.Add(SuggestionCheck(sug, problems, isChecked));
                }
            }

            // 1) mais necessários: já vêm marcados, o médico desmarca o que não quiser
            ExamList.Children.Add(SectionHeader("MAIS NECESSÁRIOS", result.Necessarios.Count,
                "Ligados aos problemas do relatório. Vêm marcados.", first: true));
            if (result.Necessarios.Count == 0)
                ExamList.Children.Add(Hint("Nenhum exame da lista tem ligação direta com os problemas do relatório (lista vazia é uma resposta válida)."));
            else AddGrouped(result.Necessarios, true, result.Problemas);

            // 2) check-up: rastreamento de rotina, vem desmarcado
            ExamList.Children.Add(SectionHeader("CHECK-UP", result.Checkup.Count,
                "Rastreamento pela idade, sexo e doenças crônicas. Não é urgente: vem desmarcado.", first: false));
            if (result.Checkup.Count == 0)
                ExamList.Children.Add(Hint("Nenhum exame de check-up indicado pela lista."));
            else AddGrouped(result.Checkup, false, result.Problemas);

            if (result.Descartes.Count > 0)
            {
                var note = new TextBlock
                {
                    Text = $"{result.Descartes.Count} sugestão(ões) da IA descartada(s) por não seguir as regras (passe o mouse para ver).",
                    FontSize = 11,
                    Opacity = 0.7,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0),
                };
                ToolTipService.SetToolTip(note, string.Join("\n", result.Descartes));
                ExamList.Children.Add(note);
            }

            // 3) o resto da lista, desmarcado, para o médico acrescentar o que quiser
            var suggested = new HashSet<string>(result.Necessarios.Concat(result.Checkup).Select(x => x.Exame.Codigo), StringComparer.OrdinalIgnoreCase);
            var others = catalog.Where(x => !suggested.Contains(x.Codigo)).ToList();
            if (others.Count > 0)
            {
                var inner = new StackPanel { Spacing = 0 };
                foreach (var g in groups)
                {
                    var items = others.Where(x => (x.Grupo ?? "OUTROS") == g).ToList();
                    if (items.Count == 0) continue;
                    if (grouped) inner.Children.Add(GroupHeader(g));
                    foreach (var exam in items) inner.Children.Add(PlainCheck(exam));
                }
                ExamList.Children.Add(new Expander
                {
                    Header = $"Outros exames da lista ({others.Count})",
                    Content = inner,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 8, 0, 0),
                });
            }

            UpdateExamCopy();
            ExamScroll.ChangeView(null, 0, null, true);
        }

        private static StackPanel SectionHeader(string title, int count, string caption, bool first)
        {
            var panel = new StackPanel { Spacing = 0, Margin = new Thickness(0, first ? 2 : 12, 0, 2) };
            panel.Children.Add(new TextBlock
            {
                Text = $"{title} ({count})",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                CharacterSpacing = 30,
            });
            panel.Children.Add(new TextBlock { Text = caption, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            return panel;
        }

        private static TextBlock Hint(string text) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.8,
            Margin = new Thickness(0, 2, 0, 2),
        };

        private static TextBlock GroupHeader(string group) => new()
        {
            Text = group,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Opacity = 0.8,
            CharacterSpacing = 40,
            Margin = new Thickness(0, 6, 0, 0),
        };

        private CheckBox SuggestionCheck(ExamSuggestion sug, IReadOnlyDictionary<string, string> problems, bool isChecked)
        {
            var parts = new List<string>();
            if (sug.Categoria == ExamCategory.Necessario)
            {
                parts.Add(string.Join(", ", sug.Problemas));
                parts.Add(sug.Tipo);
                if (sug.DoAnterior) parts.Add("pelo atendimento anterior");
            }
            if (!string.IsNullOrWhiteSpace(sug.Motivo)) parts.Add(sug.Motivo);

            var panel = new StackPanel { Spacing = 0 };
            panel.Children.Add(new TextBlock
            {
                Text = sug.Exame.Nome,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            if (parts.Count > 0)
                panel.Children.Add(new TextBlock { Text = string.Join("  ·  ", parts), FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

            var box = new CheckBox { IsChecked = isChecked, Content = panel, Margin = new Thickness(0, 2, 0, 2) };
            if (sug.Categoria == ExamCategory.Necessario)
            {
                var tip = string.Join("\n", sug.Problemas.Select(p => problems.TryGetValue(p, out var t) && t.Length > 0 ? $"{p}. {t}" : p));
                ToolTipService.SetToolTip(box, tip);
            }
            Track(box, sug.Exame);
            return box;
        }

        private CheckBox PlainCheck(ExamOption exam)
        {
            var box = new CheckBox
            {
                IsChecked = false,
                Content = new TextBlock { Text = exam.Nome, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                MinHeight = 28,
                Padding = new Thickness(8, 4, 0, 0),
            };
            Track(box, exam);
            return box;
        }

        private void Track(CheckBox box, ExamOption exam)
        {
            box.Checked += (_, _) => UpdateExamCopy();
            box.Unchecked += (_, _) => UpdateExamCopy();
            _examChecks.Add((box, exam));
        }

        private void UpdateExamCopy()
        {
            int n = _examChecks.Count(x => x.Box.IsChecked == true);
            ExamCopyButton.IsEnabled = n > 0;
            ExamCopyText.Text = n > 0 ? $"Copiar selecionados ({n})" : "Copiar selecionados";
        }

        private void ExamCopyButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _examChecks.Where(x => x.Box.IsChecked == true).Select(x => x.Exam).ToList();
            if (selected.Count == 0) return;
            var dp = new DataPackage();
            dp.SetText(TextUtil.ToCrLf(ExamSuggester.ClipboardText(selected)));
            Clipboard.SetContent(dp);
            Clipboard.Flush();
            Shell.ShowInfo(InfoBarSeverity.Success, $"{selected.Count} exame(s) copiado(s)", "Cole no SMART. A decisão de pedir é do médico.");
        }

        private async void DataButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastSent is not Payload payload) return;

            var box = new TextBox
            {
                Text = payload.Text,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Height = 520,
                Width = 880,
            };
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);

            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"{payload.Text.Length:N0} caracteres (cerca de {payload.ApproxTokens:N0} tokens). "
                       + (App.Settings.Anonymize ? "Anonimizado: sem nome, CPF, CNS e nome da mãe." : "Atenção: anonimização desligada.")
                       + " As instruções (prompt) vão junto e podem ser editadas nas configurações.",
            });
            panel.Children.Add(box);

            var dlg = new ContentDialog
            {
                Title = "Dados enviados à IA",
                Content = panel,
                CloseButtonText = "Fechar",
                XamlRoot = XamlRoot,
                RequestedTheme = Shell.CurrentTheme,
            };
            dlg.Resources["ContentDialogMaxWidth"] = 980.0;
            dlg.Resources["ContentDialogMaxHeight"] = 900.0;
            await dlg.ShowAsync();
        }
    }
}
