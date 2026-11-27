[CmdletBinding()]
param(
    [string]$ReleaseDirectory = 'BOCCHI/bin/Release_CN',
    [Parameter(Mandatory)][string]$OutputZip
)
$ErrorActionPreference = 'Stop'
$release = (Resolve-Path -LiteralPath $ReleaseDirectory).Path
$m = Get-Content -LiteralPath (Join-Path $release 'BOCCHI.json') -Raw | ConvertFrom-Json
$dllPath = Join-Path $release 'BOCCHI.dll'
$assembly = [Reflection.AssemblyName]::GetAssemblyName($dllPath)
$expectedUrl = 'https://raw.githubusercontent.com/WayneXXDD/BOCCHI/plugin-repo/plugins/BOCCHI/latest.zip'
if ($assembly.Name -cne 'BOCCHI' -or $m.InternalName -cne 'BOCCHI' -or
    $assembly.Version.ToString() -ne $m.AssemblyVersion -or [int]$m.DalamudApiLevel -ne 15) {
    throw 'Package assembly/manifest identity mismatch.'
}
if ($m.DownloadLinkInstall -cne $expectedUrl -or $m.DownloadLinkUpdate -cne $expectedUrl -or $m.IsTestingExclusive) {
    throw 'Expected the Wayne stable package URLs.'
}
Copy-Item -LiteralPath LICENSE.md,README.md -Destination $release -Force
$expected = @(Get-ChildItem -LiteralPath $release -File -Recurse | ForEach-Object {
    [IO.Path]::GetRelativePath($release, $_.FullName).Replace('\','/')
} | Sort-Object)
if ('Dalamud.dll' -in $expected -or 'Newtonsoft.Json.dll' -in $expected -or 'FFXIVClientStructs.dll' -in $expected) {
    throw 'Do not bundle the game host assemblies.'
}
foreach ($name in @('BOCCHI.dll','BOCCHI.json','BOCCHI.deps.json','icon.png','ECommons.dll','Ocelot.dll','LICENSE.md','README.md')) {
    if ($name -cnotin $expected) { throw "Missing package dependency: $name" }
}
foreach ($prefix in @('assets/','Data/','Translations/en/','Translations/zh/')) {
    if (@($expected | Where-Object { $_.StartsWith($prefix,[StringComparison]::Ordinal) }).Count -eq 0) { throw "Missing package assets: $prefix" }
}
$zipPath = [IO.Path]::GetFullPath($OutputZip)
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($release,$zipPath,[IO.Compression.CompressionLevel]::Optimal,$false)
$archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $names = @($archive.Entries | Where-Object { $_.Name } | ForEach-Object { $_.FullName.Replace('\','/') } | Sort-Object)
    if (($names -join ',') -cne ($expected -join ',')) { throw 'ZIP differs from the full Release_CN output.' }
    $manifestReader = [IO.StreamReader]::new($archive.GetEntry('BOCCHI.json').Open())
    try { $packed = $manifestReader.ReadToEnd() | ConvertFrom-Json } finally { $manifestReader.Dispose() }
    if ($packed.InternalName -cne $m.InternalName -or $packed.AssemblyVersion -ne $m.AssemblyVersion) { throw 'ZIP manifest mismatch.' }
    $dllStream = $archive.GetEntry('BOCCHI.dll').Open()
    try { $packedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($dllStream)) } finally { $dllStream.Dispose() }
    $builtHash = (Get-FileHash -LiteralPath $dllPath -Algorithm SHA256).Hash
    if ($packedHash -cne $builtHash) { throw 'ZIP DLL differs from Release_CN.' }
} finally { $archive.Dispose() }
Write-Host "Verified BOCCHI $($m.AssemblyVersion); $($expected.Count) files; DLL SHA256 $builtHash"
Write-Host "Package SHA256 $((Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash)"
