// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using App1.Pages;
using App1.Services;
using App1.Services.Ai;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace App1
{
    public sealed partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            Title = AppInfo.FullName; // nome na barra de tarefas: "Evolução IA by axchys"
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1480, 920));

            ApplyTheme(App.Settings.Theme == "Dark" ? ElementTheme.Dark : ElementTheme.Light);
            UpdateModelStatus();

            ContentFrame.Navigate(typeof(PatientPage));

            RootGrid.Loaded += (_, _) =>
            {
                if (!App.Settings.DatabaseConfigured)
                {
                    ShowInfo(InfoBarSeverity.Informational, "Primeiro acesso", "Configure o banco do SMART e a IA para começar.");
                    OpenSettings();
                }
            };
        }

        // ---------------- navegação ----------------
        public void OpenSettings()
        {
            if (ContentFrame.Content is SettingsPage) return;
            StatusBar.IsOpen = false;
            ContentFrame.Navigate(typeof(SettingsPage), null, new DrillInNavigationTransitionInfo());
        }

        public void CloseSettings(bool saved)
        {
            if (ContentFrame.CanGoBack) ContentFrame.GoBack();
            if (saved)
            {
                ApplyTheme(App.Settings.Theme == "Dark" ? ElementTheme.Dark : ElementTheme.Light);
                UpdateModelStatus();
                ShowInfo(InfoBarSeverity.Success, "Configurações salvas", "");
            }
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs e) =>
            SettingsButton.IsEnabled = e.SourcePageType != typeof(SettingsPage);

        private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();

        // ---------------- tema ----------------
        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            var next = RootGrid.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            ApplyTheme(next);
            App.Settings.Theme = next == ElementTheme.Dark ? "Dark" : "Light";
            try { SettingsStore.Save(App.Settings); } catch (Exception ex) { AppLog.Write("Salvar tema", ex); }
        }

        public ElementTheme CurrentTheme => RootGrid.ActualTheme;

        public void ApplyTheme(ElementTheme theme)
        {
            RootGrid.RequestedTheme = theme;
            bool dark = theme == ElementTheme.Dark;
            ThemeIcon.Glyph = dark ? "\uE706" : "\uE708"; // sol no escuro, lua no claro

            // botões minimizar/maximizar/fechar acompanham o tema
            var tb = AppWindow.TitleBar;
            var fg = dark ? Colors.White : Colors.Black;
            tb.ButtonForegroundColor = fg;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonPressedForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(255, 140, 140, 140) : ColorHelper.FromArgb(255, 120, 120, 120);
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(40, 255, 255, 255) : ColorHelper.FromArgb(24, 0, 0, 0);
            tb.ButtonPressedBackgroundColor = dark ? ColorHelper.FromArgb(70, 255, 255, 255) : ColorHelper.FromArgb(48, 0, 0, 0);
        }

        public void UpdateModelStatus()
        {
            var s = App.Settings;
            var model = s.GetModel(s.Provider);
            ModelStatusText.Text = string.IsNullOrWhiteSpace(model)
                ? "IA não configurada"
                : $"{AiProviderIds.NameOf(s.Provider)}  •  {model}";
        }

        // ---------------- avisos ----------------
        public void ShowInfo(InfoBarSeverity severity, string title, string message)
        {
            StatusBar.Severity = severity;
            StatusBar.Title = title;
            StatusBar.Message = message;
            StatusBar.IsOpen = true;
        }

        public void HideInfo() => StatusBar.IsOpen = false;

        public void ShowError(string title, Exception ex)
        {
            AppLog.Write(title, ex);
            var msg = ex is Microsoft.Data.SqlClient.SqlException ? "Erro no banco: " + ex.Message : ex.Message;
            ShowInfo(InfoBarSeverity.Error, title, msg);
        }
    }
}
