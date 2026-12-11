using System.Data;
using System.Text;
using CoisasDaImagem.Models;
using Microsoft.Data.SqlClient;

namespace CoisasDaImagem.Services;

public sealed record FilaLida(int Indice, string NomeFila, string Apelido, decimal? TempoMaximo);

public sealed record PacienteLido(
    int Indice, int Posicao, int PsvCod, int PacReg, string Nome, DateTime Lancado, IReadOnlyList<string> Procedimentos,
    int QtdPedidosExame, int QtdDocumentos, string Setor, char Status, DateTime? InicioAtendimento);

/// <summary>Paciente com atendimento concluído hoje (status X), para a seção "já atendidos".</summary>
public sealed record AtendidoLido(
    int Indice, int PsvCod, string Setor, int PacReg, string Nome, DateTime Chegada,
    DateTime? Inicio, DateTime? Fim, string UsuarioInicio, string UsuarioFinal, IReadOnlyList<string> Procedimentos);

/// <summary>Identifica uma linha da fila (tabela fle): setor + médico + paciente + chegada.</summary>
public sealed record ChaveFila(string Setor, int PsvCod, int PacReg, DateTime Chegada);

public enum AcaoFila
{
    /// <summary>Esperando (A) → Em atendimento (E).</summary>
    Iniciar,
    /// <summary>Em atendimento (E) → Concluído (X).</summary>
    Finalizar,
    /// <summary>Em atendimento (E) → Esperando (A). Para desfazer um clique errado.</summary>
    VoltarParaEspera,
}

public enum ResultadoAcao
{
    Ok,
    /// <summary>O paciente não estava mais no status esperado: alguém já mexeu pelo Smart.</summary>
    JaMudou,
    /// <summary>A chave bateu em mais de uma linha: nada foi alterado.</summary>
    Ambiguo,
}

public sealed record Leitura(DateTime AgoraServidor, IReadOnlyList<FilaLida> Filas, IReadOnlyList<PacienteLido> Pacientes);

public sealed record ExamesDoPaciente(IReadOnlyList<PedidoExame> Pedidos, IReadOnlyList<Documento> Documentos);

public sealed record FilaDisponivel(int PsvCod, string Nome)
{
    public override string ToString() => $"{PsvCod} – {Nome}";
}

/// <summary>
/// Lê todas as filas configuradas numa ida só ao banco.
///
/// Diferenças para o DataWindow do Smart:
///  - Nenhuma subconsulta por linha. O DataWindow rodava umas 7 subconsultas para
///    cada paciente; aqui é um lote só, não importa quantas filas.
///  - Só traz as colunas mostradas (sem fle_obs de 32 mil caracteres, e-mail, etc).
///  - Lê sem segurar bloqueio (READ UNCOMMITTED) e desiste em 3 s se encontrar
///    tabela travada, para nunca atrasar a recepção gravando no Smart.
///  - Só status 'A' (esperando) e 'E' (em atendimento). Concluídos e cancelados não vêm.
///  - Traz todos os procedimentos lançados, não só o MIN().
///  - Conta os PDFs anexados às OS do paciente (pedido médico, autorização) e os
///    pedidos de exames do sistema sem ler os arquivos; o conteúdo só é baixado
///    quando alguém abre o popup.
/// </summary>
public sealed class FilaRepository
{
    // Anexos das OS do paciente: osm (pelo paciente) -> IMG_OSM -> img.
    // Pela OS do paciente, e não pela OS gravada na fila, que quase sempre está vazia.
    private const string JoinsDocumento = """
        JOIN IMG_OSM io ON io.IMG_OSM_OSM_SERIE = o.osm_serie
                       AND io.IMG_OSM_OSM_NUM   = o.osm_num
        JOIN img i      ON i.img_cod = io.IMG_OSM_IMG_COD
        """;

    // Nunca excluídos nem arquivos pessoais.
    private const string FiltroDocumento = """
        ISNULL(i.img_del_logica, 'N') <> 'S'
                  AND ISNULL(i.img_ind_pessoal, 'N') <> 'S'
        """;

    // Pedido que só tem consulta não conta, igual ao Smart.
    private const string FiltroPedido = """
        (p.pex_del_dthr IS NULL OR p.pex_del_dthr < '19010101')
                  AND EXISTS (SELECT 1
                              FROM exs s
                              JOIN exm x ON x.exm_cod = s.exs_exm_cod
                              WHERE s.exs_pex_pac  = p.pex_pac
                                AND s.exs_pex_dthr = p.pex_dthr
                                AND x.exm_nome NOT LIKE 'CONS%')
        """;

    private static readonly string SqlLeitura = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
        SET LOCK_TIMEOUT 3000;

        IF OBJECT_ID('tempdb..#espera') IS NOT NULL DROP TABLE #espera;

        DECLARE @ini datetime, @iniDocs datetime;
        SET @ini     = DATEADD(HOUR, -@janela, GETDATE());
        SET @iniDocs = DATEADD(DAY,  -@dias,   GETDATE());

        DECLARE @q TABLE (idx int NOT NULL, psv int NOT NULL, setor varchar(10) NOT NULL);
        INSERT INTO @q (idx, psv, setor) VALUES {{FILAS}};

