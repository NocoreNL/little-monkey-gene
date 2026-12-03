<#
.SYNOPSIS
    Fails unless every package in a folder is signed and every LittleMonkeyGene DLL inside it carries a valid Authenticode signature.
.PARAMETER Path
    Folder with the .nupkg files to check. Symbol packages (.snupkg) are skipped.
#>
param(
    [Parameter(Mandatory = $true)]
    [string] $Path
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$packages = Get-ChildItem -Path $Path -Filter '*.nupkg' -File | Where-Object { $_.Extension -eq '.nupkg' }
if ($packages.Count -eq 0) {
    Write-Error "No packages found in $Path"
}

$failures = [System.Collections.Generic.List[string]]::new()

foreach ($package in $packages) {
    dotnet nuget verify --all $package.FullName
    if ($LASTEXITCODE -ne 0) {
        $failures.Add("$($package.Name): package signature does not verify")
    }

    $extracted = Join-Path ([System.IO.Path]::GetTempPath()) ([System.Guid]::NewGuid().ToString())
    [System.IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, $extracted)
    try {
        $dlls = Get-ChildItem -Path $extracted -Recurse -File -Filter 'LittleMonkeyGene.*.dll'
        if ($dlls.Count -eq 0) {
            $failures.Add("$($package.Name): no LittleMonkeyGene DLL found")
        }

        foreach ($dll in $dlls) {
            $relative = [System.IO.Path]::GetRelativePath($extracted, $dll.FullName)
            $signature = Get-AuthenticodeSignature -FilePath $dll.FullName
            if ($signature.Status -ne 'Valid') {
                $failures.Add("$($package.Name): $relative is not validly signed ($($signature.Status))")
            }
            else {
                Write-Host "$($package.Name): $relative signed by $($signature.SignerCertificate.Subject)"
            }
        }
    }
    finally {
        Remove-Item -Path $extracted -Recurse -Force
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "::error::$_" }
    exit 1
}

Write-Host 'All packages and LittleMonkeyGene DLLs are signed.'
