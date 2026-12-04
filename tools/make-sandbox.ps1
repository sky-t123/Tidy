# Creates a messy test folder under %TEMP% for exercising Tidy safely.
# All development testing uses this sandbox — never real user folders.
param(
    [string]$Name = "TidySandbox"
)

$root = Join-Path $env:TEMP $Name
if (Test-Path $root) {
    Remove-Item $root -Recurse -Force
}
New-Item -ItemType Directory -Path $root | Out-Null

function New-SandboxFile {
    param([string]$RelPath, [string]$Content, [datetime]$Modified = (Get-Date))
    $full = Join-Path $root $RelPath
    $dir = Split-Path $full -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Set-Content -Path $full -Value $Content -Encoding utf8 -NoNewline
    (Get-Item $full).LastWriteTime = $Modified
}

$old = (Get-Date).AddYears(-2)
$older = (Get-Date).AddMonths(-14)
$recent = (Get-Date).AddDays(-3)

# Mixed file types scattered at the top level
New-SandboxFile "vacation-photo-001.jpg" ("fake-jpeg-data-" + ("x" * 500)) $recent
New-SandboxFile "vacation-photo-002.jpg" ("fake-jpeg-data-" + ("y" * 700)) $recent
New-SandboxFile "screenshot 2024.png" ("fake-png-data-" + ("z" * 300)) $older
New-SandboxFile "IMG_4411.png" ("fake-png-data-" + ("q" * 350)) $old
New-SandboxFile "report-final.docx" ("fake-docx-" + ("r" * 900)) $older
New-SandboxFile "report-final (1).docx" ("fake-docx-" + ("r" * 900)) $recent   # duplicate of report-final
New-SandboxFile "budget.xlsx" ("fake-xlsx-" + ("b" * 600)) $recent
New-SandboxFile "setup-installer.exe" ("fake-exe-" + ("e" * 2000)) $old
New-SandboxFile "notes.txt" "remember to clean this folder" $recent
New-SandboxFile "todo.txt" "1. stop hoarding files" $older

# Duplicates in different places
New-SandboxFile "song.mp3" ("fake-mp3-" + ("m" * 1500)) $old
New-SandboxFile "music backup\song.mp3" ("fake-mp3-" + ("m" * 1500)) $old
New-SandboxFile "music backup\song-copy.mp3" ("fake-mp3-" + ("m" * 1500)) $recent

# Old junk
New-SandboxFile "old stuff\ancient-notes.txt" "so old" $old
New-SandboxFile "old stuff\archive-2022.zip" ("fake-zip-" + ("a" * 1200)) $old
New-SandboxFile "temp downloads\installer (1).exe" ("fake-exe2-" + ("i" * 1800)) $older
New-SandboxFile "temp downloads\random.tmp" "temporary garbage" $old
New-SandboxFile "temp downloads\another.tmp" "more garbage" $old

# Nested junk folders
New-SandboxFile "misc\deeper\even deeper\lost-file.pdf" ("fake-pdf-" + ("p" * 400)) $older
New-SandboxFile "misc\deeper\stray-note.txt" "why am I here" $old

# A few large dummy files (~2-5 MB)
$big = "0123456789abcdef" * 131072   # ~2 MB
New-SandboxFile "big-video-export.mp4" ($big + $big) $old
New-SandboxFile "disk-image-backup.iso" ($big + $big + "tail") $older
New-SandboxFile "misc\huge-log.log" $big $old

# Empty folders
New-Item -ItemType Directory -Path (Join-Path $root "empty folder") | Out-Null
New-Item -ItemType Directory -Path (Join-Path $root "old stuff\nothing here") | Out-Null
New-Item -ItemType Directory -Path (Join-Path $root "misc\void") | Out-Null

$count = (Get-ChildItem $root -Recurse -File).Count
$size = [math]::Round((Get-ChildItem $root -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Host "Sandbox ready: $root"
Write-Host "$count files, $size MB. Drag this folder onto the Tidy pet."
