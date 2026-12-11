// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System.Text;
using App1.Models;
using App1.Services;
using Microsoft.UI.Xaml;

namespace App1
{
    public partial class App : Application
    {
        public static MainWindow? Main { get; private set; }

        /// <summary>Configuração em uso (as páginas leem daqui).</summary>
        public static AppSettings Settings { get; set; } = new();

        public App()
        {
            InitializeComponent();
            // Windows-1252: acentos dos laudos RTF e textos antigos do SMART
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Settings = SettingsStore.Load();
            UnhandledException += OnUnhandledException;
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            Main = new MainWindow();
            Main.Activate();
        }

        private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            AppLog.Write("Erro não tratado", e.Exception);
            e.Handled = true;
            Main?.ShowError("Erro inesperado", e.Exception);
        }
    }
}
