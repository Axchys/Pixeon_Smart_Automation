-- Deixa o Painel de Filas iniciar e finalizar atendimento (grava na fila do Smart).
-- Só dá permissões: NÃO cria nada no banco do Smart.
-- Rode como sysadmin, DEPOIS do criar-usuario-leitura.sql. Troque o nome do banco.
-- Pode rodar de novo sem problema.

USE [NOME_DO_BANCO_DO_SMART];
GO

-- 1) O painel só pode alterar ESTES 6 campos da tabela fle, e nada mais. São os mesmos que
--    o Smart grava ao atender e finalizar (conferido no banco):
--      fle_status            A (esperando) -> E (em atendimento) -> X (concluído)
--      fle_dthr_atendimento  hora em que o atendimento começou
--      fle_usr_atendimento   USR_LOGIN de quem iniciou (conferido com usuário e senha)
--      fle_psv_resp          responsável (por padrão, o código da própria fila)
--      fle_dthr_final        hora em que o atendimento terminou
--      fle_usr_final         USR_LOGIN de quem deu a baixa (conferido com usuário e senha)
--    Não pode inserir nem apagar linhas, nem mexer em outra tabela.
GRANT UPDATE (fle_status, fle_dthr_atendimento, fle_usr_atendimento, fle_psv_resp, fle_dthr_final, fle_usr_final)
    ON dbo.fle TO painel_filas;
GO

-- 2) Conferência de usuário e senha do Smart: leitura SÓ das colunas USR_LOGIN e USR_SENHA.
--    O painel compara dentro do banco e só traz o login quando confere; a senha nunca é
--    trazida para o painel.
--    ATENÇÃO: com esta permissão, o usuário do banco "painel_filas" CONSEGUE ler as senhas do
--    Smart (que ficam em texto puro). Guarde a senha dele como guardaria a do Smart.
--    Se não quiser dar essa leitura, use o permitir-atender-com-rotina.sql no lugar deste.
GRANT SELECT (usr_login, usr_senha) ON dbo.usr TO painel_filas;
GO

-- Para desfazer (o painel volta a só ler a fila):
-- REVOKE UPDATE (fle_status, fle_dthr_atendimento, fle_usr_atendimento, fle_psv_resp, fle_dthr_final, fle_usr_final) ON dbo.fle FROM painel_filas;
-- REVOKE SELECT (usr_login, usr_senha) ON dbo.usr FROM painel_filas;
