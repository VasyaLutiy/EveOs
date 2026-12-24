Add-Type -AssemblyName System.Drawing
$b=[Drawing.Bitmap]::new("$pwd/observer/field-20261222-131951-282/ov-000.png")
foreach($y in 109,133,157,277,397){
foreach($x in 45,295,370,429,487,546){
$xs=foreach($i in $x..($x+56)){
$m=0;foreach($j in ($y-6)..($y+6)){$m=[Math]::Max($m,[int]$b.GetPixel($i,$j).G)}
if($m -gt 153){$i}
}
"$y "+($xs -join ',')
}}
$b.Dispose()
