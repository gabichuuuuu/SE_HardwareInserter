<#
.SYNOPSIS
Escribe latest.json, el manifiesto que el aviso de actualización del add-in lee de la última release.

.DESCRIPTION
El add-in descarga https://github.com/<repo>/releases/latest/download/latest.json y, si la versión es
posterior a la instalada, ofrece instalarla. El manifiesto debe adjuntarse a cada release junto a su
instalador: una release sin latest.json deja a todos sin aviso.

Con -CheckPublished no escribe nada: descarga el latest.json publicado y comprueba que su versión y su
SHA-256 coinciden con el instalador indicado.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$InstallerPath,

    # Tag de la release: la versión en las releases manuales (1.0.4) o con v en las firmadas (v1.0.4).
    [string]$Tag,

    [string]$OutputPath = 'latest.json',

    [switch]$CheckPublished,

    [string]$Repository = 'gabichuuuuu/SE_HardwareInserter'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$name = Split-Path -Leaf $installer
if ($name -notmatch '^SE_HardwareInserterSetup-(\d{1,5}(\.\d{1,5}){1,3})\.exe$') {
    throw "El instalador debe llamarse SE_HardwareInserterSetup-<versión>.exe; se recibió '$name'."
}
$version = $Matches[1]
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = $version }
if ($Tag -ne $version -and $Tag -ne "v$version") {
    throw "El tag '$Tag' no corresponde a la versión $version."
}
$sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()

if ($CheckPublished) {
    $uri = "https://github.com/$Repository/releases/latest/download/latest.json"
    $published = Invoke-RestMethod -Uri $uri -UserAgent 'SE_HardwareInserter-release-check' -MaximumRedirection 5
    if ($published.version -ne $version -or $published.tag -ne $Tag -or $published.sha256 -ne $sha256) {
        throw "El latest.json publicado ($($published.version), $($published.tag), $($published.sha256)) no coincide con $name ($version, $Tag, $sha256)."
    }
    "latest.json publicado correcto: $version ($Tag), $sha256"
    return
}

$json = [ordered]@{ version = $version; tag = $Tag; sha256 = $sha256 } | ConvertTo-Json
[IO.File]::WriteAllText(
    [IO.Path]::GetFullPath($OutputPath),
    $json + [Environment]::NewLine,
    (New-Object Text.UTF8Encoding $false))
"latest.json: $version ($Tag), $sha256"
