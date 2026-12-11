using Microsoft.Data.SqlClient;

namespace CoisasDaImagem.Services;

/// <summary>Transforma erros do SQL Server em frases que dizem o que fazer.</summary>
public static class Erros
{
    public static string Descrever(Exception ex)
    {
        if (ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("certificado", StringComparison.OrdinalIgnoreCase))
            return "O servidor recusou o certificado. Marque \"Confiar no certificado do servidor\" nas configurações.";

        if (ex is SqlException sql)
        {
            return sql.Number switch
            {
                18456 => "O servidor recusou o usuário ou a senha.",
                4060 => "O banco informado não existe ou o usuário não tem acesso a ele.",
                208 => $"Tabela não encontrada. Confira se o banco é o do Smart. ({sql.Message})",
                229 or 230 => $"O usuário não tem permissão de leitura nessa tabela. ({sql.Message})",
                1222 => "O banco estava ocupado e a leitura desistiu para não atrapalhar o Smart. Tenta de novo na próxima atualização.",
                -2 => "O banco demorou demais para responder.",
                -1 or 2 or 53 or 11001 => "Servidor não encontrado na rede. Confira o nome do servidor e da instância.",
                _ => sql.Message
            };
        }

        return ex.Message;
    }
}
