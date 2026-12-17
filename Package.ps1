param(
    [ValidatePattern('\A[vV]?[0-9]+\.[0-9]+\.[0-9]+\z')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (!$PSBoundParameters.ContainsKey('Version')) {
        if (!(Get-Command git -CommandType Application -ErrorAction SilentlyContinue) -or
            !(Test-Path -LiteralPath (Join-Path $PSScriptRoot '.git'))) {
            throw 'Run from a Git checkout or specify -Version 0.0.1.'
        }
        $tags = @(git tag --points-at HEAD | Where-Object { $_ -cmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' })
        if ($LASTEXITCODE -ne 0 -or $tags.Count -ne 1) {
            throw 'Expected exactly one vX.Y.Z tag on HEAD. Use -Version to specify a version.'
        }
        $Version = $tags[0]
    }
    $Version = $Version -replace '^v', ''
    $zipName = "kierukedo-v$Version-windows.zip"

    $fx = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
    if (!(Test-Path "$fx\csc.exe")) { $fx = "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319" }
    # Stage on the target volume so the final rename or replacement is atomic.
    $bin = (New-Item -ItemType Directory -Path bin -Force).FullName
    $destination = Join-Path $bin $zipName
    $stage = Join-Path $bin ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        $exe = Join-Path $stage 'kierukedo.exe'
        & "$fx\csc.exe" /nologo /target:winexe /win32icon:kierukedo.ico "/out:$exe" `
            "/reference:$fx\WPF\UIAutomationClient.dll" "/reference:$fx\WPF\UIAutomationTypes.dll" `
            "/reference:$fx\WPF\WindowsBase.dll" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll kierukedo.cs
        if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

        $guide = (Get-Content -LiteralPath README.md -Raw -Encoding UTF8).Split([string[]]@('<!-- source-only -->'), [StringSplitOptions]::None)[0]
        $guide = $guide.Replace('**','').Replace('`','').Replace('kierukedo-v0.0.1-windows.zip', $zipName)
        $guide = $guide -replace '\[([^\]]+)\]\(([^)]+)\)', '$1 ($2)'
        $guide = ($guide.TrimEnd() -replace '\r\n?|\n', "`r`n") + "`r`n"
        [IO.File]::WriteAllText((Join-Path $stage 'README.txt'), $guide, [Text.UTF8Encoding]::new($true))
        Copy-Item -LiteralPath LICENSE -Destination $stage
        $archive = Join-Path $stage $zipName
        Compress-Archive -LiteralPath $exe,(Join-Path $stage 'README.txt'),(Join-Path $stage 'LICENSE') -DestinationPath $archive
        if ([IO.File]::Exists($destination)) {
            [IO.File]::Replace($archive, $destination, (Join-Path $stage 'previous.zip'))
        } else {
            [IO.File]::Move($archive, $destination)
        }
        Get-FileHash -LiteralPath $destination -Algorithm SHA256
    } finally {
        try {
            # Remove only the unique directory created by this invocation.
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop
        } catch {
            Write-Warning "Could not clean up '$stage': $_" -WarningAction Continue
        }
    }
} finally {
    Pop-Location
}
