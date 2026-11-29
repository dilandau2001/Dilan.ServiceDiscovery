<#
.SYNOPSIS
    Creates a self-signed server certificate for the discovery server (gRPC and web).
.DESCRIPTION
    Creates the certificate in CurrentUser\My (no administrator needed) and exports it to a pfx file,
    which is the one used when UseCertificateFile = true and the one mounted in Docker.
    The key uses a classic CryptoAPI provider so it can also be exported on .NET Framework.
    Clients connect by name or ip, so every name/ip they use must be listed in the certificate.
.PARAMETER Trust
    Also adds the certificate to the current user trusted roots, so browsers and clients
    with AllowInvalidCertificates = false accept it. Windows asks for confirmation.
.EXAMPLE
    .\scripts\New-ServiceDiscoveryCertificate.ps1 -Password (Read-Host -AsSecureString) -Trust
#>
param(
    [Parameter(Mandatory)] [securestring] $Password,
    [string] $Name = "dilan.ServiceDiscovery",
    [string] $PfxPath = (Join-Path $PSScriptRoot "..\Src\BlazorServer\dilan.serviceDiscovery.pfx"),
    [string[]] $ExtraDnsNames = @(),
    [string[]] $ExtraIpAddresses = @(),
    [int] $Years = 5,
    [switch] $Trust
)

$ErrorActionPreference = "Stop"

$dnsNames = @($Name, "localhost", $env:COMPUTERNAME) + $ExtraDnsNames | Select-Object -Unique
$localIps = Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike "169.254.*" } | ForEach-Object { $_.IPAddress }
$ips = @("127.0.0.1") + $localIps + $ExtraIpAddresses | Select-Object -Unique

$san = (@($dnsNames | ForEach-Object { "DNS=$_" }) + @($ips | ForEach-Object { "IPAddress=$_" })) -join "&"

$cert = New-SelfSignedCertificate `
    -Type Custom `
    -Subject "CN=$Name" `
    -FriendlyName $Name `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -Provider "Microsoft Enhanced RSA and AES Cryptographic Provider" `
    -KeySpec KeyExchange `
    -KeyExportPolicy Exportable `
    -KeyUsage DigitalSignature, KeyEncipherment, CertSign `
    -TextExtension @("2.5.29.17={text}$san", "2.5.29.37={text}1.3.6.1.5.5.7.3.1", "2.5.29.19={text}CA=true") `
    -NotAfter (Get-Date).AddYears($Years) `
    -CertStoreLocation "Cert:\CurrentUser\My"

$cert | Export-PfxCertificate -FilePath $PfxPath -Password $Password | Out-Null

if ($Trust) {
    $cerPath = Join-Path ([IO.Path]::GetTempPath()) "$Name.cer"
    $cert | Export-Certificate -FilePath $cerPath | Out-Null
    Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\CurrentUser\Root" | Out-Null
    Remove-Item $cerPath
}

Write-Host "Certificate $($cert.Thumbprint) created."
Write-Host "  Names : $($dnsNames -join ', '), $($ips -join ', ')"
Write-Host "  Pfx   : $((Resolve-Path $PfxPath).Path)"
Write-Host "Keep the password out of the sources: dotnet user-secrets (UseCertificateFilePassword), or CERT_PASSWORD in .env for Docker. Rebuild so the new pfx is copied to bin."
