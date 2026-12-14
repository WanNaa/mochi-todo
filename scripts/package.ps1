[CmdletBinding()]
param(
    [string] $Tag,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'MoChi Todo\MoChi Todo.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version' }
if ($Tag -and $Tag -cne "v$version") { throw "Tag $Tag does not match v$version" }
$stem = "MoChi-Todo-$version-win-x64"
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$zip = Join-Path $OutputDirectory "$stem.zip"
if (Test-Path -LiteralPath $zip) { throw "Package already exists at $zip. Choose another output directory." }
$temp = Join-Path ([IO.Path]::GetTempPath()) ("mochi-package-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $temp
try {
    $stage = Join-Path $temp 'stage'
    $null = New-Item -ItemType Directory -Path "$stage\licenses"
    dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o "$temp\publish"
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    $exe = Get-Item -LiteralPath "$temp\publish\MoChi Todo.exe"
    if ($exe.VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw 'Unexpected executable version' }
    Copy-Item -LiteralPath $exe.FullName -Destination $stage
    Copy-Item -LiteralPath "$root\MoChi Todo\使用说明.md" -Destination $stage
    Copy-Item -LiteralPath "$root\licenses\QRCoder-MIT.txt","$root\licenses\Windows-Notifications-MIT.md","$root\MoChi Todo\Fonts\OFL.txt" -Destination "$stage\licenses"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    $package = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        if ($package.Entries.Count -ne 5 -or $null -eq $package.GetEntry('MoChi Todo.exe')) { throw 'Unexpected ZIP contents' }
    } finally { $package.Dispose() }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $stem.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Write-Output "$hash  $zip"
} finally {
    $dir = Get-Item -LiteralPath $temp
    if ($dir.FullName -eq [IO.Path]::GetFullPath($temp) -and $dir.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd('\') -and $dir.Name -match '^mochi-package-[0-9a-f]{32}$' -and !$dir.LinkType) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
