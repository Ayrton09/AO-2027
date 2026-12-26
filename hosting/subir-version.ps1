<#
  Arma y publica paquetes firmados. VERSION fija el número; la fecha firmada distingue compilaciones.
  El código y las descargas se publican en el mismo repositorio. Cada etiqueta nueva apunta al commit armado.

    powershell -ExecutionPolicy Bypass -File hosting\subir-version.ps1 -SinSubir
    powershell -ExecutionPolicy Bypass -File hosting\subir-version.ps1 -SoloSubir -Borrador
    powershell -ExecutionPolicy Bypass -File hosting\subir-version.ps1 -SoloSubir

  -SinApp / -SinServidor / -SinAppLinux sólo se admiten con -SinSubir o -Borrador.
  Antes de publicar se comparan los siete archivos remotos con el recibo local. Los avisos se suben al final.
#>
param([switch]$SinApp, [switch]$SinServidor, [switch]$SinSubir, [switch]$SoloSubir, [switch]$SinAppLinux,
      [switch]$Borrador, [string]$DistroLinux = "CoverAO-Verif", [string]$Version = "",
      [string]$Repo = "Ayrton09/AO-2027")
$ErrorActionPreference = "Stop"
$Root = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$versionFuente = (Get-Content -LiteralPath (Join-Path $Root "VERSION") -Raw).Trim()
if (-not $Version) { $Version = $versionFuente }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "VERSION debe tener formato X.Y.Z." }
if ($Version -ne $versionFuente) { throw "-Version debe coincidir con VERSION; cambiá primero la versión de la fuente." }
if ($Repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw "Repositorio inválido: $Repo" }
if ($SoloSubir -and $SinSubir) { throw "Elegí -SoloSubir o -SinSubir." }
if ($SinApp -and $SinServidor) { throw "No se eligió ningún paquete." }
if (($SinApp -or $SinServidor -or $SinAppLinux) -and -not ($SinSubir -or $Borrador)) {
  throw "Una selección parcial requiere -SinSubir o -Borrador. Para publicar se necesitan las dos apps y los dos servidores."
}
$etiqueta = "v$Version"
$dist = Join-Path $Root "dist"
$recibo = Join-Path $dist "release-preparada.json"
$id = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")
$subir = @()
$avisos = @()

