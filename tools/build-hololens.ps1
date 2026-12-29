<#
Builds the PipeLab app package for HoloLens 2: checks this PC, exports from Unity, compiles, packages.
  powershell -ExecutionPolicy Bypass -File tools\build-hololens.ps1 -CheckOnly
  powershell -ExecutionPolicy Bypass -File tools\build-hololens.ps1 -Server http://192.168.1.20:8000
Close the project in Unity first. The first run takes long, because Unity imports everything for UWP.

-CheckOnly    Only look for missing requirements. Starts nothing.
-Server       Address the app uses until someone enters another one in its settings.
-Platform     ARM64 for a headset (default), x64 for the HoloLens 2 Emulator.
-SkipExport   Compile the existing solution again.
Exit code: 0 = done, 1 = Unity or compiler error, 2 = something is missing.
#>
param(
    [string]$Project = $(if (Test-Path (Join-Path $PSScriptRoot '..\ProjectSettings')) { Split-Path $PSScriptRoot -Parent } else { Join-Path (Split-Path $PSScriptRoot -Parent) 'Digital_Twin' }),
    [string]$OutDir,
    [string]$Server,
    [ValidateSet('ARM64', 'x64')][string]$Platform = 'ARM64',
    [switch]$SkipExport,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
function Stop-Missing($what, $how) { Write-Output "MISSING: $what"; Write-Output "  $how"; exit 2 }
function Stop-Failed($what, $log) { Write-Output "FAILED: $what"; Write-Output "  Full log: $log"; exit 1 }
function Write-Ok($text) { Write-Output "ok       $text" }

# ---- Requirements, in the order they are needed ----------------------------------------------------
if (-not (Test-Path -LiteralPath "$Project\ProjectSettings\ProjectVersion.txt")) {
    Stop-Missing "a Unity project in $Project" 'Pass the folder with -Project.'
}
$Project = (Resolve-Path -LiteralPath $Project).Path
if (-not $OutDir) { $OutDir = Join-Path $Project 'Builds\HoloLens' }
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)

if ($Server) {
    $uri = $null
    if (-not [Uri]::TryCreate($Server, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -notin 'http', 'https') {
        Stop-Missing "a usable -Server address ('$Server')" 'Write it like http://192.168.1.20:8000'
    }
    if ($uri.IsLoopback -or $uri.Host -eq '0.0.0.0') {
        Stop-Missing "a network address for -Server ('$Server' would be the headset itself)" "Use this PC's IPv4 address from ipconfig."
    }
}

$version = ((Get-Content -LiteralPath "$Project\ProjectSettings\ProjectVersion.txt")[0] -split ': ')[1].Trim()
$editor = "C:\Program Files\Unity\Hub\Editor\$version\Editor"
if (-not (Test-Path -LiteralPath "$editor\Unity.exe")) { Stop-Missing "Unity $version" 'Install this version in Unity Hub.' }
Write-Ok "Unity $version"
if (-not (Test-Path -LiteralPath "$editor\Data\PlaybackEngines\MetroSupport")) {
    Stop-Missing 'the Unity module Universal Windows Platform Build Support' "Unity Hub > Installs > $version > gear > Add modules."
}
Write-Ok 'Unity UWP module'

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path -LiteralPath $vswhere)) { Stop-Missing 'Visual Studio 2022' 'Install Visual Studio 2022 Community.' }
$all = @(& $vswhere -all -products * -version '[17.0,18.0)' -format json | Out-String | ConvertFrom-Json | ForEach-Object { $_ })
if (-not $all.Count) { Stop-Missing 'Visual Studio 2022' 'Install Visual Studio 2022 Community.' }
$vs = @($all | Where-Object { $_.isComplete })[0]
if (-not $vs) {
    Stop-Missing 'a finished Visual Studio 2022 installation' 'Let the Visual Studio Installer finish, or choose Repair there if it has stopped.'
}
$tools = if ($Platform -eq 'ARM64') { 'Microsoft.VisualStudio.Component.VC.Tools.ARM64' } else { 'Microsoft.VisualStudio.Component.VC.Tools.x86.x64' }
$components = [ordered]@{
    'Microsoft.VisualStudio.Workload.Universal'     = 'the workload for Universal Windows Platform (WinUI) development'
    'Microsoft.VisualStudio.ComponentGroup.UWP.VC'  = 'C++ Universal Windows Platform tools (v143)'
    $tools                                          = "MSVC v143 C++ $Platform build tools"
}
foreach ($id in $components.Keys) {
    if (-not (& $vswhere -products * -version '[17.0,18.0)' -requires $id -property instanceId)) {
        Stop-Missing "Visual Studio 2022: $($components[$id])" "Visual Studio Installer > Visual Studio 2022 > Modify > Individual components ($id)."
    }
}
$msbuild = Join-Path $vs.installationPath 'MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path -LiteralPath $msbuild)) { Stop-Missing "MSBuild ($msbuild)" 'Repair Visual Studio 2022 in the Visual Studio Installer.' }
Write-Ok "Visual Studio 2022 ($($vs.installationVersion)) with UWP and $Platform tools"

$kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
$sdk = Get-ChildItem -Path "$kits\Include\10.*" -Directory -ErrorAction SilentlyContinue |
    Where-Object { [version]$_.Name -ge [version]'10.0.19041.0' -and (Test-Path "$($_.FullName)\um\Windows.h") -and
        (Test-Path "$kits\bin\$($_.Name)\x64\makeappx.exe") -and
        # Unity's project refers to this extension, which SDK 10.0.26100 no longer has.
        (Test-Path "$kits\Extension SDKs\WindowsMobile\$($_.Name)\SDKManifest.xml") } |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $sdk) { Stop-Missing 'a Windows SDK from 10.0.19041.0 to 10.0.22621.0' 'Visual Studio Installer > Modify > Individual components > Windows 11 SDK (10.0.22621.0).' }
Write-Ok "Windows SDK $($sdk.Name)"

$certificate = "$Project\Assets\WSATestCertificate.pfx"
if (Test-Path -LiteralPath $certificate) {
    try { $ends = (New-Object Security.Cryptography.X509Certificates.X509Certificate2 $certificate).NotAfter }
    catch { Stop-Missing 'a readable test certificate' "Unity: Player Settings > Publishing Settings > Certificate > Create. ($($_.Exception.Message))" }
    if ($ends -lt (Get-Date)) { Stop-Missing "a valid test certificate (it ended $ends)" 'Unity: Player Settings > Publishing Settings > Certificate > Create.' }
    Write-Ok "Test certificate, valid until $($ends.ToString('yyyy-MM-dd'))"
}

$free = [math]::Round((New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($OutDir))).AvailableFreeSpace / 1GB)
if ($free -lt 15) { Stop-Missing "disk space ($free GB free, 15 GB wanted)" 'Free some space or choose another drive with -OutDir.' }
Write-Ok "$free GB free"

