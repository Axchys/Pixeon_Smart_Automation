using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace SmartCpgApp
{
    // Uma linha da grade de revisão (uma nota da conferência).
    public sealed class LinhaRevisao : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public readonly ItemConf Item;
        readonly Dictionary<string, string> cfos;
        bool? confirmar = false;

        public LinhaRevisao(ItemConf item, Dictionary<string, string> cfos)
        {
            Item = item;
            this.cfos = cfos;
        }

        void Mudou(string nome) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(nome)); }

        public bool? Confirmar
        {
            get { return confirmar; }
            set { confirmar = PodeConfirmar && value == true; Mudou("Confirmar"); }
        }

        public bool PodeConfirmar { get { return Item.Pronta; } }
        public string Id { get { return Item.Id; } }
        public string Situacao
        {
            get
            {
                if (Item.JaLancada) return "JÁ NO SMART";
                if (Item.Pronta && !string.IsNullOrEmpty(Item.ConferirCfo)) return "CONFERIR CFO";
                if (Item.SemCadastro) return "SEM CADASTRO";
                return Item.Situacao;
            }
        }
        public string Nf { get { return Item.Nf; } }
        public string Emissao { get { return Item.Emissao; } }
        public string Fornecedor { get { return Item.Fornecedor; } }
        public string CnpjTexto { get { return "CNPJ " + ItemConf.CnpjFormatado(Item.Cnpj) + (string.IsNullOrEmpty(Item.Credor) ? "" : "  →  " + Item.Credor); } }
        public string ValorTexto { get { return Item.Valor.ToString("N2", new CultureInfo("pt-BR")) + (string.IsNullOrEmpty(Item.Parcelas) || Item.Parcelas == "1" ? "" : "  (" + Item.Parcelas + "x)"); } }
        public string Motivo { get { return Item.Motivo; } }
        public string Produtos { get { return Item.Produtos; } }

        public string Venc1 { get { return Item.Venc1; } set { Item.Venc1 = value; Mudou("Venc1"); } }
        public string Competencia { get { return Item.Competencia; } set { Item.Competencia = value; Mudou("Competencia"); } }
        public string Cfo { get { return Item.Cfo; } set { Item.Cfo = value; Mudou("Cfo"); Mudou("CfoNome"); } }
        public string Setor { get { return Item.Setor; } set { Item.Setor = value; Mudou("Setor"); } }
        public string Conta { get { return Item.Conta; } set { Item.Conta = value; Mudou("Conta"); } }
        public string Obs { get { return Item.Obs; } set { Item.Obs = value; Mudou("Obs"); } }
        public bool? OrcamentoOk { get { return Item.OrcamentoOk; } set { Item.OrcamentoOk = value == true; Mudou("OrcamentoOk"); } }

        public string CfoNome
        {
            get
            {
                string n;
                return cfos != null && Item.Cfo != null && cfos.TryGetValue(Item.Cfo.Trim(), out n) ? n : (string.IsNullOrEmpty(Item.Cfo) ? "" : "CFO fora da lista");
            }
        }

        public Visibility OrcamentoVisivel { get { return Item.ExigeOrcamento && Item.Pronta ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility EdicaoVisivel { get { return Item.Pronta ? Visibility.Visible : Visibility.Collapsed; } }

        public SolidColorBrush CorSituacao
        {
            get
            {
                if (Item.Pronta && !string.IsNullOrEmpty(Item.ConferirCfo)) return new SolidColorBrush(ColorHelper.FromArgb(255, 202, 80, 16));
                if (Item.Pronta) return new SolidColorBrush(ColorHelper.FromArgb(255, 16, 124, 16));
                if (Item.JaLancada) return new SolidColorBrush(ColorHelper.FromArgb(255, 96, 96, 96));
                if (Item.SemCadastro) return new SolidColorBrush(ColorHelper.FromArgb(255, 202, 80, 16));
                return new SolidColorBrush(ColorHelper.FromArgb(255, 196, 43, 28));
            }
        }
    }

    // Fornecedor sem cadastro (CNPJ não achado na EMP do Smart).
    public sealed class SemCadastro
    {
        public string Cnpj { get; set; }
        public string Nome { get; set; }
        public string Notas { get; set; }
        public string Texto { get { return ItemConf.CnpjFormatado(Cnpj) + "  " + Nome + "   (" + Notas + ")"; } }
    }
}