function Git-Fuente {
  param([string[]]$Argumentos)
  $salida = & git -C $Root @Argumentos
  if ($LASTEXITCODE -ne 0) { throw "git falló: $($Argumentos -join ' ')" }
  return $salida
}
function Github {
  param([string[]]$Argumentos)
  $salida = & gh @Argumentos
  if ($LASTEXITCODE -ne 0) { throw "gh falló: $($Argumentos -join ' ')" }
  return $salida
}
function Leer-Paginas([string]$Ruta) {
  $paginas = Github -Argumentos @("api", $Ruta, "--paginate", "--slurp") | Out-String | ConvertFrom-Json
  foreach ($pagina in $paginas) { foreach ($elemento in $pagina) { $elemento } }
}
function Buscar-Borrador {
  $coinciden = @(Leer-Paginas "repos/$Repo/releases" | Where-Object { $_.tag_name -ceq $etiqueta })
  if ($coinciden.Count -gt 1) { throw "Hay más de una release para $etiqueta." }
  if ($coinciden.Count -and -not $coinciden[0].draft) { throw "$etiqueta ya está publicada: no se reemplazan sus archivos." }
  return $coinciden
}
function Comprobar-Borrador {
  # Consultar otra vez después de la última subida. Un upload exitoso no garantiza que
  # no queden archivos viejos, duplicados o pendientes de procesar.
  $actual = @(Buscar-Borrador)
  if ($actual.Count -ne 1 -or -not $actual[0].id -or ($existente.Count -and $actual[0].id -ne $existente[0].id)) {
    throw "No se encontró el mismo borrador de $etiqueta tras la subida."
  }
  $remotos = @(Leer-Paginas "repos/$Repo/releases/$($actual[0].id)/assets")
  if ($remotos.Count -ne 7 -or $preparada.archivos.Count -ne 7) {
    throw "El borrador de $etiqueta debe contener exactamente siete archivos. Revisá los faltantes o sobrantes antes de publicar."
  }
  foreach ($registro in $preparada.archivos) {
    $nombre = Split-Path $registro.ruta -Leaf
    $asset = @($remotos | Where-Object { $_.name -ceq $nombre })
    if ($asset.Count -ne 1 -or $asset[0].state -cne "uploaded" -or $asset[0].digest -ne "sha256:$($registro.sha256)") {
      throw "No se confirmó el nombre, estado y SHA-256 remoto de $nombre. Se conserva el borrador."
    }
  }
}
function Quitar-Staging([string]$Rid) {
  if ($Rid -notin @("win-x64", "linux-x64")) { throw "Plataforma de staging inválida." }
  $base = [IO.Path]::GetFullPath($dist).TrimEnd([IO.Path]::DirectorySeparatorChar)
  $carpeta = [IO.Path]::GetFullPath((Join-Path $base "paquete-$Rid"))
  if (-not $carpeta.StartsWith($base + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
      (Split-Path $carpeta -Leaf) -ne "paquete-$Rid") { throw "Staging fuera del destino permitido." }
  foreach ($p in @($base, $carpeta)) {
    if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
      throw "No se limpia un staging que contiene enlaces: $p"
    }
  }
  if (Test-Path -LiteralPath $carpeta) {
    $directorios = New-Object 'System.Collections.Generic.Stack[string]'
    $directorios.Push($carpeta)
    while ($directorios.Count -gt 0) {
      foreach ($hijo in Get-ChildItem -LiteralPath ($directorios.Pop()) -Force) {
        if ($hijo.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Enlace dentro del staging: $($hijo.FullName)" }
        if ($hijo.PSIsContainer) { $directorios.Push($hijo.FullName) }
      }
    }
    Remove-Item -LiteralPath $carpeta -Recurse -Force
  }
  return $carpeta
}

$commit = (Git-Fuente -Argumentos @("rev-parse", "HEAD")).Trim()
if (Git-Fuente -Argumentos @("status", "--porcelain")) { throw "Hay cambios sin confirmar: el paquete debe corresponder a un commit exacto." }
if (-not $SinServidor) {
  $subir += (Join-Path $dist "CoverAO-servidor-win-x64.zip"), (Join-Path $dist "CoverAO-servidor-linux-x64.tar.gz")
  $avisos += (Join-Path $dist "servidor.json")
}
if (-not $SinApp) {
  $subir += (Join-Path $Root "desktop\release\CoverAO-Setup.exe")
  $avisos += (Join-Path $Root "desktop\release\actualizacion.json")
  if (-not $SinAppLinux) {
    $subir += (Join-Path $Root "desktop\release\CoverAO-x86_64.AppImage")
    $avisos += (Join-Path $Root "desktop\release\actualizacion-linux.json")
  }
}

if (-not $SoloSubir) {
  $node = (Get-Command node -ErrorAction Stop).Source
  if (-not $SinServidor) {
    foreach ($rid in @("win-x64", "linux-x64")) {
      $carpeta = Quitar-Staging $rid
      $out = Join-Path $carpeta "CoverAO-$rid"
      & (Join-Path $PSScriptRoot "publish.ps1") -Rid $rid -OutDir $out -Comprimir -Compilacion $id -Version $Version
      if (-not (Test-Path -LiteralPath (Join-Path $out "archivos.json"))) { throw "El paquete de $rid salió sin firma." }
      $ext = if ($rid -eq "linux-x64") { "tar.gz" } else { "zip" }
      Copy-Item -LiteralPath (Join-Path $carpeta "CoverAO-$Version-$rid.$ext") -Destination (Join-Path $dist "CoverAO-servidor-$rid.$ext") -Force
    }
    & $node (Join-Path $PSScriptRoot "firmar-servidor.js") --aviso $id (Join-Path $dist "servidor.json")
    if ($LASTEXITCODE -ne 0) { throw "No se pudo firmar el aviso del servidor." }
  }
  if (-not $SinApp) {
    & $node (Join-Path $Root "desktop\armar.js")
    if ($LASTEXITCODE -ne 0) { throw "No se pudo armar la app de Windows." }
    if (-not $SinAppLinux) {
      $comoLinux = { param($ruta) "/mnt/" + $ruta.Substring(0, 1).ToLower() + ($ruta.Substring(2) -replace '\\', '/') }
      $clave = Join-Path $HOME ".coverao-firma\clave-privada.pem"
      $env:WSL_UTF8 = "1"
      $wslEnvAnterior = $env:WSLENV
      try {
        # WSL no hereda variables arbitrarias. Se transfiere la contraseña existente sin imprimirla ni ponerla en argumentos.
        $reenviadas = @($env:WSLENV -split ':' | Where-Object { $_ })
        if ((Test-Path Env:COVERAO_FIRMA_CLAVE) -and
            -not @($reenviadas | Where-Object { ($_ -split '/')[0] -eq 'COVERAO_FIRMA_CLAVE' }).Count) {
          $env:WSLENV = (@($reenviadas) + 'COVERAO_FIRMA_CLAVE') -join ':'
        }
        & wsl -d $DistroLinux -- bash (& $comoLinux (Join-Path $PSScriptRoot "armar-app-linux.sh")) (& $comoLinux $Root) (& $comoLinux $clave)
        if ($LASTEXITCODE -ne 0) { throw "No se pudo armar la app de Linux en $DistroLinux." }
      }
      finally { $env:WSLENV = $wslEnvAnterior }
    }
  }
  New-Item -ItemType Directory -Path $dist -Force | Out-Null
  if ((Git-Fuente -Argumentos @("rev-parse", "HEAD")).Trim() -ne $commit -or (Git-Fuente -Argumentos @("status", "--porcelain"))) {
    throw "La fuente cambió durante el armado: no se certificará este resultado."
  }
  $archivos = @($subir + $avisos | ForEach-Object {
    if (-not (Test-Path -LiteralPath $_)) { throw "No está armado: $_" }
    [ordered]@{ ruta = $_.Substring($Root.Length + 1).Replace([char]92, '/'); sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
  })
  [ordered]@{ version = $Version; commit = $commit; archivos = $archivos } | ConvertTo-Json -Depth 5 |
    Set-Content -LiteralPath $recibo -Encoding UTF8
}

# También -SoloSubir valida que los archivos no sean restos de otra compilación o de otro commit.
if (-not (Test-Path -LiteralPath $recibo)) { throw "Falta el recibo de armado. Corré primero con -SinSubir." }
$preparada = Get-Content -LiteralPath $recibo -Raw | ConvertFrom-Json
if ($preparada.version -ne $Version -or $preparada.commit -ne $commit) { throw "El armado no corresponde a VERSION y HEAD actuales." }
if (-not ($SinSubir -or $Borrador) -and $preparada.archivos.Count -ne 7) { throw "El recibo debe contener exactamente siete archivos para publicar." }
foreach ($f in ($subir + $avisos)) {
  if (-not (Test-Path -LiteralPath $f)) { throw "No está armado: $f" }
  $rel = $f.Substring($Root.Length + 1).Replace([char]92, '/')
  $registro = @($preparada.archivos | Where-Object { $_.ruta -ceq $rel })
  if ($registro.Count -ne 1 -or $registro[0].sha256 -ne (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash) {
    throw "El archivo no coincide con el armado confirmado: $rel"
  }
}
if ($SinSubir) {
  if ((Git-Fuente -Argumentos @("rev-parse", "HEAD")).Trim() -ne $commit -or (Git-Fuente -Argumentos @("status", "--porcelain"))) {
    throw "La fuente cambió durante el armado: no se publicará este resultado."
  }
  Write-Host "Armado y verificado $etiqueta, sin subir:" -ForegroundColor Green
  $subir + $avisos | ForEach-Object { Write-Host "  $_" }
  return
}

# Sólo se publica un commit del repositorio principal y nunca se mueve una etiqueta existente.
if ((Git-Fuente -Argumentos @("rev-parse", "HEAD")).Trim() -ne $commit -or (Git-Fuente -Argumentos @("status", "--porcelain"))) {
  throw "La fuente cambió durante la preparación: no se publicará este resultado."
}
$origen = (Git-Fuente -Argumentos @("remote", "get-url", "origin")).Trim()
$repoOrigen = if ($origen -match '^git@github\.com:(.+?)(?:\.git)?$') { $Matches[1] }
              elseif ($origen -match '^https://github\.com/(.+?)(?:\.git)?/?$') { $Matches[1] } else { "" }
if ($repoOrigen -ne $Repo) { throw "origin debe apuntar al repositorio principal $Repo." }
Git-Fuente -Argumentos @("fetch", "--quiet", "origin", "main") | Out-Null
Git-Fuente -Argumentos @("merge-base", "--is-ancestor", $commit, "origin/main") | Out-Null
$existente = @(Buscar-Borrador)
$tagLocal = & git -C $Root rev-parse --verify --quiet "refs/tags/$etiqueta^{commit}"
if ($LASTEXITCODE -eq 0 -and $tagLocal.Trim() -ne $commit) { throw "La etiqueta local $etiqueta ya apunta a otro commit; no se mueve." }
$remotas = @(Git-Fuente -Argumentos @("ls-remote", "origin", "refs/tags/$etiqueta", "refs/tags/$etiqueta^{}"))
if ($remotas.Count -gt 0) {
  $resuelta = @($remotas | Where-Object { $_ -match '\^\{\}$' })
  $tagRemoto = if ($resuelta.Count) { ($resuelta[0] -split '\s+')[0] } else { ($remotas[0] -split '\s+')[0] }
  if ($tagRemoto -ne $commit) { throw "La etiqueta remota $etiqueta ya apunta a otro commit; no se mueve." }
}
if (-not $tagLocal) { Git-Fuente -Argumentos @("tag", $etiqueta, $commit) | Out-Null }
if ($remotas.Count -eq 0) { Git-Fuente -Argumentos @("push", "origin", "refs/tags/$etiqueta") | Out-Null }

if ($existente.Count -eq 0) {
  # Las notas son la sección de esta versión del CHANGELOG.md, más la línea de siempre sobre los paquetes.
  $notas = "AO 2027 $Version. App de Windows y Linux, y servidor para ambas plataformas. Los paquetes y avisos de actualización están firmados."
  $cambios = @()
  $enLaSeccion = $false
  $changelog = Join-Path $Root "CHANGELOG.md"
  foreach ($linea in $(if (Test-Path -LiteralPath $changelog) { Get-Content -LiteralPath $changelog -Encoding UTF8 } else { @() })) {
    if ($linea -match '^## ') { if ($enLaSeccion) { break }; $enLaSeccion = $linea -match ('^## ' + [regex]::Escape($Version) + '(\s|$)'); continue }
    if ($enLaSeccion) { $cambios += $linea }
  }
  $texto = ($cambios -join "`n").Trim()
  if ($texto) { $notas = "## Novedades`n`n$texto`n`n$notas" }
  # Las notas van por archivo: pasadas como argumento, PowerShell 5.1 parte las comillas dobles que traiga el CHANGELOG y gh
  # recibe pedazos sueltos (falló así la 1.0.26).
  $archivoDeNotas = Join-Path ([IO.Path]::GetTempPath()) "notas-$etiqueta-$([Guid]::NewGuid()).md"
  [IO.File]::WriteAllText($archivoDeNotas, $notas, (New-Object Text.UTF8Encoding $false))
  try { Github -Argumentos @("release", "create", $etiqueta, "-R", $Repo, "--verify-tag", "--title", "AO 2027 $Version", "--notes-file", $archivoDeNotas, "--draft") | Out-Null }
  finally { Remove-Item -LiteralPath $archivoDeNotas -ErrorAction SilentlyContinue }
}
foreach ($f in ($subir + $avisos)) { Github -Argumentos @("release", "upload", $etiqueta, $f, "--clobber", "-R", $Repo) | Out-Null }
if (-not $Borrador) {
  Comprobar-Borrador
  Github -Argumentos @("release", "edit", $etiqueta, "--draft=false", "--latest", "-R", $Repo) | Out-Null
}
Write-Host "Preparado $etiqueta en $Repo$(if ($Borrador) { ' (borrador)' } else { ' (publicado, latest)' })." -ForegroundColor Green
