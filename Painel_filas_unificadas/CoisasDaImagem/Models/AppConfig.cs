using System.Text.Json.Serialization;

namespace CoisasDaImagem.Models;

/// <summary>Tudo o que a tela de configurações salva em disco.</summary>
public sealed class AppConfig
{
    // Conexão
    public string Servidor { get; set; } = "";
    public string Banco { get; set; } = "";
    public bool AutenticacaoWindows { get; set; }
    public string Usuario { get; set; } = "";
    /// <summary>Senha criptografada com DPAPI (só abre neste Windows, com este usuário).</summary>
    public string SenhaProtegida { get; set; } = "";
    public bool Criptografar { get; set; } = true;
    public bool ConfiarCertificado { get; set; } = true;

    // Filas
    public List<FilaConfig> Filas { get; set; } = new();

    // Exibição
    public int IntervaloSegundos { get; set; } = 15;
    public int JanelaHoras { get; set; } = 24;
    /// <summary>psv_fila_tempo_max no Smart está em horas (true) ou minutos (false).</summary>
    public bool TempoMaximoEmHoras { get; set; } = true;
    public int MaxColunas { get; set; } = 4;
    public bool AbreviarNomes { get; set; }
    /// <summary>Mostra o botão que abre os pedidos de exames e os PDFs/imagens do paciente.</summary>
    public bool MostrarAnexos { get; set; } = true;
    /// <summary>Quantos dias para trás buscar pedidos de exames e PDFs.</summary>
    public int DiasDocumentos { get; set; } = 30;
    /// <summary>
    /// Deixa iniciar e finalizar atendimento pelo painel, gravando o status na fila do Smart.
    /// Cada ação pede usuário e senha do Smart. Vem desligado: só liga depois de rodar
    /// o sql\permitir-atender.sql.
    /// </summary>
    public bool PermitirAcoes { get; set; }

    /// <summary>
    /// O que gravar em fle_psv_resp ("Responsável" no Smart) ao iniciar o atendimento:
    /// "Fila" = código da própria fila (o que o Smart faz, pelo que os dados mostram),
    /// "Fixo" = o código em ResponsavelCodigo, "Nenhum" = não mexe no campo.
    /// </summary>
    public string ResponsavelModo { get; set; } = "Fila";

    /// <summary>
    /// Opcional: usuário e senha do Smart fixos neste PC, para não precisar digitar a cada ação.
    /// Tudo fica registrado no nome desse usuário, mesmo que outra pessoa clique.
    /// A senha fica criptografada pelo Windows (DPAPI), só abre neste PC e com este usuário do Windows.
    /// </summary>
    public bool UsarLoginFixo { get; set; }
    public string LoginFixoUsuario { get; set; } = "";
    public string LoginFixoSenhaProtegida { get; set; } = "";
    public int ResponsavelCodigo { get; set; }

    /// <summary>"" segue o Windows; "Claro" ou "Escuro" fixam o tema.</summary>
    public string Tema { get; set; } = "";
    /// <summary>Cor dos cabeçalhos das filas (#AARRGGBB). Padrão: vinho do logo.</summary>
    public string CorCabecalho { get; set; } = "#FF99332E";

    // Acesso às configurações. A senha nunca é guardada: só o hash PBKDF2 com sal.
    public string AdminUsuario { get; set; } = "";
    public string AdminSenhaHash { get; set; } = "";
    public string AdminSal { get; set; } = "";

    [JsonIgnore]
    public bool TemAcessoConfigurado => AdminUsuario.Length > 0 && AdminSenhaHash.Length > 0 && AdminSal.Length > 0;

    [JsonIgnore]
    public bool ConexaoPreenchida =>
        !string.IsNullOrWhiteSpace(Servidor) && !string.IsNullOrWhiteSpace(Banco);
}

public sealed class FilaConfig
{
    /// <summary>fle_psv_cod: o código do médico/prestador dono da fila.</summary>
    public int PsvCod { get; set; }
    /// <summary>fle_str_cod: setor. "%" pega todos os setores.</summary>
    public string Setor { get; set; } = "%";
    /// <summary>Nome no painel. Vazio usa o nome da fila cadastrado no Smart.</summary>
    public string Nome { get; set; } = "";
}

/// <summary>Uma linha editável da lista de filas na tela de configurações.</summary>
public sealed class FilaConfigItem
{
    public string Codigo { get; set; } = "";
    public string Setor { get; set; } = "%";
    public string Nome { get; set; } = "";
}
