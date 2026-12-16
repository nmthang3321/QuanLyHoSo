#requires -Version 5.1
# Windows PowerShell. Run on the intended server first. Only a temporary test pipe is created.
[CmdletBinding()]
param(
    [ValidateRange(10,900)][int]$WaitSeconds = 180,
    [string]$LogFolder = (Join-Path $env:TEMP 'QuanLyHoSo-SMB-Logs'),
    [switch]$LocalOnly
)
$role = 'Server'
$status = 'FAIL'
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$pipeName = 'QuanLyHoSo-Preflight-v1'
$start = Get-Date
$timer = [Diagnostics.Stopwatch]::StartNew()
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$null = New-Item -Path $LogFolder -ItemType Directory -Force
$log = Join-Path $LogFolder ("QLHS-SMB-{0}-{1}-{2:yyyyMMdd-HHmmss}-{3}.log" -f $role,$env:COMPUTERNAME,$start,$PID)
$utf8 = [Text.UTF8Encoding]::new($true)
$script:stage = 'START'
$script:warnings = 0
$pipe = $null
$secure = $null
$exitCode = 1

function Write-Diagnostic([string]$Message) {
    $line = '{0:yyyy-MM-ddTHH:mm:ss.fffzzz} +{1}ms [{2}] {3}' -f (Get-Date),$timer.ElapsedMilliseconds,$script:stage,$Message
    [IO.File]::AppendAllText($log, $line + [Environment]::NewLine, $utf8)
    Write-Host $line
}

function Write-Failure($Record) {
    $problem = $Record.Exception
    while ($problem) {
        Write-Diagnostic ('{0} HRESULT=0x{1:X8} Win32LowWord={2} {3}' -f $problem.GetType().FullName,$problem.HResult,($problem.HResult -band 65535),$problem.Message)
        $problem = $problem.InnerException
    }
    Write-Diagnostic ("ErrorId={0} Line={1}" -f $Record.FullyQualifiedErrorId,$Record.InvocationInfo.ScriptLineNumber)
}

function Invoke-Check([scriptblock]$Command) {
    Write-Diagnostic ('> ' + $Command.ToString().Trim())
    $before = $timer.ElapsedMilliseconds
    try {
        $result = (& $Command | Format-List * | Out-String -Width 240).Trim()
        if (!$result) { $result = '(no rows)' }
        Write-Diagnostic ("{0} [{1} ms]" -f $result,($timer.ElapsedMilliseconds - $before))
    } catch {
        $script:warnings++
        Write-Diagnostic 'WARN optional diagnostic unavailable. Continuing.'
        Write-Failure $_
    }
}

function Wait-Operation($Task, [int]$Seconds = 15) {
    if (!$Task.Wait($Seconds * 1000)) { throw [TimeoutException]::new("Timeout after $Seconds seconds") }
}

function Read-Block([int]$Size) {
    if ($Size -lt 1 -or $Size -gt 4096) { throw "Invalid test frame length $Size" }
    $bytes = [byte[]]::new($Size)
    $offset = 0
    while ($offset -lt $Size) {
        $read = $secure.ReadAsync($bytes,$offset,($Size - $offset))
        Wait-Operation $read
        if ($read.Result -eq 0) { throw 'Peer closed the test pipe.' }
        $offset += $read.Result
    }
    return ,$bytes
}

function Send-Frame($Header, [string]$Body) {
    $payload = [Text.Encoding]::UTF8.GetBytes($Body)
    $Header.Length = $payload.Length
    $meta = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Header -Compress))
    $prefix = [BitConverter]::GetBytes([int]$meta.Length)
    foreach ($block in @($prefix,$meta,$payload)) {
        Wait-Operation ($secure.WriteAsync($block,0,$block.Length))
    }
    Write-Diagnostic "TX kind=$($Header.Kind) headerBytes=$($meta.Length) bodyBytes=$($payload.Length)"
}

function Receive-Frame([string]$ExpectedKind) {
    $length = [BitConverter]::ToInt32((Read-Block 4),0)
    $header = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString((Read-Block $length)))
    if ($header.Kind -cne $ExpectedKind) { throw 'Unexpected preflight message.' }
    $body = [Text.Encoding]::UTF8.GetString((Read-Block ([int]$header.Length)))
    Write-Diagnostic "RX kind=$ExpectedKind headerBytes=$length bodyBytes=$($header.Length)"
    return [pscustomobject]@{ Header=$header; Body=$body }
}

function Confirm-Protection {
    Write-Diagnostic "Authenticated=$($secure.IsAuthenticated) Signed=$($secure.IsSigned) Encrypted=$($secure.IsEncrypted) Mutual=$($secure.IsMutuallyAuthenticated)"
    if (!$secure.IsAuthenticated -or !$secure.IsSigned -or !$secure.IsEncrypted) { throw 'Windows EncryptAndSign required.' }
}

Write-Diagnostic "Log=$log"
Write-Diagnostic "Preflight v1 Role=$role Computer=$env:COMPUTERNAME User=$($identity.Name) Elevated=$elevated PS=$($PSVersionTable.PSVersion) CLR=$([Environment]::Version) LanguageMode=$($ExecutionContext.SessionState.LanguageMode) OS64=$([Environment]::Is64BitOperatingSystem)"
Write-Diagnostic 'Diagnostic only. No application data. Review computer names, account names and IPs before sharing.'
$script:stage = 'SYSTEM'
Invoke-Check { Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber,LastBootUpTime }
Invoke-Check { Get-CimInstance Win32_ComputerSystem | Select-Object Name,Domain,PartOfDomain }
Invoke-Check { Get-NetConnectionProfile | Select-Object InterfaceAlias,NetworkCategory,IPv4Connectivity,IPv6Connectivity }
Invoke-Check { Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.AddressState -eq 'Preferred' } | Select-Object IPAddress,PrefixLength,InterfaceAlias }
Invoke-Check { Get-NetFirewallProfile -PolicyStore ActiveStore | Select-Object Name,Enabled,DefaultInboundAction,DefaultOutboundAction }

