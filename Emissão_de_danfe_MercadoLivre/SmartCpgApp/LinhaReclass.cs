using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;

namespace SmartCpgApp
{
    // Uma linha da aba Reclassificar (um compromisso já gravado numa classe errada).
    public sealed class LinhaReclass : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public readonly JsonObject Item;

        public LinhaReclass(JsonObject item)
        {
            Item = item;
            if (Item["nova_cfo_sugerida"] == null && Item["nova_cfo"] != null) Item["nova_cfo_sugerida"] = Item["nova_cfo"].ToString();
        }

        void Mudou(string nome) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(nome)); }
        string S(string k) { var v = Item[k]; return v == null ? "" : v.ToString(); }

        public string Situacao { get { return S("situacao"); } }
        public bool Pode { get { return Situacao == "PRONTA" || Situacao == "CONFERIR"; } }

        public bool? Aplicar
        {
            get { var v = Item["aplicar"]; return v != null && v.GetValue<bool>(); }
            set { Item["aplicar"] = Pode && value == true; Mudou("Aplicar"); }
        }

        public string NovaCfo
        {
            get { return S("nova_cfo"); }
            set
            {
                string t = (value ?? "").Trim();
                if (t == S("nova_cfo")) return;
                Item["nova_cfo"] = t;
                Mudou("NovaCfo"); Mudou("NovaNome");
            }
        }

        public string NovaNome
        {
            get
            {
                if (S("nova_cfo") != S("nova_cfo_sugerida")) return "(trocada à mão: setor, conta e Obs são refeitos ao aplicar)";
                return S("nova_cfo_nome");
            }
        }

        public string Compromisso { get { return S("compromisso"); } }
        public string Nf { get { return "NF " + S("nf"); } }
        public string Emissao
        {
            get
            {
                string e = S("emissao");
                return e.Length >= 10 ? e.Substring(8, 2) + "/" + e.Substring(5, 2) + "/" + e.Substring(0, 4) : e;
            }
        }
        public string Fornecedor { get { return S("fornecedor"); } }
        public string ValorTexto
        {
            get
            {
                decimal d;
                return decimal.TryParse(S("valor"), NumberStyles.Any, CultureInfo.InvariantCulture, out d)
                    ? "R$ " + d.ToString("N2", new CultureInfo("pt-BR")) : S("valor");
            }
        }
        public string Atual { get { return S("cfo_atual") + " " + S("cfo_atual_nome"); } }
        public string ObsAtual { get { return S("obs_atual"); } }
        public string ObsNova { get { return S("nova_obs"); } }
        public string SetorConta { get { return S("setor") == "" ? "" : "setor " + S("setor") + " | conta " + S("conta"); } }
        public string Motivo { get { return S("motivo"); } }

        public Brush CorSituacao
        {
            get
            {
                switch (Situacao)
                {
                    case "PRONTA": return new SolidColorBrush(Colors.SeaGreen);
                    case "CONFERIR": return new SolidColorBrush(Colors.DarkOrange);
                    case "PAGA": return new SolidColorBrush(Colors.SteelBlue);
                    default: return new SolidColorBrush(Colors.IndianRed);
                }
            }
        }
    }
}
