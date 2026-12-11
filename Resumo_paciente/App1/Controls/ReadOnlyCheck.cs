// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace App1.Controls
{
    /// <summary>
    /// "Caixa de marcação" só para exibir (VIP, Produtor rural, WhatsApp, Nome social).
    /// O CheckBox do Windows exige 32 px de altura e desalinha na ficha compacta (24 px);
    /// este tem 16 px, alinha com os campos e não reage a clique.
    /// A aparência está no App.xaml.
    /// </summary>
    public sealed class ReadOnlyCheck : Control
    {
        private Border? _checkedPart;

        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register(nameof(Text), typeof(string), typeof(ReadOnlyCheck), new PropertyMetadata(""));

        public static readonly DependencyProperty IsCheckedProperty =
            DependencyProperty.Register(nameof(IsChecked), typeof(bool), typeof(ReadOnlyCheck),
                new PropertyMetadata(false, (d, _) => ((ReadOnlyCheck)d).UpdateState()));

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        public bool IsChecked
        {
            get => (bool)GetValue(IsCheckedProperty);
            set => SetValue(IsCheckedProperty, value);
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _checkedPart = GetTemplateChild("CheckedPart") as Border;
            UpdateState();
        }

        private void UpdateState()
        {
            if (_checkedPart != null)
                _checkedPart.Visibility = IsChecked ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