$script:stage = 'SMB-SERVER'
Invoke-Check { Get-Service LanmanServer | Select-Object Name,Status,StartType }
Invoke-Check { Get-NetTCPConnection -LocalPort 445 -State Listen | Select-Object LocalAddress,LocalPort,State }
Invoke-Check { Get-SmbServerConfiguration | Select-Object EnableSMB2Protocol,EnableSecuritySignature,RequireSecuritySignature,EncryptData,RejectUnencryptedAccess,EnableSMB1Protocol }
Invoke-Check { Get-NetAdapterBinding -ComponentID ms_server | Select-Object Name,Enabled }
Invoke-Check { Get-NetFirewallRule -Name 'FPS-SMB-In-TCP*' -PolicyStore ActiveStore | Select-Object Name,Enabled,Profile,Direction,Action }
Write-Diagnostic "Group restriction configured in this shell=$([bool]$env:QUANLYHOSO_PIPE_GROUP)"
try {
    $script:stage = 'LISTEN'
    $hint = 'Check Windows PowerShell 5.1, permission to create the diagnostic pipe and other running copies of this script.'
    $acl = [IO.Pipes.PipeSecurity]::new()
    $network = if ($LocalOnly) { '' } else { '(A;;GRGW;;;NU)' }
    $acl.SetSecurityDescriptorSddlForm("D:P(D;;GA;;;AN)(A;;GA;;;$($identity.User.Value))$network")
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($pipeName,[IO.Pipes.PipeDirection]::InOut,1,
        [IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::Asynchronous,32768,32768,$acl)
    Write-Diagnostic "READY \\$env:COMPUTERNAME\pipe\$pipeName LocalOnly=$LocalOnly. Run on client: .\test-smb-client.ps1 -ServerName $env:COMPUTERNAME"
    $hint = 'No client connected in time. Compare the client log for name resolution, TCP 445 and Windows pipe permissions.'
    Wait-Operation ($pipe.WaitForConnectionAsync()) $WaitSeconds
    Write-Diagnostic 'Client connected.'
    $script:stage = 'WINDOWS-AUTH'
    $hint = 'Check trusted Windows accounts, Negotiate policy, time synchronization and the allowed Windows group with IT.'
    $secure = [Net.Security.NegotiateStream]::new($pipe,$true)
    Wait-Operation ($secure.AuthenticateAsServerAsync([Net.CredentialCache]::DefaultNetworkCredentials,
        [Net.Security.ProtectionLevel]::EncryptAndSign,[Security.Principal.TokenImpersonationLevel]::Identification))
    Confirm-Protection
    $peer = $secure.RemoteIdentity
    if (!($peer -is [Security.Principal.WindowsIdentity]) -or !$peer.IsAuthenticated -or $peer.IsGuest -or $peer.IsAnonymous) { throw 'Authenticated non-guest Windows account required.' }
    Write-Diagnostic "ClientWindowsUser=$($peer.Name) AuthenticationType=$($peer.AuthenticationType)"
    if ($env:QUANLYHOSO_PIPE_GROUP -and !([Security.Principal.WindowsPrincipal]::new($peer)).IsInRole($env:QUANLYHOSO_PIPE_GROUP)) { throw 'Windows user outside the configured group.' }
    $script:stage = 'HEALTH'
    $hint = 'Check both scripts are the same version and compare the last successful stage in both logs.'
    $request = Receive-Frame 'request'
    if ($request.Header.Route -cne 'health' -or $request.Body -notmatch '^[0-9a-f]{32}$' -or $request.Header.Machine -notmatch '^[a-zA-Z0-9._-]{1,63}$') { throw 'Invalid test request.' }
    $remote = $request.Header.Machine
    Write-Diagnostic "ClientMachine=$remote TestID=$($request.Body)"
    Send-Frame @{Kind='json'; Machine=$env:COMPUTERNAME} $request.Body
    $ack = Receive-Frame 'ack'
    if ($ack.Body -cne $request.Body) { throw 'Response not confirmed.' }
    $status = if ($remote -eq $env:COMPUTERNAME -or $LocalOnly) { 'LOCAL_ONLY' } else { 'PASS_REMOTE' }
    Write-Diagnostic "Encrypted round trip confirmed. TestID=$($request.Body)"
    $exitCode = 0
} catch {
    Write-Diagnostic "FAIL at $script:stage"
    Write-Failure $_
    Write-Diagnostic $hint
} finally {
    if ($pipe) { $pipe.Dispose() }
    if ($secure) { try { $secure.Dispose() } catch { Write-Diagnostic 'Stream closed by peer.' } }
    $identity.Dispose()
}
$script:stage = 'EVENTS'
Invoke-Check {
    Get-WinEvent -FilterHashtable @{LogName="Microsoft-Windows-SMB$role/Connectivity"; StartTime=$start; Level=2,3} -MaxEvents 8 -ErrorAction SilentlyContinue |
        Select-Object TimeCreated,Id,LevelDisplayName,ProviderName
}
$script:stage = 'SUMMARY'
Write-Diagnostic "Result=$status ExitCode=$exitCode OptionalWarnings=$script:warnings Log=$log"
Write-Diagnostic 'This preflight tests the Windows transport only. Application login, business permissions and actual file transfers still require the installed app.'
exit $exitCode
