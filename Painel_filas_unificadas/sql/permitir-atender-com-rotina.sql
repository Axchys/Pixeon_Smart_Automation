-- ALTERNATIVA MAIS SEGURA ao permitir-atender.sql. Use UM dos dois.
--
-- Faz o mesmo, mas em vez de deixar o painel ler as colunas de usuário e senha da tabela usr,
-- cria no banco do Smart um esquema "painel" com uma rotina que só responde se usuário e senha
-- conferem. Assim o usuário do banco do painel NÃO consegue ler as senhas do Smart.
-- Precisa do ok da TI/suporte do Smart, porque cria um objeto no banco deles.
--
-- Rode como sysadmin, DEPOIS do criar-usuario-leitura.sql. Troque o nome do banco.
-- Se já tinha rodado o permitir-atender.sql, rode o REVOKE do final dele para tirar a leitura da usr.

USE [NOME_DO_BANCO_DO_SMART];
GO

-- 1) O painel só pode alterar ESTES 6 campos da tabela fle, e nada mais. São os mesmos que
--    o Smart grava ao atender e finalizar (conferido no banco):
--      fle_status            A (esperando) -> E (em atendimento) -> X (concluído)
--      fle_dthr_atendimento  hora em que o atendimento começou
--      fle_usr_atendimento   usuário do Smart que iniciou (quem digitou usuário e senha)
--      fle_psv_resp          responsável (por padrão, o código da própria fila)
--      fle_dthr_final        hora em que o atendimento terminou
--      fle_usr_final         USR_LOGIN de quem deu a baixa (conferido com usuário e senha)
--    Não pode inserir nem apagar linhas, nem mexer em outra tabela.
GRANT UPDATE (fle_status, fle_dthr_atendimento, fle_usr_atendimento, fle_psv_resp, fle_dthr_final, fle_usr_final)
    ON dbo.fle TO painel_filas;
GO

-- 2) Conferência de usuário e senha do Smart (USR_LOGIN / USR_SENHA).
--    O painel NÃO recebe permissão para ler a tabela usr: ele só pode chamar esta rotina,
--    que responde o login quando usuário e senha conferem, e nada quando não conferem.
--    Nenhuma senha sai do banco.
IF SCHEMA_ID('painel') IS NULL
    EXEC('CREATE SCHEMA painel AUTHORIZATION dbo');
GO

IF OBJECT_ID('painel.ConferirUsuario', 'P') IS NOT NULL
    DROP PROCEDURE painel.ConferirUsuario;
GO

CREATE PROCEDURE painel.ConferirUsuario
    @login varchar(10),
    @senha varchar(30)
AS
BEGIN
    SET NOCOUNT ON;

    -- Senha vazia nunca confere, mesmo que algum usuário esteja sem senha no Smart.
    IF @senha IS NULL OR LEN(@senha) = 0
        RETURN;

    SELECT TOP (1) RTRIM(u.usr_login) AS usr_login
    FROM dbo.usr u
    WHERE u.usr_login = @login
      AND u.usr_senha IS NOT NULL
      AND u.usr_senha = @senha;
END
GO

GRANT EXECUTE ON painel.ConferirUsuario TO painel_filas;
GO

-- Para desfazer tudo (o painel volta a só ler):
-- REVOKE UPDATE (fle_status, fle_dthr_atendimento, fle_usr_atendimento, fle_psv_resp, fle_dthr_final, fle_usr_final) ON dbo.fle FROM painel_filas;
-- DROP PROCEDURE painel.ConferirUsuario;
-- DROP SCHEMA painel;
