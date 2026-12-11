using System.Collections.ObjectModel;
using System.Globalization;
using CoisasDaImagem.Models;
using CoisasDaImagem.Services;
using Microsoft.Data.SqlClient;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace CoisasDaImagem.Views;

public sealed partial class PainelPage : Page
{
    private AppConfig _cfg = new();
    private FilaRepository? _repositorio;
    private readonly List<FilaVm> _filas = new();

    private DispatcherQueueTimer? _timerLeitura;   // vai ao banco a cada N segundos
    private DispatcherQueueTimer? _timerRelogio;   // atualiza a hora e os tempos de espera, sem ir ao banco
    private DispatcherQueueTimer? _timerRetorno;   // some com a mensagem de "atendimento iniciado"
    private CancellationTokenSource? _cancelar;
    private bool _lendo;
    private bool _executandoAcao;

    // Paciente selecionado com um clique. Guarda a chave, porque a cada leitura a linha
    // pode mudar de lista (esperando -> em atendimento) e virar outro objeto.
    private PacienteVm? _selecionado;
    private string? _chaveSelecionada;

    // Diferença entre o relógio do servidor e o deste PC. O tempo de espera usa o
    // relógio do servidor, que é o mesmo que gravou a chegada do paciente.
    private TimeSpan _diferencaRelogio = TimeSpan.Zero;
    private DateTime? _ultimaLeituraOk;

    public PainelPage()
    {
        InitializeComponent();
    }

    private DateTime Agora => DateTime.Now + _diferencaRelogio;

    /// <summary>Iniciar/finalizar só com a opção ligada. Cada ação pede usuário e senha do Smart.</summary>
    private bool AcoesPermitidas => _cfg.PermitirAcoes;

    private bool _carregandoAtendidos;
    private DateTime _atendidosCarregadosEm = DateTime.MinValue;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _cfg = ConfigStore.Carregar();
        Aparencia.Aplicar(_cfg);   // cor dos cabeçalhos escolhida nas configurações
        AplicarTema(_cfg.Tema);
        DicaAcoes.Visibility = AcoesPermitidas ? Visibility.Visible : Visibility.Collapsed;
        if (AcoesPermitidas && _cfg.UsarLoginFixo && _cfg.LoginFixoUsuario.Length > 0)
            DicaAcoes.Text = $"Dois cliques no paciente inicia o atendimento. Ações registradas como {_cfg.LoginFixoUsuario}.";
        MontarColunas();

        _timerRelogio = DispatcherQueue.CreateTimer();
        _timerRelogio.Interval = TimeSpan.FromSeconds(1);
        _timerRelogio.Tick += (_, _) => AtualizarTempos();
        _timerRelogio.Start();
        AtualizarTempos();

        _timerRetorno = DispatcherQueue.CreateTimer();
        _timerRetorno.Interval = TimeSpan.FromSeconds(8);
        _timerRetorno.IsRepeating = false;
        _timerRetorno.Tick += (_, _) => { if (Aviso.Severity != InfoBarSeverity.Error) Aviso.IsOpen = false; };

        if (!_cfg.ConexaoPreenchida || _cfg.Filas.Count == 0)
        {
            EstadoVazioTitulo.Text = _cfg.ConexaoPreenchida ? "Nenhuma fila configurada" : "Painel ainda não configurado";
            EstadoVazio.Visibility = Visibility.Visible;
            StatusTexto.Text = "Aguardando configuração";
            return;
        }

        EstadoVazio.Visibility = Visibility.Collapsed;
        SecaoAtendidos.Visibility = Visibility.Visible;
        _repositorio = new FilaRepository(_cfg);
        _cancelar = new CancellationTokenSource();

        _timerLeitura = DispatcherQueue.CreateTimer();
        _timerLeitura.Interval = TimeSpan.FromSeconds(Math.Clamp(_cfg.IntervaloSegundos, 5, 600));
        _timerLeitura.Tick += TimerLeitura_Tick;
        _timerLeitura.Start();

