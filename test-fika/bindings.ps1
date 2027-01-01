param([Parameter(Mandatory)][string]$Game, [Parameter(Mandatory)][string]$Headless)
$ErrorActionPreference = 'Stop'
Add-Type -Path "$Game\BepInEx\core\Mono.Cecil.dll"
$modules = @()
try {
    foreach ($file in @("$Game\BepInEx\plugins\Fika\Fika.Core.dll",
        "$Headless\BepInEx\plugins\Fika\Fika.Headless.dll",
        "$PSScriptRoot\..\Fika\bin\Release\LastShift.Fika.dll",
        "$PSScriptRoot\..\Client\bin\Release\LastShift.dll")) {
        $modules += [Mono.Cecil.ModuleDefinition]::ReadModule([IO.Path]::GetFullPath($file))
    }
    $core, $hostMod, $adapter, $shift = $modules
    $plugin = $adapter.GetType('LastShift.FikaSupport.Plugin')
    function Test-HookBinding($module, $type, $name, $prefix) {
        $target = @($module.GetType($type).Methods | Where-Object Name -eq $name)
        $patch = @($plugin.Methods | Where-Object Name -eq $prefix)
        if ($target.Count -ne 1 -or $patch.Count -ne 1) { throw "Missing/ambiguous $type.$name or $prefix" }
        foreach ($param in $patch[0].Parameters) {
            if ($param.Name -match '^__(\d+)$') {
                $actual = $target[0].Parameters[[int]$Matches[1]].ParameterType.FullName
                if (!$actual -or $actual -ne $param.ParameterType.FullName.TrimEnd('&')) {
                    throw "Wrong argument for $prefix $($param.Name) ($actual)"
                }
            }
        }
        Write-Output "PASS $prefix matches $type.$name"
    }
    Test-HookBinding $hostMod 'Fika.Headless.FikaHeadlessPlugin' 'OnFikaStartRaid' 'BeforeRequest'
    Test-HookBinding $hostMod 'Fika.Headless.Patches.GameMode.Headless_LocalGameCreator_Patch' 'CreateFikaGame' 'SelectRun'
    Test-HookBinding $core 'Fika.Core.Main.Patches.LocalGame.TarkovApplication_LocalGameCreator_Patch' 'CreateFikaGame' 'SelectRun'
    Test-HookBinding $hostMod 'Fika.Headless.Classes.GameMode.HeadlessGame' 'Create' 'CreateHost'
    Test-HookBinding $core 'Fika.Core.Main.GameMode.CoopGame' 'Create' 'CreateClient'
    $start = $hostMod.GetType('Fika.Headless.FikaHeadlessPlugin')
    $body = $start.NestedTypes.Where({$_.Name -like '<BeginFikaStartRaid>*'})[0].Methods.Where({$_.Name -eq 'MoveNext'})[0].Body
    $calls = $body.Instructions | Where-Object { $_.OpCode.Name -in 'call','callvirt' } | ForEach-Object { $_.Operand.Name }
    $selection = [array]::IndexOf($calls,'set_SelectedLocation')
    if ($selection -lt 0 -or $selection -ge [array]::IndexOf($calls,'AwaitUnsafeOnCompleted')) { throw 'Async lookup changed' }
    $map = $shift.GetType('LastShift.MapEntry')
    $factory = Get-Content -LiteralPath "$Game\SPT_Runtime\SPT_Data\database\locations\factory4_day\base.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($factory['_Id'] -ne $map.Fields.Where({$_.Name -eq 'FactoryId'})[0].Constant -or
        $map.Fields.Where({$_.Name -eq 'EntryId'})[0].Constant -ne '6b34f1a05c0a5e0000000001') { throw 'Wrong location IDs' }
    if ($shift.AssemblyReferences.Name -contains 'Fika.Core') { throw 'Unexpected Fika dependency in base client' }
    if ($adapter.AssemblyReferences.Name -contains 'Fika.Headless') { throw 'Player would depend on Fika.Headless' }
    Write-Output 'PASS Factory map IDs, lookup before await, dependency boundaries'
}
finally { foreach ($module in $modules) { $module.Dispose() } }
