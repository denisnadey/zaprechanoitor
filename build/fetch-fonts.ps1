# Downloads Caveat and Nunito (SIL Open Font License) as static TTF files for the WPF app.
# Non-fatal: without them the app falls back to Segoe Print / Segoe UI.
param([string] $Dest = "src/Zapret.App/Fonts")
New-Item -ItemType Directory -Force -Path $Dest | Out-Null
$families = @{ 'Caveat' = @(700); 'Nunito' = @(600, 700, 800) }
foreach ($name in $families.Keys) {
    foreach ($w in $families[$name]) {
        try {
            # curl's default user agent makes Google Fonts answer with plain TrueType files
            $css = & curl.exe -sSfL "https://fonts.googleapis.com/css2?family=$($name):wght@$w"
            $url = ([regex]::Matches(($css -join "`n"), 'url\((https://[^)]+\.ttf)\)') | Select-Object -First 1).Groups[1].Value
            if (-not $url) { throw "no ttf url in css" }
            & curl.exe -sSfL -o (Join-Path $Dest "$name-$w.ttf") $url
            Write-Host "font $name $w ok"
        } catch {
            Write-Warning "font $name $w not downloaded: $_"
        }
    }
}
