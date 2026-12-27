<#
Baut Installer, Android-APK und Update-Dateien nach releases/. Veröffentlicht nur mit -Publish.

  ./release.ps1 -Version 0.1.0 -UpdateUrl https://github.com/rinukkusu/beisl -Publish

UpdateUrl ist ein Webordner mit dem Inhalt von releases/ oder ein GitHub-Repo (https://github.com/name/repo).
Ohne UpdateUrl sucht die App nicht nach Updates. Alte Versionen in releases/ liegen lassen: Daraus
entstehen kleine Delta-Pakete.

-Publish lädt alles als öffentliches GitHub-Release hoch, angemeldet über gh.

Android braucht die Workload maui-android (ein eigenes .NET SDK in ~/Android/dotnet hat Vorrang) und einen eigenen Signaturschlüssel. Fehlt er, legt das Skript ihn an.
Den Schlüssel und die Passwortdatei daneben unbedingt sichern: Ohne sie nimmt kein Handy je wieder ein Update an.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$')][string]$Version,
    [string]$UpdateUrl = '',
    [ValidateSet('win', 'linux', 'android')][string[]]$Platform = @('win', 'linux', 'android'),
    [string]$Output = "$PSScriptRoot/releases",
    [string]$Keystore = "$HOME/Android/beisl-release.keystore",
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Unverschlüsselt könnte jemand unterwegs ein falsches Update unterschieben; die App lehnt es deshalb ab.
if ($UpdateUrl -and $UpdateUrl -notmatch '^https://|^http://(localhost|127\.0\.0\.1)[:/]') { throw 'UpdateUrl muss mit https:// beginnen.' }
if ($Publish -and $UpdateUrl -notmatch '^https://github\.com/[^/]+/[^/]+$') { throw '-Publish braucht -UpdateUrl https://github.com/name/repo.' }
# Darf nie "Beisl" heißen: Dort liegen die Nutzerdaten, und Velopack löscht seinen Ordner beim Deinstallieren.
$packId = 'BeislApp'

function Publish-Android {
    $parts = [int[]]($Version -replace '-.*').Split('.')
    if ($parts[1] -gt 99 -or $parts[2] -gt 99) { throw 'Für Android dürfen die hinteren Teile der Version höchstens 99 sein.' }
    $project = "$PSScriptRoot/src/App.Host.Android"
    $own = "$HOME/Android/dotnet/dotnet.exe"
    $dotnet = (Test-Path $own) ? $own : 'dotnet'
    if (-not (Test-Path $Keystore)) {
        $java = & $dotnet msbuild $project -getProperty:JavaSdkDirectory
        $keytool = $java ? "$java/bin/keytool" : 'keytool'
        New-Item -ItemType Directory -Force (Split-Path $Keystore) | Out-Null
        # Zweimal dasselbe: apksigner liest je eine Zeile für den Speicher und den Schlüssel.
        $password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
        Set-Content "$Keystore.password" $password, $password
        & $keytool -genkeypair -keystore $Keystore -storetype PKCS12 -alias beisl -keyalg RSA -keysize 4096 -validity 20000 -dname 'CN=Beisl' '-storepass:file' "$Keystore.password"
        Write-Warning "Neuer Signaturschlüssel: $Keystore. Bitte zusammen mit der Datei .password sichern."
    }
    $files = "$project/bin/publish"
    if (Test-Path $files) { Remove-Item $files -Recurse -Force }
    # Scheitert das Signieren, bliebe eine unsignierte Datei liegen, die der nächste Build für fertig hält.
    Get-ChildItem "$project/bin/Release" -Recurse -Filter '*-Signed.apk*' -ErrorAction Ignore | Remove-Item
    & $dotnet publish $project -c Release -r android-arm64 -o $files "-p:Version=$Version" "-p:UpdateUrl=$UpdateUrl" "-p:PathMap=$PSScriptRoot=/_" `
        "-p:ApplicationVersion=$($parts[0] * 10000 + $parts[1] * 100 + $parts[2])" -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$Keystore" `
        -p:AndroidSigningKeyAlias=beisl "-p:AndroidSigningStorePass=file:$Keystore.password" "-p:AndroidSigningKeyPass=file:$Keystore.password"
    New-Item -ItemType Directory -Force $Output | Out-Null
    Copy-Item "$files/io.github.rinukkusu.beisl-Signed.apk" "$Output/Beisl-android.apk"
}

dotnet tool restore --tool-manifest "$PSScriptRoot/dotnet-tools.json" | Out-Null
foreach ($name in $Platform) {
    if ($name -eq 'android') { Publish-Android; continue }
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
        foreach ($name in $Platform -ne 'android') {
            dotnet vpk upload github --outputDir $Output --channel $name --repoUrl $UpdateUrl --tag "v$Version" --releaseName $Version --merge
        }
        if ('android' -in $Platform) { gh release upload "v$Version" "$Output/Beisl-android.apk" --clobber --repo $UpdateUrl }
        gh release edit "v$Version" --draft=false --repo $UpdateUrl
    }
    finally { Pop-Location; Remove-Item Env:VPK_TOKEN }
}
Get-ChildItem $Output -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