        -- 1) Relógio do servidor: o tempo de espera usa o mesmo relógio que gravou a chegada
        SELECT GETDATE() AS agora;

        -- 2) Nome e tempo máximo de cada fila
        SELECT q.idx, p.psv_fila_nome, p.psv_apel, p.psv_fila_tempo_max
        FROM @q q
        LEFT JOIN psv p ON p.psv_cod = q.psv
        ORDER BY q.idx;

        -- 3) Quem está esperando (A) ou em atendimento (E), com a posição na fila
        SELECT q.idx,
               f.fle_status,
               f.fle_dthr_atendimento,
               f.fle_psv_cod,
               f.fle_pac_reg,
               f.fle_dthr_chegada,
               f.fle_str_cod,
               f.fle_osm_serie,
               f.fle_osm_num,
               f.fle_smm_num,
               pa.pac_nome,
               ROW_NUMBER() OVER (PARTITION BY q.idx, f.fle_status ORDER BY f.fle_ordem, f.fle_dthr_chegada) AS posicao
        INTO #espera
        FROM fle f
        JOIN @q q  ON f.fle_psv_cod = q.psv
                  AND (q.setor = '%' OR RTRIM(f.fle_str_cod) LIKE q.setor)
        JOIN pac pa ON pa.pac_reg = f.fle_pac_reg
        WHERE f.fle_status IN ('A', 'E')
          AND f.fle_pac_reg > 0
          AND f.fle_dthr_chegada >= @ini
          -- Mesma regra do Smart: não mostra quem ainda está na fila anterior (ex.: triagem)
          AND NOT EXISTS (
                SELECT 1
                FROM rfe r
                JOIN fle b ON b.fle_psv_cod = r.rfe_psv_fila_anterior
                          AND b.fle_str_cod = r.rfe_str_cod
                WHERE r.rfe_ind_regra = 'F'
                  AND r.rfe_psv_cod = f.fle_psv_cod
                  AND b.fle_str_cod = f.fle_str_cod
                  AND b.fle_pac_reg = f.fle_pac_reg
                  AND b.fle_status IN ('A', 'E')
                  AND b.fle_dthr_chegada >= @ini);

        SELECT idx, posicao, fle_psv_cod, fle_pac_reg, pac_nome, fle_dthr_chegada,
               fle_str_cod, fle_osm_serie, fle_osm_num, fle_smm_num, fle_status, fle_dthr_atendimento
        FROM #espera
        ORDER BY idx, fle_status DESC, posicao;

        -- 4) O que a recepção lançou nas OS de quem está esperando (mais recente primeiro).
        --    Não filtra pelo médico da fila: nas filas de exame o lançamento fica no nome
        --    de quem pediu. O C# escolhe qual item é o desta fila.
        SELECT m.smm_pac_reg, m.smm_osm_serie, m.smm_osm, m.smm_num, k.smk_rot, m.smm_str, k.smk_str
        FROM (SELECT DISTINCT fle_pac_reg FROM #espera) e
        JOIN smm m ON m.smm_pac_reg = e.fle_pac_reg
        JOIN smk k ON k.smk_tipo = m.smm_tpcod
                  AND k.smk_cod  = m.smm_cod
        WHERE m.smm_tpcod = 'S'
          AND m.smm_hsp_num IS NULL
          AND ISNULL(m.smm_exec, '') <> 'C'
          AND ISNULL(m.smm_sfat, '') <> 'C'
          AND m.smm_dthr_lanc >= @ini
        ORDER BY m.smm_dthr_lanc DESC;

        -- 5) Quantos PDFs anexados às OS (D) e quantos pedidos de exames no sistema (P)
        --    cada paciente tem no período. Só conta: os arquivos só são lidos no popup.
        IF @anexos = 1
            SELECT 'D' AS tipo, o.osm_pac AS pac, COUNT(DISTINCT i.img_cod) AS n
            FROM (SELECT DISTINCT fle_pac_reg FROM #espera) e
            JOIN osm o ON o.osm_pac = e.fle_pac_reg
            {{JOINS_DOC}}
            WHERE i.img_dthr_reg >= @iniDocs
              AND {{FILTRO_DOC}}
            GROUP BY o.osm_pac
            UNION ALL
            SELECT 'P', p.pex_pac, COUNT(*)
            FROM (SELECT DISTINCT fle_pac_reg FROM #espera) e
            JOIN pex p ON p.pex_pac = e.fle_pac_reg
            WHERE p.pex_dthr >= @iniDocs
              AND {{FILTRO_PED}}
            GROUP BY p.pex_pac;
        ELSE
            SELECT CAST('' AS char(1)) AS tipo, 0 AS pac, 0 AS n
            WHERE 1 = 0;

        DROP TABLE #espera;
        """
        .Replace("{{JOINS_DOC}}", JoinsDocumento)
        .Replace("{{FILTRO_DOC}}", FiltroDocumento)
        .Replace("{{FILTRO_PED}}", FiltroPedido);

    private static readonly string SqlExamesDoPaciente = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
        SET LOCK_TIMEOUT 3000;

        DECLARE @iniDocs datetime;
        SET @iniDocs = DATEADD(DAY, -@dias, GETDATE());

        -- 1) Pedidos de exames eletrônicos, um exame por linha
        SELECT p.pex_dthr,
               ISNULL(p.pex_ind_ass, '')      AS ind_ass,
               ISNULL(p.pex_ind_cirurgia, 'N') AS cirurgia,
               CASE WHEN p.pex_ind_ass = 'I' THEN p.pex_empnome_exec ELSE ps.psv_apel END AS quem,
               x.exm_nome
        FROM pex p
        JOIN exs s ON s.exs_pex_pac  = p.pex_pac
                  AND s.exs_pex_dthr = p.pex_dthr
        JOIN exm x ON x.exm_cod = s.exs_exm_cod
        LEFT JOIN psv ps ON ps.psv_cod = p.pex_med
        WHERE p.pex_pac = @pac
          AND p.pex_dthr >= @iniDocs
          AND (p.pex_del_dthr IS NULL OR p.pex_del_dthr < '19010101')
          AND x.exm_nome NOT LIKE 'CONS%'
        ORDER BY p.pex_dthr DESC, x.exm_nome;

        -- 2) PDFs anexados às OS do paciente (pedido, autorização, relatório), sem o conteúdo
        SELECT i.img_cod,
               o.osm_serie,
               o.osm_num,
               i.img_nome,
               i.img_obs,
               CASE WHEN i.img_dthr_reg < '19010101' THEN NULL ELSE i.img_dthr_reg END AS registrado,
               DATALENGTH(i.img_imagem) AS bytes,
               i.img_extensao,
               i.img_ind_destaque,
               CASE WHEN i.img_ind_path = 'S' THEN i.img_path ELSE '' END AS caminho
        FROM osm o
        {{JOINS_DOC}}
        WHERE o.osm_pac = @pac
          AND i.img_dthr_reg >= @iniDocs
          AND {{FILTRO_DOC}}
        ORDER BY i.img_dthr_reg DESC, i.img_cod DESC;
        """
        .Replace("{{JOINS_DOC}}", JoinsDocumento)
        .Replace("{{FILTRO_DOC}}", FiltroDocumento);

    // Confere de novo que o arquivo é de uma OS deste paciente e não foi excluído nem é pessoal.
    private static readonly string SqlConteudoDocumento = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
        SET LOCK_TIMEOUT 5000;

        SELECT TOP (1) i.img_imagem
        FROM osm o
        {{JOINS_DOC}}
        WHERE o.osm_pac = @pac
          AND i.img_cod = @cod
          AND {{FILTRO_DOC}};
        """
        .Replace("{{JOINS_DOC}}", JoinsDocumento)
        .Replace("{{FILTRO_DOC}}", FiltroDocumento);

    private const string SqlFilasUsadas = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
        SET LOCK_TIMEOUT 3000;

        SELECT f.fle_psv_cod, MAX(p.psv_fila_nome) AS fila_nome, MAX(p.psv_apel) AS apel
        FROM fle f
        LEFT JOIN psv p ON p.psv_cod = f.fle_psv_cod
        WHERE f.fle_dthr_chegada >= DATEADD(DAY, -7, GETDATE())
        GROUP BY f.fle_psv_cod
        ORDER BY MAX(p.psv_apel);
        """;

    private const string SqlTeste = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
        SELECT TOP (0) fle_psv_cod FROM fle;
        SELECT TOP (0) pac_nome FROM pac;
        SELECT TOP (0) psv_apel FROM psv;
        SELECT TOP (0) rfe_psv_cod FROM rfe;
        SELECT TOP (0) smm_cod FROM smm;
        SELECT TOP (0) smk_rot FROM smk;
        {{ANEXOS}}
        {{ATENDER}}
        SELECT CAST(SERVERPROPERTY('ProductVersion') AS varchar(40)) AS versao, DB_NAME() AS banco;
        """;

    private const string SqlTesteAnexos = """
        SELECT TOP (0) osm_pac FROM osm;
        SELECT TOP (0) IMG_OSM_IMG_COD FROM IMG_OSM;
        SELECT TOP (0) img_cod FROM img;
        SELECT TOP (0) pex_pac FROM pex;
        SELECT TOP (0) exs_pex_pac FROM exs;
        SELECT TOP (0) exm_nome FROM exm;
        """;

    /// <summary>
    /// Muda o status de UMA linha da fila, de um jeito que não tem como estragar a fila:
    ///  - só altera se o paciente ainda estiver no status esperado (se alguém já mexeu pelo
    ///    Smart, não sobrescreve);
    ///  - tudo numa transação que só é confirmada se exatamente 1 linha mudou; se a chave
    ///    bater em mais de uma, desfaz tudo;
    ///  - grava os mesmos campos que o Smart grava (conferido no banco): status, hora e usuário
    ///    do atendimento, responsável, hora final e quem deu a baixa (fle_usr_final). Não há gatilhos nem rotinas na tabela fle:
    ///    o próprio Smart altera a tabela direto, do mesmo jeito.
    /// </summary>
    private const string SqlMudarStatus = """
        SET NOCOUNT ON;
        SET XACT_ABORT ON;
        SET LOCK_TIMEOUT 5000;

        DECLARE @alteradas TABLE (pac int);
        DECLARE @n int;

        BEGIN TRANSACTION;

        UPDATE fle
        SET fle_status = @novo,
            fle_dthr_atendimento = CASE @acao WHEN 'I' THEN GETDATE() WHEN 'V' THEN NULL ELSE fle_dthr_atendimento END,
            fle_usr_atendimento  = CASE @acao WHEN 'I' THEN @usuario WHEN 'V' THEN NULL ELSE fle_usr_atendimento END,
            fle_psv_resp         = CASE WHEN @gravarResp = 0 THEN fle_psv_resp
                                        WHEN @acao = 'I' THEN @resp
                                        WHEN @acao = 'V' THEN NULL
                                        ELSE fle_psv_resp END,
            fle_dthr_final       = CASE @acao WHEN 'F' THEN GETDATE() ELSE fle_dthr_final END,
            fle_usr_final        = CASE @acao WHEN 'F' THEN @usuario ELSE fle_usr_final END
        OUTPUT inserted.fle_pac_reg INTO @alteradas
        WHERE fle_str_cod      = @setor
          AND fle_psv_cod      = @psv
          AND fle_pac_reg      = @pac
          AND fle_dthr_chegada = @chegada
          AND fle_status       = @atual;

        SELECT @n = COUNT(*) FROM @alteradas;

        IF @n = 1
            COMMIT TRANSACTION;
        ELSE
            ROLLBACK TRANSACTION;

        SELECT @n AS alteradas;
        """;

    /// <param name="usuario">Login do Smart de quem digitou usuário e senha (já conferido).</param>
    public static async Task<ResultadoAcao> MudarStatusAsync(AppConfig cfg, ChaveFila chave, AcaoFila acao, string usuario,
                                                            bool loginFixo = false, CancellationToken ct = default)
    {
        usuario = Login(usuario);
        var (atual, novo, codigo) = acao switch
        {
            AcaoFila.Iniciar => ("A", "E", "I"),
            AcaoFila.Finalizar => ("E", "X", "F"),
            _ => ("E", "A", "V"),
        };

        await using var con = new SqlConnection(MontarConnectionString(cfg, gravacao: true));
        await con.OpenAsync(ct);
        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 15;
        cmd.CommandText = SqlMudarStatus;
        cmd.Parameters.Add("@acao", SqlDbType.Char, 1).Value = codigo;
        cmd.Parameters.Add("@atual", SqlDbType.Char, 1).Value = atual;
        cmd.Parameters.Add("@novo", SqlDbType.Char, 1).Value = novo;
        cmd.Parameters.Add("@usuario", SqlDbType.VarChar, 10).Value = usuario;
        cmd.Parameters.Add("@setor", SqlDbType.VarChar, 10).Value = chave.Setor;
        cmd.Parameters.Add("@psv", SqlDbType.Int).Value = chave.PsvCod;
        cmd.Parameters.Add("@pac", SqlDbType.Int).Value = chave.PacReg;
        // datetime2 compara exato tanto com coluna datetime quanto datetime2.
        cmd.Parameters.Add("@chegada", SqlDbType.DateTime2).Value = chave.Chegada;

        var (gravarResp, resp) = cfg.ResponsavelModo switch
        {
            "Nenhum" => (false, 0),
            "Fixo" => (cfg.ResponsavelCodigo > 0, cfg.ResponsavelCodigo),
            _ => (true, chave.PsvCod),   // "Fila": o código da própria fila, como o Smart faz
        };
        cmd.Parameters.Add("@gravarResp", SqlDbType.Bit).Value = gravarResp;
        cmd.Parameters.Add("@resp", SqlDbType.Int).Value = resp;

        var alteradas = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        var resultado = alteradas switch
        {
            1 => ResultadoAcao.Ok,
            0 => ResultadoAcao.JaMudou,
            _ => ResultadoAcao.Ambiguo,
        };

        ConfigStore.RegistrarAcao(
            $"{acao} fila={chave.PsvCod}/{chave.Setor} paciente={chave.PacReg} chegada={chave.Chegada:yyyy-MM-dd HH:mm:ss.fff} " +
            $"usuario_smart={usuario}{(loginFixo ? " (usuario fixo do PC)" : "")} responsavel={(gravarResp ? resp.ToString() : "-")} resultado={resultado} linhas={alteradas}");
        if (resultado == ResultadoAcao.Ok)
            HistoricoAcoes.Registrar(chave, acao, usuario);
        return resultado;
    }

    /// <summary>Os logins do Smart ficam em maiúsculas (SGEOVANA, PJOSE...) e têm até 10 caracteres.</summary>
    private static string Login(string usuario)
    {
        var u = usuario.Trim().ToUpperInvariant();
        return u.Length > 10 ? u[..10] : u;
    }

    // Conferência direta na tabela usr (quando a rotina painel.ConferirUsuario não foi criada).
    // Só devolve o login quando usuário e senha conferem: a senha nunca é trazida para o painel.
    private const string SqlConferirUsuario = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

        SELECT TOP (1) RTRIM(u.usr_login) AS usr_login
        FROM usr u
        WHERE LEN(@senha) > 0
          AND u.usr_login = @login
          AND u.usr_senha IS NOT NULL
          AND u.usr_senha = @senha;
        """;

    /// <summary>Lembra que a rotina não existe, para não tentar de novo a cada conferência.</summary>
    private static bool _semRotinaDeConferencia;

    /// <summary>
    /// Confere usuário e senha do Smart (USR_LOGIN / USR_SENHA). Usa a rotina
    /// painel.ConferirUsuario se ela existir (o painel nem precisa ler a tabela usr);
    /// senão, confere direto na tabela. Nos dois casos só volta o login, nunca a senha.
    /// Null = não confere.
    /// </summary>
    public static async Task<string?> ConferirUsuarioAsync(AppConfig cfg, string login, string senha, CancellationToken ct = default)
    {
        await using var con = new SqlConnection(MontarConnectionString(cfg));
        await con.OpenAsync(ct);

        if (!_semRotinaDeConferencia)
        {
            try
            {
                await using var rotina = con.CreateCommand();
                rotina.CommandType = CommandType.StoredProcedure;
                rotina.CommandText = "painel.ConferirUsuario";
                rotina.CommandTimeout = 10;
                rotina.Parameters.Add("@login", SqlDbType.VarChar, 10).Value = Login(login);
                rotina.Parameters.Add("@senha", SqlDbType.VarChar, 30).Value = senha;
                return LoginOuNulo(await rotina.ExecuteScalarAsync(ct));
            }
            catch (SqlException ex) when (ex.Number == 2812)   // 2812 = a rotina não existe
            {
                _semRotinaDeConferencia = true;
            }
        }

        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 10;
        cmd.CommandText = SqlConferirUsuario;
        cmd.Parameters.Add("@login", SqlDbType.VarChar, 10).Value = Login(login);
        cmd.Parameters.Add("@senha", SqlDbType.VarChar, 30).Value = senha;
        return LoginOuNulo(await cmd.ExecuteScalarAsync(ct));
    }

    private static string? LoginOuNulo(object? resposta) =>
        resposta is null or DBNull ? null : Login(Convert.ToString(resposta) ?? "");

    /// <summary>Maior arquivo que o painel abre. Acima disso, só pelo Smart.</summary>
    public const long LimiteBytes = 40L * 1024 * 1024;

    private readonly AppConfig _cfg;

    public FilaRepository(AppConfig cfg) => _cfg = cfg;

    public static string MontarConnectionString(AppConfig cfg, bool gravacao = false)
    {
        var b = new SqlConnectionStringBuilder
        {
            DataSource = cfg.Servidor.Trim(),
            InitialCatalog = cfg.Banco.Trim(),
            IntegratedSecurity = cfg.AutenticacaoWindows,
            Encrypt = cfg.Criptografar ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
            TrustServerCertificate = cfg.ConfiarCertificado,
            ApplicationName = "PainelFilas",      // o DBA identifica o painel no Activity Monitor
            // Leitura pode ir para uma réplica só de leitura; gravação precisa do servidor principal.
            ApplicationIntent = gravacao ? ApplicationIntent.ReadWrite : ApplicationIntent.ReadOnly,
            ConnectTimeout = 8,
        };

        if (!cfg.AutenticacaoWindows)
        {
            b.UserID = cfg.Usuario.Trim();
            b.Password = ConfigStore.AbrirSenha(cfg.SenhaProtegida);
        }

        return b.ConnectionString;
    }

    private static int Dias(AppConfig cfg) => Math.Clamp(cfg.DiasDocumentos, 1, 365);

    public async Task<Leitura> LerAsync(CancellationToken ct)
    {
        if (_cfg.Filas.Count == 0)
            throw new InvalidOperationException("Nenhuma fila configurada.");

        await using var con = new SqlConnection(MontarConnectionString(_cfg));
        await con.OpenAsync(ct);

        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 15;

        var valores = ParametrosFilas(cmd, _cfg);
        cmd.Parameters.Add("@janela", SqlDbType.Int).Value = Math.Clamp(_cfg.JanelaHoras, 1, 168);
        cmd.Parameters.Add("@dias", SqlDbType.Int).Value = Dias(_cfg);
        cmd.Parameters.Add("@anexos", SqlDbType.Bit).Value = _cfg.MostrarAnexos;
        cmd.CommandText = SqlLeitura.Replace("{{FILAS}}", valores);

        await using var r = await cmd.ExecuteReaderAsync(ct);

        // 1) agora
        await r.ReadAsync(ct);
        var agora = r.GetDateTime(0);

        // 2) filas
        await r.NextResultAsync(ct);
        var filas = new List<FilaLida>();
        while (await r.ReadAsync(ct))
            filas.Add(new FilaLida(Inteiro(r, 0), Texto(r, 1), Texto(r, 2), Numero(r, 3)));

        // 3) pacientes
        await r.NextResultAsync(ct);
        var linhas = new List<LinhaFila>();
        while (await r.ReadAsync(ct))
            linhas.Add(new LinhaFila(
                Inteiro(r, 0), Inteiro(r, 1), Inteiro(r, 2), Inteiro(r, 3), Texto(r, 4), r.GetDateTime(5),
                Texto(r, 6), InteiroOuNulo(r, 7), InteiroOuNulo(r, 8), InteiroOuNulo(r, 9),
                Texto(r, 10) == "E" ? 'E' : 'A',
                r.IsDBNull(11) ? null : r.GetDateTime(11)));

        // 4) o que foi lançado nas OS de cada paciente
        await r.NextResultAsync(ct);
        var lancados = new Dictionary<int, List<ItemLancado>>();
        while (await r.ReadAsync(ct))
        {
            var item = new ItemLancado(InteiroOuNulo(r, 1), InteiroOuNulo(r, 2), InteiroOuNulo(r, 3),
                                       Texto(r, 4), Texto(r, 5), Texto(r, 6));
            if (item.Nome.Length == 0) continue;
            var pac = Inteiro(r, 0);
            if (!lancados.TryGetValue(pac, out var lista)) lancados[pac] = lista = new List<ItemLancado>();
            lista.Add(item);
        }

        // 5) contagem de pedidos de exames e documentos por paciente
        await r.NextResultAsync(ct);
        var qtdPedidos = new Dictionary<int, int>();
        var qtdDocumentos = new Dictionary<int, int>();
        while (await r.ReadAsync(ct))
        {
            var destino = Texto(r, 0) == "P" ? qtdPedidos : qtdDocumentos;
            destino[Inteiro(r, 1)] = Inteiro(r, 2);
        }

        var pacientes = linhas
            .Select(l => new PacienteLido(
                l.Idx, l.Pos, l.Psv, l.Reg, l.Nome, l.Lancado,
                lancados.TryGetValue(l.Reg, out var itens) ? EscolherLancados(l, itens) : Array.Empty<string>(),
                qtdPedidos.GetValueOrDefault(l.Reg),
                qtdDocumentos.GetValueOrDefault(l.Reg),
                l.Setor, l.Status, l.InicioAtendimento))
            .ToList();

        return new Leitura(agora, filas, pacientes);
    }

    /// <summary>Cada fila configurada vira (índice, @psvN, @setorN) no VALUES da consulta.</summary>
    private static string ParametrosFilas(SqlCommand cmd, AppConfig cfg)
    {
        var valores = new StringBuilder();
        for (var i = 0; i < cfg.Filas.Count; i++)
        {
            if (i > 0) valores.Append(", ");
            valores.Append($"({i}, @psv{i}, @setor{i})");
            cmd.Parameters.Add($"@psv{i}", SqlDbType.Int).Value = cfg.Filas[i].PsvCod;
            cmd.Parameters.Add($"@setor{i}", SqlDbType.VarChar, 10).Value = NormalizarSetor(cfg.Filas[i].Setor);
        }
        return valores.ToString();
    }

    private static readonly string SqlAtendidos = """
        SET NOCOUNT ON;
        SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
        SET LOCK_TIMEOUT 3000;

        IF OBJECT_ID('tempdb..#atendidos') IS NOT NULL DROP TABLE #atendidos;

        DECLARE @hoje datetime;
        SET @hoje = CAST(CAST(GETDATE() AS date) AS datetime);

        DECLARE @q TABLE (idx int NOT NULL, psv int NOT NULL, setor varchar(10) NOT NULL);
        INSERT INTO @q (idx, psv, setor) VALUES {{FILAS}};

        -- Atendimentos concluídos (X) hoje, só nas filas escolhidas, feitos pelo Smart ou pelo painel.
        -- fle_usr_final = quem deu a baixa (o Smart e o painel gravam aí).
        SELECT q.idx, f.fle_psv_cod, f.fle_str_cod, f.fle_pac_reg, f.fle_dthr_chegada,
               f.fle_dthr_atendimento, f.fle_dthr_final, f.fle_usr_atendimento,
               f.fle_osm_serie, f.fle_osm_num, f.fle_smm_num, pa.pac_nome, f.fle_usr_final
        INTO #atendidos
        FROM fle f
        JOIN @q q   ON f.fle_psv_cod = q.psv
                   AND (q.setor = '%' OR RTRIM(f.fle_str_cod) LIKE q.setor)
        JOIN pac pa ON pa.pac_reg = f.fle_pac_reg
        WHERE f.fle_status = 'X'
          AND f.fle_pac_reg > 0
          AND f.fle_dthr_chegada >= DATEADD(DAY, -2, @hoje)
          AND f.fle_dthr_final >= @hoje;

        SELECT idx, fle_psv_cod, fle_str_cod, fle_pac_reg, fle_dthr_chegada, fle_dthr_atendimento,
               fle_dthr_final, fle_usr_atendimento, fle_osm_serie, fle_osm_num, fle_smm_num, pac_nome,
               fle_usr_final
        FROM #atendidos
        ORDER BY idx, pac_nome;

        -- O que foi lançado, para mostrar o exame igual à fila de espera
        SELECT m.smm_pac_reg, m.smm_osm_serie, m.smm_osm, m.smm_num, k.smk_rot, m.smm_str, k.smk_str
        FROM (SELECT DISTINCT fle_pac_reg FROM #atendidos) e
        JOIN smm m ON m.smm_pac_reg = e.fle_pac_reg
        JOIN smk k ON k.smk_tipo = m.smm_tpcod
                  AND k.smk_cod  = m.smm_cod
        WHERE m.smm_tpcod = 'S'
          AND m.smm_hsp_num IS NULL
          AND ISNULL(m.smm_exec, '') <> 'C'
          AND ISNULL(m.smm_sfat, '') <> 'C'
          AND m.smm_dthr_lanc >= DATEADD(DAY, -2, @hoje)
        ORDER BY m.smm_dthr_lanc DESC;

        DROP TABLE #atendidos;
        """;

    /// <summary>Atendimentos concluídos hoje nas filas escolhidas (lido só quando a seção é aberta).</summary>
    public static async Task<IReadOnlyList<AtendidoLido>> ListarAtendidosAsync(AppConfig cfg, CancellationToken ct = default)
    {
        if (cfg.Filas.Count == 0) return Array.Empty<AtendidoLido>();

        await using var con = new SqlConnection(MontarConnectionString(cfg));
        await con.OpenAsync(ct);
        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 20;
        cmd.CommandText = SqlAtendidos.Replace("{{FILAS}}", ParametrosFilas(cmd, cfg));

        await using var r = await cmd.ExecuteReaderAsync(ct);
        var linhas = new List<(LinhaFila Linha, DateTime? Fim, string Usuario, string UsuarioFinal)>();
        while (await r.ReadAsync(ct))
        {
            var linha = new LinhaFila(
                Idx: Inteiro(r, 0), Pos: 0, Psv: Inteiro(r, 1), Reg: Inteiro(r, 3), Nome: Texto(r, 11),
                Lancado: r.GetDateTime(4), Setor: Texto(r, 2),
                OsmSerie: InteiroOuNulo(r, 8), OsmNum: InteiroOuNulo(r, 9), SmmNum: InteiroOuNulo(r, 10),
                Status: 'X', InicioAtendimento: r.IsDBNull(5) ? null : r.GetDateTime(5));
            linhas.Add((linha, r.IsDBNull(6) ? null : r.GetDateTime(6), Texto(r, 7), Texto(r, 12)));
        }

        await r.NextResultAsync(ct);
        var lancados = new Dictionary<int, List<ItemLancado>>();
        while (await r.ReadAsync(ct))
        {
            var item = new ItemLancado(InteiroOuNulo(r, 1), InteiroOuNulo(r, 2), InteiroOuNulo(r, 3),
                                       Texto(r, 4), Texto(r, 5), Texto(r, 6));
            if (item.Nome.Length == 0) continue;
            var pac = Inteiro(r, 0);
            if (!lancados.TryGetValue(pac, out var lista)) lancados[pac] = lista = new List<ItemLancado>();
            lista.Add(item);
        }

        return linhas
            .Select(x => new AtendidoLido(
                x.Linha.Idx, x.Linha.Psv, x.Linha.Setor, x.Linha.Reg, x.Linha.Nome, x.Linha.Lancado,
                x.Linha.InicioAtendimento, x.Fim, x.Usuario, x.UsuarioFinal,
                lancados.TryGetValue(x.Linha.Reg, out var itens) ? EscolherLancados(x.Linha, itens) : Array.Empty<string>()))
            .ToList();
    }

    private sealed record LinhaFila(
        int Idx, int Pos, int Psv, int Reg, string Nome, DateTime Lancado,
        string Setor, int? OsmSerie, int? OsmNum, int? SmmNum, char Status, DateTime? InicioAtendimento);

    private sealed record ItemLancado(int? OsmSerie, int? OsmNum, int? SmmNum, string Nome, string SetorItem, string SetorProcedimento);

    /// <summary>
    /// Escolhe o que foi lançado para ESTA fila, do mais certo para o mais amplo:
    /// o item exato gravado na fila (OS + item), senão a mesma OS, senão o mesmo setor
    /// da fila, senão tudo o que foi lançado para o paciente no período.
    /// </summary>
    private static IReadOnlyList<string> EscolherLancados(LinhaFila fila, List<ItemLancado> itens)
    {
        IEnumerable<ItemLancado> escolhidos = Array.Empty<ItemLancado>();

        if (fila.OsmSerie is { } s && fila.OsmNum is { } n)
        {
            if (fila.SmmNum is { } item)
                escolhidos = itens.Where(i => i.OsmSerie == s && i.OsmNum == n && i.SmmNum == item);
            if (!escolhidos.Any())
                escolhidos = itens.Where(i => i.OsmSerie == s && i.OsmNum == n);
        }

        if (!escolhidos.Any() && fila.Setor.Length > 0)
            escolhidos = itens.Where(i => string.Equals(i.SetorItem, fila.Setor, StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(i.SetorProcedimento, fila.Setor, StringComparison.OrdinalIgnoreCase));

        if (!escolhidos.Any())
            escolhidos = itens;

        return escolhidos.Select(i => i.Nome).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Pedidos de exames e lista de PDFs/imagens do paciente, sem baixar os arquivos.</summary>
    public static async Task<ExamesDoPaciente> ListarExamesAsync(AppConfig cfg, int pac, CancellationToken ct = default)
    {
        await using var con = new SqlConnection(MontarConnectionString(cfg));
        await con.OpenAsync(ct);
        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 15;
        cmd.CommandText = SqlExamesDoPaciente;
        cmd.Parameters.Add("@pac", SqlDbType.Int).Value = pac;
        cmd.Parameters.Add("@dias", SqlDbType.Int).Value = Dias(cfg);

        await using var r = await cmd.ExecuteReaderAsync(ct);

        // 1) pedidos: várias linhas (uma por exame) viram um pedido
        var pedidos = new List<PedidoExame>();
        DateTime? dataAtual = null;
        var exames = new List<string>();
        string quem = "", indAss = "", cirurgia = "";

        void FecharPedido()
        {
            if (dataAtual is { } d && exames.Count > 0)
                pedidos.Add(new PedidoExame(d, quem, indAss == "I", cirurgia == "S", exames.ToList()));
            exames.Clear();
        }

        while (await r.ReadAsync(ct))
        {
            var data = r.GetDateTime(0);
            if (dataAtual != data)
            {
                FecharPedido();
                dataAtual = data;
                indAss = Texto(r, 1);
                cirurgia = Texto(r, 2);
                quem = Texto(r, 3);
            }
            var exame = Texto(r, 4);
            if (exame.Length > 0) exames.Add(exame);
        }
        FecharPedido();

        // 2) documentos (o mesmo arquivo ligado a duas OS aparece uma vez só)
        await r.NextResultAsync(ct);
        var documentos = new List<Documento>();
        var codigos = new HashSet<decimal>();
        while (await r.ReadAsync(ct))
        {
            var codigo = Convert.ToDecimal(r.GetValue(0));
            if (!codigos.Add(codigo)) continue;
            documentos.Add(new Documento(
                Codigo: codigo,
                Pac: pac,
                OsmSerie: Inteiro(r, 1),
                OsmNum: Inteiro(r, 2),
                Nome: Texto(r, 3),
                Observacao: Texto(r, 4),
                Registrado: r.IsDBNull(5) ? null : r.GetDateTime(5),
                Bytes: r.IsDBNull(6) ? 0 : Convert.ToInt64(r.GetValue(6)),
                Extensao: Texto(r, 7).ToLowerInvariant(),
                Destaque: Texto(r, 8) == "S",
                Caminho: Texto(r, 9)));
        }

        return new ExamesDoPaciente(pedidos, documentos);
    }

    /// <summary>
    /// Baixa o arquivo de um documento. Lê em partes (SequentialAccess) e para se passar
    /// de <see cref="LimiteBytes"/>, para um PDF escaneado enorme não travar o painel.
    /// </summary>
    public static async Task<byte[]?> LerConteudoAsync(AppConfig cfg, Documento doc, CancellationToken ct = default)
    {
        byte[]? dados = null;
        await using (var con = new SqlConnection(MontarConnectionString(cfg)))
        {
            await con.OpenAsync(ct);
            await using var cmd = con.CreateCommand();
            cmd.CommandTimeout = 60;
            cmd.CommandText = SqlConteudoDocumento;
            cmd.Parameters.Add("@pac", SqlDbType.Int).Value = doc.Pac;
            var codigo = cmd.Parameters.Add("@cod", SqlDbType.Decimal);
            codigo.Precision = 18;
            codigo.Scale = 0;
            codigo.Value = doc.Codigo;

            await using var r = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleRow, ct);
            if (!await r.ReadAsync(ct)) return null;   // foi excluído desde que a lista abriu
            if (!await r.IsDBNullAsync(0, ct))
            {
                await using var origem = r.GetStream(0);
                dados = await CopiarComLimiteAsync(origem, ct);
            }
        }

        if (dados is { Length: > 0 }) return dados;

        // Se o arquivo não estiver no banco mas tiver caminho gravado, tenta a pasta.
        if (doc.Caminho.Length == 0) return dados;
        return await Task.Run<byte[]?>(async () =>
        {
            if (!File.Exists(doc.Caminho)) return null;
            await using var arquivo = File.OpenRead(doc.Caminho);
            return await CopiarComLimiteAsync(arquivo, ct);
        }, ct);
    }

    private static async Task<byte[]> CopiarComLimiteAsync(Stream origem, CancellationToken ct)
    {
        using var destino = new MemoryStream();
        var buffer = new byte[81920];
        int lidos;
        while ((lidos = await origem.ReadAsync(buffer, ct)) > 0)
        {
            if (destino.Length + lidos > LimiteBytes) throw new ArquivoGrandeException();
            destino.Write(buffer, 0, lidos);
        }
        return destino.ToArray();
    }

    public static async Task<IReadOnlyList<FilaDisponivel>> ListarFilasUsadasAsync(AppConfig cfg, CancellationToken ct = default)
    {
        await using var con = new SqlConnection(MontarConnectionString(cfg));
        await con.OpenAsync(ct);
        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 30;
        cmd.CommandText = SqlFilasUsadas;

        var lista = new List<FilaDisponivel>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var nomeFila = Texto(r, 1);
            var apelido = Texto(r, 2);
            var nome = nomeFila.Length > 0 ? nomeFila : apelido.Length > 0 ? apelido : "(sem nome)";
            lista.Add(new FilaDisponivel(Inteiro(r, 0), nome));
        }
        return lista;
    }

    public static async Task<string> TestarAsync(AppConfig cfg, CancellationToken ct = default)
    {
        await using var con = new SqlConnection(MontarConnectionString(cfg));
        await con.OpenAsync(ct);
        await using var cmd = con.CreateCommand();
        cmd.CommandTimeout = 15;
        cmd.CommandText = SqlTeste
            .Replace("{{ANEXOS}}", cfg.MostrarAnexos ? SqlTesteAnexos : "")
            .Replace("{{ATENDER}}", cfg.PermitirAcoes
                ? "SELECT CASE WHEN HAS_PERMS_BY_NAME('fle', 'OBJECT', 'UPDATE', 'fle_status', 'COLUMN') = 1 " +
                  "AND HAS_PERMS_BY_NAME('fle', 'OBJECT', 'UPDATE', 'fle_psv_resp', 'COLUMN') = 1 " +
                  "AND HAS_PERMS_BY_NAME('fle', 'OBJECT', 'UPDATE', 'fle_usr_final', 'COLUMN') = 1 " +
                  "AND (ISNULL(HAS_PERMS_BY_NAME('painel.ConferirUsuario', 'OBJECT', 'EXECUTE'), 0) = 1 " +
                  "OR HAS_PERMS_BY_NAME('usr', 'OBJECT', 'SELECT', 'usr_senha', 'COLUMN') = 1) THEN 1 ELSE 0 END AS pode_atender;"
                : "");

        string versao = "", banco = "";
        bool? podeAtender = null;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        do
        {
            if (r.FieldCount == 1 && r.GetName(0) == "pode_atender" && await r.ReadAsync(ct))
                podeAtender = Inteiro(r, 0) == 1;
            else if (r.FieldCount == 2 && await r.ReadAsync(ct))
            {
                versao = Texto(r, 0);
                banco = Texto(r, 1);
            }
        } while (await r.NextResultAsync(ct));

        var tabelas = cfg.MostrarAnexos ? 12 : 6;
        var texto = $"Conectado ao banco {banco} (SQL Server {versao}). As {tabelas} tabelas que o painel usa estão acessíveis.";
        return podeAtender switch
        {
            true => texto + " Permissão para iniciar/finalizar atendimento: ok.",
            false => texto + " ATENÇÃO: falta a permissão para iniciar/finalizar atendimento. Rode o sql\\permitir-atender.sql.",
            null => texto,
        };
    }

    private static string NormalizarSetor(string setor)
    {
        var s = (setor ?? "").Trim().Replace('*', '%');
        if (s.Length == 0) return "%";
        return s.Length > 10 ? s[..10] : s;
    }

    private static string Texto(SqlDataReader r, int i) =>
        r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i))?.Trim() ?? "";

    private static int Inteiro(SqlDataReader r, int i) =>
        r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i));

    private static int? InteiroOuNulo(SqlDataReader r, int i) =>
        r.IsDBNull(i) ? null : Convert.ToInt32(r.GetValue(i));

    private static decimal? Numero(SqlDataReader r, int i) =>
        r.IsDBNull(i) ? null : Convert.ToDecimal(r.GetValue(i));
}
