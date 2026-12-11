<#
    Gera o instalador do Painel de Filas.

    1. Compila o painel em Release, x64, autocontido (o PC de destino não precisa de .NET).
    2. Passa o resultado para o Inno Setup, que gera instalador\saida\PainelFilas-Setup-<versão>.exe

    Uso normal: dois cliques no GERAR-INSTALADOR.bat (na pasta da solução).

    Se a compilação por aqui falhar, publique pelo Visual Studio (botão direito no projeto
    -> Publicar -> win-x64) e rode apontando para a pasta publicada:
        GERAR-INSTALADOR.bat -PastaPublicada "C:\caminho\da\pasta\publish"
#>
param(
    [string]$PastaPublicada = ""
)

$ErrorActionPreference = 'Stop'
$raiz    = Split-Path -Parent $PSScriptRoot
$projeto = Join-Path $raiz 'CoisasDaImagem\CoisasDaImagem.csproj'
$iss     = Join-Path $PSScriptRoot 'PainelFilas.iss'

function Passo([string]$texto) { Write-Host ""; Write-Host "==> $texto" -ForegroundColor Cyan }
function Falha([string]$texto) { Write-Host ""; Write-Host "ERRO: $texto" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- versão
[xml]$csproj = Get-Content $projeto -Raw -Encoding UTF8
$versao = $csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
if (-not $versao) { $versao = '1.0.0' }
Passo "Painel de Filas, versão $versao"

# ---------------------------------------------------------------- Inno Setup
function Achar-ISCC {
    $comando = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($comando) { return $comando.Source }
    foreach ($c in @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                     "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
                     "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    return $null
}

$iscc = Achar-ISCC
if (-not $iscc) {
    Write-Host ""
    Write-Host "O Inno Setup (gratuito) não está instalado. Ele é que monta o instalador." -ForegroundColor Yellow
    if (Get-Command 'winget' -ErrorAction SilentlyContinue) {
        $resposta = Read-Host "Instalar agora pelo winget? (S/N)"
        if ($resposta -match '^[sS]') {
            winget install --id JRSoftware.InnoSetup -e --accept-source-agreements --accept-package-agreements
            $iscc = Achar-ISCC
        }
    }
    if (-not $iscc) { Falha "Instale o Inno Setup 6 (https://jrsoftware.org/isdl.php) e rode de novo." }
}
Write-Host "Inno Setup: $iscc"

# ---------------------------------------------------------------- compilar
if ($PastaPublicada) {
    $PastaPublicada = (Resolve-Path $PastaPublicada).Path
    Passo "Usando a pasta já publicada: $PastaPublicada"
}
else {
    $PastaPublicada = Join-Path $PSScriptRoot 'publicado'
    if (Test-Path $PastaPublicada) { Remove-Item $PastaPublicada -Recurse -Force }

    # Compila com o MSBuild do Visual Studio, do mesmo jeito que o VS faz. O "dotnet publish"
    # roda o compilador de XAML por outro caminho e, com o Windows em português, quebra com o
    # erro WMC9999 escondendo a mensagem de verdade.
    $msbuild = (Get-Command 'MSBuild.exe' -ErrorAction SilentlyContinue).Source
    if (-not $msbuild) {
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        if (Test-Path $vswhere) {
            $msbuild = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild `
                -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        }
    }

    if ($msbuild) {
        Passo "Compilando o painel com o MSBuild do Visual Studio (Release, x64, autocontido)..."
        Write-Host "MSBuild: $msbuild"
        & $msbuild $projeto /restore /t:Publish /m /nologo /v:minimal `
            /p:Configuration=Release /p:Platform=x64 /p:RuntimeIdentifier=win-x64 `
            /p:SelfContained=true /p:PublishProfile=win-x64 "/p:PublishDir=$PastaPublicada"
    }
    else {
        # Sem Visual Studio: tenta o dotnet, com mensagens em inglês para o erro de XAML aparecer.
        $dotnet = Get-Command 'dotnet' -ErrorAction SilentlyContinue
        if (-not $dotnet) { Falha "Não achei o Visual Studio nem o .NET SDK 8. Instale o Visual Studio com 'Desenvolvimento de aplicativos WinUI'." }
        Passo "Visual Studio não encontrado; compilando com o dotnet (Release, x64, autocontido)..."
        $env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
        & dotnet publish $projeto -c Release -r win-x64 --self-contained true `
            -p:Platform=x64 -p:PublishProfile=win-x64 -o $PastaPublicada
    }

    if ($LASTEXITCODE -ne 0) {
        Falha ("A compilação falhou (veja a mensagem acima; a linha com 'error' diz o arquivo e o motivo). " +
               "Mande essa mensagem para corrigir.")
    }
}

if (-not (Test-Path (Join-Path $PastaPublicada 'CoisasDaImagem.exe'))) {
    Falha "Não achei CoisasDaImagem.exe em $PastaPublicada. A pasta publicada está incompleta."
}

# ---------------------------------------------------------------- instalador
Passo "Gerando o instalador..."
& $iscc "/DVersao=$versao" "/DPastaPublicada=$PastaPublicada" $iss
if ($LASTEXITCODE -ne 0) { Falha "O Inno Setup não conseguiu gerar o instalador (veja a mensagem acima)." }

$setup = Join-Path $PSScriptRoot "saida\PainelFilas-Setup-$versao.exe"
Write-Host ""
Write-Host "Pronto! Instalador gerado em:" -ForegroundColor Green
Write-Host "  $setup" -ForegroundColor Green
Start-Process explorer.exe "/select,`"$setup`""
