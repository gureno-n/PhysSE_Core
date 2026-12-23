[CmdletBinding()]
param(
    [switch]$Rollback
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$runtime = Join-Path $root 'Runtime'
$releases = Join-Path $runtime 'releases'
$manifest = Join-Path $runtime 'current.json'
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Invoke-DotNet {
    param([string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

function Test-Release {
    param([string]$ReleaseId)

    if ($ReleaseId -cnotmatch '^[0-9a-fA-F]{32}$') {
        throw 'Invalid release ID.'
    }

    $directory = Join-Path $releases $ReleaseId
    $dll = Join-Path $directory 'PhysSE.McpServer.dll'
    if (-not [System.IO.File]::Exists($dll)) {
        throw "Missing server DLL: $dll"
    }

    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = 'dotnet'
    $info.Arguments = '"' + $dll + '"'
    $info.WorkingDirectory = $directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = $utf8

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    $started = $false
    $timer = [System.Diagnostics.Stopwatch]::StartNew()

    try {
        $started = $process.Start()
        if (-not $started) {
            throw 'Failed to start MCP server.'
        }

        $writer = New-Object System.IO.StreamWriter($process.StandardInput.BaseStream, $utf8)
        $writer.NewLine = "`n"
        $writer.AutoFlush = $true

        $requests = @(
            @{
                jsonrpc = '2.0'
                id = 1
                method = 'initialize'
                params = @{
                    protocolVersion = '2025-06-18'
                    capabilities = @{}
                    clientInfo = @{ name = 'PhysSE.Update'; version = '1.0' }
                }
            }
            @{ jsonrpc = '2.0'; method = 'notifications/initialized' }
            @{ jsonrpc = '2.0'; id = 2; method = 'tools/list'; params = @{} }
            @{ jsonrpc = '2.0'; id = 3; method = 'ping'; params = @{} }
        )

        foreach ($request in $requests) {
            $json = ConvertTo-Json -InputObject $request -Depth 10 -Compress
            $write = $writer.WriteLineAsync($json)
            $remaining = 15000 - $timer.ElapsedMilliseconds
            if ($remaining -le 0 -or -not $write.Wait([int]$remaining)) {
                throw 'MCP smoke test timed out.'
            }

            if (-not $request.ContainsKey('id')) {
                continue
            }

            while ($true) {
                $remaining = 15000 - $timer.ElapsedMilliseconds
                if ($remaining -le 0) {
                    throw 'MCP smoke test timed out.'
                }

                $read = $process.StandardOutput.ReadLineAsync()
                if (-not $read.Wait([int]$remaining)) {
                    throw 'MCP smoke test timed out.'
                }

                $line = $read.GetAwaiter().GetResult()
                if ($null -eq $line) {
                    throw 'MCP server closed stdout unexpectedly.'
                }

                $response = ConvertFrom-Json -InputObject $line
                if ($null -eq $response -or $response.jsonrpc -cne '2.0') {
                    throw 'Invalid JSON-RPC response.'
                }

                $names = $response.PSObject.Properties.Name
                if ($names -cnotcontains 'id') {
                    if ($names -ccontains 'method') {
                        continue
                    }
                    throw 'Missing JSON-RPC response ID.'
                }

                if (($response.id -isnot [int] -and $response.id -isnot [long]) -or
                    $response.id -ne $request.id) {
                    throw "Unexpected response ID for $($request.method)."
                }

                if ($names -ccontains 'error') {
                    throw "MCP $($request.method) failed: $line"
                }
                if ($names -cnotcontains 'result' -or
                    $response.result -isnot [PSCustomObject]) {
                    throw "Invalid result for $($request.method)."
                }

                if ($request.method -eq 'initialize') {
                    if ([string]::IsNullOrWhiteSpace($response.result.protocolVersion)) {
                        throw 'Missing MCP protocol version.'
                    }
                }

                if ($request.method -eq 'tools/list') {
                    $tools = $response.result.tools
                    if ($tools -isnot [array] -or $tools.Count -eq 0) {
                        throw 'MCP tools/list returned no tools.'
                    }
                }

                break
            }
        }
    }
    finally {
        try {
            if ($started -and -not $process.HasExited) {
                try {
                    $process.StandardInput.Close()
                }
                finally {
                    if (-not $process.WaitForExit(1000)) {
                        $process.Kill()
                        [void]$process.WaitForExit(1000)
                    }
                }
            }
        }
        finally {
            $process.Dispose()
        }
    }
}

[void][System.IO.Directory]::CreateDirectory($runtime)
$lock = [System.IO.File]::Open(
    (Join-Path $runtime 'update.lock'),
    [System.IO.FileMode]::OpenOrCreate,
    [System.IO.FileAccess]::ReadWrite,
    [System.IO.FileShare]::None
)

try {
    $oldCurrent = $null
    $state = $null
    $exists = [System.IO.File]::Exists($manifest)

    if ($exists) {
        $state = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($manifest, $utf8))
        $oldCurrent = $state.current
        if ($oldCurrent -isnot [string] -or $oldCurrent -cnotmatch '^[0-9a-fA-F]{32}$') {
            throw 'Invalid current release ID.'
        }
    }

    if ($Rollback) {
        if ($null -eq $state -or -not $state.previous) {
            throw 'No previous release available.'
        }
        $target = $state.previous
        if ($target -isnot [string] -or $target -cnotmatch '^[0-9a-fA-F]{32}$') {
            throw 'Invalid previous release ID.'
        }
    }
    else {
        $target = [Guid]::NewGuid().ToString('N')
        $output = Join-Path $releases $target

        Push-Location -LiteralPath $root
        try {
            Invoke-DotNet -Arguments @(
                'build', 'PhysSE.sln', '-c', 'Release', '-m:1',
                '--artifacts-path', 'artifacts/relay'
            )
            Invoke-DotNet -Arguments @(
                'publish', 'src/PhysSE.McpServer', '-c', 'Release',
                '--artifacts-path', 'artifacts/relay', '-m:1', '--no-build', '-o', $output
            )
        }
        finally {
            Pop-Location
        }
    }

    Test-Release -ReleaseId $target

    $next = [ordered]@{
        current = $target
        previous = $oldCurrent
    }
    $json = ConvertTo-Json -InputObject $next -Compress
    $temp = Join-Path $runtime ('current.' + [Guid]::NewGuid().ToString('N') + '.tmp')
    [System.IO.File]::WriteAllText($temp, $json, $utf8)

    if ($exists) {
        [System.IO.File]::Replace($temp, $manifest, ($temp + '.bak'))
    }
    else {
        [System.IO.File]::Move($temp, $manifest)
    }

    Write-Output "Active MCP release: $target"
}
finally {
    $lock.Dispose()
}