        _ = LerAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _timerLeitura?.Stop();
        _timerRelogio?.Stop();
        _timerRetorno?.Stop();
        _cancelar?.Cancel();
        Popup.Fechar();
    }

    private async void TimerLeitura_Tick(DispatcherQueueTimer sender, object args) => await LerAsync();

    private async Task LerAsync()
    {
        // Se o banco estiver lento, não empilha leituras uma em cima da outra.
        if (_lendo || _repositorio is not { } repositorio || _cancelar is not { } cancelar) return;
        _lendo = true;
        try
        {
            var leitura = await repositorio.LerAsync(cancelar.Token);
            if (cancelar.IsCancellationRequested) return;

            _diferencaRelogio = leitura.AgoraServidor - DateTime.Now;
            Aplicar(leitura);

            _ultimaLeituraOk = DateTime.Now;
            if (Aviso.Severity == InfoBarSeverity.Error) Aviso.IsOpen = false;
            StatusTexto.Text = $"Atualizado às {Agora:HH:mm:ss}";

            // Lista de já atendidos aberta: atualiza junto, no máximo uma vez por minuto.
            if (SecaoAtendidos.IsExpanded && DateTime.Now - _atendidosCarregadosEm > TimeSpan.FromMinutes(1))
                _ = CarregarAtendidosAsync();
        }
        catch (Exception ex)
        {
            if (cancelar.IsCancellationRequested) return;

            ConfigStore.RegistrarErro(ex);
            MostrarAviso(InfoBarSeverity.Error, "Sem conexão com o banco",
                Erros.Descrever(ex) + (_ultimaLeituraOk is { } t ? $" Mostrando os dados de {t:HH:mm:ss}." : ""));
            StatusTexto.Text = "Tentando de novo…";
        }
        finally
        {
            _lendo = false;
        }
    }

    private void MontarColunas()
    {
        AreaFilas.Children.Clear();
        AreaFilas.ColumnDefinitions.Clear();
        AreaFilas.RowDefinitions.Clear();
        _filas.Clear();
        Desselecionar();

        var total = _cfg.Filas.Count;
        if (total == 0) return;

        var colunas = Math.Min(total, Math.Clamp(_cfg.MaxColunas, 1, 8));
        var linhas = (int)Math.Ceiling(total / (double)colunas);

        for (var c = 0; c < colunas; c++)
            AreaFilas.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var l = 0; l < linhas; l++)
            AreaFilas.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < total; i++)
        {
            var config = _cfg.Filas[i];
            var vm = new FilaVm(config.Nome.Length > 0 ? config.Nome : $"Fila {config.PsvCod}");
            _filas.Add(vm);

            var coluna = new FilaView(vm) { AcoesPermitidas = AcoesPermitidas };
            coluna.PacienteSelecionado += (_, paciente) => Selecionar(paciente);
            coluna.AnexosSolicitados += (_, paciente) => _ = Popup.AbrirAsync(_cfg, paciente);
            coluna.AcaoSolicitada += (_, pedido) => _ = ExecutarAsync(pedido.Paciente, pedido.Acao);
            Grid.SetColumn(coluna, i % colunas);
            Grid.SetRow(coluna, i / colunas);
            AreaFilas.Children.Add(coluna);
        }
    }

    private void Aplicar(Leitura leitura)
    {
        var agora = Agora;

        foreach (var fila in leitura.Filas)
        {
            if (fila.Indice < 0 || fila.Indice >= _filas.Count) continue;
            var vm = _filas[fila.Indice];
            var config = _cfg.Filas[fila.Indice];

            vm.Nome = config.Nome.Length > 0 ? config.Nome
                    : fila.NomeFila.Length > 0 ? fila.NomeFila
                    : fila.Apelido.Length > 0 ? fila.Apelido
                    : $"Fila {config.PsvCod}";

            // Uma regra só para o tempo máximo, na unidade escolhida nas configurações.
            TimeSpan? limite = fila.TempoMaximo is { } m && m > 0
                ? (_cfg.TempoMaximoEmHoras ? TimeSpan.FromHours((double)m) : TimeSpan.FromMinutes((double)m))
                : null;
            vm.DefinirLimite(limite);
        }

        var porFila = leitura.Pacientes.ToLookup(p => p.Indice);
        for (var i = 0; i < _filas.Count; i++)
        {
            var fila = _filas[i];
            var daFila = porFila[i].ToList();
            Sincronizar(fila.EmAtendimento, daFila.Where(p => p.Status == 'E').ToList(), agora, fila.Limite);
            Sincronizar(fila.Pacientes, daFila.Where(p => p.Status != 'E').ToList(), agora, fila.Limite);
            fila.AtualizarContagem();
        }

        RestaurarSelecao();
    }

    private static string Chave(PacienteLido p) => $"{p.PsvCod}|{p.Setor}|{p.PacReg}|{p.Lancado.Ticks}";

    /// <summary>
    /// Atualiza a lista no lugar, em vez de apagar e recriar tudo, para o painel
    /// não piscar na TV a cada leitura.
    /// </summary>
    private void Sincronizar(ObservableCollection<PacienteVm> atual, IList<PacienteLido> novos, DateTime agora, TimeSpan? limite)
    {
        var chavesNovas = new HashSet<string>(novos.Select(Chave));
        for (var i = atual.Count - 1; i >= 0; i--)
            if (!chavesNovas.Contains(atual[i].Chave))
                atual.RemoveAt(i);

        for (var i = 0; i < novos.Count; i++)
        {
            var novo = novos[i];
            var chave = Chave(novo);

            var j = -1;
            for (var k = i; k < atual.Count; k++)
                if (atual[k].Chave == chave) { j = k; break; }

            PacienteVm vm;
            if (j < 0)
            {
                vm = new PacienteVm(chave);
                atual.Insert(i, vm);
            }
            else
            {
                vm = atual[j];
                if (j != i) atual.Move(j, i);
            }

            vm.Preencher(
                novo,
                Formatos.Nome(novo.Nome, _cfg.AbreviarNomes),
                Formatos.Lancados(novo.Procedimentos),
                agora,
                limite,
                _cfg.MostrarAnexos ? novo.QtdPedidosExame : 0,
                _cfg.MostrarAnexos ? novo.QtdDocumentos : 0);
        }
    }

    private void AtualizarTempos()
    {
        var agora = Agora;
        Relogio.Text = agora.ToString("HH:mm");
        foreach (var fila in _filas)
            foreach (var paciente in fila.Todos)
                paciente.AtualizarTempo(agora, fila.Limite);

        if (_selecionado is not null) AtualizarBarraAcoes();
    }

    // ------------------------------------------------------------------ seleção

    private void Selecionar(PacienteVm paciente)
    {
        if (_selecionado is not null && !ReferenceEquals(_selecionado, paciente))
            _selecionado.Selecionado = false;

        _selecionado = paciente;
        _chaveSelecionada = paciente.Chave;
        paciente.Selecionado = true;
        AtualizarBarraAcoes();
        BarraAcoes.Visibility = Visibility.Visible;
    }

    private void Desselecionar()
    {
        if (_selecionado is not null) _selecionado.Selecionado = false;
        _selecionado = null;
        _chaveSelecionada = null;
        BarraAcoes.Visibility = Visibility.Collapsed;
    }

    /// <summary>Depois de cada leitura, acha de novo o paciente selecionado (ou tira a seleção se ele saiu).</summary>
    private void RestaurarSelecao()
    {
        if (_chaveSelecionada is null) return;

        var paciente = _filas.SelectMany(f => f.Todos).FirstOrDefault(p => p.Chave == _chaveSelecionada);
        if (paciente is null)
        {
            Desselecionar();
            return;
        }
        if (!ReferenceEquals(paciente, _selecionado)) Selecionar(paciente);
        else AtualizarBarraAcoes();
    }

    private void AtualizarBarraAcoes()
    {
        if (_selecionado is not { } p) return;

        SelecionadoNome.Text = p.Nome;
        SelecionadoDetalhe.Text = p.EmAtendimento
            ? $"Em atendimento há {p.AguardandoTexto}"
            : $"{p.Posicao}º da fila, esperando há {p.AguardandoTexto}";

        var pode = AcoesPermitidas && !_executandoAcao;
        BotaoIniciar.Visibility = AcoesPermitidas && p.Esperando ? Visibility.Visible : Visibility.Collapsed;
        BotaoFinalizar.Visibility = AcoesPermitidas && p.EmAtendimento ? Visibility.Visible : Visibility.Collapsed;
        BotaoVoltar.Visibility = AcoesPermitidas && p.EmAtendimento ? Visibility.Visible : Visibility.Collapsed;
        BotaoPedidos.Visibility = p.TemAnexos ? Visibility.Visible : Visibility.Collapsed;
        BotaoIniciar.IsEnabled = BotaoFinalizar.IsEnabled = BotaoVoltar.IsEnabled = pode;
    }

    private void Iniciar_Click(object sender, RoutedEventArgs e) { if (_selecionado is { } p) _ = ExecutarAsync(p, AcaoFila.Iniciar); }
    private void Finalizar_Click(object sender, RoutedEventArgs e) { if (_selecionado is { } p) _ = ExecutarAsync(p, AcaoFila.Finalizar); }
    private void Voltar_Click(object sender, RoutedEventArgs e) { if (_selecionado is { } p) _ = ExecutarAsync(p, AcaoFila.VoltarParaEspera); }
    private void Pedidos_Click(object sender, RoutedEventArgs e) { if (_selecionado is { } p) _ = Popup.AbrirAsync(_cfg, p); }
    private void Desselecionar_Click(object sender, RoutedEventArgs e) => Desselecionar();

    // ------------------------------------------------------------------ gravar no Smart

    /// <summary>
    /// Inicia, finaliza ou volta para a espera, gravando na fila do Smart. Toda ação pede
    /// usuário e senha do Smart de quem está fazendo; a mesma janela serve de confirmação.
    /// </summary>
    private async Task ExecutarAsync(PacienteVm paciente, AcaoFila acao)
    {
        // Nunca fica sem resposta: se não dá para fazer, diz por quê.
        if (!AcoesPermitidas)
        {
            Selecionar(paciente);
            MostrarAviso(InfoBarSeverity.Warning, "Iniciar e finalizar pelo painel está desligado",
                "Para ligar: Configurações → Atender pelo painel → \"Permitir iniciar e finalizar atendimento pelo painel\" → Salvar.");
            return;
        }
        if (acao == AcaoFila.Iniciar && paciente.EmAtendimento)
        {
            Selecionar(paciente);
            MostrarAviso(InfoBarSeverity.Informational, "Já está em atendimento",
                $"Para dar baixa em {paciente.Nome}, use \"Finalizar atendimento\" na barra de baixo ou o botão direito.");
            return;
        }
        if (_executandoAcao || paciente.ChaveFila is not { } chave) return;

        string? usuario;
        bool loginFixo;
        try
        {
            (usuario, loginFixo) = await UsuarioDaAcaoAsync(paciente, acao);
        }
        catch (Exception ex)
        {
            ConfigStore.RegistrarErro(ex);
            MostrarAviso(InfoBarSeverity.Error, "Não consegui conferir o usuário do Smart", Erros.Descrever(ex));
            return;
        }
        if (usuario is null) return;   // cancelou

        _executandoAcao = true;
        AtualizarBarraAcoes();
        try
        {
            var resultado = await FilaRepository.MudarStatusAsync(_cfg, chave, acao, usuario, loginFixo);
            switch (resultado)
            {
                case ResultadoAcao.Ok:
                    MostrarAviso(InfoBarSeverity.Success, acao switch
                    {
                        AcaoFila.Iniciar => "Atendimento iniciado",
                        AcaoFila.Finalizar => "Atendimento finalizado",
                        _ => "Voltou para a espera",
                    }, $"{paciente.Nome}, por {usuario}, às {Agora:HH:mm}.");
                    if (acao == AcaoFila.Finalizar) Desselecionar();
                    if (SecaoAtendidos.IsExpanded) _ = CarregarAtendidosAsync();
                    break;

                case ResultadoAcao.JaMudou:
                    MostrarAviso(InfoBarSeverity.Warning, "Nada foi alterado",
                        $"O status de {paciente.Nome} já tinha mudado, provavelmente pelo Smart. A lista foi atualizada.");
                    break;

                default:
                    MostrarAviso(InfoBarSeverity.Error, "Nada foi alterado",
                        $"A fila tem mais de uma linha igual para {paciente.Nome}, então o painel não mexeu em nenhuma. " +
                        "Faça pelo Smart e avise o suporte.");
                    break;
            }
        }
        catch (SqlException ex) when (ex.Number is 229 or 230)
        {
            ConfigStore.RegistrarErro(ex);
            MostrarAviso(InfoBarSeverity.Error, "Sem permissão para alterar a fila",
                "O usuário do banco só pode ler. Rode o sql\\permitir-atender.sql no servidor.");
        }
        catch (Exception ex)
        {
            ConfigStore.RegistrarErro(ex);
            MostrarAviso(InfoBarSeverity.Error, "Não consegui alterar a fila", Erros.Descrever(ex));
        }
        finally
        {
            _executandoAcao = false;
            AtualizarBarraAcoes();
        }

        await LerAsync();   // mostra o resultado na hora, sem esperar a próxima atualização
    }

    /// <summary>
    /// Quem está fazendo a ação. Com usuário e senha fixos configurados, usa eles sem perguntar,
    /// mas ainda confere com o Smart: se a senha mudou lá, avisa e pede para digitar.
    /// </summary>
    private async Task<(string? Usuario, bool LoginFixo)> UsuarioDaAcaoAsync(PacienteVm paciente, AcaoFila acao)
    {
        if (_cfg.UsarLoginFixo && _cfg.LoginFixoUsuario.Length > 0)
        {
            var senha = ConfigStore.AbrirSenha(_cfg.LoginFixoSenhaProtegida);
            if (senha.Length > 0)
            {
                var login = await FilaRepository.ConferirUsuarioAsync(_cfg, _cfg.LoginFixoUsuario, senha);
                if (login is not null) return (login, true);

                MostrarAviso(InfoBarSeverity.Warning, "O usuário fixo não conferiu com o Smart",
                    $"A senha de {_cfg.LoginFixoUsuario} salva nas configurações não confere mais. Digite usuário e senha, e atualize nas configurações.");
            }
            else
            {
                // Config copiada de outro PC/usuário do Windows: a senha não abre aqui.
                MostrarAviso(InfoBarSeverity.Warning, "A senha do usuário fixo precisa ser digitada de novo",
                    "Ela foi salva em outro computador ou outro usuário do Windows. Atualize nas configurações.");
            }
        }

        return (await PedirUsuarioSmartAsync(paciente, acao), false);
    }

    /// <summary>
    /// Pede usuário e senha do Smart (USR_LOGIN / USR_SENHA) e confere no banco pela rotina
    /// painel.ConferirUsuario. Devolve o login conferido, ou null se cancelou.
    /// Depois de 5 erros seguidos, bloqueia por 1 minuto.
    /// </summary>
    private async Task<string?> PedirUsuarioSmartAsync(PacienteVm paciente, AcaoFila acao)
    {
        var (titulo, botao, frase) = acao switch
        {
            AcaoFila.Iniciar => ("Iniciar atendimento", "Iniciar atendimento",
                                 $"Iniciar o atendimento de {paciente.Nome}."),
            AcaoFila.Finalizar => ("Dar baixa", "Finalizar atendimento",
                                   $"Finalizar o atendimento de {paciente.Nome}. Ele sai da fila no Smart."),
            _ => ("Voltar para a espera", "Voltar para a espera",
                  $"Devolver {paciente.Nome} para a fila de espera."),
        };

        var usuario = new TextBox { Header = "Usuário do Smart", CharacterCasing = CharacterCasing.Upper, MaxLength = 10 };
        var senha = new PasswordBox { Header = "Senha do Smart", MaxLength = 30 };
        var erro = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };

        var conteudo = new StackPanel { Spacing = 12, MinWidth = 360 };
        conteudo.Children.Add(new TextBlock
        {
            Text = frase + " Entre com o seu usuário e senha do Smart: fica registrado quem fez.",
            TextWrapping = TextWrapping.Wrap,
        });
        conteudo.Children.Add(usuario);
        conteudo.Children.Add(senha);
        conteudo.Children.Add(erro);

        var dialogo = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = titulo,
            Content = conteudo,
            PrimaryButtonText = botao,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = TemaAtual(),
        };

        string? login = null;
        dialogo.PrimaryButtonClick += async (_, args) =>
        {
            var adiamento = args.GetDeferral();
            try
            {
                string? problema = null;
                if (Acesso.SmartBloqueado is { } espera)
                {
                    problema = $"Muitas tentativas erradas. Espere {Math.Ceiling(espera.TotalSeconds)} segundos.";
                }
                else if (usuario.Text.Trim().Length == 0 || senha.Password.Length == 0)
                {
                    problema = "Preencha o usuário e a senha do Smart.";
                }
                else
                {
                    try
                    {
                        login = await FilaRepository.ConferirUsuarioAsync(_cfg, usuario.Text, senha.Password);
                        if (login is null)
                        {
                            await Acesso.SmartErrouAsync();
                            problema = Acesso.SmartBloqueado is not null
                                ? "Muitas tentativas erradas. Espere 1 minuto."
                                : "Usuário ou senha do Smart incorretos.";
                        }
                        else
                        {
                            Acesso.SmartAcertou();
                        }
                    }
                    catch (SqlException ex) when (ex.Number is 229 or 230 or 2812)
                    {
                        // 2812 = a rotina painel.ConferirUsuario não existe ainda.
                        ConfigStore.RegistrarErro(ex);
                        problema = "O painel ainda não consegue conferir a senha do Smart. Rode o sql\\permitir-atender.sql no servidor.";
                    }
                    catch (Exception ex)
                    {
                        ConfigStore.RegistrarErro(ex);
                        problema = Erros.Descrever(ex);
                    }
                }

                if (problema is not null)
                {
                    login = null;
                    erro.Message = problema;
                    erro.IsOpen = true;
                    senha.Password = "";
                    args.Cancel = true;   // mantém a janela aberta para tentar de novo
                }
            }
            finally
            {
                adiamento.Complete();
            }
        };

        return await dialogo.ShowAsync() == ContentDialogResult.Primary ? login : null;
    }

    // ------------------------------------------------------------------ já atendidos hoje

    private void SecaoAtendidos_Expanding(Expander sender, ExpanderExpandingEventArgs args) => _ = CarregarAtendidosAsync();

    private void AtualizarAtendidos_Click(object sender, RoutedEventArgs e) => _ = CarregarAtendidosAsync();

    private void AtendidoPedidos_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AtendidoVm a)
            _ = Popup.AbrirAsync(_cfg, a.PacReg, a.Nome, a.NomeCompleto, a.Lancado == "—" ? "" : a.Lancado);
    }

    /// <summary>A lista aberta ocupa no máximo 45% da altura, para as filas continuarem visíveis.</summary>
    private void Pagina_SizeChanged(object sender, SizeChangedEventArgs e) =>
        AtendidosRolagem.MaxHeight = Math.Max(200, e.NewSize.Height * 0.45);

    /// <summary>
    /// Concluídos hoje nas filas deste painel (feitos pelo Smart ou pelo painel), numa lista só:
    /// separados por fila e em ordem alfabética. "Baixa dada por" vem do FLE_USR_FINAL do Smart.
    /// </summary>
    private async Task CarregarAtendidosAsync()
    {
        if (_carregandoAtendidos || !_cfg.ConexaoPreenchida || _cfg.Filas.Count == 0) return;
        _carregandoAtendidos = true;
        AtendidosCarregando.IsActive = true;
        try
        {
            var lidos = await FilaRepository.ListarAtendidosAsync(_cfg);
            var alfabetica = StringComparer.Create(CultureInfo.GetCultureInfo("pt-BR"), ignoreCase: true);

            var grupos = lidos
                .GroupBy(a => a.Indice)
                .Select(g => new GrupoAtendidosVm
                {
                    Nome = g.Key >= 0 && g.Key < _filas.Count ? _filas[g.Key].Nome : $"Fila {g.First().PsvCod}",
                    Itens = g.Select(ParaAtendidoVm).OrderBy(v => v.Nome, alfabetica).ToList(),
                })
                .OrderBy(g => g.Nome, alfabetica)
                .ToList();

            ListaAtendidos.ItemsSource = grupos;
            AtendidosTitulo.Text = $"Pacientes já atendidos hoje ({lidos.Count})";
            AtendidosStatus.Text = lidos.Count == 0
                ? "Nenhum atendimento concluído hoje nas filas deste painel."
                : $"Atualizado às {Agora:HH:mm:ss}. Separados por fila, em ordem alfabética.";
            _atendidosCarregadosEm = DateTime.Now;
        }
        catch (Exception ex)
        {
            ConfigStore.RegistrarErro(ex);
            AtendidosStatus.Text = "Não consegui carregar: " + Erros.Descrever(ex);
        }
        finally
        {
            _carregandoAtendidos = false;
            AtendidosCarregando.IsActive = false;
        }
    }

    private AtendidoVm ParaAtendidoVm(AtendidoLido a)
    {
        // Quem deu baixa vem do Smart (FLE_USR_FINAL). O histórico do PC só cobre baixas antigas
        // feitas pelo painel antes de ele passar a gravar esse campo.
        var quemBaixou = a.UsuarioFinal.Length > 0
            ? a.UsuarioFinal
            : HistoricoAcoes.Baixa(a.PsvCod, a.Setor, a.PacReg, a.Chegada)?.Usuario ?? "";
        return new AtendidoVm
        {
            PacReg = a.PacReg,
            Nome = Formatos.Nome(a.Nome, _cfg.AbreviarNomes),
            NomeCompleto = a.Nome,
            Lancado = a.Procedimentos.Count > 0 ? Formatos.Lancados(a.Procedimentos) : "—",
            Chegada = a.Chegada.ToString("HH:mm"),
            Inicio = a.Inicio?.ToString("HH:mm") ?? "—",
            Fim = a.Fim?.ToString("HH:mm") ?? "—",
            IniciadoPor = a.UsuarioInicio.Length > 0 ? a.UsuarioInicio : "—",
            BaixaPor = quemBaixou.Length > 0 ? quemBaixou : "—",
            TemBaixaPor = quemBaixou.Length > 0,
        };
    }

    private void MostrarAviso(InfoBarSeverity gravidade, string titulo, string mensagem)
    {
        Aviso.Severity = gravidade;
        Aviso.Title = titulo;
        Aviso.Message = mensagem;
        Aviso.IsOpen = true;

        _timerRetorno?.Stop();
        if (gravidade != InfoBarSeverity.Error) _timerRetorno?.Start();
    }

    // ------------------------------------------------------------------ tema

    private static FrameworkElement? Raiz => App.Janela?.Content as FrameworkElement;

    private static ElementTheme TemaAtual() => Raiz?.ActualTheme ?? ElementTheme.Default;

    private void AplicarTema(string tema)
    {
        if (Raiz is { } raiz)
            raiz.RequestedTheme = tema switch
            {
                "Claro" => ElementTheme.Light,
                "Escuro" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        // Lua: vai para o escuro. Sol: vai para o claro.
        IconeTema.Glyph = TemaAtual() == ElementTheme.Dark ? "\uE706" : "\uE708";
    }

    /// <summary>Alterna claro/escuro e guarda a escolha neste PC (não precisa de senha).</summary>
    private void Tema_Click(object sender, RoutedEventArgs e)
    {
        var novo = TemaAtual() == ElementTheme.Dark ? "Claro" : "Escuro";
        AplicarTema(novo);

        _cfg.Tema = novo;
        try
        {
            var salvo = ConfigStore.Carregar();   // só troca o tema, sem mexer no resto
            salvo.Tema = novo;
            ConfigStore.Salvar(salvo);
        }
        catch (Exception ex)
        {
            ConfigStore.RegistrarErro(ex);
        }
    }

    // ------------------------------------------------------------------ configurações

    private bool _pedindoAcesso;

    /// <summary>O painel é aberto; as configurações pedem usuário e senha.</summary>
    private async void Configuracoes_Click(object sender, RoutedEventArgs e)
    {
        if (_pedindoAcesso) return;
        _pedindoAcesso = true;
        try
        {
            if (await PedirAcessoAsync())
                Frame.Navigate(typeof(ConfigPage));
        }
        finally
        {
            _pedindoAcesso = false;
        }
    }

    /// <summary>
    /// Na primeira vez (sem usuário cadastrado), cria o acesso. Depois, confere usuário e senha.
    /// </summary>
    private async Task<bool> PedirAcessoAsync()
    {
        var cfg = ConfigStore.Carregar();   // lê de novo: a senha pode ter mudado em outra janela
        var primeiraVez = !cfg.TemAcessoConfigurado;

        var explicacao = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Text = primeiraVez
                ? "É a primeira vez. Crie o usuário e a senha que vão proteger as configurações deste painel. O painel continua aberto para qualquer um ver."
                : "O painel pode ser visto por qualquer um; para mudar as configurações, entre com o usuário e a senha.",
        };
        var usuario = new TextBox { Header = "Usuário" };
        var senha = new PasswordBox { Header = primeiraVez ? "Senha (mínimo 6 caracteres)" : "Senha" };
        var confirmacao = new PasswordBox
        {
            Header = "Confirme a senha",
            Visibility = primeiraVez ? Visibility.Visible : Visibility.Collapsed,
        };
        var erro = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };

        var conteudo = new StackPanel { Spacing = 12, MinWidth = 360 };
        conteudo.Children.Add(explicacao);
        conteudo.Children.Add(usuario);
        conteudo.Children.Add(senha);
        conteudo.Children.Add(confirmacao);
        conteudo.Children.Add(erro);

        var dialogo = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = primeiraVez ? "Criar acesso às configurações" : "Entrar nas configurações",
            Content = conteudo,
            PrimaryButtonText = primeiraVez ? "Criar e entrar" : "Entrar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = TemaAtual(),
        };

        dialogo.PrimaryButtonClick += async (_, args) =>
        {
            var adiamento = args.GetDeferral();
            try
            {
                string? problema;
                if (primeiraVez)
                {
                    problema = Acesso.ValidarNova(usuario.Text, senha.Password, confirmacao.Password);
                    if (problema is null)
                    {
                        Acesso.DefinirSenha(cfg, usuario.Text, senha.Password);
                        try { ConfigStore.Salvar(cfg); }
                        catch (Exception ex) { problema = $"Não consegui salvar: {ex.Message}"; }
                    }
                }
                else if (Acesso.TempoBloqueado is { } espera)
                {
                    problema = $"Muitas tentativas erradas. Espere {Math.Ceiling(espera.TotalSeconds)} segundos.";
                }
                else
                {
                    problema = await Acesso.ConferirAsync(cfg, usuario.Text, senha.Password)
                        ? null
                        : Acesso.TempoBloqueado is not null
                            ? "Muitas tentativas erradas. Espere 1 minuto."
                            : "Usuário ou senha incorretos.";
                }

                if (problema is not null)
                {
                    erro.Message = problema;
                    erro.IsOpen = true;
                    senha.Password = "";
                    confirmacao.Password = "";
                    args.Cancel = true;   // mantém a janela aberta para tentar de novo
                }
            }
            finally
            {
                adiamento.Complete();
            }
        };

        return await dialogo.ShowAsync() == ContentDialogResult.Primary;
    }

    private void TelaCheia_Click(object sender, RoutedEventArgs e) => AlternarTelaCheia();

    private void TelaCheia_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        AlternarTelaCheia();
        args.Handled = true;
    }

    private void Esc_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Esc fecha o popup; se não houver popup, tira a seleção; senão, sai da tela cheia.
        if (Popup.EstaAberto)
        {
            Popup.Fechar();
            args.Handled = true;
            return;
        }

        if (_selecionado is not null)
        {
            Desselecionar();
            args.Handled = true;
            return;
        }

        if (App.Janela?.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            AlternarTelaCheia();
            args.Handled = true;
        }
    }

    private void AlternarTelaCheia()
    {
        var janela = App.Janela?.AppWindow;
        if (janela is null) return;

        var estaCheia = janela.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        janela.SetPresenter(estaCheia ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);
        IconeTelaCheia.Glyph = estaCheia ? "\uE740" : "\uE73F";
    }
}
