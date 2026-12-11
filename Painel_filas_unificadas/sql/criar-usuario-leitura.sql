-- Cria um usuário só de leitura para o Painel de Filas.
-- Rode como sysadmin. Troque a senha e o nome do banco antes de executar.
-- Ele só enxerga as tabelas que o painel lê; não grava nada em lugar nenhum.

USE master;
GO
CREATE LOGIN painel_filas
    WITH PASSWORD = 'TROQUE-ESTA-SENHA',
         CHECK_POLICY = ON,
         DEFAULT_DATABASE = [NOME_DO_BANCO_DO_SMART];
GO

USE [NOME_DO_BANCO_DO_SMART];
GO
CREATE USER painel_filas FOR LOGIN painel_filas WITH DEFAULT_SCHEMA = dbo;
GO

GRANT SELECT ON dbo.fle TO painel_filas;   -- fila
GRANT SELECT ON dbo.pac TO painel_filas;   -- paciente (só o nome é usado)
GRANT SELECT ON dbo.psv TO painel_filas;   -- médico / nome da fila / tempo máximo
GRANT SELECT ON dbo.rfe TO painel_filas;   -- regra de fila anterior
GRANT SELECT ON dbo.smm TO painel_filas;   -- lançamentos (pedido médico)
GRANT SELECT ON dbo.smk TO painel_filas;   -- nome do procedimento
GO

-- Pedidos médicos (popup). Pule este bloco se desligar
-- "Permitir abrir os pedidos de exames e os PDFs" nas configurações do painel.
-- Atenção: o SQL Server não filtra por linha, então este usuário consegue ler
-- qualquer anexo da tabela img. Quem esconde excluídos e pessoais é o painel.
-- Guarde a senha dele como guardaria a do Smart.
GRANT SELECT ON dbo.osm     TO painel_filas;   -- OS do paciente
GRANT SELECT ON dbo.IMG_OSM TO painel_filas;   -- ligação anexo -> OS
GRANT SELECT ON dbo.img     TO painel_filas;   -- o PDF em si
GRANT SELECT ON dbo.pex     TO painel_filas;   -- pedido de exames feito no sistema
GRANT SELECT ON dbo.exs     TO painel_filas;   -- exames de cada pedido
GRANT SELECT ON dbo.exm     TO painel_filas;   -- nome do exame
GO

-- Se as tabelas do Smart não estiverem no esquema dbo, troque "dbo." acima
-- pelo esquema certo e ajuste o DEFAULT_SCHEMA.
