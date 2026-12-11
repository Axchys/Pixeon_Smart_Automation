using System.Collections.ObjectModel;
using CoisasDaImagem.Models;
using CoisasDaImagem.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Color = Windows.UI.Color;

namespace CoisasDaImagem.Views;

public sealed partial class ConfigPage : Page
{
    private AppConfig _salva = new();
    private readonly ObservableCollection<FilaConfigItem> _itens = new();
    private Color _corCabecalho = Cores.CabecalhoPadrao;

    public ConfigPage()
    {
        InitializeComponent();
        ListaFilas.ItemsSource = _itens;
        MontarPaleta(PaletaCabecalho, Cores.PaletaCabecalho, "Cabeçalho", EscolherCorCabecalho);
    }

    private static void MontarPaleta(Panel destino, IReadOnlyList<(string Nome, Color Cor)> paleta,
                                     string rotulo, Action<Color> escolher)
    {
        foreach (var (nome, cor) in paleta)
        {
            var botao = new Button
            {
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                Content = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    Background = new SolidColorBrush(cor),
                },
            };
            ToolTipService.SetToolTip(botao, nome);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(botao, $"{rotulo}: {nome}");
            botao.Click += (_, _) => escolher(cor);
            destino.Children.Add(botao);
        }
    }

    private void EscolherCorCabecalho(Color cor)
    {
        _corCabecalho = cor;
        AmostraCabecalho.Background = new SolidColorBrush(cor);
        AmostraCabecalhoTexto.Foreground = new SolidColorBrush(Cores.TextoSobre(cor));
        NomeCorCabecalho.Text = Cores.Nome(cor);
        SeletorCabecalho.Color = cor;
    }

    private void UsarCabecalhoPersonalizado_Click(object sender, RoutedEventArgs e)
    {
        EscolherCorCabecalho(SeletorCabecalho.Color);
        FlyoutCabecalho.Hide();
    }



    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _salva = ConfigStore.Carregar();
        var c = _salva;

        CampoServidor.Text = c.Servidor;
        CampoBanco.Text = c.Banco;
        CampoAutenticacao.SelectedIndex = c.AutenticacaoWindows ? 1 : 0;
        CampoUsuario.Text = c.Usuario;
        CampoSenha.PlaceholderText = c.SenhaProtegida.Length > 0 ? "Senha salva. Deixe em branco para manter." : "";
        CampoCriptografar.IsChecked = c.Criptografar;
        CampoConfiar.IsChecked = c.ConfiarCertificado;

        _itens.Clear();
        foreach (var f in c.Filas)
            _itens.Add(new FilaConfigItem { Codigo = f.PsvCod.ToString(), Setor = f.Setor, Nome = f.Nome });

        CampoIntervalo.Value = c.IntervaloSegundos;
        CampoJanela.Value = c.JanelaHoras;
        CampoUnidade.SelectedIndex = c.TempoMaximoEmHoras ? 0 : 1;
        CampoColunas.Value = c.MaxColunas;
        CampoAbreviar.IsOn = c.AbreviarNomes;
        CampoAnexos.IsOn = c.MostrarAnexos;
        CampoDias.Value = c.DiasDocumentos;
        CampoPermitirAcoes.IsOn = c.PermitirAcoes;
        CampoResponsavelModo.SelectedIndex = c.ResponsavelModo switch { "Fixo" => 1, "Nenhum" => 2, _ => 0 };
        CampoResponsavelCodigo.Text = c.ResponsavelCodigo > 0 ? c.ResponsavelCodigo.ToString() : "";
        CampoLoginFixo.IsOn = c.UsarLoginFixo;
        CampoLoginFixoUsuario.Text = c.LoginFixoUsuario;
        CampoLoginFixoSenha.PlaceholderText = c.LoginFixoSenhaProtegida.Length > 0 ? "Senha salva. Deixe em branco para manter." : "";
        CamposLoginFixo.Visibility = c.UsarLoginFixo ? Visibility.Visible : Visibility.Collapsed;
        EscolherCorCabecalho(Cores.DeTexto(c.CorCabecalho) ?? Cores.CabecalhoPadrao);
        CampoAdminUsuario.Text = c.AdminUsuario;

        CaminhoConfig.Text = $"Configuração salva em {ConfigStore.CaminhoArquivo}";
        AtualizarCamposUsuario();
    }

    private void CampoAutenticacao_SelectionChanged(object sender, SelectionChangedEventArgs e) => AtualizarCamposUsuario();

    private void CampoLoginFixo_Toggled(object sender, RoutedEventArgs e) =>
        CamposLoginFixo.Visibility = CampoLoginFixo.IsOn ? Visibility.Visible : Visibility.Collapsed;

    private void CampoResponsavelModo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CampoResponsavelCodigo.Visibility = CampoResponsavelModo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;

    private void AtualizarCamposUsuario() =>
        CamposUsuario.Visibility = CampoAutenticacao.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Só os campos de conexão, para testar ou listar filas antes de salvar.</summary>
    private AppConfig? LerConexao(List<string> erros)
    {
        var cfg = new AppConfig
        {
            Servidor = CampoServidor.Text.Trim(),
            Banco = CampoBanco.Text.Trim(),
            AutenticacaoWindows = CampoAutenticacao.SelectedIndex == 1,
            Usuario = CampoUsuario.Text.Trim(),
            SenhaProtegida = CampoSenha.Password.Length > 0
                ? ConfigStore.ProtegerSenha(CampoSenha.Password)
                : _salva.SenhaProtegida,
            Criptografar = CampoCriptografar.IsChecked == true,
            ConfiarCertificado = CampoConfiar.IsChecked == true,
            MostrarAnexos = CampoAnexos.IsOn,
            PermitirAcoes = CampoPermitirAcoes.IsOn,   // o teste também confere a permissão de gravar   // o teste de conexão confere as tabelas de anexo só se estiver ligado
        };

        if (cfg.Servidor.Length == 0) erros.Add("Informe o servidor.");
        if (cfg.Banco.Length == 0) erros.Add("Informe o banco de dados.");
        if (!cfg.AutenticacaoWindows && cfg.Usuario.Length == 0) erros.Add("Informe o usuário do SQL Server.");
        if (!cfg.AutenticacaoWindows && cfg.SenhaProtegida.Length == 0) erros.Add("Informe a senha.");

        return erros.Count == 0 ? cfg : null;
    }

    private AppConfig? LerFormulario(List<string> erros)
    {
        var cfg = LerConexao(erros);
        if (cfg is null) return null;

        for (var i = 0; i < _itens.Count; i++)
        {
            var item = _itens[i];
            if (!int.TryParse(item.Codigo.Trim(), out var codigo) || codigo <= 0)
            {
                erros.Add($"Linha {i + 1} das filas: o código do médico precisa ser um número. Corrija ou remova a linha.");
                continue;
            }
            cfg.Filas.Add(new FilaConfig
            {
                PsvCod = codigo,
                Setor = string.IsNullOrWhiteSpace(item.Setor) ? "%" : item.Setor.Trim(),
                Nome = item.Nome.Trim(),
            });
        }

        cfg.IntervaloSegundos = Numero(CampoIntervalo, 15, 5, 600);
        cfg.JanelaHoras = Numero(CampoJanela, 24, 1, 168);
        cfg.TempoMaximoEmHoras = CampoUnidade.SelectedIndex != 1;
        cfg.MaxColunas = Numero(CampoColunas, 4, 1, 8);
        cfg.AbreviarNomes = CampoAbreviar.IsOn;
        cfg.MostrarAnexos = CampoAnexos.IsOn;
        cfg.DiasDocumentos = Numero(CampoDias, 30, 1, 365);
        cfg.PermitirAcoes = CampoPermitirAcoes.IsOn;
        cfg.ResponsavelModo = CampoResponsavelModo.SelectedIndex switch { 1 => "Fixo", 2 => "Nenhum", _ => "Fila" };

        // Usuário e senha fixos: senha em branco mantém a que já estava salva.
        cfg.UsarLoginFixo = CampoLoginFixo.IsOn;
        cfg.LoginFixoUsuario = CampoLoginFixoUsuario.Text.Trim().ToUpperInvariant();
        cfg.LoginFixoSenhaProtegida = CampoLoginFixoSenha.Password.Length > 0
            ? ConfigStore.ProtegerSenha(CampoLoginFixoSenha.Password)
            : _salva.LoginFixoSenhaProtegida;
        if (cfg.UsarLoginFixo && (cfg.LoginFixoUsuario.Length == 0 || cfg.LoginFixoSenhaProtegida.Length == 0))
            erros.Add("Usuário e senha fixos: preencha o usuário e a senha do Smart, ou desligue a opção.");
        if (cfg.ResponsavelModo == "Fixo")
        {
            if (int.TryParse(CampoResponsavelCodigo.Text.Trim(), out var codigoResp) && codigoResp > 0)
                cfg.ResponsavelCodigo = codigoResp;
            else
                erros.Add("Atender pelo painel: informe o código (psv) do responsável, ou escolha outra opção.");
        }
        cfg.Tema = _salva.Tema;   // o tema é trocado pelo botão do painel
        cfg.CorCabecalho = Cores.ParaTexto(_corCabecalho);

        // Acesso: mantém a senha atual, a não ser que tenham digitado uma nova.
        cfg.AdminUsuario = CampoAdminUsuario.Text.Trim();
        cfg.AdminSenhaHash = _salva.AdminSenhaHash;
        cfg.AdminSal = _salva.AdminSal;
        if (CampoAdminSenha.Password.Length > 0 || CampoAdminConfirma.Password.Length > 0)
        {
            if (Acesso.ValidarNova(cfg.AdminUsuario, CampoAdminSenha.Password, CampoAdminConfirma.Password) is { } problema)
                erros.Add($"Acesso: {problema}");
            else
                Acesso.DefinirSenha(cfg, cfg.AdminUsuario, CampoAdminSenha.Password);
        }
        else if (cfg.AdminUsuario.Length < 3)
        {
            erros.Add("Acesso: o usuário precisa ter pelo menos 3 caracteres.");
        }

        return erros.Count == 0 ? cfg : null;
    }

    private static int Numero(NumberBox campo, int padrao, int min, int max) =>
        double.IsNaN(campo.Value) ? padrao : Math.Clamp((int)Math.Round(campo.Value), min, max);

    private void MostrarErros(List<string> erros)
    {
        ErroFormulario.Title = "Confira os campos";
        ErroFormulario.Message = string.Join(" ", erros);
        ErroFormulario.IsOpen = true;
    }

    private async void Testar_Click(object sender, RoutedEventArgs e)
    {
        var erros = new List<string>();
        var cfg = LerConexao(erros);
        if (cfg is null) { MostrarErros(erros); return; }
        ErroFormulario.IsOpen = false;

        BotaoTestar.IsEnabled = false;
        Testando.IsActive = true;
        try
        {
            ResultadoTeste.Message = await FilaRepository.TestarAsync(cfg);
            ResultadoTeste.Title = "Conexão funcionando";
            ResultadoTeste.Severity = InfoBarSeverity.Success;
        }
        catch (Exception ex)
        {
            ResultadoTeste.Message = Erros.Descrever(ex);
            ResultadoTeste.Title = "A conexão falhou";
            ResultadoTeste.Severity = InfoBarSeverity.Error;
        }
        finally
        {
            ResultadoTeste.IsOpen = true;
            BotaoTestar.IsEnabled = true;
            Testando.IsActive = false;
        }
    }

    private async void CarregarFilas_Click(object sender, RoutedEventArgs e)
    {
        var erros = new List<string>();
        var cfg = LerConexao(erros);
        if (cfg is null) { MostrarErros(erros); return; }
        ErroFormulario.IsOpen = false;

        BotaoCarregar.IsEnabled = false;
        try
        {
            var filas = await FilaRepository.ListarFilasUsadasAsync(cfg);
            FilasDisponiveis.ItemsSource = filas;
            FilasDisponiveis.PlaceholderText = filas.Count == 0
                ? "Nenhuma fila teve pacientes nos últimos 7 dias"
                : $"{filas.Count} filas encontradas. Escolha uma.";
        }
        catch (Exception ex)
        {
            ResultadoTeste.Title = "Não consegui carregar as filas";
            ResultadoTeste.Message = Erros.Descrever(ex);
            ResultadoTeste.Severity = InfoBarSeverity.Error;
            ResultadoTeste.IsOpen = true;
        }
        finally
        {
            BotaoCarregar.IsEnabled = true;
        }
    }

    private void AdicionarSelecionada_Click(object sender, RoutedEventArgs e)
    {
        if (FilasDisponiveis.SelectedItem is not FilaDisponivel fila) return;
        var codigo = fila.PsvCod.ToString();
        if (_itens.Any(i => i.Codigo.Trim() == codigo && i.Setor.Trim() == "%")) return;
        _itens.Add(new FilaConfigItem { Codigo = codigo, Setor = "%" });
    }

    private void AdicionarVazia_Click(object sender, RoutedEventArgs e) =>
        _itens.Add(new FilaConfigItem());

    private void RemoverFila_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FilaConfigItem item)
            _itens.Remove(item);
    }

    private void Salvar_Click(object sender, RoutedEventArgs e)
    {
        var erros = new List<string>();
        var cfg = LerFormulario(erros);
        if (cfg is null) { MostrarErros(erros); return; }

        try
        {
            ConfigStore.Salvar(cfg);
        }
        catch (Exception ex)
        {
            MostrarErros(new List<string> { $"Não consegui salvar a configuração: {ex.Message}" });
            return;
        }

        Voltar();
    }

    private void Cancelar_Click(object sender, RoutedEventArgs e) => Voltar();

    private void Voltar()
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(PainelPage));
    }
}
