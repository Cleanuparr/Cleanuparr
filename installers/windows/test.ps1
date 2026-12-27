# Installs, upgrades and uninstalls for real. Run elevated on a throwaway machine.
param(
    [Parameter(Mandatory)][string]$PreviousInstaller,
    [Parameter(Mandatory)][string]$Installer
)

$ErrorActionPreference = 'Stop'

$app = Join-Path $env:ProgramFiles 'Cleanuparr'
$config = Join-Path $app 'config'
$userName = 'cleanuparr-test'
$system = 'S-1-5-18'
$administrators = 'S-1-5-32-544'
# Inno Setup's exit code when it stops before the installation
$stopped = 7

if ((Test-Path $app) -or (Get-Service Cleanuparr -ErrorAction SilentlyContinue)) {
    throw 'Cleanuparr is already installed here.'
}

function Assert($Condition, [string]$Message) {
    if (-not $Condition) {
        Get-Content (Join-Path $app 'cleanuparr-installer.log') -ErrorAction SilentlyContinue | Write-Host
        throw "FAILED: $Message"
    }

    Write-Host "ok: $Message"
}

function Install([string]$Path, [string]$Tasks, [string]$Folder = $app) {
    $process = Start-Process $Path -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/TASKS=`"$Tasks`"", "/DIR=`"$Folder`"" -PassThru
    if (-not $process.WaitForExit(180000)) {
        throw "$Path did not finish"
    }

    Assert ($process.ExitCode -eq 0) "$(Split-Path $Path -Leaf) installed with tasks '$Tasks'"
}

# The system account in session 0 has no desktop user, as with remote management tools
function Install-WithoutDesktopUser([string]$ConfigUser = '', [string]$Folder = $app) {
    $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=`"`" /DIR=`"$Folder`""
    if ($ConfigUser) {
        $arguments += " /CONFIGUSER=`"$ConfigUser`""
    }

    $task = 'cleanuparr-test-setup'
    $action = New-ScheduledTaskAction -Execute $Installer -Argument $arguments
    Register-ScheduledTask $task -Action $action -User 'S-1-5-18' -RunLevel Highest -Force | Out-Null
    try {
        Start-ScheduledTask $task
        for ($i = 0; $i -lt 180; $i++) {
            Start-Sleep 1
            $result = (Get-ScheduledTaskInfo $task).LastTaskResult
            # 267009 still runs, 267011 has not started
            if ($result -notin 267009, 267011) {
                Write-Host "setup without a desktop user returned $result"
                return $result
            }
        }

        throw 'Setup without a desktop user did not finish'
    }
    finally {
        Stop-ScheduledTask $task
        Unregister-ScheduledTask $task -Confirm:$false
    }
}

function Wait-ForHealth {
    for ($i = 0; $i -lt 60; $i++) {
        try {
            Invoke-WebRequest 'http://localhost:11011/health' -UseBasicParsing -TimeoutSec 2 | Out-Null
            return $true
        }
        catch {
            Start-Sleep 1
        }
    }

    return $false
}

# Exit codes: 0 allowed, 5 access denied
function Invoke-AsStandardUser([string]$Command) {
    $script = "try { $Command; exit 0 } catch { if (`$_.Exception.GetBaseException() -is [UnauthorizedAccessException]) { exit 5 }; exit 9 }"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
    $process = Start-Process powershell.exe -Credential $credential -WorkingDirectory 'C:\' -ArgumentList '-NoProfile', '-EncodedCommand', $encoded -PassThru
    $process.WaitForExit()
    return $process.ExitCode
}

function Get-ReadResult {
    return Invoke-AsStandardUser "[IO.File]::Open('$config\users.db', 'Open', 'Read', 'ReadWrite').Dispose()"
}

function Get-WriteResult {
    return Invoke-AsStandardUser "[IO.File]::WriteAllText('$config\planted.txt', 'x')"
}

function Get-UnexpectedAccess([string[]]$AllowedSids) {
    foreach ($item in @(Get-Item $config) + @(Get-ChildItem $config -Recurse -Force)) {
        foreach ($rule in (Get-Acl $item.FullName).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
            if ($rule.IdentityReference.Value -notin $AllowedSids) {
                "$($item.FullName): $($rule.IdentityReference.Value) $($rule.FileSystemRights)"
            }
        }
    }
}

$password = ConvertTo-SecureString "Aa1!$([guid]::NewGuid())" -AsPlainText -Force
New-LocalUser $userName -Password $password | Out-Null
Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $userName
$credential = [pscredential]::new("$env:COMPUTERNAME\$userName", $password)

