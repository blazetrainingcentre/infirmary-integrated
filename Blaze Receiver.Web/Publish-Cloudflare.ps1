param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$cloudflarePublic = [IO.Path]::GetFullPath((Join-Path $repositoryRoot "Blaze Receiver.Cloudflare\public"))
$expectedPublic = [IO.Path]::GetFullPath((Join-Path $repositoryRoot "Blaze Receiver.Cloudflare\public"))

if ($cloudflarePublic -ne $expectedPublic) {
    throw "Refusing to clean an unexpected publish directory: $cloudflarePublic"
}

$temporaryPublish = Join-Path ([IO.Path]::GetTempPath()) ("blaze-receiver-publish-" + [Guid]::NewGuid().ToString("N"))

try {
    New-Item -ItemType Directory -Path $temporaryPublish | Out-Null
    dotnet publish (Join-Path $PSScriptRoot "BlazeReceiver.csproj") -c $Configuration -o $temporaryPublish -p:RunAOTCompilation=true
    if ($LASTEXITCODE -ne 0) {
        throw "Blaze Receiver publish failed."
    }

    $publishedWebRoot = Join-Path $temporaryPublish "wwwroot"
    if (-not (Test-Path -LiteralPath (Join-Path $publishedWebRoot "index.html"))) {
        throw "Published web root is missing index.html."
    }

    New-Item -ItemType Directory -Force -Path $cloudflarePublic | Out-Null
    Get-ChildItem -LiteralPath $cloudflarePublic -Force | Remove-Item -Recurse -Force
    Copy-Item -Path (Join-Path $publishedWebRoot "*") -Destination $cloudflarePublic -Recurse -Force
    Write-Host "Cloudflare output refreshed at $cloudflarePublic"
}
finally {
    if (Test-Path -LiteralPath $temporaryPublish) {
        Remove-Item -LiteralPath $temporaryPublish -Recurse -Force
    }
}
