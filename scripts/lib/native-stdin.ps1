<#
    Runs a native command with EXACT bytes on its standard input (Item 12, S5b).

    WHY NOT A POWERSHELL PIPE. `$text | & docker ...` re-encodes through $OutputEncoding (ASCII by
    default in Windows PowerShell 5.1, so every non-ASCII byte becomes '?'), and a redirected
    Process.StandardInput on a UTF-8 console emits a BOM the moment the process starts - psql then
    reads "U+FEFF--" and the first comment is no longer a comment. Operator SQL must reach psql
    byte-for-byte, and the committed grant script must reach it UNMODIFIED.

    HOW. Console.InputEncoding is switched to BOM-less UTF-8 only for the instant the process is
    created (the stdin writer captures it then), and the payload is written to the BASE stream.

    SECRETS. Anything secret belongs in -StdinBytes or -Environment, never in -ArgumentList: a
    command line is readable by every local process. -Environment entries are set on THIS child only,
    never on the calling process.
#>

function ConvertTo-NativeArgumentString {
    param([string[]]$ArgumentList)
    $quoted = foreach ($a in $ArgumentList) {
        if ($a -eq '') { '""' }
        elseif ($a -notmatch '[\s"]') { $a }
        else { '"' + ($a -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"' }
    }
    return ($quoted -join ' ')
}

function Invoke-NativeWithStdin {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [byte[]]$StdinBytes = [byte[]]::new(0),
        [hashtable]$Environment = @{},
        [string]$WorkingDirectory
    )

    # A .ps1 stand-in (tests) is run through Windows PowerShell with the same arguments. -Command with
    # every argument single-quoted, not -File: -File would try to bind "-e", "-U", ... as parameters
    # of a script that has none, instead of passing them through as strings.
    if ($FilePath -like '*.ps1') {
        $q = { param($s) "'" + ($s -replace "'", "''") + "'" }
        $cmd = '& ' + (& $q $FilePath) + ' ' + (($ArgumentList | ForEach-Object { & $q $_ }) -join ' ') + '; exit $LASTEXITCODE'
        $ArgumentList = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', $cmd)
        $FilePath = 'powershell.exe'
    }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ConvertTo-NativeArgumentString -ArgumentList $ArgumentList
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    if ($WorkingDirectory) { $psi.WorkingDirectory = $WorkingDirectory }
    foreach ($k in $Environment.Keys) { $psi.EnvironmentVariables[$k] = [string]$Environment[$k] }

    $previous = [Console]::InputEncoding
    try {
        try { [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
        $p = [System.Diagnostics.Process]::Start($psi)
    }
    finally {
        try { [Console]::InputEncoding = $previous } catch { }
        foreach ($k in @($Environment.Keys)) { $psi.EnvironmentVariables.Remove($k) }
    }

    $stdoutTask = $p.StandardOutput.ReadToEndAsync()
    $stderrTask = $p.StandardError.ReadToEndAsync()
    $stdin = $p.StandardInput.BaseStream
    try {
        if ($StdinBytes.Length -gt 0) { $stdin.Write($StdinBytes, 0, $StdinBytes.Length) }
        $stdin.Flush()
    }
    catch { }
    finally { try { $stdin.Close() } catch { } }
    $p.WaitForExit()

    return [pscustomobject]@{
        ExitCode = $p.ExitCode
        StdOut   = $stdoutTask.Result
        StdErr   = $stderrTask.Result
    }
}
