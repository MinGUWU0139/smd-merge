$ErrorActionPreference = 'Stop'

# Large embedded resources are stored as 4 MiB chunks so they can be kept in
# ordinary Git objects. Rebuild the original .gz files before compiling.
$resDir = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Resources'))
$expected = @{
    'smd_vrf.exe.gz'      = '9D62093A9F89992CBBC54DBF5523FBFE928D0D78BCB7E665C7FCFF74A9F5318A'
    'smd_viewer3d.exe.gz' = 'F59AF0F2CD31A46DC8CB52278EECA4447722333EC3FAB0E34EC700CA1D61A2BD'
}

foreach ($name in $expected.Keys) {
    $parts = @(Get-ChildItem -LiteralPath $resDir -File -Filter "$name.part*" | Sort-Object Name)
    if ($parts.Count -eq 0) {
        throw "Missing chunks for $name"
    }
    $partNumbers = @($parts | ForEach-Object { [int]($_.Name.Substring($name.Length + 5)) })
    for ($i = 0; $i -lt $partNumbers.Count; $i++) {
        if ($partNumbers[$i] -ne $i + 1) { throw "Chunk sequence broken for $name" }
    }
    $target = Join-Path $resDir $name
    $out = [IO.File]::Open($target, [IO.FileMode]::Create, [IO.FileAccess]::Write)
    try {
        foreach ($part in $parts) {
            $bytes = [IO.File]::ReadAllBytes($part.FullName)
            $out.Write($bytes, 0, $bytes.Length)
        }
    } finally {
        $out.Dispose()
    }
    $hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    if ($hash -ne $expected[$name]) {
        Remove-Item -LiteralPath $target -Force
        throw "Hash mismatch after reassembling $name"
    }
    Write-Host "OK $name  $hash"
}
