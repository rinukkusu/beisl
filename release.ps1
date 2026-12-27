<#
Baut Installer und Update-Dateien nach releases/. Veröffentlicht nur mit -Publish.

  ./release.ps1 -Version 0.1.0 -UpdateUrl https://github.com/rinukkusu/beisl -Publish

UpdateUrl ist ein Webordner mit dem Inhalt von releases/ oder ein GitHub-Repo (https://github.com/name/repo).
Ohne UpdateUrl sucht die App nicht nach Updates. Alte Versionen in releases/ liegen lassen: Daraus
entstehen kleine Delta-Pakete.

-Publish lädt alles als öffentliches GitHub-Release hoch, angemeldet über gh.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$')][string]$Version,
    [string]$UpdateUrl = '',
    [ValidateSet('win', 'linux')][string[]]$Platform = @('win', 'linux'),
    [string]$Output = "$PSScriptRoot/releases",
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Unverschlüsselt könnte jemand unterwegs ein falsches Update unterschieben; die App lehnt es deshalb ab.
if ($UpdateUrl -and $UpdateUrl -notmatch '^https://|^http://(localhost|127\.0\.0\.1)[:/]') { throw 'UpdateUrl muss mit https:// beginnen.' }
if ($Publish -and $UpdateUrl -notmatch '^https://github\.com/[^/]+/[^/]+$') { throw '-Publish braucht -UpdateUrl https://github.com/name/repo.' }
# Darf nie "Beisl" heißen: Dort liegen die Nutzerdaten, und Velopack löscht seinen Ordner beim Deinstallieren.
$packId = 'BeislApp'

dotnet tool restore --tool-manifest "$PSScriptRoot/dotnet-tools.json" | Out-Null
foreach ($name in $Platform) {
    $windows = $name -eq 'win'
    $project = $windows ? 'App.Host.Windows' : 'App.Host.Linux'
    $files = "$PSScriptRoot/src/$project/bin/publish"
    if (Test-Path $files) { Remove-Item $files -Recurse -Force }
    dotnet publish "$PSScriptRoot/src/$project" -c Release -r "$name-x64" --self-contained -o $files "-p:Version=$Version" "-p:UpdateUrl=$UpdateUrl" `
        "-p:PathMap=$PSScriptRoot=/_" # sonst steht der eigene Benutzername in den DLLs

    $options = '--packId', $packId, '--packVersion', $Version, '--packDir', $files, '--packTitle', 'Beisl',
        '--packAuthors', 'Beisl', '--outputDir', $Output, '--runtime', "$name-x64", '--channel', $name
    Push-Location $PSScriptRoot
    try {
        if ($windows) {
            dotnet vpk pack @options --mainExe Beisl.exe --icon src/App.Host.Windows/app.ico --framework webview2 --shortcuts StartMenuRoot
        }
        else {
            dotnet vpk '[linux]' pack @options --mainExe Beisl --icon src/App.Host.Linux/icon.png --categories 'Network;IRCClient;'
        }
    }
    finally { Pop-Location }
}
if ($Publish) {
    $env:VPK_TOKEN = gh auth token
    Push-Location $PSScriptRoot
    try {
        # Erst als Entwurf sammeln, damit nie ein halbes Release öffentlich ist.
        $last = $Platform[-1]
        foreach ($name in $Platform) {
            $step = $name -eq $last ? @('--publish') : @()
            dotnet vpk upload github --outputDir $Output --channel $name --repoUrl $UpdateUrl --tag "v$Version" --releaseName $Version --merge @step
        }
    }
    finally { Pop-Location; Remove-Item Env:VPK_TOKEN }
}
Get-ChildItem $Output -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
