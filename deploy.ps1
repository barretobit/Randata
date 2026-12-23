# Publishes the Randata API to MonsterASP.NET with Web Deploy, then checks that it answers.
#
# Double-click deploy.bat. The first run asks for the site name, the website address and the
# Web Deploy password. After a successful publish they are saved in deploy-settings.xml
# (git-ignored). The password in it is encrypted: only this Windows user on this computer can
# read it. Later runs ask nothing.
#
# Another website or a new password? Run: deploy.bat -NewSettings

param([switch]$NewSettings)

$ErrorActionPreference = 'Stop'
[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12

$projectPath = Join-Path $PSScriptRoot 'RandataApi\RandataApi.csproj'
$productionSettingsPath = Join-Path $PSScriptRoot 'RandataApi\appsettings.Production.json'
$deploySettingsPath = Join-Path $PSScriptRoot 'deploy-settings.xml'

function Read-DeploySettings {
    Write-Host 'Copy these values from the MonsterASP.NET control panel of the website.'

    $siteName = (Read-Host 'Site name (for example site12345)').Trim()
    if ($siteName -notmatch '^site\d+$') { throw "'$siteName' is not a site name. It looks like site12345." }

    $address = (Read-Host 'Website address (for example randata.runasp.net)').Trim().TrimEnd('/')
    if ($address -notmatch '^https?://') { $address = "https://$address" }

    $password = Read-Host 'Web Deploy password' -AsSecureString
    if ($password.Length -eq 0) { throw 'The Web Deploy password is empty.' }

    [pscustomobject]@{ SiteName = $siteName; Address = $address; Password = $password }
}

function Publish-Website($settings) {
    # MSBuild reads environment variables as properties: $(Password) is the Web Deploy password.
    # Passing it this way keeps it off the command line and needs no escaping.
    $env:Password = [System.Net.NetworkCredential]::new('', $settings.Password).Password
    try {
        dotnet publish $projectPath -c Release "-p:PublishProfile=MonsterASP" "-p:SiteName=$($settings.SiteName)" | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw 'Publish failed. Wrong site name or password? Run: deploy.bat -NewSettings'
        }
    }
    finally {
        Remove-Item Env:Password -ErrorAction SilentlyContinue
    }
}

function Test-Website($address) {
    Write-Host "Checking $address ..."
    $health = $null
    foreach ($attempt in 1..6) {
        try {
            $health = Invoke-RestMethod "$address/health" -TimeoutSec 30
            break
        }
        catch {
            $lastError = $_.Exception.Message
            Start-Sleep -Seconds 5
        }
    }
    if ($null -eq $health -or $health.status -ne 'ok') {
        Write-Warning "Published, but $address/health does not answer correctly. $lastError"
        return
    }
    Write-Host "The API runs: version $($health.version), commit $($health.commit)."

    try {
        $data = Invoke-RestMethod "$address/health/data" -TimeoutSec 60
        Write-Host "The prices are up to date: $($data.assets) assets, the newest price is of $($data.newest_date)."
    }
    catch {
        Write-Warning ("The API runs, but its prices are outdated or could not be loaded: see $address/health/data. " +
            'Is a script of the sql folder still to be run? ' +
            "GET /finance/admin/database/check finds out whether the database can be reached. $($_.Exception.Message)")
    }
}

# The server reads the database connection and the admin key from this git-ignored file.
if (-not (Test-Path $productionSettingsPath)) {
    throw 'RandataApi\appsettings.Production.json is missing. Copy appsettings.Example.json and fill in the values.'
}
if (Select-String -Path $productionSettingsPath -Pattern 'DATABASE_SERVER|DATABASE_PASSWORD|ADMIN_KEY' -CaseSensitive -Quiet) {
    throw 'Replace the example values in RandataApi\appsettings.Production.json first.'
}

$settings = $null
if (-not $NewSettings -and (Test-Path $deploySettingsPath)) {
    try {
        $settings = Import-Clixml $deploySettingsPath
        Write-Host "Publishing to $($settings.SiteName) with the saved settings."
    }
    catch {
        # Saved by another Windows user or on another computer: the password cannot be decrypted here.
        Write-Host 'The saved settings cannot be read here. Type them again.'
    }
}
$isNew = $null -eq $settings
if ($isNew) { $settings = Read-DeploySettings }

Publish-Website $settings

# Saved only after a successful publish, so mistyped values are never kept.
if ($isNew) {
    $settings | Export-Clixml $deploySettingsPath
    Write-Host 'Settings saved, the password encrypted for this Windows user.'
}

Test-Website $settings.Address
Write-Host "Done. Documentation: $($settings.Address)/docs"
