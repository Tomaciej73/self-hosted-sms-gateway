#requires -Version 7.4
param([Parameter(Mandatory)][string]$KoleoWatchRoot, [switch]$BrowserCheck)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$checkout = (Resolve-Path -LiteralPath $KoleoWatchRoot).Path
$webProject = Join-Path $root 'src/SmsGateway.Web'
$assembly = Join-Path $webProject 'bin/Debug/net10.0/SmsGateway.Web.dll'
$dotnet = (Get-Command dotnet).Source
$node = (Get-Command node).Source
Push-Location -LiteralPath $root
try {
    & $dotnet build $webProject
    if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
}
finally { Pop-Location }

$fixture = [IO.Directory]::CreateTempSubdirectory('sms-gateway-koleo-qa-')
$process = $null
$saved = @{}
$rsa = [Security.Cryptography.RSA]::Create(2048)
try {
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=localhost', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $names = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('localhost')
    $names.AddIpAddress([Net.IPAddress]::Loopback)
    $request.CertificateExtensions.Add($names.Build())
    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddHours(1))
    try {
        $pfx = Join-Path $fixture.FullName 'fixture.pfx'
        $pem = Join-Path $fixture.FullName 'fixture.pem'
        $pfxPassword = [Guid]::NewGuid().ToString('N')
        [IO.File]::WriteAllBytes($pfx, $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $pfxPassword))
        [IO.File]::WriteAllText($pem, $cert.ExportCertificatePem())
    }
    finally { $cert.Dispose() }

    $admin = 'koleowatch-fixture'
    $password = 'Aa1!' + [Guid]::NewGuid().ToString('N')
    $settings = @{
        ASPNETCORE_ENVIRONMENT = 'Development'
        DOTNET_ENVIRONMENT = 'Development'
        ASPNETCORE_URLS = 'https://127.0.0.1:0'
        Kestrel__Certificates__Default__Path = $pfx
        Kestrel__Certificates__Default__Password = $pfxPassword
        Gateway__DataDirectory = (Join-Path $fixture.FullName 'db')
        Gateway__KeyDirectory = (Join-Path $fixture.FullName 'keys')
        Gateway__BackupDirectory = (Join-Path $fixture.FullName 'backups')
        Gateway__SecretsDirectory = (Join-Path $fixture.FullName 'secrets')
        Gateway__Bootstrap__UserName = $admin
        Gateway__Bootstrap__Password = $password
        Gateway__AllowLiveProviders = 'false'
        Gateway__Smsik__ContractApproved = 'false'
        Gateway__ApplyMigrationsOnStartup = 'true'
        Gateway__WorkerEnabled = 'true'
        Gateway__Defaults__SendingEnabled = 'true'
        Gateway__Defaults__DryRun = 'true'
        Gateway__WorkerPollSeconds = '1'
        Gateway__PollStatusSeconds = '1'
        KOLEOWATCH_ROOT = $checkout
        GATEWAY_TEST_ADMIN = $admin
        GATEWAY_TEST_PASSWORD = $password
        GATEWAY_TEST_URL = ''
        NODE_EXTRA_CA_CERTS = $pem
    }
    foreach ($entry in $settings.GetEnumerator()) {
        $saved[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }

    Push-Location -LiteralPath $webProject
    try {
        & $dotnet $assembly --bootstrap-admin
        if ($LASTEXITCODE -ne 0) { throw 'Fixture administrator could not be created.' }
    }
    finally { Pop-Location }
    [Environment]::SetEnvironmentVariable('Gateway__Bootstrap__Password', $null)

    $output = Join-Path $fixture.FullName 'server.log'
    $process = Start-Process -FilePath $dotnet -ArgumentList @('bin/Debug/net10.0/SmsGateway.Web.dll') `
        -WorkingDirectory $webProject -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput $output -RedirectStandardError (Join-Path $fixture.FullName 'error.log')
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(25)
    $url = $null
    while ([DateTimeOffset]::UtcNow -lt $deadline -and !$process.HasExited) {
        $line = Get-Content -LiteralPath $output -ErrorAction SilentlyContinue |
            Select-String 'Now listening on: (https://127\.0\.0\.1:[0-9]+)' | Select-Object -First 1
        if ($line) {
            $url = $line.Matches[0].Groups[1].Value
            break
        }
        Start-Sleep -Milliseconds 250
    }
    if (!$url) { throw 'The local HTTPS fixture did not start.' }
    $env:GATEWAY_TEST_URL = $url
    & $node --experimental-transform-types (Join-Path $PSScriptRoot 'smoke.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'KoleoWatch fixture failed.' }
    if ($BrowserCheck) {
        & $node (Join-Path $PSScriptRoot 'panel.mjs')
        if ($LASTEXITCODE -ne 0) { throw 'Browser fixture failed.' }
    }
}
finally {
    if ($process -and !$process.HasExited) {
        Stop-Process -InputObject $process
        $process.WaitForExit()
    }
    $rsa.Dispose()
    foreach ($entry in $saved.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
    $temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    $target = [IO.Path]::GetFullPath($fixture.FullName)
    if ($target.StartsWith($temporaryRoot, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($target).StartsWith('sms-gateway-koleo-qa-', [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
