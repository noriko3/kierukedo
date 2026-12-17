$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
    if (!(Test-Path "$fx\csc.exe")) { $fx = "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319" }
    $stage = Join-Path $env:TEMP ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        $exe = Join-Path $stage 'kierukedo.exe'
        & "$fx\csc.exe" /nologo /target:winexe /win32icon:kierukedo.ico "/out:$exe" `
            "/reference:$fx\WPF\UIAutomationClient.dll" "/reference:$fx\WPF\UIAutomationTypes.dll" `
            "/reference:$fx\WPF\WindowsBase.dll" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll kierukedo.cs
        if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

        $guide = (Get-Content -LiteralPath README.md -Raw -Encoding UTF8).Split([string[]]@('<!-- source-only -->'), [StringSplitOptions]::None)[0]
        $guide = $guide.Replace('**','').Replace('`','').Replace('[MIT License](LICENSE)','MIT License (LICENSE)')
        Set-Content -LiteralPath (Join-Path $stage 'README.txt') -Value $guide.TrimEnd() -Encoding UTF8
        Copy-Item -LiteralPath LICENSE -Destination $stage
        New-Item -ItemType Directory -Path bin -Force | Out-Null
        Compress-Archive -LiteralPath $exe,(Join-Path $stage 'README.txt'),(Join-Path $stage 'LICENSE') -DestinationPath bin/kierukedo.zip -Force
        Get-FileHash -LiteralPath bin/kierukedo.zip -Algorithm SHA256
    } finally {
        foreach ($name in 'kierukedo.exe','README.txt','LICENSE') {
            $file = Join-Path $stage $name
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
        }
        [IO.Directory]::Delete($stage)
    }
} finally {
    Pop-Location
}
