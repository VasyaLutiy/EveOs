# The manifest describes deployment inputs. Archival files are deliberately not read here.
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$entries=@(Import-Csv -LiteralPath (Join-Path $repo 'assets\combat\manifest.csv'))
if ($entries.Count -lt 26 -or @($entries.Path | Sort-Object -Unique).Count -ne $entries.Count) {throw 'Invalid combat assets'}
foreach ($entry in $entries) {
    if ($entry.Path -notmatch '^assets\\combat\\(digits\\(labels\.csv|[0-9]+\.jpg)|templates\\(npcs\.csv|[a-z0-9-]+\.(jpg|png)))$' -or
        $entry.SHA256 -notmatch '^[0-9a-f]{64}$') {throw "Invalid combat manifest row: $($entry.Path)"}
}
if ($entries[0].Path -ne 'assets\combat\digits\labels.csv') {throw 'Expected labels.csv first'}
$catalog='assets\combat\templates\npcs.csv'
if ($entries.Path -notcontains $catalog) {throw 'Missing NPC catalog'}
if(Test-Path -LiteralPath (Join-Path $repo $catalog)){
    foreach($row in (Get-Content -LiteralPath (Join-Path $repo $catalog) | Select-Object -Skip 1)){
        $fields=$row.Split(',')
        if($fields.Count -ne 7){throw 'Invalid NPC catalog entry'}
        foreach($index in 1,4){
            if($entries.Path -cnotcontains ('assets\combat\templates\'+$fields[$index])){throw "Unlisted NPC template: $($fields[$index])"}
        }
    }
}
$labelPath=Join-Path $repo $entries[0].Path
if (Test-Path -LiteralPath $labelPath -PathType Leaf) {
    $labels=@(Get-Content -LiteralPath $labelPath)
    if ($labels.Count -ne 15) {throw 'Expected 15 training rows'}
    for ($n=0;$n -lt 15;$n++) {
        if ($entries[$n+1].Path -cne ('assets\combat\digits\'+$labels[$n].Split(',')[0])) {
            throw "Unexpected training image at row $($n+1)"
        }
    }
}
$entries
