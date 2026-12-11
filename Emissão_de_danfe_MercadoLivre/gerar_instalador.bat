@echo off
setlocal EnableExtensions EnableDelayedExpansion
rem ============================================================================
rem  Gera o instalador do Smart CPG (instalador\Output\SmartCpg_Setup_<versao>.exe)
rem   1. compila e publica o app (Release, x64, com o .NET e o Windows App SDK juntos)
rem   2. instala o Inno Setup se faltar (winget)
rem   3. monta o instalador .exe
rem  Rode com dois cliques nesta pasta (a da SmartCpgApp.slnx).
rem ============================================================================
cd /d "%~dp0"
set "RAIZ=%~dp0"
set "PROJ=%RAIZ%SmartCpgApp\SmartCpgApp.csproj"
set "PUB=%RAIZ%publish"

for /f %%v in ('powershell -NoProfile -Command "Get-Date -Format yyyy.M.d.HHmm"') do set "VERSAO=%%v"
echo.
echo === Smart CPG - gerando o instalador versao !VERSAO! ===
echo.

if not exist "%PROJ%" (
  echo ERRO: nao achei !PROJ!
  goto :erro
)

rem ---------------------------------------------------------------- 1. publicar
if exist "%PUB%" rmdir /s /q "%PUB%"

set "MSBUILD="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if exist "%VSWHERE%" (
  for /f "usebackq delims=" %%m in (`"%VSWHERE%" -latest -prerelease -products * -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe`) do (
    if not defined MSBUILD set "MSBUILD=%%m"
  )
)

if defined MSBUILD (
  echo [1/3] Compilando com o MSBuild do Visual Studio...
  "%MSBUILD%" "%PROJ%" /restore /t:Publish /m /v:minimal /nologo ^
    /p:Configuration=Release /p:Platform=x64 /p:RuntimeIdentifier=win-x64 ^
    /p:SelfContained=true /p:WindowsAppSDKSelfContained=true /p:PublishTrimmed=false ^
    /p:Version=%VERSAO% /p:PublishDir="%PUB%\\"
) else (
  where dotnet >nul 2>&1 || (
    echo ERRO: nao achei o Visual Studio nem o .NET SDK. Instale o Visual Studio com "Desenvolvimento de aplicativos WinUI".
    goto :erro
  )
  echo [1/3] Compilando com o dotnet...
  dotnet publish "%PROJ%" -c Release -r win-x64 --self-contained true -p:Platform=x64 ^
    -p:WindowsAppSDKSelfContained=true -p:PublishTrimmed=false -p:Version=%VERSAO% -o "%PUB%"
)
if errorlevel 1 (
  echo ERRO: a compilacao falhou. Veja as mensagens acima.
  goto :erro
)
if not exist "%PUB%\SmartCpgApp.exe" (
  echo ERRO: a publicacao nao gerou !PUB!\SmartCpgApp.exe
  goto :erro
)
echo       OK: !PUB!
echo.

rem ---------------------------------------------------------------- 2. Inno Setup
call :acharIscc
if not defined ISCC (
  echo [2/3] Inno Setup nao encontrado. Instalando pelo winget...
  where winget >nul 2>&1 || (
    echo ERRO: sem winget. Baixe e instale o Inno Setup 7 em https://jrsoftware.org/isdl.php e rode de novo.
    goto :erro
  )
  winget install --id JRSoftware.InnoSetup.7 -e --silent --accept-source-agreements --accept-package-agreements
  call :acharIscc
)
if not defined ISCC (
  echo ERRO: o Inno Setup nao foi instalado. Instale em https://jrsoftware.org/isdl.php e rode de novo.
  goto :erro
)
echo [2/3] Inno Setup: !ISCC!
echo.

rem ---------------------------------------------------------------- 3. instalador
echo [3/3] Montando o instalador...
"%ISCC%" -q "-dMyVersion=%VERSAO%" "-dPublishDir=%PUB%" "%RAIZ%instalador\SmartCpg.iss"
if errorlevel 1 (
  echo ERRO: o Inno Setup falhou. Veja as mensagens acima.
  goto :erro
)
echo.
echo === PRONTO ===
echo Instalador: !RAIZ!instalador\Output\SmartCpg_Setup_!VERSAO!.exe
echo Copie esse .exe para o computador, de dois cliques e siga o assistente.
echo (Os dados e a configuracao ficam em Documentos\SmartCpg e nao sao apagados ao atualizar.)
explorer "%RAIZ%instalador\Output"
echo.
pause
exit /b 0

:acharIscc
set "ISCC="
for %%p in ("%ProgramFiles%\Inno Setup 7\ISCC.exe" "%ProgramFiles(x86)%\Inno Setup 7\ISCC.exe" "%LOCALAPPDATA%\Programs\Inno Setup 7\ISCC.exe" "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" "%ProgramFiles%\Inno Setup 6\ISCC.exe" "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe") do (
  if not defined ISCC if exist "%%~p" set "ISCC=%%~p"
)
if not defined ISCC for /f "delims=" %%i in ('where ISCC.exe 2^>nul') do if not defined ISCC set "ISCC=%%i"
exit /b 0

:erro
echo.
pause
exit /b 1
