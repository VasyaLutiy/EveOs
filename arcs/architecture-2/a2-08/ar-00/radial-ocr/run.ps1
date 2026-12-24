param([switch]$Fetch, [ValidateRange(1,50)][int]$Repeat=5, [ValidateSet('fast','best','both')][string]$ModelSet='both')
$ErrorActionPreference = 'Stop'
$oldPath = $env:Path
Push-Location (Join-Path $PSScriptRoot '..\..\..\..\..')
try {
    $cache = Join-Path (Get-Location) 'bin\motion-ocr'
    $zip = "$cache\tesseract.5.2.0.zip"
    $model = "$cache\tessdata\eng.traineddata"
    New-Item -ItemType Directory -Force -Path "$cache\tessdata" | Out-Null
    New-Item -ItemType Directory -Force -Path "$cache\best" | Out-Null
    function Resolve-OcrFile($path, $url, $hash) {
        if (!(Test-Path -LiteralPath $path)) {
            if (!$Fetch) { throw "Missing $path. Run with -Fetch to download." }
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $path -TimeoutSec 60
        }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hash) { throw "SHA256 mismatch for $path" }
    }
    Resolve-OcrFile $zip 'https://api.nuget.org/v3-flatcontainer/tesseract/5.2.0/tesseract.5.2.0.nupkg' '202D82FC7C7D8384DF7DA57206D5E1F456CCDABD648C46E67CDFAA3A911D4795'
    if ($ModelSet -ne 'best') {
        Resolve-OcrFile $model 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/4.1.0/eng.traineddata' '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2'
    }
    if ($ModelSet -ne 'fast') {
        Resolve-OcrFile "$cache\best\eng.traineddata" 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_best/4.1.0/eng.traineddata' '8280AED0782FE27257A68EA10FE7EF324CA0F8D85BD2FD145D1C2B560BCB66BA'
    }
    Expand-Archive -LiteralPath $zip -DestinationPath "$cache\package" -Force
    $exe = 'bin\EveOS.RadialBench.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /r:System.Drawing.dll "/r:$cache\package\lib\net48\Tesseract.dll" "/out:$exe" src\Reflexes\Combat\CombatNumbers.cs "$PSScriptRoot\RadialBench.cs"
    if ($LASTEXITCODE) { throw 'Build failed' }
    $env:Path = "$cache\package\x64;$oldPath"
    if (!(Test-Path "$env:WINDIR\System32\vcruntime140_1.dll")) {
        # Some machines already have the Microsoft runtime alongside 64-bit Python.
        $runtime = Get-ChildItem "$env:LOCALAPPDATA\Python\pythoncore-*-64\vcruntime140_1.dll" -ErrorAction SilentlyContinue |
            Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -eq 'Valid' } | Select-Object -First 1
        if (!$runtime) { throw 'Missing Microsoft VC++ x64 runtime (vcruntime140_1.dll)' }
        $env:Path = "$($runtime.DirectoryName);$env:Path"
    }
    foreach ($kind in 'fast','best') {
        if ($ModelSet -ne 'both' -and $kind -ne $ModelSet) { continue }
        & ".\$exe" "$PSScriptRoot\rows.csv" $Repeat $kind
        if ($LASTEXITCODE) { throw 'Benchmark failed' }
    }
} finally { $env:Path = $oldPath; Pop-Location }
