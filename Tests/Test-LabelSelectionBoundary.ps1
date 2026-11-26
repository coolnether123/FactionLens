param()

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$patch = [System.IO.File]::ReadAllText(
    (Join-Path $root 'Source\Patches\WorldLabelPatch.cs'))
$overlay = [System.IO.File]::ReadAllText(
    (Join-Path $root 'Source\Presentation\WorldLabelOverlay.cs'))

$failures = [System.Collections.Generic.List[string]]::new()
if ($patch -notmatch
    'prefix:\s*new HarmonyMethod' -or
    $patch -notmatch
    'BeforeWorldSelectorOnGui')
{
    $failures.Add(
        'Label clicks must run before vanilla can consume MouseDown.')
}
if ($overlay -notmatch
    'EventType\.MouseDown' -or
    $overlay -notmatch
    '(?s)IsSettingsClick\(currentEvent\).*?LabelSelection\.CanSelect\(currentEvent\.button, settingsClick\).*?BindAndHandleInput\(label, selectLabel && IsSelectableLabel\(label\.WorldObject\)\)')
{
    $failures.Add(
        'Only left-button MouseDown may select a label.')
}
if ($overlay -notmatch
    'Find\.WorldSelector\.ClearSelection\(\)' -or
    $overlay -notmatch
    'Find\.WorldSelector\.Select\(')
{
    $failures.Add(
        'Label clicks must replace selection through WorldSelector.')
}
if ($overlay -notmatch
    'pendingSelection\s*=\s*worldObject' -or
    $patch -notmatch
    'AfterWorldSelectorOnGui\(\) => Presentation\.WorldLabelOverlay\.ApplyPendingSelection\(\)')
{
    $failures.Add(
        'The prefix must capture the click and the postfix must apply ' +
        'selection after vanilla input handling.')
}
if ($overlay -notmatch
    'Event\.current\.Use\(\)')
{
    $failures.Add(
        'A handled nameplate click must be consumed.')
}

if ($failures.Count -gt 0)
{
    foreach ($failure in $failures)
    {
        Write-Error $failure
    }
    exit 1
}

Write-Output (
    'PASS: world-object nameplates capture clicks before vanilla and ' +
    'apply exact selection afterward.')