try {
    Install $PreviousInstaller 'installservice'
    Assert (Wait-ForHealth) 'the previous version runs'
    Assert ((Get-ReadResult) -eq 0) 'a standard user reads the config of the previous version'

    New-Item (Join-Path $config 'nested') -ItemType Directory | Out-Null
    Set-Content (Join-Path $config 'nested\marker.txt') 'kept'
    $outside = Join-Path $env:TEMP 'cleanuparr-outside'
    New-Item $outside -ItemType Directory -Force | Out-Null
    Set-Content (Join-Path $outside 'outside.txt') 'x'
    icacls (Join-Path $outside 'outside.txt') /inheritance:r /grant:r "*${administrators}:F" /Q | Out-Null
    $outsideAcl = (Get-Acl (Join-Path $outside 'outside.txt')).Sddl
    New-Item (Join-Path $config 'link') -ItemType Junction -Value $outside | Out-Null

    Install $Installer 'installservice'
    Assert (Wait-ForHealth) 'the new version runs after the upgrade'
    Assert ((Get-Content (Join-Path $config 'nested\marker.txt')) -eq 'kept') 'the config survives the upgrade'
    Assert ((Get-Acl (Join-Path $outside 'outside.txt')).Sddl -eq $outsideAcl) 'the target of a link keeps its permissions'
    (Get-Item (Join-Path $config 'link')).Delete()

    $unexpected = @(Get-UnexpectedAccess @($system, $administrators))
    Assert ($unexpected.Count -eq 0) "only the system and administrators have access $($unexpected -join '; ')"
    Assert ((Get-ReadResult) -eq 5) 'a standard user cannot read the config'
    Assert ((Get-WriteResult) -eq 5) 'a standard user cannot write to the config'
    Stop-Service Cleanuparr

    sc.exe config Cleanuparr obj= 'NT AUTHORITY\NetworkService' | Write-Host
    Assert ($LASTEXITCODE -eq 0) 'the service has another account'
    Install $Installer 'installservice'
    Assert (Wait-ForHealth) 'the service still runs under a chosen account after an upgrade'
    $unexpected = @(Get-UnexpectedAccess @($system, $administrators, 'S-1-5-20'))
    Assert ($unexpected.Count -eq 0) "only the chosen account has access in addition $($unexpected -join '; ')"
    Assert ((Get-ReadResult) -eq 5) 'a standard user still cannot read the config'

    Assert ((Install-WithoutDesktopUser) -eq $stopped) 'setup stops when it cannot tell who will use the app'
    Assert ((Install-WithoutDesktopUser "$env:COMPUTERNAME\no-such-user") -eq $stopped) 'setup stops when the given user does not exist'
    Assert (Wait-ForHealth) 'setup starts the service again after it stopped'
    Stop-Service Cleanuparr

    $testUser = (Get-LocalUser $userName).SID.Value
    Assert ((Install-WithoutDesktopUser ".\$userName") -eq 0) 'setup accepts a given user'
    Assert ((Get-ReadResult) -eq 0) 'the given user reads the config'
    Assert ((Get-WriteResult) -eq 0) 'the given user writes to the config'
    $unexpected = @(Get-UnexpectedAccess @($system, $administrators, $testUser))
    Assert ($unexpected.Count -eq 0) "only the given user has access in addition $($unexpected -join '; ')"
    Assert ((Install-WithoutDesktopUser) -eq 0) 'the next upgrade remembers the given user'
    Assert ((Get-ReadResult) -eq 0) 'the remembered user reads the config'

    $session = (Get-Process -Id $PID).SessionId
    $explorer = Get-CimInstance Win32_Process -Filter "Name='explorer.exe' AND SessionId=$session" | Select-Object -First 1
    $configUser = if ($explorer) { (Invoke-CimMethod -InputObject $explorer -MethodName GetOwnerSid).Sid } else { $testUser }

    Install $Installer ''
    Get-Process Cleanuparr -ErrorAction SilentlyContinue | Stop-Process -Force
    Assert (-not (Get-Service Cleanuparr -ErrorAction SilentlyContinue)) 'the service is gone without the service task'
    $unexpected = @(Get-UnexpectedAccess @($system, $administrators, $configUser))
    Assert ($unexpected.Count -eq 0) "no other user has access without the service $($unexpected -join '; ')"
    $rules = (Get-Acl $config).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    Assert (@($rules | Where-Object { $_.IdentityReference.Value -eq $configUser }).Count -gt 0) 'the desktop user, or the remembered one, has access without the service'

    Install $Installer 'installservice'
    Assert (Wait-ForHealth) 'the service runs again'
    Start-Process (Join-Path $app 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
    Assert (-not (Get-Service Cleanuparr -ErrorAction SilentlyContinue)) 'the uninstaller removes the service'
    Assert (Test-Path (Join-Path $config 'users.db')) 'a silent uninstall keeps the config'

    Assert ((Install-WithoutDesktopUser -Folder 'C:\CleanuparrStopped') -eq $stopped) 'a new install stops when it cannot tell who will use the app'
    Assert (-not (Test-Path 'C:\CleanuparrStopped')) 'a stopped install leaves nothing behind'

    $app = 'C:\CleanuparrCustom'
    $config = Join-Path $app 'config'
    $write = "[IO.File]::WriteAllText('$app\nested\early.txt', 'x')"
    New-Item (Join-Path $app 'nested') -ItemType Directory | Out-Null
    Assert ((Invoke-AsStandardUser $write) -eq 0) 'a standard user writes to a new folder on the system drive'

    Install $Installer 'installservice'
    Assert (Wait-ForHealth) 'the service runs from a custom folder'
    Assert ((Invoke-AsStandardUser $write) -eq 5) 'a standard user cannot change files that were in the custom folder'
    Assert ((Invoke-AsStandardUser "[IO.File]::WriteAllText('$app\added.txt', 'x')") -eq 5) 'a standard user cannot add files to the custom folder'
    Assert ((Invoke-AsStandardUser "[IO.File]::Open('$app\Cleanuparr.exe', 'Open', 'Write', 'ReadWrite, Delete').Dispose()") -eq 5) 'a standard user cannot change the program'
    Assert ((Invoke-AsStandardUser "[IO.File]::Open('$app\Cleanuparr.exe', 'Open', 'Read', 'ReadWrite, Delete').Dispose()") -eq 0) 'a standard user can still read the program'
    Assert ((Get-ReadResult) -eq 5) 'a standard user cannot read the config in the custom folder'
    Start-Process (Join-Path $app 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
}
finally {
    Remove-LocalUser $userName
}
