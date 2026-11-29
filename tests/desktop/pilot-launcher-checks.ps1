param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../../tools/desktop/pilot-common.ps1')
$session='00112233445566778899aabbccddeeff'
$line='[sdk] Local\TruckRadio.Telemetry.v1.ets2.4242.'+$session
$checks=0
if((Get-TruckRadioPilotSession -LogText $line -WriterId 4242) -cne $session){throw 'Valid endpoint rejected'};$checks++
if((Get-TruckRadioPilotSession -LogText ($line+"`n"+$line) -WriterId 4242) -cne $session){throw 'Repeated identical endpoint rejected'};$checks++
foreach($invalid in @($line.Replace('4242','4243'),$line.Replace('.Telemetry.','.Lab.'),$line.Replace($session,('0'*32)),($line+"`n"+$line.Replace($session,'ffeeddccbbaa99887766554433221100')),($line+'f'),$line.Replace($session,'invalid'))) {
    $rejected=$false
    try {Get-TruckRadioPilotSession -LogText $invalid -WriterId 4242 | Out-Null}catch{$rejected=$true}
    if(!$rejected){throw 'Invalid/ambiguous endpoint accepted'};$checks++
}
$tokens=$null;$parseErrors=$null
[void][Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../../tools/desktop/start-ets2-pilot.ps1'),[ref]$tokens,[ref]$parseErrors)
if($parseErrors.Count){throw 'Pilot launcher has parse errors'};$checks++
$result=@{passed=$true;checks=$checks;publicStreams=$false;gameLogRead=$false;gameFilesChanged=$false}|ConvertTo-Json
$output=[IO.File]::Open($Evidence,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
try {$writer=[IO.StreamWriter]::new($output);$writer.WriteLine($result);$writer.Dispose()}finally{$output.Dispose()}
Write-Output "PASS $checks pilot launcher checks"