if (-not $SkipExport) {
    $lock = "$Project\Temp\UnityLockfile"
    if (Test-Path -LiteralPath $lock) {
        try { [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None').Dispose() }
        catch { Stop-Missing 'exclusive use of the project' 'Close it in Unity, then run this again.' }
    }
    Write-Ok 'Project is not open in Unity'
}
if ($CheckOnly) { Write-Output 'Everything needed for the build is here.'; exit 0 }

# ---- 1. Export -------------------------------------------------------------------------------------
$logs = Join-Path $Project 'Logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$clock = [Diagnostics.Stopwatch]::StartNew()
if (-not $SkipExport) {
    $log = Join-Path $logs 'hololens-export.log'
    Write-Output "Exporting from Unity to $OutDir ..."
    $unityArgs = "-batchmode -buildTarget WindowsStoreApps -projectPath `"$Project`" -logFile `"$log`" " +
        "-executeMethod PipeLab.Integration.EditorTools.PipeLabHoloLensSetup.BuildBatch -pipelabBuildPath `"$OutDir`""
    if ($Server) { $unityArgs += " -pipelabServer `"$Server`"" }
    $unity = Start-Process -FilePath "$editor\Unity.exe" -ArgumentList $unityArgs -PassThru
    $null = $unity.Handle # keeps the exit code readable
    $unity.WaitForExit()
    if ($unity.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $log) {
            Select-String -LiteralPath $log -Pattern 'error CS\d+|\[PipeLab HoloLens\] (Needs|Build|Start|Some|Install|Scene|The)|BuildFailedException|Error building|another Unity instance|No valid Unity.*license' |
                Select-Object -ExpandProperty Line -Unique | Select-Object -First 15
        }
        Stop-Failed "Unity export (exit code $($unity.ExitCode))" $log
    }
    Write-Ok "Exported after $([int]$clock.Elapsed.TotalMinutes) min"
}
$solution = @(Get-ChildItem -LiteralPath $OutDir -Filter *.sln -ErrorAction SilentlyContinue)
if ($solution.Count -ne 1) { Stop-Missing "exactly one solution in $OutDir (found $($solution.Count))" 'Run without -SkipExport, or use an empty -OutDir.' }

# ---- 2. Compile and package ------------------------------------------------------------------------
# Unity writes the newest SDK on this PC into the project; use the one checked above.
$name = [IO.Path]::GetFileNameWithoutExtension($solution[0].Name)
$vcxproj = Join-Path $OutDir "$name\$name.vcxproj"
$text = [IO.File]::ReadAllText($vcxproj)
$fixed = $text -replace '(?<=<WindowsTargetPlatformVersion>)[\d.]+', $sdk.Name -replace '(?<=Include="WindowsMobile, Version=)[\d.]+', $sdk.Name
if ($fixed -ne $text) { [IO.File]::WriteAllText($vcxproj, $fixed, (New-Object Text.UTF8Encoding $true)) }

# A headset only accepts an update with a higher version: 1.0.<year and day>.<hour and minute>.
$manifest = Join-Path $OutDir "$name\Package.appxmanifest"
$text = [IO.File]::ReadAllText($manifest)
$text = $text -replace '(?<=<Identity [^>]*Version=")[\d.]+', "1.0.$((Get-Date).ToString('yy'))$((Get-Date).DayOfYear.ToString('000')).$([int](Get-Date).ToString('HHmm'))"
[IO.File]::WriteAllText($manifest, $text, (New-Object Text.UTF8Encoding $true))

# Release, not Master: plain HTTP to the server is only allowed in development builds.
$log = Join-Path $logs 'hololens-msbuild.log'
Write-Output "Compiling $($solution[0].Name) for $Platform ..."
$started = Get-Date
& $msbuild $solution[0].FullName -restore -m:2 -nr:false -nologo -v:minimal "-flp:LogFile=$log;Verbosity=normal" `
    -p:Configuration=Release "-p:Platform=$Platform" -p:PlatformToolset=v143 -p:AppxBundle=Never `
    -p:UapAppxPackageBuildMode=SideloadOnly -p:AppxPackageSigningEnabled=true `
    -p:ResolveAssemblyWarnOrErrorOnTargetArchitectureMismatch=None
if ($LASTEXITCODE -ne 0) { Stop-Failed "Compiling (exit code $LASTEXITCODE)" $log }

$package = Get-ChildItem -LiteralPath $OutDir -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.msix', '.appx' -and $_.LastWriteTime -ge $started -and $_.FullName -match '\\AppPackages\\' -and $_.FullName -notmatch '\\Dependencies\\' } |
    Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $package) { Stop-Failed 'The compiler finished, but there is no new app package' $log }
$signature = Get-AuthenticodeSignature -LiteralPath $package.FullName
if (-not $signature.SignerCertificate) { Stop-Failed "The package is not signed ($($signature.Status))" $log }
Write-Output "DONE after $([int]$clock.Elapsed.TotalMinutes) min: $($package.FullName) ($([math]::Round($package.Length / 1MB)) MB)"
Write-Output "  Signed by $($signature.SignerCertificate.Subject). Install the .cer beside it on the headset first (HOLOLENS_SETUP.md, step 5)."
exit 0
