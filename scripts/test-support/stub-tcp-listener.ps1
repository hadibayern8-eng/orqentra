<#
.SYNOPSIS
    Binds a real TCP listener on -Port and sits there until killed, for process-manager tests.

.DESCRIPTION
    Stands in for the real service (node/dotnet/vite) in tests that must prove behavior against
    an ACTUAL bound port, not a process that merely exists. Accepts and immediately closes any
    connection, which is all Wait-TcpListening's raw connect probe needs to see.
#>
param([Parameter(Mandatory)][int]$Port)

$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
$listener.Start()
try {
    while ($true) {
        if ($listener.Pending()) {
            $client = $listener.AcceptTcpClient()
            $client.Close()
        }
        Start-Sleep -Milliseconds 100
    }
}
finally {
    $listener.Stop()
}
