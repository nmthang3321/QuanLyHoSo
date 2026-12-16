#requires -Version 5.1
# Run under the normal Windows account that will use QuanLyHoSo. Use only an approved server.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9.-]{0,252}$')][string]$ServerName,
    [ValidateRange(3,60)][int]$TimeoutSeconds = 10,
    [string]$LogFolder = (Join-Path $env:TEMP 'QuanLyHoSo-SMB-Logs')
)
$role = 'Client'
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

$script:stage = 'SMB-CLIENT'
Write-Diagnostic "Target=$ServerName Port=445 Pipe=\\$ServerName\pipe\$pipeName TimeoutSeconds=$TimeoutSeconds"
Invoke-Check { Get-Service LanmanWorkstation | Select-Object Name,Status,StartType }
Invoke-Check { Get-SmbClientConfiguration | Select-Object EnableSecuritySignature,RequireSecuritySignature,EnableInsecureGuestLogons,RequireEncryption,BlockNTLM }
Invoke-Check { Get-NetAdapterBinding -ComponentID ms_msclient | Select-Object Name,Enabled }
Invoke-Check { Get-SmbMapping -LocalPath 'Z:' | Select-Object LocalPath,RemotePath,Status }
Invoke-Check { [Net.Dns]::GetHostAddresses($ServerName) | Select-Object IPAddressToString,AddressFamily }
$local = $ServerName -in @('localhost','127.0.0.1',$env:COMPUTERNAME)
if (!$local) {
    $script:stage = 'TCP-445'
    Invoke-Check { Test-NetConnection -ComputerName $ServerName -Port 445 -InformationLevel Detailed -WarningAction SilentlyContinue |
        Select-Object ComputerName,RemoteAddress,RemotePort,InterfaceAlias,SourceAddress,TcpTestSucceeded }
} else { Write-Diagnostic 'LOCAL TEST ONLY. Does not exercise network SMB.' }
try {
    $script:stage = 'PIPE-CONNECT'
    $hint = 'Confirm READY on the intended server. Check TCP 445, Windows account and IPC$/Named Pipes permissions. A working mapped drive alone is insufficient.'
    $target = if ($ServerName -eq 'localhost') { '.' } else { $ServerName }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new($target,$pipeName,[IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::Asynchronous,[Security.Principal.TokenImpersonationLevel]::Identification)
    $pipe.Connect($TimeoutSeconds * 1000)
    Write-Diagnostic "Connected=$($pipe.IsConnected)"
    $script:stage = 'WINDOWS-AUTH'
    $hint = 'Check Windows trust, permitted accounts, group membership and Negotiate/SPN policy. Compare the server log.'
    $secure = [Net.Security.NegotiateStream]::new($pipe,$true)
    $spn = if ($env:QUANLYHOSO_PIPE_SPN) { $env:QUANLYHOSO_PIPE_SPN } else { 'QuanLyHoSo/' + $ServerName.ToLowerInvariant() }
    Write-Diagnostic "SPN=$spn MutualRequired=$([bool]$env:QUANLYHOSO_PIPE_SPN)"
    Wait-Operation ($secure.AuthenticateAsClientAsync([Net.CredentialCache]::DefaultNetworkCredentials,$spn,
        [Net.Security.ProtectionLevel]::EncryptAndSign,[Security.Principal.TokenImpersonationLevel]::Identification))
    Confirm-Protection
    if ($env:QUANLYHOSO_PIPE_SPN -and !$secure.IsMutuallyAuthenticated) { throw 'Mutual authentication required.' }
    $script:stage = 'HEALTH'
    $hint = 'Check server group authorization and both script versions. Compare the last successful stage in both logs.'
    $testId = [Guid]::NewGuid().ToString('N')
    Write-Diagnostic "TestID=$testId"
    Send-Frame @{Kind='request'; Route='health'; Machine=$env:COMPUTERNAME} $testId
    $reply = Receive-Frame 'json'
    if ($reply.Body -cne $testId -or $reply.Header.Machine -notmatch '^[a-zA-Z0-9._-]{1,63}$') { throw 'Invalid response from preflight server.' }
    Send-Frame @{Kind='ack'} $testId
    $remote = $reply.Header.Machine
    $status = if ($local -or $remote -eq $env:COMPUTERNAME) { 'LOCAL_ONLY' } else { 'PASS_REMOTE' }
    Write-Diagnostic "Encrypted round trip OK. ServerMachine=$remote TestID=$testId"
    Invoke-Check { Get-SmbConnection | Where-Object { $_.ServerName -in @($ServerName,$remote) } |
        Select-Object ServerName,ShareName,UserName,Dialect,Signed,Encrypted,NumOpens }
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
