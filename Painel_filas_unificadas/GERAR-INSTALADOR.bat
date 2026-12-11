@echo off
rem Gera o instalador do Painel de Filas (instalador\saida\PainelFilas-Setup-<versao>.exe).
rem Dois cliques aqui. Opcional: -PastaPublicada "caminho" para usar uma pasta ja publicada.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0instalador\gerar-instalador.ps1" %*
echo.
pause
