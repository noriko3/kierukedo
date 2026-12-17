$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
    if (!(Test-Path "$fx\csc.exe")) { $fx = "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319" }
    $tempRoot = (Resolve-Path -LiteralPath $env:TEMP).ProviderPath
    $stage = Join-Path $tempRoot ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        $exe = Join-Path $stage 'kierukedo.exe'
        & "$fx\csc.exe" /nologo /target:winexe /win32icon:kierukedo.ico "/out:$exe" `
            "/reference:$fx\WPF\UIAutomationClient.dll" "/reference:$fx\WPF\UIAutomationTypes.dll" `
            "/reference:$fx\WPF\WindowsBase.dll" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll kierukedo.cs
        if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

        $guide = (Get-Content -LiteralPath README.md -Raw -Encoding UTF8).Split([string[]]@('<!-- source-only -->'), [StringSplitOptions]::None)[0]
        $guide = $guide.Replace('**','').Replace('`','').Replace('[MIT License](LICENSE)','MIT License (LICENSE)')
        $guide = ($guide.TrimEnd() -replace '\r\n?|\n', "`r`n") + "`r`n"
        [IO.File]::WriteAllText((Join-Path $stage 'README.txt'), $guide, [Text.UTF8Encoding]::new($true))
        Copy-Item -LiteralPath LICENSE -Destination $stage
        New-Item -ItemType Directory -Path bin -Force | Out-Null
        Compress-Archive -LiteralPath $exe,(Join-Path $stage 'README.txt'),(Join-Path $stage 'LICENSE') -DestinationPath bin/kierukedo.zip -Force
        Get-FileHash -LiteralPath bin/kierukedo.zip -Algorithm SHA256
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
