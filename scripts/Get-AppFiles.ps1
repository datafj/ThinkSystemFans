param([Parameter(Mandatory)][string]$Source)

$required = 'ThinkSystemFans.exe', 'ThinkSystemFans.dll', 'ThinkSystemFans.deps.json',
    'ThinkSystemFans.runtimeconfig.json', 'LICENSE'
foreach ($name in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $Source $name) -PathType Leaf)) {
        throw "Missing $name. Publish the app again."
    }
}

Get-ChildItem -LiteralPath $Source -File | Where-Object {
    $_.Name -in $required -or $_.Name -eq 'createdump.exe' -or $_.Extension -eq '.dll'
}
Get-ChildItem -LiteralPath $Source -Directory | Where-Object {
    $_.Name -cmatch '^[a-z]{2,3}(-[A-Za-z]{2,4})?$'
} | ForEach-Object {
    Get-ChildItem -LiteralPath $_.FullName -File -Filter '*.resources.dll'
}
