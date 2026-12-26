#Requires -RunAsAdministrator
# Enabling a policy without changing it must not change the service. The defaults of the policy
# template must therefore be the ones that the installed service created in the registry.
$ErrorActionPreference = 'Stop'
$templates = Join-Path $PSScriptRoot '../ADMX'
[xml]$policies = Get-Content -Raw (Join-Path $templates 'WinFIMLog.admx')
[xml]$texts = Get-Content -Raw (Join-Path $templates 'en-US/WinFIMLog.adml')
$service = Get-ItemProperty 'HKLM:\SOFTWARE\WinFIMLog'

# The policy editor rejects a template that refers to a text or an input form that does not exist.
$resources = $texts.policyDefinitionResources.resources
$defined = @($resources.stringTable.string.id | ForEach-Object { "string.$_" }) +
    @($resources.presentationTable.presentation.id | ForEach-Object { "presentation.$_" })
$missing = [regex]::Matches($policies.OuterXml, '\$\(([^)]+)\)') | ForEach-Object { $_.Groups[1].Value } |
    Where-Object { $_ -cnotin $defined }
if ($missing) { throw "The template refers to undefined texts or forms: $($missing -join ', ')" }

$defaults = @{}
foreach ($presentation in $resources.presentationTable.presentation) {
    foreach ($box in $presentation.decimalTextBox) { if ($box) { $defaults[$box.refId] = [int]$box.defaultValue } }
    foreach ($box in $presentation.checkBox) { if ($box) { $defaults[$box.refId] = [int]($box.defaultChecked -eq 'true') } }
}

$compared = 0
$wrong = foreach ($elements in $policies.policyDefinitions.policies.policy.elements) {
    foreach ($element in @($elements.decimal) + @($elements.boolean)) {
        if (-not $element) { continue }
        $compared++
        $expected = $service.($element.valueName)
        $actual = $defaults[$element.id]
        Write-Host "$($element.valueName): template $actual, service $expected"
        if ($actual -ne $expected) { $element.valueName }
    }
}
if (-not $compared) { throw 'The template contains no value to compare.' }
if ($wrong) { throw "The policy template has other defaults than the service: $($wrong -join ', ')" }
Write-Host 'Policy template test passed.' -ForegroundColor Green
