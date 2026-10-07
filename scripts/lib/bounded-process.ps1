<#
    Runs a child process with a WALL-CLOCK BOUND and a TRUSTWORTHY exit code (Build Order Step 13, S13-5).

    WHY THIS EXISTS. An S13-3 harness read ExitCode from a `Start-Process -PassThru` object without taking its Handle;
    Windows PowerShell then reports $null after exit, and `$null -ne 0` counted every mutant as "caught". This helper
    is the one way the S13-5 resolver tooling harnesses wait for a child:

      - the process is created with System.Diagnostics.Process.Start (the object owns its handle from creation, so
        ExitCode is always readable after exit);
      - a run that does not finish within -TimeoutSeconds is a FAILURE: the WHOLE process tree is killed
        (taskkill /T /F) and the result reports TimedOut = $true, ExitCode = 124;
      - an exit code that cannot be read is NEVER success: it is reported as -999 with Known = $false;
      - stdout / stderr are captured asynchronously (no pipe deadlock); secrets travel only in -Environment (set on this
        child only, never on the caller) - never in -ArgumentList.

    Success is exactly: Known -and -not TimedOut -and ExitCode -eq 0. Callers use Test-BoundedSuccess.
#>

function Invoke-BoundedProcess {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [hashtable]$Environment = @{},
        [string]$WorkingDirectory,
        [int]$TimeoutSeconds = 600
    )
    . (Join-Path $PSScriptRoot 'native-stdin.ps1')
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ConvertTo-NativeArgumentString -ArgumentList $ArgumentList
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardInput = $true
    $psi.CreateNoWindow = $true
    if ($WorkingDirectory) { $psi.WorkingDirectory = $WorkingDirectory }
    foreach ($k in $Environment.Keys) { $psi.EnvironmentVariables[$k] = [string]$Environment[$k] }

    $p = [System.Diagnostics.Process]::Start($psi)
    foreach ($k in @($Environment.Keys)) { $psi.EnvironmentVariables.Remove($k) }
    try { $p.StandardInput.Close() } catch { }
    $stdoutTask = $p.StandardOutput.ReadToEndAsync()
    $stderrTask = $p.StandardError.ReadToEndAsync()

    $timedOut = -not $p.WaitForExit([Math]::Max(1, $TimeoutSeconds) * 1000)
    if ($timedOut) {
        & taskkill.exe /PID $p.Id /T /F 2>&1 | Out-Null
        try { [void]$p.WaitForExit(15000) } catch { }
    }
    else {
        $p.WaitForExit()   # flushes the async readers
    }

    $code = $null
    try { $code = $p.ExitCode } catch { $code = $null }
    $known = ($code -is [int])
    if ($timedOut) { $code = 124 }
    elseif (-not $known) { $code = -999 }

    $out = ''; $err = ''
    try { if ($stdoutTask.Wait(5000)) { $out = $stdoutTask.Result } } catch { }
    try { if ($stderrTask.Wait(5000)) { $err = $stderrTask.Result } } catch { }
    return [pscustomobject]@{ ExitCode = [int]$code; Known = $known; TimedOut = $timedOut; StdOut = $out; StdErr = $err; ProcessId = $p.Id }
}

function Test-BoundedSuccess {
    param([Parameter(Mandatory)]$Result)
    return ($Result.Known -and -not $Result.TimedOut -and $Result.ExitCode -eq 0)
}
