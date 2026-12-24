# Only validated session identifiers may be passed back to a batch launcher.
param([Parameter(Mandatory=$true)][ValidateSet('pilot','engineering','flightTest')][string]$Role)
$ErrorActionPreference='Stop'
$file=Join-Path (Split-Path -Parent $PSScriptRoot) '.local\sessions.json'
try {
    $settings=Get-Content -Raw -Encoding UTF8 -LiteralPath $file | ConvertFrom-Json
    $id=[Guid]::ParseExact([string]$settings.$Role,'D')
    if($id -eq [Guid]::Empty){throw 'Empty ID'}
    $id.ToString('D')
} catch {
    [Console]::Error.WriteLine("Configure $Role in .local\sessions.json (see examples\sessions.example.json).")
    exit 1
}
